using RelaxKonOS.Server.ProcessGuardian;

namespace RelaxKonOS.Server.EventAlerts;

/// <summary>Agent availability is independent of its event database and of workload health.</summary>
internal sealed class GuardianAvailabilityMonitor(EventAlertStore store, ILogger<GuardianAvailabilityMonitor> logger,
    IProcessGuardianService? service = null) : BackgroundService
{
    private readonly GuardianAvailabilityState _state = new(store);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (service is not NamedPipeProcessGuardianService { EventsEnabled: true } agent) return;
        var id = agent.AgentResourceId;
        var warned = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var status = await agent.GetStatusAsync(stoppingToken);
                await _state.ObserveAsync(id, status is { IsInstalled: true, IsRunning: true, ProblemCode: "" }, stoppingToken);
                warned = false;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception)
            {
                _state.Interrupt();
                if (!warned) logger.LogWarning("Unable to record Guardian heartbeat. Monitoring will retry.");
                warned = true;
            }
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }
}

internal sealed class GuardianAvailabilityState(EventAlertStore store)
{
    private int _consecutive;

    internal void Interrupt() => _consecutive = 0;

    internal async Task ObserveAsync(Guid id, bool healthy, CancellationToken ct)
    {
        _consecutive = healthy ? Math.Clamp(_consecutive + 1, 1, 2) : Math.Clamp(_consecutive - 1, -3, -1);
        // Debounce locally, but another executor can change availability between
        // identical samples. Only the shared checkpoint can suppress a report.
        if (_consecutive is not (2 or -3)) return;
        var definition = EventAlertCatalog.GuardianAgentUnavailable;
        await store.AppendAsync(new($"guardian-heartbeat:{Guid.NewGuid():N}", definition, id, Guid.NewGuid(),
            healthy ? "guardian.agent_recovered" : definition.Type, null, definition.DefaultSeverity, null,
            healthy, DateTimeOffset.UtcNow), ct);
    }
}
