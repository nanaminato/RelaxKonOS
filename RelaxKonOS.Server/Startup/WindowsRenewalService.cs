using System.Security.Principal;
using Microsoft.Extensions.Hosting.WindowsServices;

namespace RelaxKonOS.Server.Startup;

/// <summary>SCM lifetime only. The scheduler has no listener and never starts Core or the Helper.</summary>
internal sealed class WindowsRenewalService(ILogger<WindowsRenewalService> logger) : BackgroundService
{
    private const string Name = "RelaxKonOSCertificateRenewal";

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
        builder.Services.AddHostedService<WindowsRenewalService>();
        using var host = builder.Build();
        await host.RunAsync();
        return 0;
    }

    internal static bool ValidConfiguration(string root, IConfiguration config)
    {
        if (config["Server:Mode"] != "system" || config["Storage:Provider"] != "sqlite" ||
            config["PrivilegedHelper:UserExecutionBackend"] != "disabled" ||
            config["PrivilegedHelper:SharedSecret"] != null || config["Jwt:Secret"] != null ||
            config["GuardianAgent:SharedSecret"] != null) return false;
        var data = new DirectoryInfo(Path.Combine(root, "data"));
        if (!data.Exists) return false;
        var target = data.LinkTarget == null ? data.FullName : data.ResolveLinkTarget(true)!.FullName;
        return string.Equals(Path.Combine(target, "relaxkonos.db"), config["Storage:DatabasePath"], StringComparison.OrdinalIgnoreCase)
            && string.Equals(Path.Combine(target, "managed-certificates"), config["Certificate:StorageRoot"], StringComparison.OrdinalIgnoreCase);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Allow the automatic Server service to win at boot. Every pass reopens
        // the same durable daily slot as Core, never a second timer-owned ledger.
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                var code = await CertificateRenewalHost.RunPassAsync(AppContext.BaseDirectory, true, stoppingToken);
                if (code != 0) logger.LogWarning("Offline certificate renewal refused. Code={Code}", code);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception)
            {
                // Do not expose CA URLs, account emails or filesystem paths to the Windows event log.
                logger.LogWarning("Offline certificate renewal unavailable.");
            }
            finally
            {
                // Dedicated process. Do not retain SQLite handles between ticks,
                // particularly while the installer is waiting to take Core offline.
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            }
        }
    }
}
