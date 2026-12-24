using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Security.Cryptography;
using RelaxKonOS.Protocol.GatewayProxy;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

internal sealed partial class SquidLinuxSource
{
    [DllImport("libc", SetLastError = true)]
    private static extern int fchown(SafeFileHandle fd, uint owner, uint group);
    [DllImport("libc", SetLastError = true)]
    private static extern nint flistxattr(SafeFileHandle fd, IntPtr list, nuint size);

    internal static async Task<SquidSourceFile?> ReplaceEntryAsync(string path, SquidSourceFile expected,
        ReadOnlyMemory<byte> content, Func<Task<bool>> current)
    {
        if (!OperatingSystem.IsLinux() || !SquidNativeGraph.Safe(path) || !await current()) return null;
        using var original = Open(path, false, default);
        var before = Inspect(original, false);
        if (before.Identity != expected.Identity || before.Stamp != expected.Stamp || (before.Mode & 0xE00) != 0)
            return null;
        // Do not silently discard ACLs, labels or other metadata that cannot be reproduced.
        using var input = File.OpenHandle(Pinned(original), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (flistxattr(input, IntPtr.Zero, 0) != 0 ||
            !(await File.ReadAllBytesAsync(Pinned(original))).AsSpan().SequenceEqual(expected.Bytes)) return null;
        var directory = Path.GetDirectoryName(path)!;
        using var parent = Open(directory, true, default);
        var pinned = Pinned(parent);
        var temporary = Path.Combine(pinned, $".squid-{Guid.NewGuid():N}.tmp");
        await using var output = new FileStream(temporary, new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
            UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
        });
        var moved = false;
        try
        {
            await output.WriteAsync(content);
            var handle = output.SafeFileHandle;
            if (fchown(handle, before.Owner, before.Group) != 0 || flistxattr(handle, IntPtr.Zero, 0) != 0)
                throw new IOException();
            File.SetUnixFileMode(handle, (UnixFileMode)(before.Mode & 0x1FF));
            output.Flush(true);
            var staged = Inspect(handle, false);
            if (staged.Mode != before.Mode || staged.Group != before.Group || !await current()) return null;
            Recheck(path, original, false, before.Stamp, default);
            File.Move(temporary, Path.Combine(pinned, Path.GetFileName(path)), overwrite: true);
            moved = true;
            LinuxDirectorySync.Flush(directory);
            // rename changes ctime. Sample the still-open staged inode, never a new path occupant.
            var installed = Inspect(handle, false);
            Recheck(path, handle, false, installed.Stamp, default);
            return new(installed.Identity, content.ToArray(), installed.Stamp);
        }
        finally { if (!moved) File.Delete(temporary); }
    }
}

// Production Linux host adapter for P3-04 Squid conditional listener publication.
// Manages the shared publication lock, dedicated encrypted recovery journal, mode-preserving
// atomic file replacement, active config validation, service reload and controlled traffic probe.
internal sealed class LinuxSquidListenerHost : ISquidListenerHost
{
    internal const string Root = "/var/lib/relaxkonos-squid-recovery";
    private readonly string entryPath;
    private readonly string recoveryRoot;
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
        this.authorized = authorized;
        this.ready = ready;
        this.observe = observe;
        this.parse = parse;
        this.probe = probe;
    }

    public Task<IDisposable> AcquireAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IDisposable>(SquidLinuxSource.AcquireListenerLock());
    }

    public SquidListenerJournal OpenJournal()
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        if (recoveryRoot == Root) return SquidLinuxSource.OpenListenerJournal(true);
        Directory.CreateDirectory(recoveryRoot, (UnixFileMode)0x1C0);
        void Verify()
        {
            if (!Directory.Exists(recoveryRoot) || (File.GetAttributes(recoveryRoot) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Invalid squid recovery directory");
        }
        Verify();
        var key = ProtectedHostJournal.LoadOrCreateKey(Path.Combine(recoveryRoot, ".journal.key"));
        try { return new(recoveryRoot, key, Verify); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    public Task<bool> AuthorizedAsync(SquidPublishIntent intent, CancellationToken ct) => authorized(intent, ct);
    public Task<bool> ReadyAsync(SquidPublishIntent intent, CancellationToken ct) => ready(intent, ct);
    public Task<SquidObservation> ObserveAsync(CancellationToken ct) => observe(ct);
    public Task<SquidParseOutcome> ParseAsync(SquidValidationTree tree, CancellationToken ct) => parse(tree, ct);

    public Task<SquidSourceFile?> ReplaceAsync(SquidSourceFile expected, ReadOnlyMemory<byte> content, Func<Task<bool>> current) =>
        SquidLinuxSource.ReplaceEntryAsync(entryPath, expected, content, current);

    public async Task<bool> ValidateActiveAsync(SquidInstance instance)
    {
        if (!OperatingSystem.IsLinux() || instance.Entry != entryPath) return false;
        var live = await observe(CancellationToken.None);
        if (live.Instance != instance || live.Problem != null || live.Graph?.Revision == null) return false;
        // Apply the same package and namespace checks to the actual bytes after swap or compensation.
        var tree = SquidValidationTree.Capture(live);
        return tree != null && await parse(tree, CancellationToken.None) == SquidParseOutcome.Accepted;
    }

    public async Task<bool> ReloadAsync(SquidInstance instance)
    {
        if (!OperatingSystem.IsLinux() || instance.State != SquidServiceState.Running || instance.Entry != entryPath)
            return false;
        return await SquidLinuxSource.ReloadListenerAsync(instance);
    }

    public Task<SquidTrialEvidence?> ProbeAsync(SquidTrialRequest request, CancellationToken ct) =>
        // Never fabricate proxy access evidence when no controlled origin probe is wired.
        probe != null ? probe(request, ct) : Task.FromResult<SquidTrialEvidence?>(null);
}
