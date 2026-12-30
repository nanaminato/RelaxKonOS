using RelaxKonOS.Server.Observability;

namespace RelaxKonOS.Server.EventAlerts;

// User reads and the optional local monitor share the same /info incident.
// A healthy systemd unit cannot resolve a stalled Engine API request.
internal sealed class DockerApiHealth(EventAlertStore store, ObservabilityOptions instance,
    ILogger<DockerApiHealth> logger)
{
    internal Observation EngineInfo { get; } = new(store, instance, logger, EventAlertCatalog.DockerApiTimeout, "docker.api_recovered");
    internal Observation Inventory { get; } = new(store, instance, logger, EventAlertCatalog.DockerInventoryTimeout, "docker.inventory_recovered");

    internal Observation Version { get; } = new(store, instance, logger,
        EventAlertCatalog.DockerVersionTimeout, "docker.version_recovered");
    internal Observation NetworkInspect { get; } = new(store, instance, logger,
        EventAlertCatalog.DockerNetworkInspectTimeout, "docker.network_inspect_recovered");

    // Each endpoint owns its incident. An unrelated success cannot close it.
    internal sealed class Observation(EventAlertStore store, ObservabilityOptions instance, ILogger<DockerApiHealth> logger,
        EventAlertCatalog.Definition definition, string recovery)
    {
        private readonly SemaphoreSlim _gate = new(1, 1);
        private long _started;
        private long _through;
        private bool? _responsive;

        internal long Begin() => Interlocked.Increment(ref _started);

        internal async Task ReportAsync(long attempt, bool responsive, CancellationToken ct = default)
        {
            if (!Guid.TryParse(instance.InstanceId, out var id) || id == Guid.Empty) return;
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                await _gate.WaitAsync(budget.Token);
                try
                {
                    // Overlapping reads are one observation. In particular, a request already
                    // in flight at the timeout cannot prove subsequent recovery.
                    if (attempt <= _through) return;
                    _through = Volatile.Read(ref _started);
                    if (responsive == _responsive) return;
                    await store.AppendAsync(new($"{definition.ResourceType}:{Guid.NewGuid():N}", definition, id, Guid.NewGuid(),
                        responsive ? recovery : definition.Type, null, definition.DefaultSeverity,
                        null, responsive, DateTimeOffset.UtcNow), budget.Token);
                    _responsive = responsive;
                }
                catch
                {
                    // A notification can fail after commit. Consult the durable checkpoint again.
                    _responsive = null;
                    throw;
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
