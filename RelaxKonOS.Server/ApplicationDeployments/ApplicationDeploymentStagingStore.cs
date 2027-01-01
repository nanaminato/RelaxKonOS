using System.Collections.Concurrent;
using RelaxKonOS.Protocol.ApplicationDeployments;

namespace RelaxKonOS.Server.ApplicationDeployments;

/// <summary>
/// Server-private staging area for deployment archives. A staged archive is bound to the operator
/// who staged it and expires; the host path never appears in a deployment request or an operation
/// record. Entries live under the deployment root, so cleanup can never reach another application's
/// or another user's resources.
/// </summary>
internal sealed class ApplicationDeploymentStagingStore
{
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly string _root;
    private readonly ApplicationDeploymentOptions _options;
    private readonly ILogger<ApplicationDeploymentStagingStore> _logger;

    public ApplicationDeploymentStagingStore(IHostEnvironment environment, ApplicationDeploymentOptions options,
        ILogger<ApplicationDeploymentStagingStore> logger)
    {
        this._options = options;
        this._logger = logger;
        _root = Path.Combine(environment.ContentRootPath, options.RootDirectory, "staging");
    }

    /// <summary>Streams an upload into the staging area, enforcing the byte limit while writing.</summary>
    public async Task<DeploymentStagedFileDto> StageAsync(string fileName, Stream content, string actor, CancellationToken cancellationToken)
    {
        PurgeExpired();
        var safeName = SanitizeFileName(fileName);
        var id = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(_root);
        var temporary = Path.Combine(_root, id + ".uploading");
        var destination = Path.Combine(_root, id + ".archive");
        long length = 0;
        _logger.LogInformation("Application deployment archive staging started. FileName={FileName}, MaximumBytes={MaximumBytes}",
            safeName, _options.MaximumArchiveBytes);
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                var buffer = new byte[81920];
                int read;
                while ((read = await content.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    length += read;
                    if (length > _options.MaximumArchiveBytes)
                    {
                        _logger.LogWarning("Application deployment archive staging rejected an oversized upload. FileName={FileName}, ReceivedBytes={ReceivedBytes}, MaximumBytes={MaximumBytes}",
                            safeName, length, _options.MaximumArchiveBytes);
                        throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ArchiveTooLarge, 400);
                    }
                    await stream.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                }
                await stream.FlushAsync(cancellationToken);
            }
            if (length == 0)
            {
                _logger.LogWarning("Application deployment archive staging rejected an empty upload. FileName={FileName}", safeName);
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ArchiveUnavailable, 400);
            }
            File.Move(temporary, destination);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Application deployment archive staging failed. FileName={FileName}, ReceivedBytes={ReceivedBytes}",
                safeName, length);
            if (File.Exists(temporary)) File.Delete(temporary);
            if (File.Exists(destination)) File.Delete(destination);
            throw;
        }

        var expiresAt = Expiry();
        _entries[id] = new Entry(ApplicationDeploymentValidation.Reference(actor), safeName, destination, length, expiresAt);
        _logger.LogInformation("Application deployment archive staging completed. ReferenceId={ReferenceId}, FileName={FileName}, Bytes={Bytes}, ExpiresAt={ExpiresAt}",
            id, safeName, length, expiresAt);
        return new DeploymentStagedFileDto(id, safeName, length, expiresAt);
    }

    internal void RequireOwner(string referenceId, string owner) => _ = Owned(referenceId, owner);

    private Entry Owned(string referenceId, string owner)
    {
        PurgeExpired();
        if (string.IsNullOrWhiteSpace(referenceId) || string.IsNullOrWhiteSpace(owner)
            || !_entries.TryGetValue(referenceId, out var entry)
            || entry.ActorReference != ApplicationDeploymentValidation.Reference(owner))
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.FileReferenceUnavailable, 409);
        return entry;
    }

    /// <summary>Opens a staged archive for the operator that staged it; the entry survives to expiry
    /// so a retried deployment can reuse the same upload.</summary>
    public StagedArchive Open(string referenceId, string actor)
    {
        var entry = Owned(referenceId, actor);
        if (entry.ExpiresAt <= DateTimeOffset.UtcNow
            || !TryInspect(entry.Path, out var path, out var info) || info.Length != entry.Length)
        {
            if (_entries.TryRemove(referenceId, out var removed)) RemoveFile(removed.Path);
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.FileReferenceUnavailable, 409);
        }
        try
        {
            var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.SequentialScan);
            return new StagedArchive(stream, entry.FileName, entry.Length);
        }
        catch (IOException)
        {
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.FileReferenceUnavailable, 409);
        }
    }

    /// <summary>Drops one staged archive. It only ever removes a file created by this store.</summary>
    public void Discard(string referenceId, string actor)
    {
        if (string.IsNullOrWhiteSpace(referenceId) || !_entries.TryGetValue(referenceId, out var entry)) return;
        if (entry.ActorReference != ApplicationDeploymentValidation.Reference(actor)) return;
        if (_entries.TryRemove(referenceId, out var removed)) RemoveFile(removed.Path);
    }

    private void PurgeExpired()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var pair in _entries.Where(pair => pair.Value.ExpiresAt <= now))
            if (_entries.TryRemove(pair.Key, out var entry)) RemoveFile(entry.Path);
    }

    private DateTimeOffset Expiry() => DateTimeOffset.UtcNow.AddMinutes(Math.Clamp(_options.StagingLifetimeMinutes, 5, 240));

    private static void RemoveFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { /* A later purge retries; a failed cleanup never fails the operation. */ }
        catch (UnauthorizedAccessException) { }
    }

    private static string SanitizeFileName(string fileName)
    {
        var name = Path.GetFileName(fileName ?? string.Empty);
        if (string.IsNullOrWhiteSpace(name)) return "archive.zip";
        var cleaned = new string([.. name.Where(character => !char.IsControl(character))]);
        return cleaned.Length <= 128 ? cleaned : cleaned[..128];
    }

    private static bool TryInspect(string value, out string path, out FileInfo info)
    {
        path = string.Empty; info = null!;
        try
        {
            if (string.IsNullOrWhiteSpace(value) || !Path.IsPathFullyQualified(value)) return false;
            path = Path.GetFullPath(value);
            if (Directory.Exists(path) || !File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) return false;
            info = new FileInfo(path);
            return info.Exists && info.Length > 0;
        }
        catch { return false; }
    }

    private sealed record Entry(string ActorReference, string FileName, string Path, long Length, DateTimeOffset ExpiresAt);
}

/// <summary>A staged archive stream. Its text is never surfaced to a client.</summary>
internal sealed class StagedArchive(Stream stream, string fileName, long length) : IDisposable
{
    public Stream Stream { get; } = stream;
    public string FileName { get; } = fileName;
    public long Length { get; } = length;
    public void Dispose() => Stream.Dispose();
}
