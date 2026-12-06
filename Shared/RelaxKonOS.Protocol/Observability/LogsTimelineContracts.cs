using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.Observability;

public static class LogsTimelineRoutes
{
    public const string Query = $"/{RelaxKonOSEndpoints.ApiVersionPrefix}/logs-timeline/query";
}

public enum LogsTimelineSource { DockerContainer, DockerStack, Guardian, Website, Deployment, WebsiteSite }
public enum LogsTimelineCoverage { Sampled, TailLimited, EmptyUnverified, Unavailable, Denied }

public sealed record LogsTimelineTarget(LogsTimelineSource Source, string ResourceId);
public sealed record LogsTimelineCursor(DateTimeOffset At, string Key);
public sealed record LogsTimelineQuery(IReadOnlyList<LogsTimelineTarget> Targets, DateTimeOffset From,
    DateTimeOffset To, LogsTimelineCursor? Before = null, int PageSize = 50);
public sealed record LogsTimelineEntry(LogsTimelineTarget Target, DateTimeOffset At, string OriginalTimestamp,
    string Key, string Kind, string Message, Guid? OperationId = null, bool Truncated = false, string? Channel = null);
public sealed record LogsTimelineSourceStatus(LogsTimelineTarget Target, LogsTimelineCoverage Coverage,
    string? Reason = null, DateTimeOffset? OldestObservedAt = null, DateTimeOffset? UnverifiedBefore = null);
public sealed record LogsTimelinePage(IReadOnlyList<LogsTimelineEntry> Entries,
    IReadOnlyList<LogsTimelineSourceStatus> Sources, LogsTimelineCursor? Next);
