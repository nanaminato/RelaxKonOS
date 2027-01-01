using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace RelaxKonOS.Server;

[SupportedOSPlatform("windows")]
internal static class WindowsServiceProcess
{
    internal static int RunningPid(string name) => OwnProcessPid(name) ?? 0;

    // Only a positively stopped own-process service has a zero result.
    // Missing/inaccessible, shared and transitioning services are unknown.
    internal static int? OwnProcessPid(string name)
    {
        using var manager = OpenSCManager(null, null, 1); // SC_MANAGER_CONNECT
        if (manager.IsInvalid) return null;
        using var service = OpenService(manager, name, 4); // SERVICE_QUERY_STATUS
        if (service.IsInvalid || !QueryServiceStatusEx(service, 0, out var state,
                Marshal.SizeOf<ServiceStatus>(), out _)) return null;
        return Interpret(state.Type, state.State, state.Pid);
    }

    internal static int? Interpret(uint type, uint state, int pid) => (type, state, pid) switch
    {
        (0x10, 4, > 4) => pid, // SERVICE_WIN32_OWN_PROCESS, SERVICE_RUNNING
        (0x10, 1, 0) => 0,     // SERVICE_STOPPED
        _ => null
    };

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
}
