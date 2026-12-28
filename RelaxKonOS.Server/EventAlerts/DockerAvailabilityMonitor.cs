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
    private DockerServiceSample? _previous;
    private DockerServiceSample? _reported;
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
                var sample = installed ? await SampleAsync(stoppingToken) : null;
                delay = await ObserveAsync(id, sample, stoppingToken);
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

    internal async Task<DockerServiceSample?> SampleAsync(CancellationToken ct)
    {
        var result = await transport.ExecuteAsync(new(PrivilegedOperationKind.DockerEngineAvailability), ct);
        return result.Success ? result.DockerAvailability : null;
    }

    internal async Task<TimeSpan> ObserveAsync(Guid id, DockerServiceSample? sample, CancellationToken ct)
    {
        // A busy Helper, an ambiguous unit or an absent runtime proves neither failure nor recovery.
        if (sample is not { Scope.Length: 64, ActiveEnter: >= 0, ActiveExit: >= 0, InactiveEnter: >= 0, InactiveExit: >= 0 }
            || !sample.Scope.All(char.IsAsciiHexDigitLower) || !Enum.IsDefined(sample.State)
            || (sample.State != DockerServiceState.Inactive && sample.ActiveEnter == 0))
        {
            _consecutive = 0;
            return BackOff();
        }
        if (sample != _previous) _consecutive = 0;
        _previous = sample;
        var healthy = sample.State == DockerServiceState.Running;
        var threshold = options.DockerStoppedSamples;
        _consecutive = healthy ? Math.Clamp(_consecutive + 1, 1, 2) : Math.Clamp(_consecutive - 1, -threshold, -1);
        if (_consecutive == (healthy ? 2 : -threshold))
        {
            if (_reported != sample)
            {
                var minimumGap = TimeSpan.FromSeconds(threshold * options.DockerSampleSeconds);
                await store.RecordDockerAsync(id, sample, minimumGap, ct);
                _reported = sample;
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
