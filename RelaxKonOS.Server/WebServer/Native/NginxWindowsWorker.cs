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
    private int[]? IndependentWorkers()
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
                    row["ParentProcessId"] is not uint parent || row["ExecutablePath"] is not string path ||
                    !path.Equals(executable, StringComparison.OrdinalIgnoreCase)) return null;
                if (id == master.Id) { found = true; continue; }
                if (parent != master.Id || !workers.Add((int)id) || workers.Count > workerCount) return null;
            }
        }
        return found && workers.Count == workerCount && !master.HasExited ? workers.ToArray() : null;
    }

    private int[]? WorkerIds()
    {
        if (workerCount is < 1 or > 32 || !Member(master) || master.StartTime.ToUniversalTime() != _masterStart) return null;
        if (job == null) return IndependentWorkers();
        var data = new byte[8 + 34 * IntPtr.Size];
        if (!QueryInformationJobObject(job, 3, data, data.Length, out _)) return null;
        var count = BitConverter.ToInt32(data, 4);
        if (count is < 2 or > 34 || BitConverter.ToInt32(data) != count) return null;
        var workers = new SortedSet<int>();
        var foundMaster = false;
        for (var index = 0; index < count; index++)
        {
            var pid = BitConverter.ToInt32(data, 8 + index * IntPtr.Size);
            if (pid == master.Id) { foundMaster = true; continue; }
            using var process = Process.GetProcessById(pid);
            if (!Member(process)) continue; // e.g. console host
            if (!workers.Add(pid) || workers.Count > workerCount) return null;
        }
        return foundMaster && workers.Count == workerCount ? workers.ToArray() : null;
    }

    private GenerationSet? Observe(IReadOnlyList<NginxRouteCheck> checks, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);
        GenerationSet? generation = new();
        try
        {
            if (WorkerIds() is not { } ids) return null;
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
            if (!NginxWindowsListeners.Owns(generation.Members, executable, checks, ct)
                || WorkerIds() is not { } confirmed || !ids.SequenceEqual(confirmed) || !generation.Alive) return null;
            var result = generation;
            generation = null;
            return result;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception
            or NotSupportedException or UnauthorizedAccessException or ManagementException or COMException) { return null; }
        finally { generation?.Dispose(); }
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
        if (_workers == null || !Owns(checks, ct)) return SiteReload.Unknown;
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
