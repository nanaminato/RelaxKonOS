using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.EventAlerts;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.ProcessGuardian;
using RelaxKonOS.Server.UserExecution;

namespace RelaxKonOS.Server.Startup;

// Guardian is a host service, independent of Docker and of optional application modules.
// Do not register the HTTP server, interactive commands, retention or an event consumer here.
internal static class GuardianWatchHost
{
    internal static async Task<int> RunAsync()
    {
        if (!OperatingSystem.IsLinux()) return 64;
        var builder = Host.CreateApplicationBuilder();
        var config = builder.Configuration;
        config.AddJsonFile("appsettings.host.json", optional: true, reloadOnChange: false);
        var mode = new ServerModeResolver(config, UserExecutionBackendResolver.Resolve(config, builder.Environment));
        var agent = config.GetSection("GuardianAgent").Get<GuardianAgentOptions>();
        var options = config.GetSection(EventAlertsOptions.SectionName).Get<EventAlertsOptions>() ?? new();
        options.Validate();
        if (!builder.Environment.IsProduction() || mode.Mode != ServerMode.System ||
            !Directory.Exists("/run/systemd/system") || agent == null ||
            !Guid.TryParse(config["Observability:InstanceId"], out var id) || id == Guid.Empty) return 64;
        if (agent.Enabled && (agent.PipeName != "relaxkonos-guardian" || string.IsNullOrWhiteSpace(agent.SharedSecret)))
            return 64;

        const string directory = "/run/relaxkonos-guardian-watch";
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

        // Heartbeats contain only catalog values. Keep audit credentials out of this host.
        builder.Services.AddSingleton<Observability.IObservabilitySanitizer>(
            new Observability.ObservabilitySanitizer(new() { InstanceId = id.ToString() }));
        builder.Services.AddSingleton(options);
        builder.Services.AddStandbyEventStore();
        if (agent.Enabled && options.Enabled)
        {
            var client = new NamedPipeProcessGuardianService(agent);
            AddStandby(builder.Services, client.AgentResourceId, client.ProbeInstalledAgentAsync);
        }
        using var host = builder.Build();
        await host.RunAsync(lease.Lost);
        return lease.Lost.IsCancellationRequested ? 75 : 0;
    }

    internal static void AddStandby(IServiceCollection services, Guid id, Func<CancellationToken, Task<bool>> probe) =>
        services.AddHostedService(provider => new Standby(provider.GetRequiredService<IHostEnvironment>(),
            provider.GetRequiredService<IConfiguration>(), id, probe, provider.GetRequiredService<EventAlertStore>(),
            provider.GetRequiredService<ILogger<Standby>>()));

    internal sealed class Standby(IHostEnvironment environment, IConfiguration config,
        Guid id, Func<CancellationToken, Task<bool>> probe, EventAlertStore store, ILogger<Standby> log)
        : BackgroundService
    {
        private readonly OfflineGeneration generations = new();

        public override void Dispose()
        {
            base.Dispose();
            generations.Dispose();
        }

        private GuardianAvailabilityState? _monitor;
        private object? _generation;

        private object? Generation(ModuleManagementStore.OfflineOwnership? ownership)
        {
            store.VerifyWatchLease();
            if (ownership == null || (config["ModuleManagement:Mode"] ?? "normal") != "normal") return null;
            return OperatingSystem.IsWindows() ? generations.ObserveWindows(environment.ContentRootPath, ownership)
                : generations.Observe(environment.ContentRootPath);
        }

        internal async Task<bool> SampleAsync(CancellationToken ct)
        {
            // Every Core startup replaces state.json, even at an unchanged module revision.
            // Never hold host.lock over the pipe connection or the agent response.
            var root = environment.ContentRootPath;
            object? before;
            using (var ownership = ModuleManagementStore.AcquireOfflineOwnership(root))
                before = Generation(ownership);
            if (before == null) return false;
            var healthy = await probe(ct);
            using var commit = ModuleManagementStore.AcquireOfflineOwnership(root);
            if (Generation(commit) != before) return false;
            if (_monitor == null || _generation != before)
            {
                _monitor = new GuardianAvailabilityState(store);
                _generation = before;
            }
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(TimeSpan.FromSeconds(2));
            await _monitor.ObserveAsync(id, healthy, budget.Token);
            return true;
        }

        protected override async Task ExecuteAsync(CancellationToken ct)
        {
            var warned = false;
            while (!ct.IsCancellationRequested)
            {
                var observed = false;
                try
                {
                    observed = await SampleAsync(ct);
                    warned = false;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                catch (Exception ex)
                {
                    if (!warned) log.LogWarning("Unable to confirm offline Guardian observation ({FailureType}). Retrying.", ex.GetType().Name);
                    warned = true;
                }
                if (!observed)
                {
                    _monitor = null;
                    _generation = null;
                }
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
        }
    }
}
