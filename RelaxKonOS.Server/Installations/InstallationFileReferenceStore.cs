using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using RelaxKonOS.Server.Files;
using Microsoft.Extensions.Logging;
using RelaxKonOS.Protocol.Installations;

namespace RelaxKonOS.Server.Installations;

/// <summary>
/// Keeps selected archive paths out of the durable installation protocol. References are
/// short-lived, bound to their creator and revalidated before the worker opens the file.
/// </summary>
public sealed class InstallationFileReferenceStore(IHostEnvironment environment, ILogger<InstallationFileReferenceStore> logger,
    TimeProvider? clock = null) : BackgroundService
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(20);
    // Every currently supported managed runtime has a 128 MiB archive limit. Keep the shared
    // transport cap at that boundary so a malformed upload cannot consume host disk first.
    public const long MaximumUploadedPackageBytes = 128L * 1024 * 1024;
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    // Account for writers, pending references and installer-owned snapshots together.
    internal const int MaximumConcurrentUploads = 8;
    private readonly SemaphoreSlim _slots = new(MaximumConcurrentUploads, MaximumConcurrentUploads);
    private volatile bool _stopping;
    private string UploadRoot => Path.Combine(Storage.ServerDataDirectory.Resolve(environment), "installation-packages");

    public InstallationFileReferenceDto Create(InstallationServiceId service, string actor, string path)
    {
        PurgeExpired();
        try
        {
            var fileName = Path.GetFileName(path);
            if (!Path.IsPathFullyQualified(path) || !ValidName(fileName)) throw new InvalidDataException();
            var files = new PinnedDirectoryReader([Path.GetDirectoryName(path)!]);
            var stamp = files.Identify(path);
            var digest = files.Digest(path, stamp, MaximumUploadedPackageBytes);
            var length = new FileInfo(path).Length;
            if (length is <= 0 or > MaximumUploadedPackageBytes || files.Identify(path) != stamp)
                throw new InvalidDataException();
            return Register(service, actor, fileName, length, digest, () =>
            {
                var file = files.ReadPinned(path, (int)length);
                if (file.PathStamp != stamp) throw new InvalidDataException();
                return file.Bytes;
            }, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException)
        {
            throw new InstallationException(InstallationProblemCodes.FileReferenceUnavailable, 400);
        }
    }

    private static bool ValidName(string? name) => !string.IsNullOrWhiteSpace(name) && name.Length <= 128 &&
        !name.Any(char.IsControl);

    private InstallationFileReferenceDto Register(InstallationServiceId service, string actor, string fileName,
        long length, string digest, Func<ReadOnlyMemory<byte>> snapshot, FileStream? upload)
    {
        var id = Guid.NewGuid().ToString("N");
        var expires = _clock.GetUtcNow().Add(Lifetime);
        var entry = new Entry(service, InstallationOperationStore.Reference(actor), fileName, length, expires, digest, snapshot, upload);
        lock (_entries)
        {
            if (_stopping || !_entries.TryAdd(id, entry))
                throw new InstallationException(InstallationProblemCodes.StoreUnavailable, 503);
        }
        return new(id, fileName, length, expires);
    }

    /// <summary>
    /// Copies a package selected or downloaded by the desktop host into a private, short-lived
    /// server staging area. The installation worker consumes it through the same actor-bound
    /// reference used for server-resident files, so client paths never enter an operation record.
    /// </summary>
    public async Task<InstallationFileReferenceDto> StageUploadAsync(InstallationServiceId service, string actor,
        string fileName, Stream content, long? declaredLength, CancellationToken cancellationToken)
    {
        PurgeExpired();
        var safeFileName = Path.GetFileName(fileName);
        if (!ValidName(safeFileName) || declaredLength is <= 0 or > MaximumUploadedPackageBytes)
            throw new InstallationException(InstallationProblemCodes.FileReferenceUnavailable, 400);

        cancellationToken.ThrowIfCancellationRequested();
        if (_stopping || !_slots.Wait(0))
            throw new InstallationException(InstallationProblemCodes.StoreUnavailable, 503);
        try
        {
            return await WriteUploadAsync(service, actor, safeFileName!, content, declaredLength, cancellationToken);
        }
        catch
        {
            _slots.Release();
            throw;
        }
    }

    private async Task<InstallationFileReferenceDto> WriteUploadAsync(InstallationServiceId service, string actor,
        string safeFileName, Stream content, long? declaredLength, CancellationToken cancellationToken)
    {
        FileStream output;
        try
        {
            var root = UploadRoot;
            Directory.CreateDirectory(root);
            output = new InstallationUploadDirectory(root).Create();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            logger.LogWarning("Private installation staging is unavailable.");
            throw new InstallationException(InstallationProblemCodes.StoreUnavailable, 503);
        }
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long total = 0;
            while (true)
            {
                var read = await content.ReadAsync(buffer, cancellationToken);
                if (read == 0) break;
                total += read;
                if (total > MaximumUploadedPackageBytes)
                    throw new InstallationException(InstallationProblemCodes.FileReferenceUnavailable, 400);
                await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                hash.AppendData(buffer, 0, read);
            }
            if (total == 0 || declaredLength is { } length && length != total)
                throw new InstallationException(InstallationProblemCodes.FileReferenceUnavailable, 400);
            await output.FlushAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return Register(service, actor, safeFileName, total, Convert.ToHexString(hash.GetHashAndReset()), () =>
            {
                if (output.Length != total) throw new InvalidDataException();
                output.Position = 0;
                var bytes = new byte[(int)total];
                output.ReadExactly(bytes);
                return bytes;
            }, output);
        }
        catch
        {
            await output.DisposeAsync();
            throw;
        }
    }

    private Entry? Take(InstallationServiceId service, string actor, string id)
    {
        if (string.IsNullOrWhiteSpace(id) || !_entries.TryGetValue(id, out var entry) ||
            entry.Service != service || entry.ActorReference != InstallationOperationStore.Reference(actor)) return null;
        return _entries.TryRemove(new KeyValuePair<string, Entry>(id, entry)) ? entry : null;
    }

    internal void Discard(InstallationServiceId service, string actor, string id)
    {
        if (Take(service, actor, id) is { } entry) Cleanup(entry);
    }

    public InstallationFileSource Open(InstallationServiceId service, string actor, string id)
    {
        PurgeExpired();
        var entry = Take(service, actor, id)
            ?? throw new InstallationException(InstallationProblemCodes.FileReferenceUnavailable, 409);
        try
        {
            // Stream the exact bytes checked here. A concurrent writer must not change
            // the native installer's input between verification and consumption.
            if (entry.ExpiresAt <= _clock.GetUtcNow()) throw new InvalidDataException();
            var snapshot = entry.Snapshot();
            if (snapshot.Length != entry.Length ||
                Convert.ToHexString(SHA256.HashData(snapshot.Span)) != entry.Digest ||
                !MemoryMarshal.TryGetArray(snapshot, out var bytes) || bytes.Array == null)
                throw new InvalidDataException();
            return new InstallationFileSource(new MemoryStream(bytes.Array, bytes.Offset, bytes.Count, writable: false),
                entry.FileName, entry.Length, () => Cleanup(entry));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Cleanup(entry);
            throw new InstallationException(InstallationProblemCodes.FileReferenceUnavailable, 409);
        }
        catch
        {
            Cleanup(entry);
            throw;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1), _clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken)) PurgeExpired();
        }
        finally
        {
            lock (_entries) _stopping = true;
            foreach (var pair in _entries)
                if (_entries.TryRemove(pair)) Cleanup(pair.Value);
        }
    }

    private void PurgeExpired()
    {
        var now = _clock.GetUtcNow();
        foreach (var pair in _entries.Where(pair => pair.Value.ExpiresAt <= now))
            if (_entries.TryRemove(pair)) Cleanup(pair.Value);
    }

    private void Cleanup(Entry entry)
    {
        if (entry.Upload == null) return;
        try { entry.Upload.Dispose(); }
        finally { _slots.Release(); }
    }

    private sealed record Entry(InstallationServiceId Service, string ActorReference, string FileName, long Length,
        DateTimeOffset ExpiresAt, string Digest, Func<ReadOnlyMemory<byte>> Snapshot, FileStream? Upload);
}

public sealed class InstallationFileSource(Stream stream, string fileName, long length, Action? cleanup) : IDisposable
{
    private Action? _cleanup = cleanup;
    public Stream Stream { get; } = stream;
    public string FileName { get; } = fileName;
    public long Length { get; } = length;
    public void Dispose()
    {
        Stream.Dispose();
        Interlocked.Exchange(ref _cleanup, null)?.Invoke();
    }
}
