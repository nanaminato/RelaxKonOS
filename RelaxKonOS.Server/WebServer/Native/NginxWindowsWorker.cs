using System.ComponentModel;
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace RelaxKonOS.Server.WebServer.Native;

// The host supplies a verified master, a pinned executable and, for supervised launches, a dedicated Job.
// Keep all worker handles alive across the request. A recycled PID or a spontaneous restart
// must not silently inherit the listener proof used for the reviewed operation.
[SupportedOSPlatform("windows")]
internal sealed class NginxWindowsWorker(SafeFileHandle? job, Process master, string executable, int workerCount) : IDisposable
{
    // The Windows master has 60 child slots. Reload must be able to
    // start a complete successor generation before retiring the previous one.
    // Reconciliation may still need to observe a larger existing generation.
    internal static bool CanReload(int count) => count is >= 1 and <= 30;

    private readonly DateTime _masterStart = master.StartTime.ToUniversalTime();
    private GenerationSet? _workers;

    private sealed class GenerationSet : IDisposable
    {
        internal List<(Process Owner, DateTime StartedUtc)> Members { get; } = [];
        internal bool Alive => Members.All(w => !w.Owner.HasExited);
        internal string Stamp => string.Join(",", Members.Select(w =>
            FormattableString.Invariant($"{w.Owner.Id}/{w.StartedUtc.Ticks}")));

        public void Dispose()
        {
            foreach (var (process, _) in Members) process.Dispose();
        }
    }

    private bool _disposed;
    private bool _uncertain;

    private bool Member(Process process) => !process.HasExited
        && (job == null || IsProcessInJob(process.SafeHandle, job, out var member) && member)
        && string.Equals(process.MainModule?.FileName, executable, StringComparison.OrdinalIgnoreCase);

