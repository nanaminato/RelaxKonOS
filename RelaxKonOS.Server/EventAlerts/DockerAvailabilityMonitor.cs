using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Observability;

namespace RelaxKonOS.Server.EventAlerts;

/// <summary>Probe configured native Engine APIs. Track native service state separately from API timeouts.</summary>
internal sealed class DockerAvailabilityMonitor(EventAlertStore store, EventAlertsOptions options,
    ObservabilityOptions instance, IPrivilegedOperationTransport? transport, ILogger<DockerAvailabilityMonitor> logger,
    DockerApiHealth api, IHostEnvironment environment)
    : BackgroundService
{
    // The Helper refuses concurrent Docker lifecycle reads. Serialize only the
    // systemd sample, never the Engine requests or the checkpoint commits.
    private readonly SemaphoreSlim _sampleGate = new(1, 1);
    private int _consecutive;
    private DockerServiceSample? _previous;
    private DockerServiceSample? _reported;
    private int _backoff;
    internal sealed class Probe(string file, Func<bool> enabled, DockerApiHealth.Observation observation)
    {
        internal string File { get; } = file;
        internal bool Enabled => enabled();
        internal DockerApiHealth.Observation Observation { get; } = observation;
        internal Task Pending { get; set; } = Task.CompletedTask;
    }

    internal Probe Info { get; } = new("docker-info.lock", () => options.DockerApiProbeEnabled, api.EngineInfo);
    internal Probe Inventory { get; } = new("docker-inventory.lock", () => options.DockerInventoryProbeEnabled, api.Inventory);
    internal Probe Ping { get; } = new("docker-ping.lock", () => options.DockerPingProbeEnabled, api.Ping);
    internal Probe Version { get; } = new("docker-version.lock", () => options.DockerVersionProbeEnabled, api.Version);
    internal Probe NetworkInspect { get; } = new("docker-network-inspect.lock",
        () => options.DockerNetworkInspectProbeEnabled, api.NetworkInspect);

    internal IReadOnlyList<(Probe Probe, EngineResourceKind Kind)> Lists { get; } =
    [
        (new("docker-container-list.lock", () => options.DockerContainerListProbeEnabled, api.ContainerList), EngineResourceKind.Container),
        (new("docker-image-list.lock", () => options.DockerImageListProbeEnabled, api.ImageList), EngineResourceKind.Image),
        (new("docker-network-list.lock", () => options.DockerNetworkListProbeEnabled, api.NetworkList), EngineResourceKind.Network),
        (new("docker-volume-list.lock", () => options.DockerVolumeListProbeEnabled, api.VolumeList), EngineResourceKind.Volume),
    ];

    internal IReadOnlyList<(Probe Probe, DockerResourceProbe Target)> Resources { get; } = CreateResources(api, options);

    private static IReadOnlyList<(Probe, DockerResourceProbe)> CreateResources(DockerApiHealth api, EventAlertsOptions options)
    {
        var probes = new List<(Probe, DockerResourceProbe)>();
        Add(DockerResourceProbe.ContainerInspect(options.DockerContainerInspectId),
            EventAlertCatalog.DockerContainerInspectTimeout, "docker.container_inspect_recovered");
        Add(DockerResourceProbe.ContainerStats(options.DockerContainerStatsId),
            EventAlertCatalog.DockerContainerStatsTimeout, "docker.container_stats_recovered");
        Add(DockerResourceProbe.ContainerLogs(options.DockerContainerLogsId),
            EventAlertCatalog.DockerContainerLogsTimeout, "docker.container_logs_recovered");
        Add(DockerResourceProbe.ImageInspect(options.DockerImageInspectId),
            EventAlertCatalog.DockerImageInspectTimeout, "docker.image_inspect_recovered");
        Add(DockerResourceProbe.TargetNetworkInspect(options.DockerTargetNetworkInspectId),
            EventAlertCatalog.DockerTargetNetworkInspectTimeout, "docker.target_network_inspect_recovered");
        Add(DockerResourceProbe.VolumeInspect(options.DockerVolumeInspectName),
            EventAlertCatalog.DockerVolumeInspectTimeout, "docker.volume_inspect_recovered");
        return probes;

        void Add(DockerResourceProbe? target, EventAlertCatalog.Definition definition, string recovery)
        {
            if (target == null) return;
            var observation = api.Targeted(definition, recovery, target.Path);
            probes.Add((new Probe(definition.ResourceType + ".lock", static () => true, observation), target));
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!Guid.TryParse(instance.InstanceId, out var id) || id == Guid.Empty) return;
        try
        {
            if (OperatingSystem.IsLinux()) await MonitorAsync(id, stoppingToken);
            else if (OperatingSystem.IsWindows() && options.HasDockerProbes)
            {
                while (!stoppingToken.IsCancellationRequested)
                {
                    try { await SampleWindowsAsync(id, stoppingToken, stoppingToken); }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                    catch (Exception)
                    {
                        _windowsCount = 0;
                        logger.LogWarning("Unable to confirm Windows Docker service state. Monitoring will retry.");
                    }
                    await Task.Delay(TimeSpan.FromSeconds(options.DockerSampleSeconds), stoppingToken);
                }
            }
        }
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

    internal Task DrainAsync() => Task.WhenAll([Info.Pending, Inventory.Pending, Ping.Pending,
        Version.Pending, NetworkInspect.Pending, .. Lists.Select(item => item.Probe.Pending),
        .. Resources.Select(item => item.Probe.Pending)]);

    // Check the host generation before dispatch and before committing the result.
    internal delegate Task OwnershipGuard(Func<CancellationToken, Task> commit, CancellationToken ct);

    internal void ScheduleLocalProbes(DockerServiceSample? sample, CancellationToken ct, OwnershipGuard? guard = null)
    {
        if (!options.HasDockerProbes || ct.IsCancellationRequested || sample is not { State: DockerServiceState.Running }
            || DockerProcessStamp.RunningService()?.TrackObservation(requireService: true) is not { } current) return;
        ScheduleReads((probe, read) => _ = ScheduleProbe(probe, sample, current, read, token => SampleAsync(token, guard), ct, guard));
    }

    // SCM exposes no systemd activation history. Record only observed edges.
    internal sealed record WindowsSample(DockerProcessStamp? Running);
    private WindowsSample? _lastWindows;
    private int _windowsCount;

    private static WindowsSample? ReadWindows()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var pid = WindowsServiceProcess.OwnProcessPid("docker");
        if (pid == null) return null;
        if (pid == 0) return new(Running: null);
        return DockerProcessStamp.RunningService() is { } stamp && stamp.Pid == pid ? new(stamp) : null;
    }

    internal async Task SampleWindowsAsync(Guid id, CancellationToken budget, CancellationToken ct, OwnershipGuard? guard = null)
    {
        if (!OperatingSystem.IsWindows() || !options.HasDockerProbes || ct.IsCancellationRequested) return;
        budget.ThrowIfCancellationRequested();
        var sample = ReadWindows();
        if (options.DockerServiceProbeEnabled)
            await ObserveWindowsAsync(id, sample, ReadWindows, budget);
        budget.ThrowIfCancellationRequested();
        if (sample?.Running is not { } service) return;
        bool Current() => DockerProcessStamp.RunningService() == service;
        ScheduleReads((probe, read) =>
        {
            if (probe.Enabled && probe.Pending.IsCompleted && !ct.IsCancellationRequested)
                probe.Pending = ProbeAsync(probe, read, _ => Task.FromResult(Current()), Current, ct, guard);
        });
    }

    internal async Task ObserveWindowsAsync(Guid id, WindowsSample? sample, Func<WindowsSample?> confirm, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (sample == null || sample != _lastWindows) _windowsCount = 0;
        _lastWindows = sample;
        if (sample == null) return;
        var running = sample.Running != null;
        var required = running ? 2 : options.DockerStoppedSamples;
        _windowsCount = Math.Min(required, _windowsCount + 1);
        if (_windowsCount < required) return;

        var definition = EventAlertCatalog.DockerEngineUnavailable;
        await store.AppendAsync(new($"docker-heartbeat:{Guid.NewGuid():N}", definition, id,
            Guid.NewGuid(), running ? "docker.engine_recovered" : definition.Type, null,
            definition.DefaultSeverity, null, running, DateTimeOffset.UtcNow), ct,
            confirmObservation: token =>
            {
                token.ThrowIfCancellationRequested();
                var confirmed = confirm() == sample;
                if (!confirmed) _windowsCount = 0;
                token.ThrowIfCancellationRequested();
                return Task.FromResult(confirmed);
            });
    }

    internal delegate Task<bool?> ProbeRead(CancellationToken ct, Func<CancellationToken, Task<bool>> stillOwner);

    private void ScheduleReads(Action<Probe, ProbeRead> schedule)
    {
        schedule(Info, (token, _) => LocalDockerInventoryReader.ProbeLocalInfoAsync(token));
        schedule(Ping, (token, _) => LocalDockerInventoryReader.ProbeLocalPingAsync(token));
        schedule(Version, (token, _) => LocalDockerInventoryReader.ProbeLocalVersionAsync(token));
        schedule(NetworkInspect, (token, _) => LocalDockerInventoryReader.ProbeLocalNetworkInspectAsync(token));
        foreach (var (probe, kind) in Lists)
            schedule(probe, (token, _) => LocalDockerInventoryReader.ProbeLocalListAsync(kind, token));
        foreach (var (probe, target) in Resources)
            schedule(probe, (token, _) => LocalDockerInventoryReader.ProbeResourceAsync(target, token));
        schedule(Inventory, LocalDockerInventoryReader.ProbeLocalInventoryAsync);
    }

    private static async Task<bool> CanReadAsync(Func<bool> current, OwnershipGuard? guard, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return false;
        if (guard == null) return current() && !ct.IsCancellationRequested;
        var allowed = false;
        await guard(budget =>
        {
            allowed = !budget.IsCancellationRequested && current() && !budget.IsCancellationRequested;
            return Task.CompletedTask;
        }, ct);
        return allowed && !ct.IsCancellationRequested;
    }

    internal Task ScheduleProbe(Probe probe, DockerServiceSample? sample, Func<bool> current, ProbeRead read,
        Func<CancellationToken, Task<DockerServiceSample?>> confirm, CancellationToken ct, OwnershipGuard? guard = null)
    {
        if (probe.Enabled && probe.Pending.IsCompleted && !ct.IsCancellationRequested &&
            _consecutive == 2 && sample is { State: DockerServiceState.Running } && sample == _reported)
            probe.Pending = ProbeAsync(probe, read, async token => await confirm(token) == sample, current, ct, guard);
        return probe.Pending;
    }

    internal async Task ProbeAsync(Probe probe,
        ProbeRead read,
        Func<CancellationToken, Task<bool>> confirm, Func<bool> current, CancellationToken ct, OwnershipGuard? guard)
    {
        try
        {
            // A Core restart may overlap the tail of a read. Keep one independent
            // flight per source across processes without blocking passive samples.
            var data = ModuleManagementStore.DataDirectory(environment.ContentRootPath);
            var path = Path.Combine(data, "module-management", probe.File);
            if (new FileInfo(path).LinkTarget != null) return;
            using var lease = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var files = new PinnedDirectoryReader([data]);
            var stamp = files.IdentifySharedFile(path);
            bool OwnsProbe()
            {
                if (!probe.Enabled || !current()) return false;
                store.VerifyWatchLease();
                files.VerifySharedFile(path, lease.SafeFileHandle, stamp);
                return true;
            }
            // Acquiring and verifying the per-source lease can outlive the service sample.
            // Release the short ownership guard before awaiting the Engine.
            if (!await CanReadAsync(OwnsProbe, guard, ct)) return;
            var source = probe.Observation;
            var attempt = source.Begin();
            // Recheck the held file and source switch as well as the host generation
            // before each follow-up request, without holding the host lock during I/O.
            if (await read(ct, next => CanReadAsync(OwnsProbe, guard, next)) is not bool healthy ||
                ct.IsCancellationRequested) return;
            if (!await CanReadAsync(OwnsProbe, guard, ct)) return;
            // A Linux confirmation may queue behind another source and wait for Helper.
            // Keep only the source lease until we can revalidate ownership for the write.
            using var confirmation = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (guard != null) confirmation.CancelAfter(TimeSpan.FromSeconds(2));
            if (!await confirm(confirmation.Token) || confirmation.IsCancellationRequested) return;
            async Task CommitAsync(CancellationToken token)
            {
                if (!token.IsCancellationRequested)
                    await source.ReportAsync(attempt, healthy, OwnsProbe, token);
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

    internal async Task<DockerServiceSample?> SampleAsync(CancellationToken ct, OwnershipGuard? guard = null)
    {
        await _sampleGate.WaitAsync(ct);
        try
        {
            // Cancellation and semaphore release can race. Do not dispatch a stale confirmation.
            ct.ThrowIfCancellationRequested();
            if (guard != null && !await CanReadAsync(static () => true, guard, ct)) return null;
            if (transport == null) throw new InvalidOperationException("Linux lifecycle transport required.");
            // Core and the standby share the same short read budget. A lost service
            // observation is unknown, never an Engine timeout or a recovery signal.
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                var result = await transport.ExecuteAsync(new(PrivilegedOperationKind.DockerEngineAvailability), budget.Token);
                ct.ThrowIfCancellationRequested();
                var sample = result.DockerAvailability;
                return !budget.IsCancellationRequested && Valid(sample) &&
                    result == new PrivilegedOperationResult(true, DockerAvailability: sample) ? sample : null;
            }
            catch (OperationCanceledException) when (budget.IsCancellationRequested)
            {
                ct.ThrowIfCancellationRequested();
                return null;
            }
        }
        finally { _sampleGate.Release(); }
    }

    private static bool Valid([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] DockerServiceSample? sample) =>
        sample is { Scope.Length: 64, ActiveEnter: >= 0, ActiveExit: >= 0, InactiveEnter: >= 0, InactiveExit: >= 0 } &&
        sample.Scope.All(char.IsAsciiHexDigitLower) && Enum.IsDefined(sample.State) &&
        (sample.State == DockerServiceState.Inactive || sample.ActiveEnter > 0);

    internal async Task<TimeSpan> ObserveAsync(Guid id, DockerServiceSample? sample, CancellationToken ct)
    {
        // A busy Helper, an ambiguous unit or an absent runtime proves neither failure nor recovery.
        if (!Valid(sample))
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
