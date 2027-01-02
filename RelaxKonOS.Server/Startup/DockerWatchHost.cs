using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.EventAlerts;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Observability;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.UserExecution;

namespace RelaxKonOS.Server.Startup;

// Linux runs a dedicated process. Windows shares the observation service. Neither has HTTP listeners, interactive grants,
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
        using var lease = new WatchLease(directory, owner);
        builder.Services.AddSingleton(lease);
        builder.Services.AddHostedService<WatchLease.Monitor>();

        builder.AddServerObservability(isDevelopment: false, includeEventAlerts: false);
        builder.Services.AddSingleton(helper);
        builder.Services.AddSingleton<IPrivilegedOperationTransport, UnixSocketPrivilegedOperationTransport>();
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton<OfflineGeneration>();
        builder.Services.AddStandbyEventStore();
        builder.Services.AddScoped<DockerApiHealth>();
        builder.Services.AddScoped<DockerAvailabilityMonitor>();
        builder.Services.AddHostedService<Standby>();
        using var host = builder.Build();
        await host.RunAsync(lease.Lost);
        return lease.Lost.IsCancellationRequested ? 75 : 0;
    }

    internal static void AddWindowsStandby(IServiceCollection services, Guid id)
    {
        var identity = new ObservabilityOptions { InstanceId = id.ToString() };
        services.AddSingleton(identity);
        services.AddScoped<DockerApiHealth>();
        // Docker only uses a verified native service pipe. Do not resolve the FRPC Helper channel.
        services.AddScoped(provider => new DockerAvailabilityMonitor(provider.GetRequiredService<EventAlertStore>(),
            provider.GetRequiredService<EventAlertsOptions>(), identity, null,
            provider.GetRequiredService<ILogger<DockerAvailabilityMonitor>>(), provider.GetRequiredService<DockerApiHealth>(),
            provider.GetRequiredService<IHostEnvironment>()));
        services.AddHostedService<Standby>();
    }

    internal sealed class Standby(IHostEnvironment environment, IConfiguration config, IServiceProvider services,
        EventAlertsOptions options, ObservabilityOptions identity, OfflineGeneration generations, ILogger<Standby> logger) : BackgroundService
    {
        private readonly SemaphoreSlim _gate = new(1, 1);

        // Serialize the short sample and commit sections. Neither waiting on the
        // Engine nor waiting for a turn here keeps Core or another offline job out.
        internal async Task<bool> WithOwnershipAsync(Func<object, CancellationToken, Task> action, CancellationToken ct)
        {
            await _gate.WaitAsync(ct);
            try
            {
                services.GetService<WatchLease>()?.Verify();
                var root = environment.ContentRootPath;
                using var ownership = ModuleManagementStore.AcquireOfflineOwnership(root);
                if (ownership is null || !ownership.AllowsExecution(config, ServerModules.DockerId) ||
                    OperatingSystem.IsLinux() && (!Directory.Exists("/run/systemd/system") || !File.Exists("/usr/bin/dockerd"))) return false;
                var stamp = OperatingSystem.IsWindows() ? generations.ObserveWindows(root, ownership) : generations.Observe(root);
                using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
                budget.CancelAfter(TimeSpan.FromSeconds(2));
                await action(stamp, budget.Token);
                return true;
            }
            finally { _gate.Release(); }
        }

        internal Task WithGenerationAsync(object? generation, Func<CancellationToken, Task> action, CancellationToken ct) =>
            WithOwnershipAsync((stamp, token) => stamp == generation ? action(token) : Task.CompletedTask, ct);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!options.Enabled) return;
            var instanceId = Guid.Parse(identity.InstanceId!);
            var cadence = TimeSpan.FromSeconds(options.DockerSampleSeconds);
            var warned = false;
            while (!stoppingToken.IsCancellationRequested)
            {
                var delay = cadence;
                using var session = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                using var scope = services.CreateScope();
                DockerAvailabilityMonitor? monitor = null;
                object? generation = null;

                // Core atomically rewrites state on startup even at the same revision.
                // A fresh scope resets debounce and API caches at every handoff.
                Task CommitAsync(Func<CancellationToken, Task> commit, CancellationToken ct) =>
                    WithGenerationAsync(generation, commit, ct);

                async Task PrepareAsync(object stamp, CancellationToken token)
                {
                    generation ??= stamp;
                    if (generation != stamp)
                    {
                        session.Cancel();
                        return;
                    }
                    monitor ??= scope.ServiceProvider.GetRequiredService<DockerAvailabilityMonitor>();
                    if (OperatingSystem.IsWindows())
                        await monitor.SampleWindowsAsync(instanceId, token, session.Token, CommitAsync);
                }

                try
                {
                    while (await WithOwnershipAsync(PrepareAsync, session.Token))
                    {
                        if (session.IsCancellationRequested) break;
                        if (OperatingSystem.IsLinux())
                        {
                            // Never pin host.lock or the standby gate across the Helper round trip.
                            using var budget = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
                            budget.CancelAfter(TimeSpan.FromSeconds(2));
                            var sample = await monitor!.SampleAsync(budget.Token, CommitAsync);
                            var accepted = false;
                            await CommitAsync(async token =>
                            {
                                delay = await monitor.ObserveAsync(instanceId, sample, token);
                                token.ThrowIfCancellationRequested();
                                monitor.ScheduleLocalProbes(sample, session.Token, CommitAsync);
                                accepted = true;
                            }, session.Token);
                            if (!accepted) break;
                        }
                        warned = false;
                        if (session.IsCancellationRequested) break;
                        await Task.Delay(delay, session.Token);
                        delay = cadence;
                    }
                }
                catch (OperationCanceledException) when (session.IsCancellationRequested) { }
                catch (Exception)
                {
                    if (!warned) logger.LogWarning("No confirmed offline Docker service sample. Retrying.");
                    warned = true;
                }
                finally
                {
                    await session.CancelAsync();
                    if (monitor != null) await monitor.DrainAsync();
                }
                if (!stoppingToken.IsCancellationRequested)
                    await Task.Delay(cadence, stoppingToken);
            }
        }
    }
}
