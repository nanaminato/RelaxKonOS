using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace RelaxKonOS.Client.Services.ServerCenter.UninstallPreview;

[SupportedOSPlatform("windows")]
internal static class WindowsIntegrationProbe
{
    public static IReadOnlyList<IntegrationFact> Read(bool personal, string program, string data, string version, string? listenUrl)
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
            IntegrationFact Service(string name, ResourceKind kind) =>
                Query(manager, name, kind, program, data, version, listenUrl);
            return [Service("RelaxKonOSServer", ResourceKind.Server),
                Service("RelaxKonOSCertificateRenewal", ResourceKind.CertificateRenewalService),
                Service("RelaxKonOSSubscriptionRefresh", ResourceKind.SubscriptionRefreshService),
                Service("RelaxKonOSTunnelWatch", ResourceKind.TunnelWatch),
                Service("RelaxKonOSProxyExpiry", ResourceKind.ProxyExpiry),
                Service("RelaxKonOSGuardian", ResourceKind.Guardian),
                Service("RelaxKonOSPrivilegedHelper", ResourceKind.Helper)];
        }
        finally { CloseServiceHandle(manager); }
    }

    private static IntegrationFact Query(nint manager, string name, ResourceKind kind, string root, string data, string version, string? listenUrl)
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
            var account = key?.GetValue("ObjectName", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            var matches = MatchesRegistration(kind, root, data, version, listenUrl, command, account);
            return new(kind, Finding.Present, matches ? Finding.Present : Finding.Unknown, running);
        }
        finally { CloseServiceHandle(service); }
    }

    internal static bool MatchesRegistration(ResourceKind kind, string root, string data, string version,
        string? listenUrl, string? command, string? account)
    {
        var expectedAccount = kind is ResourceKind.Guardian or ResourceKind.Helper ? "LocalSystem" : @"NT AUTHORITY\LocalService";
        if (!string.Equals(account, expectedAccount, StringComparison.OrdinalIgnoreCase)) return false;
        var payload = Path.Combine(root, "versions", version);
        var executable = kind switch
        {
            ResourceKind.Guardian => Path.Combine(root, "guardian-service", version, "RelaxKonOS.Guardian.Agent.exe"),
            ResourceKind.Helper => Path.Combine(payload, "privileged-helper", "RelaxKonOS.PrivilegedHelper.exe"),
            _ => Path.Combine(payload, "server", "RelaxKonOS.Server.exe")
        };
        var arguments = kind switch
        {
            ResourceKind.Server when Uri.TryCreate(listenUrl, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
                => $"--urls \"{uri.AbsoluteUri.TrimEnd('/')}\"",
            ResourceKind.Guardian => $"--config \"{Path.Combine(data, "guardian", "guardian.json")}\"",
            ResourceKind.Helper => $"--windows-service --config \"{Path.Combine(data, "privileged-helper", "helper.json")}\"",
            ResourceKind.ProxyExpiry => "proxy-expiry-worker",
            ResourceKind.CertificateRenewalService => "certificate-renewal-worker",
            ResourceKind.SubscriptionRefreshService => "subscription-refresh-worker",
            ResourceKind.TunnelWatch => "tunnel-watch-worker",
            _ => null
        };
        return arguments != null && command == $"\"{executable}\" {arguments}";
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
