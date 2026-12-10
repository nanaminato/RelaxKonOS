using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Observability;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Observability;
using RelaxKonOS.Server.ProcessGuardian;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.WebsitePublishing;
using RelaxKonOS.ServerModule.Docker.Contracts;
using RelaxKonOS.ServerModule.WebServer.Contracts;

namespace RelaxKonOS.Server.Endpoints;

internal static class LogsTimelineEndpoints
{
    private const int Tail = 100;
    private const int MaximumLineLength = 512;
    private const int PageMessageBytes = 32 * 1024;

    internal static void MapLogsTimelineEndpoints(this IEndpointRouteBuilder app) =>
        app.MapPost(LogsTimelineRoutes.Query, QueryAsync).RequireAuthorization().WithTags("LogsTimeline")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(8192));

    private static async Task<IResult> QueryAsync(LogsTimelineQuery query, HttpContext http,
        IAuthorizationService authorization, IServerModeResolver mode, RelaxKonOS.Server.Startup.ServerModules modules,
        IObservabilitySanitizer sanitizer, IResidentModuleWorkLeaseSource leases)
    {
        if (!IsValid(query))
            return Results.Problem(statusCode: 400, title: "Invalid timeline query.",
                extensions: new Dictionary<string, object?> { ["problemCode"] = "logs-timeline.invalid-query" });
        http.Response.Headers.CacheControl = "no-store";
        var entries = new List<LogsTimelineEntry>();
        var statuses = new List<LogsTimelineSourceStatus>();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
        budget.CancelAfter(TimeSpan.FromSeconds(15));
        foreach (var target in query.Targets.Distinct())
        {
            var sample = new Sample(target, sanitizer);
            var (module, feature) = target.Source switch
            {
                LogsTimelineSource.DockerContainer or LogsTimelineSource.DockerStack =>
                    (RelaxKonOS.Server.Startup.ServerModules.DockerId, (ServerHostFeature?)ServerHostFeature.Docker),
                LogsTimelineSource.Website or LogsTimelineSource.WebsiteSite => (RelaxKonOS.Server.Startup.ServerModules.WebServerId, ServerHostFeature.WebServer),
                LogsTimelineSource.Deployment => (RelaxKonOS.Server.Startup.ServerModules.ApplicationDeploymentsId, ServerHostFeature.ApplicationDeployments),
                _ => (null, null)
            };
            if (target.Source is LogsTimelineSource.Website or LogsTimelineSource.WebsiteSite or LogsTimelineSource.Deployment
                && !(await authorization.AuthorizeAsync(http.User, null, ApplicationDeploymentEndpoints.ReadPolicy)).Succeeded)
            {
                statuses.Add(new LogsTimelineSourceStatus(target, LogsTimelineCoverage.Denied, "permission-denied"));
                continue;
            }
            if (module is not null && !modules.IsEnabled(module))
            {
                statuses.Add(new LogsTimelineSourceStatus(target, LogsTimelineCoverage.Unavailable, "module-disabled"));
                continue;
            }
            if (feature is { } required && (!mode.Supports(required)
                || (mode.Mode == ServerMode.User && !OperatingSystem.IsWindows() && required != ServerHostFeature.ApplicationDeployments)))
            {
                statuses.Add(new LogsTimelineSourceStatus(target, LogsTimelineCoverage.Unavailable, "host-feature-unavailable"));
                continue;
            }
            try
            {
                // Release module admission after each bounded sample, including live refreshes.
                // Guardian is a Core proxy to its independent agent and has no resident module.
                using var lease = module is not null ? await leases.AcquireAsync(module, budget.Token) : null;
                using var stopping = lease is null ? null :
                    CancellationTokenSource.CreateLinkedTokenSource(budget.Token, lease.Stopping);
                var token = stopping?.Token ?? budget.Token;
                token.ThrowIfCancellationRequested();
                await ReadAsync(sample, http.RequestServices, token);
                token.ThrowIfCancellationRequested();
                entries.AddRange(sample.Entries);
                statuses.Add(sample.Status);
            }
            catch (OperationCanceledException) when (!http.RequestAborted.IsCancellationRequested)
            {
                statuses.Add(new LogsTimelineSourceStatus(target, LogsTimelineCoverage.Unavailable, "read-interrupted"));
            }
            catch (Exception ex) when (ex is ModuleUnavailableException or GuardianReadException or DockerStackException
                or ApplicationDeploymentException or WebsitePublicationException or IOException or UnauthorizedAccessException
                or System.Text.Json.JsonException)
            {
                // Stable source codes carry no paths, credentials, or stack traces.
                var reason = ex switch
                {
                    ModuleUnavailableException => "module-unavailable",
                    UnauthorizedAccessException => "permission-denied",
                    GuardianReadException { ProblemCode: "guardian.agent_not_installed" } => "agent-not-installed",
                    _ => "source-read-failed"
                };
                statuses.Add(new LogsTimelineSourceStatus(target, ex is UnauthorizedAccessException ? LogsTimelineCoverage.Denied :
                    LogsTimelineCoverage.Unavailable, reason));
            }
        }
        return Results.Ok(Page(query, entries, statuses));
    }

    internal static bool IsValid(LogsTimelineQuery query) =>
        query.Targets is { Count: > 0 and <= 6 } && query.PageSize is > 0 and <= 100
        && query.From < query.To && query.To - query.From <= TimeSpan.FromDays(31)
        && (query.Before is null || query.Before.At >= query.From && query.Before.At <= query.To
            && query.Before.Key is { Length: 64 } && query.Before.Key.All(char.IsAsciiHexDigit))
        && query.Targets.All(target => target is not null && Enum.IsDefined(target.Source)
            && target.ResourceId is { Length: > 0 and <= 128 }
            && target.ResourceId.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-')
            && (target.Source is not (LogsTimelineSource.Website or LogsTimelineSource.Deployment)
                || Guid.TryParseExact(target.ResourceId, "D", out var id) && id != Guid.Empty));

    internal static LogsTimelinePage Page(LogsTimelineQuery query, IEnumerable<LogsTimelineEntry> entries,
        IReadOnlyList<LogsTimelineSourceStatus> statuses)
    {
        // A fixed upper bound and a full ordering key keep newer arrivals out of a history page.
        // A rotated source can still remove old rows, which is reflected in its coverage.
        var candidates = entries.Where(row => row.At >= query.From && row.At <= query.To
            && (query.Before is not { } before || row.At < before.At
                || row.At == before.At && string.CompareOrdinal(row.Key, before.Key) < 0))
            .OrderByDescending(row => row.At).ThenByDescending(row => row.Key, StringComparer.Ordinal)
            .Take(query.PageSize + 1).ToArray();
        var page = new List<LogsTimelineEntry>();
        var bytes = 0;
        foreach (var entry in candidates.Take(query.PageSize))
        {
            bytes += Encoding.UTF8.GetByteCount(entry.Message);
            if (bytes > PageMessageBytes) break;
            page.Add(entry);
        }
        var last = page.LastOrDefault();
        return new LogsTimelinePage(page, statuses, candidates.Length > page.Count && last is not null ? new LogsTimelineCursor(last.At, last.Key) : null);
    }

    private static async Task ReadAsync(Sample sample, IServiceProvider services, CancellationToken ct)
    {
        var id = sample.Target.ResourceId;
        switch (sample.Target.Source)
        {
            case LogsTimelineSource.DockerContainer:
                var engine = services.GetRequiredService<IDockerEngineService>();
                var container = await engine.GetContainerAsync(id, ct);
                if (container is null) { sample.Unavailable("container-unavailable"); return; }
                if (DockerApplicationResourcePolicy.IsManagedContainer(container))
                {
                    sample.Unavailable("use-deployment-source");
                    return;
                }
                var docker = await engine.GetContainerLogsAsync(container.Id, Tail, ct);
                if (docker is null) { sample.Unavailable("container-logs-unavailable"); return; }
                sample.AddTimestamped(docker.Lines, docker.Truncated);
                break;
            case LogsTimelineSource.DockerStack:
                var stack = services.GetRequiredService<DockerStackOperationCoordinator>().History(id, Tail);
                foreach (var row in stack)
                    sample.AddOperation(row.OperationId, row.CreatedAt, row.StartedAt, row.CompletedAt,
                        row.Kind.ToString(), row.State.ToString(), row.ProblemCode);
                sample.Limited = stack.Count >= Tail;
                break;
            case LogsTimelineSource.Guardian:
                var guardian = await services.GetRequiredService<IProcessGuardianService>().ListLogsAsync(id, ct);
                foreach (var row in guardian.TakeLast(Tail))
                    sample.Add(row.Timestamp, row.Timestamp.ToString("O"), "log", row.Message,
                        channel: row.Stream is "stdout" or "stderr" ? row.Stream : null);
                // The Agent returns its retained log tail without an authoritative start marker.
                sample.Limited = guardian.Count != 0;
                break;
            case LogsTimelineSource.Website:
            case LogsTimelineSource.WebsiteSite:
                var publicationStore = services.GetRequiredService<WebsitePublicationStore>();
                var publications = sample.Target.Source == LogsTimelineSource.Website
                    ? publicationStore.History(Guid.Parse(id), Tail) : publicationStore.HistoryForSite(id, Tail);
                foreach (var row in publications)
                    sample.AddOperation(row.OperationId, row.CreatedAt, row.StartedAt, row.CompletedAt,
                        "Publication", row.State.ToString(), row.ProblemCode);
                sample.Limited = publications.Count >= Tail;
                break;
            case LogsTimelineSource.Deployment:
                var manager = services.GetRequiredService<ApplicationDeploymentManager>();
                var operations = manager.Operations(Guid.Parse(id), Tail);
                foreach (var row in operations)
                    sample.AddOperation(row.OperationId, row.CreatedAt, row.StartedAt, row.CompletedAt,
                        row.Kind.ToString(), row.State.ToString(), row.ProblemCode);
                var liveLogs = services.GetRequiredService<ApplicationDeploymentLiveLogs>();
                var tails = operations.Take(4).Select(operation => liveLogs.Snapshot(operation.OperationId)).ToArray();
                var deploymentOutput = tails.SelectMany(snapshot => snapshot.Lines.Select(line => (snapshot.OperationId, Line: line)))
                    .OrderByDescending(item => item.Line.Timestamp).Take(Tail + 1).ToArray();
                foreach (var row in deploymentOutput.Take(Tail))
                    sample.Add(row.Line.Timestamp, row.Line.Timestamp.ToString("O"), "log", row.Line.Message, row.OperationId);
                sample.Limited = operations.Length >= Tail || tails.Any(tail => tail.Truncated)
                    || deploymentOutput.Length > Tail;
                try
                {
                    var logs = await manager.LogsAsync(Guid.Parse(id), Tail, ct);
                    sample.AddTimestamped(logs.Lines, logs.Truncated);
                    // The source cannot distinguish no current output from an unavailable container.
                    if (logs.Lines.Count == 0) sample.Incomplete("deployment-log-tail-unverified");
                }
                catch (Exception ex) when (ex is ApplicationDeploymentException or IOException)
                {
                    sample.Incomplete("deployment-log-tail-unverified");
                }
                break;
        }
    }

    private sealed class Sample(LogsTimelineTarget target, IObservabilitySanitizer sanitizer)
    {
        private readonly Dictionary<string, int> _duplicates = new(StringComparer.Ordinal);
        private string? _reason;
        private bool _unavailable;
        internal LogsTimelineTarget Target => target;
        internal List<LogsTimelineEntry> Entries { get; } = [];
        internal bool Limited { get; set; }
        internal LogsTimelineSourceStatus Status
        {
            get
            {
                DateTimeOffset? oldest = Entries.Count == 0 ? null : Entries.Min(entry => entry.At);
                var coverage = _unavailable ? LogsTimelineCoverage.Unavailable : Entries.Count == 0
                    ? LogsTimelineCoverage.EmptyUnverified : Limited ? LogsTimelineCoverage.TailLimited : LogsTimelineCoverage.Sampled;
                return new LogsTimelineSourceStatus(target, coverage, _reason ?? (Limited ? "retained-tail-only" : null), oldest, Limited ? oldest : null);
            }
        }

        internal void Unavailable(string code) { _unavailable = true; _reason = code; }
        internal void Incomplete(string code) { Limited = true; _reason = code; }

        internal void AddOperation(Guid id, DateTimeOffset created, DateTimeOffset? started, DateTimeOffset? completed,
            string operation, string state, string? problem)
        {
            Add(created, created.ToString("O"), "requested", operation, id);
            if (started is { } start) Add(start, start.ToString("O"), "started", operation, id);
            if (completed is { } finish) Add(finish, finish.ToString("O"), "completed", $"{operation}: {state} {problem}", id);
        }

        internal void AddTimestamped(IReadOnlyList<string> lines, bool truncated)
        {
            Limited |= truncated || lines.Count >= Tail;
            foreach (var line in lines.TakeLast(Tail))
            {
                var split = line.IndexOf(' ');
                if (split is > 0 and <= 40 && DateTimeOffset.TryParse(line.AsSpan(0, split), CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var timestamp))
                    Add(timestamp, line[..split], "log", line[(split + 1)..]);
                else
                    Incomplete("lines-without-source-time");
            }
        }

        internal void Add(DateTimeOffset at, string original, string kind, string raw, Guid? operationId = null, string? channel = null)
        {
            // Remove control escapes before the domain and general credential filters run.
            // Treat line breaks as boundaries for the secret detector and drop other controls.
            var visible = new string(raw.Take(8192).Where(c => c is '\r' or '\n'
                || !char.IsControl(c) && CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.Format).ToArray());
            var clean = sanitizer.SanitizeSummary(visible, 8192);
            var truncated = clean.Length > MaximumLineLength || raw.Length > MaximumLineLength;
            clean = ApplicationDeploymentLogSanitizer.Sanitize(clean);
            var identity = $"{target.Source}|{target.ResourceId}|{original}|{kind}|{operationId}|{channel}|{clean}";
            var occurrence = _duplicates.GetValueOrDefault(identity);
            _duplicates[identity] = occurrence + 1;
            var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{identity}|{occurrence}")));
            Entries.Add(new LogsTimelineEntry(target, at.ToUniversalTime(), original, key, kind, clean, operationId, truncated, channel));
        }
    }
}
