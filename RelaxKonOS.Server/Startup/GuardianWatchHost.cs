using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.EventAlerts;
using RelaxKonOS.Server.Files;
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
        var reader = new PinnedDirectoryReader([directory]);
        reader.VerifySharedFile(path, owner.SafeFileHandle, reader.IdentifySharedFile(path));

        // Heartbeats contain only catalog values. Keep audit credentials out of this host.
        builder.Services.AddSingleton<Observability.IObservabilitySanitizer>(
            new Observability.ObservabilitySanitizer(new() { InstanceId = id.ToString() }));
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton<EventAlertStore>();
        builder.Services.AddSingleton(new NamedPipeProcessGuardianService(agent));
        if (agent.Enabled && options.Enabled) builder.Services.AddHostedService<Standby>();
        using var host = builder.Build();
        await host.RunAsync();
        return 0;
    }

    private sealed class Standby(IHostEnvironment environment, IConfiguration config,
        NamedPipeProcessGuardianService agent, EventAlertStore store, ILogger<Standby> log)
        : BackgroundService
    {
        private GuardianAvailabilityState? _monitor;
        private string? _generation;

        private string? Generation(ModuleManagementStore.OfflineOwnership? ownership)
        {
            if (ownership == null || (config["ModuleManagement:Mode"] ?? "normal") != "normal") return null;
            var data = ModuleManagementStore.DataDirectory(environment.ContentRootPath);
            return new PinnedDirectoryReader([data]).IdentifySharedFile(Path.Combine(data, "module-management", "state.json"));
        }

        private async Task<bool> SampleAsync(CancellationToken ct)
        {
            // Every Core startup replaces state.json, even at an unchanged module revision.
            // Never hold host.lock over the pipe connection or the agent response.
            var root = environment.ContentRootPath;
            string? before;
            using (var ownership = ModuleManagementStore.AcquireOfflineOwnership(root))
                before = Generation(ownership);
            if (before == null) return false;
            var healthy = await agent.ProbeInstalledAgentAsync(ct);
            using var commit = ModuleManagementStore.AcquireOfflineOwnership(root);
            if (Generation(commit) != before) return false;
            if (_monitor == null || _generation != before)
            {
                _monitor = new GuardianAvailabilityState(store);
                _generation = before;
            }
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(TimeSpan.FromSeconds(2));
            await _monitor.ObserveAsync(agent.AgentResourceId, healthy, budget.Token);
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
