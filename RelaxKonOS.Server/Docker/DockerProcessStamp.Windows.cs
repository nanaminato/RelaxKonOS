using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace RelaxKonOS.Server.Docker;

internal sealed partial record DockerProcessStamp
{
    // A Windows pipe can be a proxy into a VM. Only the running, own-process
    // Docker service may supply an exit witness for a native operation.
    internal static DockerProcessStamp? CaptureWindows(SafePipeHandle pipe)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var peer = WindowsPeer(pipe);
        if (peer == null || !peer.IsDirect(ServicePidWindows())) return null;
        return WindowsPeer(pipe) == peer ? new(null, null, peer.Pid, peer.Created) : null;
    }

    internal sealed record PipeProcess(int Pid, long Created, string Image, uint Session)
    {
        internal bool IsDirect(int servicePid) =>
            Pid > 4 && Pid == servicePid && Created > 0 && Session == 0 &&
            string.Equals(Path.GetFileName(Image), "dockerd.exe", StringComparison.OrdinalIgnoreCase);
    }

    [SupportedOSPlatform("windows")]
    internal static PipeProcess? WindowsPeer(SafePipeHandle pipe) =>
        GetNamedPipeServerProcessId(pipe, out var pid) ? InspectProcess(pid) : null;

    [SupportedOSPlatform("windows")]
    private static PipeProcess? InspectProcess(int pid)
    {
        if (pid <= 4) return null;
        using var process = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (process.IsInvalid || !ProcessIdToSessionId(pid, out var session)) return null;
        var length = 32768;
        var path = new StringBuilder(length);
        if (!QueryFullProcessImageName(process, 0, path, ref length) ||
            !GetProcessTimes(process, out var created, out var exited, out _, out _) || exited != 0) return null;
        return new(pid, created, path.ToString(), session);
    }

    [SupportedOSPlatform("windows")]
    private static int ServicePidWindows()
    {
        using var manager = OpenSCManager(null, null, 1); // SC_MANAGER_CONNECT
        if (manager.IsInvalid) return 0;
        using var service = OpenService(manager, "docker", 4); // SERVICE_QUERY_STATUS
        if (service.IsInvalid || !QueryServiceStatusEx(service, 0, out var state,
                Marshal.SizeOf<ServiceStatus>(), out _)) return 0;
        return state is { Type: 0x10, State: 4 } ? state.Pid : 0;
    }

    [SupportedOSPlatform("windows")]
    private bool WindowsSupersededBy(DockerProcessStamp current)
    {
        if (this is not { Boot: null, Namespace: null, WindowsCreated: > 0, Pid: > 4 } ||
            current is not { Boot: null, Namespace: null, WindowsCreated: > 0, Pid: > 4 } ||
            Pid == current.Pid || !WindowsExited(current.Pid)) return false;
        var replacement = InspectProcess(current.Pid);
        return replacement != null && replacement.Created == current.WindowsCreated &&
            replacement.IsDirect(ServicePidWindows());
    }

    [SupportedOSPlatform("windows")]
    internal bool WindowsExited(int current)
    {
        if (Pid <= 4 || WindowsCreated is not > 0 || current <= 4 || Pid == current) return false;
        using var process = OpenProcess(0x101000, false, Pid); // SYNCHRONIZE | PROCESS_QUERY_LIMITED_INFORMATION
        return process.IsInvalid ? AbsentFromProcessList(Pid, current) : MatchesExitedProcess(process);
    }

    [SupportedOSPlatform("windows")]
    internal bool MatchesExitedProcess(SafeProcessHandle process)
    {
        // A terminated process may still be referenced. Only the signalled
        // object matching the original PID and creation time can prove that exit.
        return GetProcessId(process) == Pid && WaitForSingleObject(process, 0) == 0 &&
            GetProcessTimes(process, out var created, out var exited, out _, out _) && exited != 0 && created == WindowsCreated;
    }

    [SupportedOSPlatform("windows")]
    internal static bool AbsentFromProcessList(int previous, int current)
    {
        // Access denied when opening a process is not exit evidence. A full
        // buffer might be truncated. A still-present or reused PID blocks.
        var ids = new int[16384];
        var capacity = ids.Length * sizeof(int);
        if (!K32EnumProcesses(ids, capacity, out var bytes) || bytes <= 0 || bytes >= capacity ||
            bytes % sizeof(int) != 0) return false;
        var present = ids.AsSpan(0, bytes / sizeof(int));
        return present.Contains(Environment.ProcessId) && present.Contains(current) && !present.Contains(previous);
    }

    private sealed class ServiceHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public ServiceHandle() : base(true) { }
        protected override bool ReleaseHandle() => CloseServiceHandle(handle);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint Type, State, Accepted, Error, ServiceError, Checkpoint, WaitHint;
        public int Pid;
        public uint Flags;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern ServiceHandle OpenSCManager(string? machine, string? database, uint access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern ServiceHandle OpenService(ServiceHandle manager, string name, uint access);
    [DllImport("advapi32.dll")]
    private static extern bool QueryServiceStatusEx(ServiceHandle service, int level, out ServiceStatus state, int size, out int needed);
    [DllImport("advapi32.dll")]
    private static extern bool CloseServiceHandle(IntPtr handle);
    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out int pid);
    [DllImport("kernel32.dll")]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long creation, out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll")]
    private static extern int GetProcessId(SafeProcessHandle process);
    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);
    [DllImport("kernel32.dll")]
    private static extern bool ProcessIdToSessionId(int pid, out uint session);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(SafeProcessHandle process, int flags, StringBuilder path, ref int length);
    [DllImport("kernel32.dll")]
    private static extern bool K32EnumProcesses([Out] int[] ids, int size, out int needed);
}
