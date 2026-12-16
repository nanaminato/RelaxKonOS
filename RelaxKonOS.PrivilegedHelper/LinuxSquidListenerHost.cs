using System.Diagnostics;
using System.Security.Cryptography;
using RelaxKonOS.Protocol.GatewayProxy;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

// Production Linux host adapter for P3-04 Squid conditional listener publication.
// Manages the shared publication lock, dedicated encrypted recovery journal, mode-preserving
// atomic file replacement, active config validation, service reload and controlled traffic probe.
internal sealed class LinuxSquidListenerHost : ISquidListenerHost
{
    private static readonly SemaphoreSlim SharedGate = new(1, 1);
    private readonly string entryPath;
    private readonly string recoveryRoot;
    private readonly byte[] journalKey;
    private readonly Func<SquidPublishIntent, CancellationToken, Task<bool>> authorized;
    private readonly Func<SquidPublishIntent, CancellationToken, Task<bool>> ready;
    private readonly Func<CancellationToken, Task<SquidObservation>> observe;
    private readonly Func<SquidValidationTree, CancellationToken, Task<SquidParseOutcome>> parse;
    private readonly Func<SquidTrialRequest, CancellationToken, Task<SquidTrialEvidence?>>? probe;

    internal LinuxSquidListenerHost(
        string entryPath,
        string recoveryRoot,
        Func<SquidPublishIntent, CancellationToken, Task<bool>> authorized,
        Func<SquidPublishIntent, CancellationToken, Task<bool>> ready,
        Func<CancellationToken, Task<SquidObservation>> observe,
        Func<SquidValidationTree, CancellationToken, Task<SquidParseOutcome>> parse,
        Func<SquidTrialRequest, CancellationToken, Task<SquidTrialEvidence?>>? probe = null)
    {
        this.entryPath = entryPath;
        this.recoveryRoot = Path.GetFullPath(recoveryRoot);
        Directory.CreateDirectory(this.recoveryRoot);
        journalKey = LoadOrCreateKey(Path.Combine(this.recoveryRoot, ".journal.key"));
        this.authorized = authorized;
        this.ready = ready;
        this.observe = observe;
        this.parse = parse;
        this.probe = probe;
    }

    private static byte[] LoadOrCreateKey(string path)
    {
        if (File.Exists(path))
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("Symlink squid journal key");
            var existing = File.ReadAllBytes(path);
            if (existing.Length == 32) return existing;
            throw new IOException("Corrupt squid journal key");
        }
        var key = RandomNumberGenerator.GetBytes(32);
        var opts = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (OperatingSystem.IsLinux()) opts.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var fs = new FileStream(path, opts);
        fs.Write(key);
        fs.Flush(true);
        return key;
    }

    private sealed class ReleaseLease : IDisposable
    {
        public void Dispose() => SharedGate.Release();
    }

    public async Task<IDisposable> AcquireAsync(CancellationToken ct)
    {
        await SharedGate.WaitAsync(ct);
        return new ReleaseLease();
    }

    public SquidListenerJournal OpenJournal() =>
        new(recoveryRoot, journalKey, () =>
        {
            if (!Directory.Exists(recoveryRoot) || (File.GetAttributes(recoveryRoot) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Invalid squid recovery directory");
        });

    public Task<bool> AuthorizedAsync(SquidPublishIntent intent, CancellationToken ct) => authorized(intent, ct);
    public Task<bool> ReadyAsync(SquidPublishIntent intent, CancellationToken ct) => ready(intent, ct);
    public Task<SquidObservation> ObserveAsync(CancellationToken ct) => observe(ct);
    public Task<SquidParseOutcome> ParseAsync(SquidValidationTree tree, CancellationToken ct) => parse(tree, ct);

    public async Task<SquidSourceFile?> ReplaceAsync(SquidSourceFile expected, ReadOnlyMemory<byte> content, Func<Task<bool>> current)
    {
        if (!await current()) return null;
        var path = entryPath;
        if (!File.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return null;
        var liveBytes = await File.ReadAllBytesAsync(path);
        if (!liveBytes.AsSpan().SequenceEqual(expected.Bytes)) return null;

        var dir = Path.GetDirectoryName(path) ?? throw new IOException();
        var tmp = Path.Combine(dir, $".squid-{Guid.NewGuid():N}.tmp");
        try
        {
            var opts = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (OperatingSystem.IsLinux())
                opts.UnixCreateMode = File.GetUnixFileMode(path);
            await using (var fs = new FileStream(tmp, opts))
            {
                await fs.WriteAsync(content);
                await fs.FlushAsync();
                fs.Flush(true);
            }
            if (!await current()) return null;
            File.Move(tmp, path, overwrite: true);
            if (OperatingSystem.IsLinux()) LinuxDirectorySync.Flush(dir);
            var writtenBytes = await File.ReadAllBytesAsync(path);
            var info = new FileInfo(path);
            var stamp = Convert.ToHexString(SHA256.HashData(writtenBytes));
            return expected with
            {
                Identity = $"{info.Length}:{info.LastWriteTimeUtc.Ticks}",
                Stamp = stamp,
                Bytes = writtenBytes
            };
        }
        finally
        {
            if (File.Exists(tmp)) try { File.Delete(tmp); } catch { }
        }
    }

    public async Task<bool> ValidateActiveAsync(SquidInstance instance)
    {
        if (!OperatingSystem.IsLinux() || string.IsNullOrWhiteSpace(instance.Entry)) return false;
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = SquidInstanceProbe.Binary,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            }
        };
        process.StartInfo.ArgumentList.Add("-k");
        process.StartInfo.ArgumentList.Add("parse");
        process.StartInfo.ArgumentList.Add("-f");
        process.StartInfo.ArgumentList.Add(instance.Entry);
        if (!process.Start()) return false;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await process.WaitForExitAsync(timeout.Token);
        return process.ExitCode == 0;
    }

    public async Task<bool> ReloadAsync(SquidInstance instance)
    {
        if (!OperatingSystem.IsLinux()) return false;
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = "/usr/bin/systemctl",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            }
        };
        process.StartInfo.ArgumentList.Add("reload");
        process.StartInfo.ArgumentList.Add("squid.service");
        if (!process.Start()) return false;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await process.WaitForExitAsync(timeout.Token);
        return process.ExitCode == 0;
    }

    public Task<SquidTrialEvidence?> ProbeAsync(SquidTrialRequest request, CancellationToken ct) =>
        // Never fabricate proxy access evidence when no controlled origin probe is wired.
        probe != null ? probe(request, ct) : Task.FromResult<SquidTrialEvidence?>(null);
}
