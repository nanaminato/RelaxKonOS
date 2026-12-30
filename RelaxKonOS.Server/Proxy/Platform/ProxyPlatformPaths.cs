using Microsoft.Extensions.Hosting;

namespace RelaxKonOS.Server.Proxy.Platform;

/// <summary>Fixed host-global locations. Callers can select an engine, never a filesystem path.</summary>
public sealed class ProxyPlatformPaths : IProxyPlatformPaths
{
    private static string PersonalData => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RelaxKonOS-Personal", "data");

    public ProxyPlatformPaths(IConfiguration? configuration = null) : this(configuration?["Server:Mode"] == "user") { }

    // The offline driver has no host configuration. Only recognize this account's
    // canonical installation. Certificate checks also require the exact sibling state path.
    internal static ProxyPlatformPaths ForOfflineInstallation(string server) =>
        new(OperatingSystem.IsWindows() && Path.IsPathFullyQualified(server) &&
            string.Equals(server, Path.Combine(PersonalData, "server"), StringComparison.OrdinalIgnoreCase));

    internal bool IsWindowsPersonal { get; }
    private readonly string _root;

    private ProxyPlatformPaths(bool personal)
    {
        IsWindowsPersonal = OperatingSystem.IsWindows() && personal;
        _root = OperatingSystem.IsWindows()
            ? personal
                ? Path.Combine(PersonalData, "Proxy")
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "RelaxKonOS", "Proxy")
            : "/var/lib/relaxkonos/proxy";
    }

    public string GetEngineVersionsDirectory(string engineId) => Path.Combine(_root, "engines", ValidateEngine(engineId), "versions");
    public string GetEngineDataDirectory(string engineId) => Path.Combine(_root, "engines", ValidateEngine(engineId), "data");
    public string GetProtectedConfigurationDirectory() => OperatingSystem.IsWindows()
        ? Path.Combine(_root, "config")
        : "/etc/relaxkonos/proxy";
    public string GetStateDirectory() => Path.Combine(_root, "state");
    public string GetSanitizedLogDirectory() => OperatingSystem.IsWindows()
        ? Path.Combine(_root, "logs")
        : "/var/log/relaxkonos/proxy";

    private static string ValidateEngine(string engineId) => engineId == RelaxKonOS.Server.Proxy.Mihomo.MihomoEngine.Id
        ? engineId : throw new ArgumentOutOfRangeException(nameof(engineId), "Unknown proxy engine.");
}

/// <summary>Pure capability detection. It never changes firewall, Defender, routes, DNS, or services.</summary>
public sealed class ProxyPlatformService(IHostSystemProxyService systemProxy) : IProxyPlatformService
{
    public async Task<RelaxKonOS.Protocol.Proxy.ProxyPlatformCapabilities> GetCapabilitiesAsync(CancellationToken cancellationToken)
    {
        var supported = OperatingSystem.IsWindows() || OperatingSystem.IsLinux();
        var tunAvailable = OperatingSystem.IsWindows() || OperatingSystem.IsLinux()
            && File.Exists("/dev/net/tun") && LinuxProxyManagementRoutes.Available;
        return new RelaxKonOS.Protocol.Proxy.ProxyPlatformCapabilities(
            SupportsTun: supported && tunAvailable,
            SupportsAutoRoute: supported,
            SupportsAutoRedirect: false,
            SupportsDnsHijack: supported,
            SupportsNamedPipeController: OperatingSystem.IsWindows(),
            SupportsUnixSocketController: OperatingSystem.IsLinux(),
            SystemProxy: await systemProxy.GetCapabilitiesAsync(cancellationToken),
            ProblemCode: supported ? "" : RelaxKonOS.Protocol.Proxy.ProxyProblemCodes.PlatformCapabilityUnavailable);
    }
}
