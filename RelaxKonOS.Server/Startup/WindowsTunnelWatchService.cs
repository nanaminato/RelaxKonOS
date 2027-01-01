using System.Security.Principal;
using Microsoft.Extensions.Hosting.WindowsServices;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.EventAlerts;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.UserExecution;

namespace RelaxKonOS.Server.Startup;

internal static class WindowsTunnelWatchService
{
    private const string Name = "RelaxKonOSTunnelWatch";
    private const string Pipe = "relaxkonos-privileged-helper-tunnel-watch";

    internal static async Task<int> RunAsync()
    {
        if (!OperatingSystem.IsWindows() || !WindowsServiceHelpers.IsWindowsService()) return 64;
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User?.IsWellKnown(WellKnownSidType.LocalServiceSid) != true ||
            !new WindowsPrincipal(identity).IsInRole((SecurityIdentifier)new NTAccount("NT SERVICE", Name)
                .Translate(typeof(SecurityIdentifier)))) return 64;

        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            DisableDefaults = true, ContentRootPath = AppContext.BaseDirectory, EnvironmentName = Environments.Production
        });
        var config = builder.Configuration;
        config.Sources.Clear();
        config.AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.tunnel-watch.json"), false, false);
        if (!ValidConfiguration(AppContext.BaseDirectory, config)) return 64;
        builder.Services.AddWindowsService(settings => settings.ServiceName = Name);
        var mode = new ServerModeResolver(config, UserExecutionBackendResolver.Resolve(config, builder.Environment));
        if (mode.Mode != ServerMode.System) return 64;
        return await TunnelWatchHost.RunHostAsync(builder,
            config.GetSection(EventAlertsOptions.SectionName).Get<EventAlertsOptions>() ?? new(), mode,
            config.GetSection("Storage").Get<StorageOptions>()!,
            config.GetSection("PrivilegedHelper").Get<PrivilegedHelperOptions>()!,
            Guid.Parse(config["Observability:InstanceId"]!));
    }

    internal static bool ValidConfiguration(string root, IConfiguration config)
    {
        if (!bool.TryParse(config["GuardianHeartbeat"], out _) || config["Server:Mode"] != "system" || config["Storage:Provider"] != "sqlite" ||
            config["PrivilegedHelper:UserExecutionBackend"] != "disabled" ||
            !Guid.TryParse(config["Observability:InstanceId"], out var instance) || instance == Guid.Empty ||
            config.AsEnumerable().Any(pair => pair.Value != null && !Allowed(pair.Key, pair.Value))) return false;

        static bool Allowed(string key, string value) => key switch
        {
            "GuardianHeartbeat" or "Server:Mode" or "Storage:Provider" or "Storage:DatabasePath" or "Observability:InstanceId" or
            "PrivilegedHelper:UserExecutionBackend" or "PrivilegedHelper:PipeName" or "PrivilegedHelper:SharedSecret" or
            "ModuleManagement:Authority" or "ModuleManagement:Mode" or "EventAlerts:Enabled" or
            "EventAlerts:DockerServiceProbeEnabled" or "EventAlerts:DockerStoppedSamples" or
            "EventAlerts:DockerApiProbeEnabled" or "EventAlerts:DockerInventoryProbeEnabled" or
            "EventAlerts:DockerPingProbeEnabled" or "EventAlerts:DockerVersionProbeEnabled" or
            "EventAlerts:DockerContainerListProbeEnabled" or
            "EventAlerts:DockerImageListProbeEnabled" or
            "EventAlerts:DockerNetworkListProbeEnabled" or
            "EventAlerts:DockerVolumeListProbeEnabled" or
            "EventAlerts:DockerNetworkInspectProbeEnabled" or "EventAlerts:DockerContainerInspectId" or
            "EventAlerts:DockerContainerLogsId" or "EventAlerts:DockerContainerStatsId" or
            "EventAlerts:DockerTargetNetworkInspectId" or "EventAlerts:DockerImageInspectId" or
            "EventAlerts:DockerVolumeInspectName" or "EventAlerts:DockerSampleSeconds" or
            "EventAlerts:TunnelServiceId" or "EventAlerts:TunnelDefinitionId" or "EventAlerts:TunnelSampleSeconds" => true,
            _ => key.Split(':') is ["Modules", { Length: > 0 }, "Enabled"] && bool.TryParse(value, out _)
        };

        var data = ModuleManagementStore.DataDirectory(root);
        if (!Directory.Exists(data) || !string.Equals(Path.Combine(data, "relaxkonos.db"),
                config["Storage:DatabasePath"], StringComparison.OrdinalIgnoreCase)) return false;
        var secret = config["PrivilegedHelper:SharedSecret"];
        var pipe = config["PrivilegedHelper:PipeName"];
        try
        {
            var options = config.GetSection(EventAlertsOptions.SectionName).Get<EventAlertsOptions>() ?? new();
            options.Validate();
            if (!options.Enabled || !options.TunnelServiceId.HasValue) return pipe == null && secret == null;
            return pipe == Pipe && secret != null && Convert.FromBase64String(secret).Length >= 32;
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException) { return false; }
    }
}
