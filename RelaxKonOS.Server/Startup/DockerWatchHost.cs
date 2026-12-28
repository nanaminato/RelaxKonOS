using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.EventAlerts;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Observability;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.UserExecution;

namespace RelaxKonOS.Server.Startup;

// Linux system installation only. A standby has no HTTP listener, engine client,
// module activation, retention job or installation coordinator.
internal static class DockerWatchHost
{
    internal static async Task<int> RunAsync()
    {
        if (!OperatingSystem.IsLinux()) return 64;
        var builder = Host.CreateApplicationBuilder();
        var config = builder.Configuration;
        config.AddJsonFile("appsettings.host.json", optional: true, reloadOnChange: false);
        var mode = new ServerModeResolver(config, UserExecutionBackendResolver.Resolve(config, builder.Environment));
        var helper = config.GetSection("PrivilegedHelper").Get<PrivilegedHelperOptions>();
        var options = config.GetSection(EventAlertsOptions.SectionName).Get<EventAlertsOptions>() ?? new();
        options.Validate();
        if (!builder.Environment.IsProduction() || mode.Mode != ServerMode.System ||
            !mode.Supports(ServerHostFeature.Docker) || !mode.Supports(ServerHostFeature.PrivilegedOperations) ||
            helper is null || !Path.IsPathFullyQualified(helper.SocketPath) ||
            !Guid.TryParse(config["Observability:InstanceId"], out var id) || id == Guid.Empty)
            return 64;

        const string directory = "/run/relaxkonos-docker-watch";
        const string path = directory + "/owner";
        if (!Directory.Exists(directory) || new DirectoryInfo(directory).LinkTarget != null ||
            new FileInfo(path).LinkTarget != null) return 78;
        FileStream stream;
        try { stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException ex) when (ex.HResult == 11) { return 75; }
        using var owner = stream;
        var reader = new PinnedDirectoryReader([directory]);
        reader.VerifySharedFile(path, owner.SafeFileHandle, reader.IdentifySharedFile(path));

        builder.AddServerObservability(isDevelopment: false, includeEventAlerts: false);
        builder.Services.AddSingleton(helper);
        builder.Services.AddSingleton<IPrivilegedOperationTransport, UnixSocketPrivilegedOperationTransport>();
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton<EventAlertStore>();
        builder.Services.AddSingleton<DockerApiHealth>();
        builder.Services.AddTransient<DockerAvailabilityMonitor>();
        builder.Services.AddHostedService<Standby>();
        using var host = builder.Build();
        await host.RunAsync();
        return 0;
    }

    private sealed class Standby(IHostEnvironment environment, IConfiguration config, IServiceProvider services,
        EventAlertsOptions options, ObservabilityOptions identity, ILogger<Standby> logger) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!options.Enabled) return;
            var root = environment.ContentRootPath;
            var instanceId = Guid.Parse(identity.InstanceId!);
            var cadence = TimeSpan.FromSeconds(options.DockerSampleSeconds);
            DockerAvailabilityMonitor? monitor = null;
            string? generation = null;
            var warned = false;
            while (!stoppingToken.IsCancellationRequested)
            {
                var delay = cadence;
                try
                {
                    // Hold the same exclusion as Core and offline jobs only for this
                    // sample and commit. Never hold it during the interval or backoff.
                    using var ownership = ModuleManagementStore.AcquireOfflineOwnership(root);
                    if (ownership is null || !ownership.AllowsExecution(config, ServerModules.DockerId) ||
                        !Directory.Exists("/run/systemd/system") || !File.Exists("/usr/bin/dockerd"))
                    {
                        monitor = null;
                    }
                    else
                    {
                        var data = ModuleManagementStore.DataDirectory(root);
                        var files = new PinnedDirectoryReader([data]);
                        var stamp = files.IdentifySharedFile(Path.Combine(data, "module-management", "state.json"));
                        // Core atomically rewrites state at startup, even if its desired
                        // revision is unchanged. Discard samples spanning that handoff.
                        if (stamp != generation) monitor = null;
                        generation = stamp;
                        monitor ??= services.GetRequiredService<DockerAvailabilityMonitor>();
                        using var budget = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                        budget.CancelAfter(TimeSpan.FromSeconds(2));
                        var sample = await monitor.SampleAsync(budget.Token);
                        delay = await monitor.ObserveAsync(instanceId, sample, budget.Token);
                    }
                    warned = false;
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception)
                {
                    monitor = null;
                    if (!warned) logger.LogWarning("No confirmed offline Docker service sample. Retrying.");
                    warned = true;
                }
                await Task.Delay(delay, stoppingToken);
            }
        }
    }
}
