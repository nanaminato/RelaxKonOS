using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Observability;

namespace RelaxKonOS.Server.EventAlerts;

/// <summary>Observe the installed local daemon without connecting to a socket that can start it.</summary>
internal sealed class DockerAvailabilityMonitor(EventAlertStore store, EventAlertsOptions options,
    ObservabilityOptions instance, IPrivilegedOperationTransport transport, ILogger<DockerAvailabilityMonitor> logger)
    : BackgroundService
{
    private int _consecutive;
    private bool? _reported;
    private int _backoff;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!OperatingSystem.IsLinux() || !Guid.TryParse(instance.InstanceId, out var id) || id == Guid.Empty) return;
        var warned = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            TimeSpan delay;
            try
            {
                var installed = Directory.Exists("/run/systemd/system") && File.Exists("/usr/bin/dockerd");
                var running = installed ? await SampleAsync(stoppingToken) : null;
                delay = await ObserveAsync(id, running, stoppingToken);
                warned = false;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception)
            {
                _consecutive = 0;
                delay = BackOff();
                if (!warned) logger.LogWarning("Unable to sample or record local Docker availability. Monitoring will retry.");
                warned = true;
            }
            await Task.Delay(delay, stoppingToken);
        }
    }

    internal async Task<bool?> SampleAsync(CancellationToken ct)
    {
        var result = await transport.ExecuteAsync(new(PrivilegedOperationKind.DockerEngineAvailability), ct);
        return result.Success ? result.DockerServiceRunning : null;
    }

    internal async Task<TimeSpan> ObserveAsync(Guid id, bool? running, CancellationToken ct)
    {
        // A busy Helper, an ambiguous unit or an absent runtime proves neither failure nor recovery.
        if (running is not bool healthy)
        {
            _consecutive = 0;
            return BackOff();
        }
        var threshold = options.DockerStoppedSamples;
        _consecutive = healthy ? Math.Clamp(_consecutive + 1, 1, 2) : Math.Clamp(_consecutive - 1, -threshold, -1);
        if (_consecutive == (healthy ? 2 : -threshold))
        {
            if (_reported != healthy)
            {
                var definition = EventAlertCatalog.DockerEngineUnavailable;
                await store.AppendAsync(new($"docker-heartbeat:{Guid.NewGuid():N}", definition, id, Guid.NewGuid(),
                    healthy ? "docker.engine_recovered" : definition.Type, null, definition.DefaultSeverity, null,
                    healthy, DateTimeOffset.UtcNow), ct);
                _reported = healthy;
            }
            if (!healthy) return BackOff();
        }
        _backoff = 0;
        return TimeSpan.FromSeconds(options.DockerSampleSeconds);
    }

    private TimeSpan BackOff()
    {
        _backoff = Math.Min(_backoff + 1, 6);
        return TimeSpan.FromSeconds(Math.Min(300, options.DockerSampleSeconds << _backoff));
    }
}
