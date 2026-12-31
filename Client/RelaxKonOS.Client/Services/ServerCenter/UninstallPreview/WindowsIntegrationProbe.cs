using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace RelaxKonOS.Client.Services.ServerCenter.UninstallPreview;

[SupportedOSPlatform("windows")]
internal static class WindowsIntegrationProbe
{
    public static IReadOnlyList<IntegrationFact> Read(bool personal, string program, string version)
    {
        if (personal)
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false);
            var command = key?.GetValue("RelaxKonOSPersonal", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            var owned = command?.EndsWith("\"" + Path.Combine(program, "Start-PersonalServer.ps1") + "\"",
                StringComparison.OrdinalIgnoreCase) == true;
            return [new(ResourceKind.Startup, command is null ? Finding.Absent : Finding.Present,
                owned ? Finding.Present : Finding.Unknown, Finding.Unknown)];
        }

        // SC_MANAGER_CONNECT and SERVICE_QUERY_STATUS only. Do not enumerate unrelated services.
        var manager = OpenSCManagerW(null, null, 1);
        if (manager == 0) throw new UnauthorizedAccessException();
        try
        {
            return [Query(manager, "RelaxKonOSServer", ResourceKind.Server, program, @"server\RelaxKonOS.Server.exe"),
                Query(manager, "RelaxKonOSCertificateRenewal", ResourceKind.CertificateRenewalService, program,
                    $@"versions\{version}\server\RelaxKonOS.Server.exe"),
                Query(manager, "RelaxKonOSSubscriptionRefresh", ResourceKind.SubscriptionRefreshService, program,
                    $@"versions\{version}\server\RelaxKonOS.Server.exe"),
                Query(manager, "RelaxKonOSTunnelWatch", ResourceKind.TunnelWatch, program,
                    $@"versions\{version}\server\RelaxKonOS.Server.exe"),
                Query(manager, "RelaxKonOSProxyExpiry", ResourceKind.ProxyExpiry, program, @"server\RelaxKonOS.Server.exe"),
                Query(manager, "RelaxKonOSGuardian", ResourceKind.Guardian, program, $@"guardian-service\{version}\RelaxKonOS.Guardian.Agent.exe"),
                Query(manager, "RelaxKonOSPrivilegedHelper", ResourceKind.Helper, program, @"privileged-helper\RelaxKonOS.PrivilegedHelper.exe")];
        }
        finally { CloseServiceHandle(manager); }
    }

    private static IntegrationFact Query(nint manager, string name, ResourceKind kind, string root, string suffix)
    {
        var service = OpenServiceW(manager, name, 4);
        if (service == 0)
            return new(kind, Marshal.GetLastWin32Error() == 1060 ? Finding.Absent : Finding.Unknown,
                Finding.Unknown, Finding.Unknown);
        try
        {
            var running = QueryServiceStatus(service, out var status) ? status.State switch
            {
                1 => Finding.Absent,
                4 => Finding.Present,
                _ => Finding.Unknown
            } : Finding.Unknown;
            using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + name, false);
            var command = key?.GetValue("ImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            var executable = command?.StartsWith('"') == true ? command.Split('"').ElementAtOrDefault(1)
                : command?.Split(' ').FirstOrDefault();
            var matches = kind == ResourceKind.Guardian
                ? string.Equals(Path.Combine(root, suffix), executable, StringComparison.OrdinalIgnoreCase)
                : ImpactPaths.CompareNames(root, executable, true) == PathRelation.Contains &&
                executable!.EndsWith(@"\" + suffix, StringComparison.OrdinalIgnoreCase);
            if (kind == ResourceKind.CertificateRenewalService)
                matches = command == $"\"{Path.Combine(root, suffix)}\" certificate-renewal-worker" &&
                    string.Equals(key?.GetValue("ObjectName") as string, @"NT AUTHORITY\LocalService", StringComparison.OrdinalIgnoreCase);
            if (kind == ResourceKind.SubscriptionRefreshService)
                matches = command == $"\"{Path.Combine(root, suffix)}\" subscription-refresh-worker" &&
                    string.Equals(key?.GetValue("ObjectName") as string, @"NT AUTHORITY\LocalService", StringComparison.OrdinalIgnoreCase);
            if (kind == ResourceKind.TunnelWatch)
                matches = command == $"\"{Path.Combine(root, suffix)}\" tunnel-watch-worker" &&
                    string.Equals(key?.GetValue("ObjectName") as string, @"NT AUTHORITY\LocalService", StringComparison.OrdinalIgnoreCase);
            return new(kind, Finding.Present, matches ? Finding.Present : Finding.Unknown, running);
        }
        finally { CloseServiceHandle(service); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint Type, State, Controls, Error, ServiceError, Checkpoint, WaitHint;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint OpenSCManagerW(string? machine, string? database, uint access);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern nint OpenServiceW(nint manager, string name, uint access);
    [DllImport("advapi32.dll")]
    private static extern bool QueryServiceStatus(nint service, out ServiceStatus status);
    [DllImport("advapi32.dll")]
    private static extern bool CloseServiceHandle(nint handle);
}
