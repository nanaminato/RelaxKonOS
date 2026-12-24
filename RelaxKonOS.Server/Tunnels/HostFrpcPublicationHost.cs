using System.Collections.Concurrent;
using System.Security.Cryptography;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.Tunnels;

// Production host adapter for P3-05 frpc conditional publication.
// Owns per-target/draft locks, independent AES-GCM recovery journals, atomic file replacement
// with 0600 permissions, and delegates service reload + controlled traffic probing.
internal sealed class HostFrpcPublicationHost : IFrpcPublicationHost
{
    private readonly string dataRoot;
    private readonly string journalRoot;
    private readonly Func<FrpcTarget, CancellationToken, Task<bool>>? reloader;
    private readonly Func<FrpcTrafficRequest, CancellationToken, Task<FrpcTrafficEvidence?>>? trafficProbe;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> locks = new(StringComparer.Ordinal);

    internal HostFrpcPublicationHost(
        string dataRoot,
        Func<FrpcTarget, CancellationToken, Task<bool>>? reloader = null,
        Func<FrpcTrafficRequest, CancellationToken, Task<FrpcTrafficEvidence?>>? trafficProbe = null)
    {
        this.dataRoot = Path.GetFullPath(dataRoot);
        journalRoot = Path.Combine(this.dataRoot, "tunnels", "recovery");
        this.reloader = reloader;
        this.trafficProbe = trafficProbe;
    }

    public bool SupportsPublication(FrpcTarget target) =>
        target.Owner == FrpcOwner.ServerChild && reloader != null && trafficProbe != null &&
        File.Exists(Path.Combine(journalRoot, ".journal.key"));

    private byte[] LoadJournalKey()
    {
        var keyPath = Path.Combine(journalRoot, ".journal.key");
        if ((File.GetAttributes(journalRoot) & FileAttributes.ReparsePoint) != 0 ||
            (File.GetAttributes(keyPath) & FileAttributes.ReparsePoint) != 0 ||
            OperatingSystem.IsLinux() && File.GetUnixFileMode(keyPath) != (UnixFileMode.UserRead | UnixFileMode.UserWrite))
            throw new IOException("Unprotected frpc journal key");
        using var file = File.OpenRead(keyPath);
        if (file.Length != 32) throw new IOException("Invalid frpc journal key");
        var key = new byte[32];
        try { file.ReadExactly(key); return key; }
        catch { CryptographicOperations.ZeroMemory(key); throw; }
    }

    private string ActiveConfigPath(FrpcTarget target) => target.Owner switch
    {
        FrpcOwner.ServerChild => Path.Combine(dataRoot, "tunnels", "frp", target.Service, "frpc.toml"),
        _ => throw new PlatformNotSupportedException()
    };

    private sealed class MultiLease(SemaphoreSlim first, SemaphoreSlim? second) : IDisposable
    {
        public void Dispose()
        {
            second?.Release();
            first.Release();
        }
    }

    public async Task<IDisposable> AcquireAsync(FrpcTarget target, Guid profileId, CancellationToken ct)
    {
        var k1 = $"target:{(int)target.Owner}:{target.Service}";
        var k2 = $"draft:{profileId:N}";
        var ordered = string.CompareOrdinal(k1, k2) <= 0 ? (k1, k2) : (k2, k1);
        var s1 = locks.GetOrAdd(ordered.Item1, _ => new SemaphoreSlim(1, 1));
        var s2 = ordered.Item1 == ordered.Item2 ? null : locks.GetOrAdd(ordered.Item2, _ => new SemaphoreSlim(1, 1));
        await s1.WaitAsync(ct);
        try
        {
            if (s2 != null) await s2.WaitAsync(ct);
            return new MultiLease(s1, s2);
        }
        catch
        {
            s1.Release();
            throw;
        }
    }

    public FrpcRecoveryJournal OpenJournal(FrpcTarget target)
    {
        if (!Guid.TryParseExact(target.Service, "N", out var id) || id == Guid.Empty ||
            id.ToString("N") != target.Service || !Enum.IsDefined(target.Owner)) throw new InvalidDataException();
        var key = LoadJournalKey();
        try
        {
            var dir = Path.Combine(journalRoot, $"{(int)target.Owner}-{target.Service}");
            if (SupportsPublication(target)) Directory.CreateDirectory(dir);
            void Verify()
            {
                if (!Directory.Exists(dir) || (File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Invalid frpc recovery directory");
            }
            Verify();
            return new FrpcRecoveryJournal(dir, key, Verify);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    public async Task<FrpcActiveFile?> ReadActiveAsync(FrpcTarget target, CancellationToken ct)
    {
        var path = ActiveConfigPath(target);
        if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return null;
        var info = new FileInfo(path);
        if (info.Length is <= 0 or > 1024 * 1024) return null;
        var bytes = await File.ReadAllBytesAsync(path, ct);
        var revision = Convert.ToHexString(SHA256.HashData(bytes));
        var identity = $"{info.Length}:{info.LastWriteTimeUtc.Ticks}:{revision[..16]}";
        return new FrpcActiveFile(identity, revision, bytes);
    }

    public Task<bool> ValidateCandidateAsync(FrpcTarget target, ReadOnlyMemory<byte> candidate, CancellationToken ct)
    {
        if (candidate.Length is <= 0 or > 1024 * 1024) return Task.FromResult(false);
        var key = RandomNumberGenerator.GetBytes(32);
        try
        {
            var parsed = FrpcConfigurationReader.Read(candidate.Span, key);
            return Task.FromResult(parsed is { WriterLayout: true } && parsed.Proxies.Count > 0);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    public async Task<FrpcActiveFile?> ReplaceAsync(FrpcTarget target, FrpcActiveFile expected, ReadOnlyMemory<byte> content,
        Func<Task<bool>> current)
    {
        if (!SupportsPublication(target) || !await current()) return null;
        var path = ActiveConfigPath(target);
        var live = await ReadActiveAsync(target, CancellationToken.None);
        if (live == null || live.Identity != expected.Identity || live.Revision != expected.Revision ||
            !live.Bytes.AsSpan().SequenceEqual(expected.Bytes))
            return null;

        var dir = Path.GetDirectoryName(path) ?? throw new IOException();
        var tmp = Path.Combine(dir, $".frpc-{Guid.NewGuid():N}.tmp");
        try
        {
            var opts = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (OperatingSystem.IsLinux()) opts.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using (var fs = new FileStream(tmp, opts))
            {
                await fs.WriteAsync(content);
                await fs.FlushAsync();
                fs.Flush(true);
            }
            if (!await current()) return null;
            File.Move(tmp, path, overwrite: true);
            return await ReadActiveAsync(target, CancellationToken.None);
        }
        finally
        {
            if (File.Exists(tmp)) try { File.Delete(tmp); } catch { }
        }
    }

    public Task<bool> ReloadAsync(FrpcTarget target, CancellationToken ct) =>
        reloader != null ? reloader(target, ct) : Task.FromResult(false);

    public Task<FrpcTrafficEvidence?> ProbeTrafficAsync(FrpcTrafficRequest request, CancellationToken ct) =>
        // Never fake end-to-end tunnel connectivity when no controlled traffic probe is configured.
        trafficProbe != null ? trafficProbe(request, ct) : Task.FromResult<FrpcTrafficEvidence?>(null);
}
