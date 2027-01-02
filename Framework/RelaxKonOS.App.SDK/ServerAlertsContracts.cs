using RelaxKonOS.Protocol.Observability;

namespace RelaxKonOS.AppSDK;

/// <summary>Read-only operational alert summary and first page for the connected server.</summary>
public interface IServerAlerts
{
    /// <summary>Invalidate the current page on subscribe, reconnect and change. ReadAsync remains authoritative.</summary>
    Task WatchAsync(Action invalidate, CancellationToken cancellationToken);
    Task<ServerAlertsResult> ReadAsync(CancellationToken cancellationToken = default);
    Task<LogsTimelineResult> QueryTimelineAsync(LogsTimelineQuery query, CancellationToken cancellationToken = default);
}

public sealed record LogsTimelineResult(AppCapabilityResult Status, LogsTimelinePage? Page = null, bool InvalidQuery = false);

public sealed record ServerAlertsResult(AppCapabilityResult Status, ServerAlertsSnapshot? Snapshot = null);

public sealed record ServerAlertsSnapshot(int OpenCount, int AcknowledgedCount, int CriticalCount,
    IReadOnlyList<ServerAlert> Alerts);

public sealed record ServerAlert(Guid AlertId, string Severity, string Type, string ProblemCode, string Status,
    int OccurrenceCount, DateTimeOffset LastOccurredAt);
