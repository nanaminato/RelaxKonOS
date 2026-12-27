using System.ComponentModel;
using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace RelaxKonOS.Server.WebServer.Native;

// The host supplies a verified master, a pinned executable and, for supervised launches, a dedicated Job.
// Keep the worker handle alive across the request. A recycled PID or a spontaneous restart
// must not silently inherit the listener proof used for the reviewed operation.
[SupportedOSPlatform("windows")]
internal sealed class NginxWindowsWorker(SafeFileHandle? job, Process master, string executable) : IDisposable
{
    private readonly DateTime _masterStart = master.StartTime.ToUniversalTime();
    private Process? _worker;
    private bool _disposed;
    private bool _uncertain;

    private bool Member(Process process) => !process.HasExited
        && (job == null || IsProcessInJob(process.SafeHandle, job, out var member) && member)
        && string.Equals(process.MainModule?.FileName, executable, StringComparison.OrdinalIgnoreCase);

    // Independently started nginx has no platform Job. Require a complete process
    // census and exactly one child of the verified, still-open master.
    private int? IndependentWorker()
    {
        using var search = new ManagementObjectSearcher(new ManagementScope(@"root\cimv2"),
            new ObjectQuery("SELECT ProcessId,ParentProcessId,ExecutablePath FROM Win32_Process WHERE Name='nginx.exe'"),
            new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(2), Rewindable = false });
        using var rows = search.Get();
        int? worker = null;
        var found = false;
        foreach (ManagementBaseObject row in rows)
        {
            using (row)
            {
                if (row["ProcessId"] is not uint id || id is <= 4 or > int.MaxValue ||
                    row["ParentProcessId"] is not uint parent || row["ExecutablePath"] is not string path ||
                    !path.Equals(executable, StringComparison.OrdinalIgnoreCase)) return null;
                if (id == master.Id) { found = true; continue; }
                if (worker != null || parent != master.Id) return null;
                worker = (int)id;
            }
        }
        return found && !master.HasExited ? worker : null;
    }

    private int? SingleWorker()
    {
        if (!Member(master) || master.StartTime.ToUniversalTime() != _masterStart) return null;
        if (job == null) return IndependentWorker();
        var data = new byte[8 + 32 * IntPtr.Size];
        if (!QueryInformationJobObject(job, 3, data, data.Length, out _)) return null;
        var count = BitConverter.ToInt32(data, 4);
        if (count is < 2 or > 32 || BitConverter.ToInt32(data) != count) return null;
        int? worker = null;
        var foundMaster = false;
        for (var index = 0; index < count; index++)
        {
            var pid = BitConverter.ToInt32(data, 8 + index * IntPtr.Size);
            if (pid == master.Id) { foundMaster = true; continue; }
            using var process = Process.GetProcessById(pid);
            if (!Member(process)) continue; // e.g. console host
            if (worker != null || process.StartTime.ToUniversalTime() < _masterStart) return null;
            worker = pid;
        }
        return foundMaster ? worker : null;
    }

    private Process? Observe(IReadOnlyList<NginxRouteCheck> checks, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);
        Process? process = null;
        try
        {
            if (SingleWorker() is not { } pid) return null;
            process = Process.GetProcessById(pid);
            if (!Member(process) || process.StartTime.ToUniversalTime() < _masterStart || !NginxWindowsListeners.Owns(process, process.StartTime.ToUniversalTime(),
                executable, checks, ct) || SingleWorker() != pid || process.HasExited) return null;
            var result = process;
            process = null;
            return result;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception
            or NotSupportedException or UnauthorizedAccessException or ManagementException or COMException) { return null; }
        finally { process?.Dispose(); }
    }

    internal string Generation => _worker is { HasExited: false } worker
        ? FormattableString.Invariant($"{worker.Id}/{worker.StartTime.ToUniversalTime().Ticks}")
        : throw new InvalidOperationException();

    internal bool Owns(IReadOnlyList<NginxRouteCheck> checks, CancellationToken ct)
    {
        if (_uncertain) return false;
        if (_worker == null)
        {
            _worker = Observe(checks, ct);
            return _worker != null;
        }
        return SameWorker(checks, ct);
    }

    // The dispatcher may need to prepare a pinned executable after entering the
    // uncertain state. Recheck immediately before starting the signal process.
    internal bool SameWorker(IReadOnlyList<NginxRouteCheck> checks, CancellationToken ct)
    {
        using var current = Observe(checks, ct);
        return current != null && _worker != null && current.Id == _worker.Id && !_worker.HasExited;
    }

    internal async Task<SiteReload> ReloadAsync(IReadOnlyList<NginxRouteCheck> checks,
        Func<CancellationToken, Task<bool>> dispatch, CancellationToken ct)
    {
        if (_worker == null || !Owns(checks, ct)) return SiteReload.Unknown;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        _uncertain = true;
        try
        {
            if (!await dispatch(deadline.Token)) return SiteReload.Unknown;
            await _worker.WaitForExitAsync(deadline.Token);
            while (true)
            {
                if (Observe(checks, deadline.Token) is { } next)
                {
                    _worker.Dispose();
                    _worker = next;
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
        _worker?.Dispose();
    }

    [DllImport("kernel32.dll")]
    private static extern bool IsProcessInJob(SafeProcessHandle process, SafeFileHandle job, out bool member);
    [DllImport("kernel32.dll")]
    private static extern bool QueryInformationJobObject(SafeFileHandle job, int kind, [Out] byte[] data, int size, out int written);
}
