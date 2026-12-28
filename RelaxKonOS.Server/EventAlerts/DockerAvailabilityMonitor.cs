using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Observability;

namespace RelaxKonOS.Server.EventAlerts;

/// <summary>Sample systemd independently of any optional Engine API request.</summary>
internal sealed class DockerAvailabilityMonitor(EventAlertStore store, EventAlertsOptions options,
    ObservabilityOptions instance, IPrivilegedOperationTransport transport, ILogger<DockerAvailabilityMonitor> logger,
    DockerApiHealth api, IHostEnvironment environment)
    : BackgroundService
{
    private int _consecutive;
    private DockerServiceSample? _previous;
    private DockerServiceSample? _reported;
    private int _backoff;
    private Task _infoProbe = Task.CompletedTask;
    private Task _inventoryProbe = Task.CompletedTask;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!OperatingSystem.IsLinux() || !Guid.TryParse(instance.InstanceId, out var id) || id == Guid.Empty) return;
        try { await MonitorAsync(id, stoppingToken); }
        finally { await DrainAsync(); }
    }

    private async Task MonitorAsync(Guid id, CancellationToken stoppingToken)
    {
        var warned = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            TimeSpan delay;
            try
            {
                var installed = Directory.Exists("/run/systemd/system") && File.Exists("/usr/bin/dockerd");
                var sample = installed ? await SampleAsync(stoppingToken) : null;
                delay = await ObserveAsync(id, sample, stoppingToken);
                ScheduleLocalProbes(sample, stoppingToken);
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

    internal Task DrainAsync() => Task.WhenAll(_infoProbe, _inventoryProbe);

    // Confirm and record only under the same host generation that started the read.
    internal delegate Task OwnershipGuard(Func<CancellationToken, Task> commit, CancellationToken ct);

    internal void ScheduleLocalProbes(DockerServiceSample? sample, CancellationToken ct, OwnershipGuard? guard = null)
    {
        _ = ScheduleProbe(false, sample, LocalDockerInventoryReader.ProbeLocalInfoAsync, SampleAsync, ct, guard);
        _ = ScheduleProbe(true, sample, token => LocalDockerInventoryReader.ProbeLocalInventoryAsync(token,
            StillOwnerAsync), SampleAsync, ct, guard);

        async Task<bool> StillOwnerAsync(CancellationToken token)
        {
            if (guard == null) return true;
            var current = false;
            await guard(budget =>
            {
                current = !budget.IsCancellationRequested;
                return Task.CompletedTask;
            }, token);
            return current && !token.IsCancellationRequested;
        }
    }

    internal Task ScheduleProbe(bool inventory, DockerServiceSample? sample, Func<CancellationToken, Task<bool?>> read,
        Func<CancellationToken, Task<DockerServiceSample?>> confirm, CancellationToken ct, OwnershipGuard? guard = null)
    {
        // An unanswered list request must not stall /info or suppress passive service checks.
        ref var probe = ref (inventory ? ref _inventoryProbe : ref _infoProbe);
        var enabled = inventory ? options.DockerInventoryProbeEnabled : options.DockerApiProbeEnabled;
        if (enabled && probe.IsCompleted && !ct.IsCancellationRequested &&
            _consecutive == 2 && sample is { State: DockerServiceState.Running } && sample == _reported)
            probe = ProbeAsync(inventory, sample, read, confirm, ct, guard);
        return probe;
    }

    private async Task ProbeAsync(bool inventory, DockerServiceSample sample,
        Func<CancellationToken, Task<bool?>> read,
        Func<CancellationToken, Task<DockerServiceSample?>> confirm, CancellationToken ct, OwnershipGuard? guard)
    {
        try
        {
            // A Core restart may overlap the tail of a read. Keep one independent
            // flight per source across processes without blocking passive samples.
            var data = ModuleManagementStore.DataDirectory(environment.ContentRootPath);
            var path = Path.Combine(data, "module-management", inventory ? "docker-inventory.lock" : "docker-info.lock");
            if (new FileInfo(path).LinkTarget != null) return;
            using var lease = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var files = new PinnedDirectoryReader([data]);
            files.VerifySharedFile(path, lease.SafeFileHandle, files.IdentifySharedFile(path));
            var source = inventory ? api.Inventory : api.EngineInfo;
            var attempt = source.Begin();
            if (await read(ct) is not bool healthy || ct.IsCancellationRequested) return;
            async Task CommitAsync(CancellationToken token)
            {
                if (await confirm(token) == sample && !token.IsCancellationRequested)
                    await source.ReportAsync(attempt, healthy, token);
            }
            if (guard == null) await CommitAsync(ct);
            else await guard(CommitAsync, ct);
        }
        catch (Exception)
        {
            // No socket access, request rejected, ambiguous identity or shutdown.
            // None establishes health, timeout or recovery. Never log Engine data.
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