    // Independently started nginx has no platform Job. Require a complete process
    // census and exactly the configured children of the verified, still-open master.
    private int[]? IndependentWorkers(bool managed)
    {
        using var search = new ManagementObjectSearcher(new ManagementScope(@"root\cimv2"),
            new ObjectQuery("SELECT ProcessId,ParentProcessId,ExecutablePath FROM Win32_Process WHERE Name='nginx.exe'"),
            new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(2), Rewindable = false });
        using var rows = search.Get();
        var workers = new SortedSet<int>();
        var found = false;
        foreach (ManagementBaseObject row in rows)
        {
            using (row)
            {
                if (row["ProcessId"] is not uint id || id is <= 4 or > int.MaxValue ||
                    row["ParentProcessId"] is not uint parent || row["ExecutablePath"] is not string path) return null;
                if (!path.Equals(executable, StringComparison.OrdinalIgnoreCase))
                {
                    // Other installations are independent of this SCM registration.
                    // Never filter a foreign child of the pinned master.
                    if (managed && parent != master.Id && id != master.Id) continue;
                    return null;
                }
                if (id == master.Id) { found = true; continue; }
                if (parent != master.Id || !workers.Add((int)id) || workers.Count > workerCount) return null;
            }
        }
        return found && workers.Count == workerCount && !master.HasExited ? workers.ToArray() : null;
    }

    private int[]? WorkerIds(bool managed)
    {
        if (workerCount is < 1 or > 32 || !Member(master) || master.StartTime.ToUniversalTime() != _masterStart) return null;
        if (job == null) return IndependentWorkers(managed);
        // Windows can create one console host per nginx process. Size the
        // census for the complete Job, but never count a console as a worker.
        var capacity = 2 * (workerCount + 1);
        var data = new byte[8 + capacity * IntPtr.Size];
        if (!QueryInformationJobObject(job, 3, data, data.Length, out _)) return null;
        var count = BitConverter.ToInt32(data, 4);
        if (count < workerCount + 1 || count > capacity || BitConverter.ToInt32(data) != count) return null;
        var workers = new SortedSet<int>();
        var foundMaster = false;
        for (var index = 0; index < count; index++)
        {
            var pid = BitConverter.ToInt32(data, 8 + index * IntPtr.Size);
            if (pid == master.Id) { foundMaster = true; continue; }
            using var process = Process.GetProcessById(pid);
            if (!Member(process))
            {
                if (process.HasExited || !string.Equals(process.MainModule?.FileName,
                        Path.Combine(Environment.SystemDirectory, "conhost.exe"), StringComparison.OrdinalIgnoreCase))
                    return null;
                continue;
            }
            if (!workers.Add(pid) || workers.Count > workerCount) return null;
        }
        return foundMaster && workers.Count == workerCount ? workers.ToArray() : null;
    }

    // Only the managed service can use process evidence alone. Native site edits
    // still require verified listener ownership and route probes on each pass.
    private GenerationSet? Observe(IReadOnlyList<NginxRouteCheck>? checks, CancellationToken ct, bool managed = false)
    {
        ct.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);
        GenerationSet? generation = new();
        try
        {
            if (WorkerIds(managed) is not { } ids) return null;
            foreach (var id in ids)
            {
                ct.ThrowIfCancellationRequested();
                var process = Process.GetProcessById(id);
                try
                {
                    // Retain the handle even for a child that is not listed as a TCP owner.
                    _ = process.SafeHandle;
                    var start = process.StartTime.ToUniversalTime();
                    if (!Member(process) || start < _masterStart) return null;
                    generation.Members.Add((process, start));
                    process = null;
                }
                finally { process?.Dispose(); }
            }
            if (!managed && (checks == null || !NginxWindowsListeners.Owns(generation.Members, executable, checks, ct))
                || WorkerIds(managed) is not { } confirmed || !ids.SequenceEqual(confirmed) || !generation.Alive) return null;
            var result = generation;
            generation = null;
            return result;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception
            or NotSupportedException or UnauthorizedAccessException or ManagementException or COMException) { return null; }
        finally { generation?.Dispose(); }
    }

    internal static string? ManagedGeneration(Process master, string executable, int count)
    {
        using var observer = new NginxWindowsWorker(null, master, executable, count);
        using var current = observer.Observe(null, CancellationToken.None, managed: true);
        return current?.Stamp;
    }

    internal static async Task<string?> ReloadManagedAsync(Process master, string executable, int count,
        Func<bool> verifyMaster, Func<CancellationToken, Task<bool>> dispatch, CancellationToken ct)
    {
        if (!CanReload(count) || !verifyMaster()) return null;
        using var observer = new NginxWindowsWorker(null, master, executable, count);
        using var original = observer.Observe(null, ct, managed: true);
        if (original == null || !verifyMaster() || !original.Alive) return null;
        var started = DateTime.UtcNow;
        if (!await dispatch(ct)) return null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            foreach (var (owner, _) in original.Members)
            {
                await owner.WaitForExitAsync(deadline.Token);
                if (owner.ExitCode != 0) return null;
            }
            // The Windows master starts replacements before retiring old workers.
            // A crash followed by a later respawn is not evidence of a reload.
            var retired = original.Members.Max(w => w.Owner.ExitTime.ToUniversalTime());
            while (!master.HasExited)
            {
                using var next = observer.Observe(null, deadline.Token, managed: true);
                if (next != null)
                    return next.Members.All(w => w.StartedUtc >= started && w.StartedUtc <= retired)
                        && verifyMaster() && next.Alive && !master.HasExited && !deadline.IsCancellationRequested
                        ? next.Stamp : null;
                await Task.Delay(75, deadline.Token);
            }
            return null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }

    internal string Generation => _workers is { Alive: true } workers
        ? workers.Stamp : throw new InvalidOperationException();

    internal bool Owns(IReadOnlyList<NginxRouteCheck> checks, CancellationToken ct)
    {
        if (_uncertain) return false;
        if (_workers == null)
        {
            _workers = Observe(checks, ct);
            return _workers != null;
        }
        return SameWorkers(checks, ct);
    }

    // The dispatcher may need to prepare a pinned executable after entering the
    // uncertain state. Recheck immediately before starting the signal process.
    internal bool SameWorkers(IReadOnlyList<NginxRouteCheck> checks, CancellationToken ct)
    {
        using var current = Observe(checks, ct);
        return current != null && _workers is { Alive: true } && current.Stamp == _workers.Stamp;
    }

    internal async Task<SiteReload> ReloadAsync(IReadOnlyList<NginxRouteCheck> checks,
        Func<CancellationToken, Task<bool>> dispatch, CancellationToken ct)
    {
        if (!CanReload(workerCount) || _workers == null || !Owns(checks, ct)) return SiteReload.Unknown;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        _uncertain = true;
        try
        {
            if (!await dispatch(deadline.Token)) return SiteReload.Unknown;
            foreach (var (process, _) in _workers.Members)
                await process.WaitForExitAsync(deadline.Token);
            while (true)
            {
                if (Observe(checks, deadline.Token) is { } next)
                {
                    _workers.Dispose();
                    _workers = next;
                    _uncertain = false;
                    return SiteReload.Confirmed;
                }
                await Task.Delay(75, deadline.Token);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return SiteReload.Unknown; }
    }

    public void Dispose()
    {
        _disposed = true;
        _workers?.Dispose();
    }

    [DllImport("kernel32.dll")]
    private static extern bool IsProcessInJob(SafeProcessHandle process, SafeFileHandle job, out bool member);
    [DllImport("kernel32.dll")]
    private static extern bool QueryInformationJobObject(SafeFileHandle job, int kind, [Out] byte[] data, int size, out int written);
}
