using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting.WindowsServices;
using System.Security.Principal;

namespace RelaxKonOS.Server.Startup;

internal sealed class WindowsSubscriptionService(ILogger<WindowsSubscriptionService> logger) : BackgroundService
{
    private const string Name = "RelaxKonOSSubscriptionRefresh";

    internal static async Task<int> RunAsync()
    {
        if (!OperatingSystem.IsWindows() || !WindowsServiceHelpers.IsWindowsService()) return 64;
        using var identity = WindowsIdentity.GetCurrent();
        if (identity.User?.IsWellKnown(WellKnownSidType.LocalServiceSid) != true ||
            !new WindowsPrincipal(identity).IsInRole((SecurityIdentifier)new NTAccount("NT SERVICE", Name)
                .Translate(typeof(SecurityIdentifier)))) return 64;
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            ContentRootPath = AppContext.BaseDirectory, EnvironmentName = Environments.Production
        });
        builder.Services.AddWindowsService(options => options.ServiceName = Name);
        builder.Services.AddHostedService<WindowsSubscriptionService>();
        using var host = builder.Build();
        await host.RunAsync();
        return 0;
    }

    internal static bool ValidConfiguration(string root, IConfiguration config)
    {
        if (config["Server:Mode"] != "system" || config["Storage:Provider"] != "sqlite" ||
            config["PrivilegedHelper:UserExecutionBackend"] != "disabled" ||
            config.AsEnumerable().Any(pair => pair.Value != null && !Allowed(pair.Key, pair.Value))) return false;
        static bool Allowed(string key, string value) => key switch
        {
            "Server:Mode" or "Storage:Provider" or "Storage:DatabasePath" or
            "PrivilegedHelper:UserExecutionBackend" or "ModuleManagement:Authority" or "ModuleManagement:Mode" => true,
            _ => key.Split(':') is ["Modules", { Length: > 0 }, "Enabled"] && bool.TryParse(value, out _)
        };

        var data = new DirectoryInfo(Path.Combine(root, "data"));
        if (!data.Exists) return false;
        var target = data.LinkTarget == null ? data.FullName : data.ResolveLinkTarget(true)!.FullName;
        return string.Equals(Path.Combine(target, "relaxkonos.db"), config["Storage:DatabasePath"],
            StringComparison.OrdinalIgnoreCase);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Let automatic Core startup acquire the installation lock first.
        await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));
        do
        {
            try
            {
                var code = await SubscriptionRefreshHost.RunPassAsync(
                    ["subscription-refresh-once"], AppContext.BaseDirectory, stoppingToken);
                if (code != 0) logger.LogWarning("Offline subscription refresh refused. Code={Code}", code);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception) { logger.LogWarning("Offline subscription refresh unavailable."); }
            finally { SqliteConnection.ClearAllPools(); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
