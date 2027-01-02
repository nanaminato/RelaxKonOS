using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.Observability;

namespace RelaxKonOS.Server.EventAlerts;

// User reads and the optional local monitor share the same /info incident.
// A healthy systemd unit cannot resolve a stalled Engine API request.
internal sealed class DockerApiHealth(EventAlertStore store, ObservabilityOptions instance,
    ILogger<DockerApiHealth> logger)
{
    internal Observation EngineInfo { get; } = new(store, instance, logger, EventAlertCatalog.DockerApiTimeout, "docker.api_recovered");
    internal Observation Inventory { get; } = new(store, instance, logger, EventAlertCatalog.DockerInventoryTimeout, "docker.inventory_recovered");

    internal Observation Ping { get; } = new(store, instance, logger,
        EventAlertCatalog.DockerPingTimeout, "docker.ping_recovered");
    internal Observation Version { get; } = new(store, instance, logger,
        EventAlertCatalog.DockerVersionTimeout, "docker.version_recovered");
    internal Observation ContainerList { get; } = new(store, instance, logger,
        EventAlertCatalog.DockerContainerListTimeout, "docker.container_list_recovered");
    internal Observation ImageList { get; } = new(store, instance, logger,
        EventAlertCatalog.DockerImageListTimeout, "docker.image_list_recovered");
    internal Observation NetworkList { get; } = new(store, instance, logger,
        EventAlertCatalog.DockerNetworkListTimeout, "docker.network_list_recovered");
    internal Observation VolumeList { get; } = new(store, instance, logger,
        EventAlertCatalog.DockerVolumeListTimeout, "docker.volume_list_recovered");
    internal Observation NetworkInspect { get; } = new(store, instance, logger,
        EventAlertCatalog.DockerNetworkInspectTimeout, "docker.network_inspect_recovered");

    internal Observation ListFor(EngineResourceKind kind) => kind switch
    {
        EngineResourceKind.Container => ContainerList,
        EngineResourceKind.Image => ImageList,
        EngineResourceKind.Network => NetworkList,
        EngineResourceKind.Volume => VolumeList,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    internal Observation Targeted(EventAlertCatalog.Definition definition, string recovery, string path) =>
        new(store, instance, logger, definition, recovery, path);

    // Each endpoint owns its incident. An unrelated success cannot close it.
    internal sealed class Observation(EventAlertStore store, ObservabilityOptions instance, ILogger<DockerApiHealth> logger,
        EventAlertCatalog.Definition definition, string recovery, string? target = null)
    {
        private readonly SemaphoreSlim _gate = new(1, 1);
        private long _started;
        private long _successThrough;
        private long _timeoutThrough;

        internal long Begin() => Interlocked.Increment(ref _started);

        internal async Task ReportAsync(long attempt, bool responsive, Func<bool> current, CancellationToken ct = default)
        {
            if (!Guid.TryParse(instance.InstanceId, out var id) || id == Guid.Empty) return;
            // A changed target needs its own successful baseline. Do not put a
            // container ID, volume name or request path in a shared alert.
            if (target != null)
            {
                var key = System.Text.Encoding.UTF8.GetBytes($"{id:N}:{definition.ResourceType}:{target}");
                id = new Guid(System.Security.Cryptography.SHA256.HashData(key).AsSpan(0, 16));
            }
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                await _gate.WaitAsync(budget.Token);
                try
                {
                    // A fast success cannot speak for a slower, still outstanding request.
                    // A timeout fences both outcomes, including duplicates arriving after recovery.
                    if (attempt <= (responsive ? _successThrough : _timeoutThrough)) return;
                    if (!current()) return;
                    var through = Volatile.Read(ref _started);
                    // Recheck after the SQLite writer wait, including the first healthy baseline.
                    // A rolled-back observation must not suppress the next generation's results.
                    bool? accepted = null;
                    Task<bool> Confirm(CancellationToken token)
                    {
                        token.ThrowIfCancellationRequested();
                        var valid = current();
                        accepted = valid;
                        return Task.FromResult(valid);
                    }
                    // A different owner may have advanced the shared checkpoint
                    // since this reader last reported the same result.
                    await store.AppendAsync(new($"{definition.ResourceType}:{Guid.NewGuid():N}", definition, id, Guid.NewGuid(),
                        responsive ? recovery : definition.Type, null, definition.DefaultSeverity,
                        null, responsive, DateTimeOffset.UtcNow), budget.Token, confirmObservation: Confirm);
                    // A duplicate checkpoint can return before opening a transaction.
                    if (!(accepted ?? current())) return;
                    _successThrough = through;
                    if (!responsive) _timeoutThrough = through;
                }
                finally { _gate.Release(); }
            }
            catch (Exception)
            {
                // Never change an authorization result or include the request or response in a diagnostic.
                logger.LogWarning("Unable to record Docker API availability.");
            }
        }
    }
}
