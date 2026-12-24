using RelaxKonOS.Protocol.ProcessGuardian;
using RelaxKonOS.Server.ProcessGuardian;

namespace RelaxKonOS.Server.EventAlerts;

internal sealed class GuardianEventCollector(EventAlertStore store, ILogger<GuardianEventCollector> logger,
    IProcessGuardianService? service = null) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (service is not NamedPipeProcessGuardianService { EventsEnabled: true } agent) return;
        var cursor = new GuardianEventCursor(Guid.Empty, 0);
        var unavailable = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var batch = await agent.ReadEventsAsync(cursor, stoppingToken);
                cursor = await CommitAsync(store, batch, cursor, stoppingToken);
                unavailable = false;
                if (batch.Items.Count == 64) continue;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception)
            {
                if (!unavailable) logger.LogWarning("Guardian event collection interrupted. Unacknowledged events will be retried.");
                unavailable = true;
            }
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }

    internal static async Task<GuardianEventCursor> CommitAsync(EventAlertStore store, GuardianEventBatch batch,
        GuardianEventCursor previous, CancellationToken ct)
    {
        if (batch.Source == Guid.Empty || batch.AcknowledgedThrough < 0 || batch.Items is not { Count: <= 64 } ||
            previous.Source == batch.Source && previous.Sequence != batch.AcknowledgedThrough)
            throw new InvalidDataException("Invalid Guardian event cursor.");
        var cursor = new GuardianEventCursor(batch.Source, batch.AcknowledgedThrough);
        foreach (var item in batch.Items)
        {
            if (item == null || item.Sequence != checked(cursor.Sequence + 1) || item.Workload == Guid.Empty ||
                item.OccurredAt == default || item.OccurredAt.Offset != TimeSpan.Zero)
                throw new InvalidDataException("Invalid Guardian event.");
            cursor = new(batch.Source, item.Sequence);
            var key = FormattableString.Invariant($"guardian:{batch.Source:N}:{item.Sequence}");
            var definition = item.Workload.HasValue ? EventAlertCatalog.GuardianWorkloadFailed :
                EventAlertCatalog.GuardianServerRestartFailed;
            var recovered = item.Workload.HasValue ? "guardian.workload_recovered" : "guardian.server_recovered";
            await store.AppendAsync(new(key, definition, item.Workload ?? batch.Source, Guid.NewGuid(),
                item.Recovered ? recovered : definition.Type,
                null, definition.DefaultSeverity, null, item.Recovered, item.OccurredAt), ct, cursor);
        }
        return cursor;
    }
}
