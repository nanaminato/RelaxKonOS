using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.Proxy.Platform;
using RelaxKonOS.Server.ProxyServer;
using RelaxKonOS.Server.Secrets;
using RelaxKonOS.Server.UserExecution;

namespace RelaxKonOS.Server.Startup;

/// <summary>System service with no HTTP listener, module host, or installation authority.</summary>
internal static class ProxyExpiryHost
{
    public static async Task<int> RunAsync()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows()) return 64;
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            ContentRootPath = OperatingSystem.IsWindows() ? AppContext.BaseDirectory : Directory.GetCurrentDirectory()
        });
        if (OperatingSystem.IsWindows())
        {
            builder.Services.AddWindowsService(options => options.ServiceName = "RelaxKonOSProxyExpiry");
            builder.Configuration.AddJsonFile("appsettings.proxy-expiry.json", optional: false, reloadOnChange: false);
        }
        else builder.Configuration.AddJsonFile("appsettings.host.json", optional: true, reloadOnChange: false);
        var mode = new ServerModeResolver(builder.Configuration,
            UserExecutionBackendResolver.Resolve(builder.Configuration, builder.Environment));
        var helper = builder.Configuration.GetSection("PrivilegedHelper").Get<PrivilegedHelperOptions>();
        if (!builder.Environment.IsProduction() || mode.Mode != ServerMode.System || !mode.Supports(ServerHostFeature.Proxy)
            || helper is null || (OperatingSystem.IsWindows()
                ? helper.PipeName != "relaxkonos-privileged-helper-proxy-expiry" || string.IsNullOrWhiteSpace(helper.SharedSecret)
                : !Path.IsPathFullyQualified(helper.SocketPath))) return 64;
        if (!await InboundCheckpointCommand.AllowStartupAsync(builder.Configuration, builder.Environment)) return 66;
        builder.AddServerObservability(isDevelopment: false, includeEventAlerts: false);
        builder.Services.AddHostDataProtection().DisableAutomaticKeyGeneration();
        builder.Services.AddSingleton<IServerModeResolver>(mode);
        builder.Services.AddSingleton(helper);
        if (OperatingSystem.IsWindows())
            builder.Services.AddSingleton<IPrivilegedOperationTransport, WindowsNamedPipePrivilegedOperationTransport>();
        else builder.Services.AddSingleton<IPrivilegedOperationTransport, UnixSocketPrivilegedOperationTransport>();
        builder.Services.AddSingleton<IProxyPlatformPaths, ProxyPlatformPaths>();
        builder.Services.AddSingleton(ProxyServerStore.ForHost);
        builder.Services.AddTransient<IProxyServerExpiryExecutor>(services => new ProxyServerPublicationService(
            services.GetRequiredService<ProxyServerStore>(), services.GetRequiredService<IPrivilegedOperationTransport>(),
            services.GetRequiredService<IServerModeResolver>()) { Standalone = true });
        builder.Services.AddHostedService(services => new ProxyServerExpiryService(
            services.GetRequiredService<IServiceScopeFactory>(), services.GetRequiredService<ProxyServerStore>(),
            services.GetRequiredService<ILogger<ProxyServerExpiryService>>(), TimeSpan.FromSeconds(1)));
        using var host = builder.Build();
        await host.RunAsync();
        return 0;
    }
}
