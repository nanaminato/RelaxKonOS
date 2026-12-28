using RelaxKonOS.Server.Observability;

namespace RelaxKonOS.Server.EventAlerts;

// This source only observes requests already authorized by the Docker module.
// A healthy systemd unit cannot resolve a stalled Engine API request.
internal sealed class DockerApiHealth(EventAlertStore store, ObservabilityOptions instance,
    ILogger<DockerApiHealth> logger)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private long _started;
    private long _through;
    private bool? _responsive;

    internal long Begin() => Interlocked.Increment(ref _started);

    internal async Task ReportAsync(long attempt, bool responsive)
    {
        if (!Guid.TryParse(instance.InstanceId, out var id) || id == Guid.Empty) return;
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(2));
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
                var definition = EventAlertCatalog.DockerApiTimeout;
                await store.AppendAsync(new($"docker-api:{Guid.NewGuid():N}", definition, id, Guid.NewGuid(),
                    responsive ? "docker.api_recovered" : definition.Type, null, definition.DefaultSeverity,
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
