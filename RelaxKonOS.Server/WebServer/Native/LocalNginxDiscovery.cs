using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.UserExecution;

namespace RelaxKonOS.Server.WebServer.Native;

// The host selects permitted roots independently of command-line arguments. Service ImagePath,
// systemd arguments and includes can never enlarge the file grant.
internal sealed record NginxProbePlan(IReadOnlyList<string> BinaryRoots, IReadOnlyList<string> ConfigRoots,
    IReadOnlyList<NginxLaunch> Launches, IReadOnlyList<string> Issues);

internal interface INginxLaunchCatalog
{
    Task<NginxProbePlan> ReadAsync(ObservationScope scope, CancellationToken ct);
}

internal sealed class LocalNginxDiscovery(INginxLaunchCatalog catalog, TimeProvider clock) : INginxInstanceDiscovery
{
    private const string Source = "nginx.instances";
    private static bool Authorized(ObservationScope scope) =>
        scope is { SessionId: not null, Execution: { } execution } && scope.Policy == ObservationPolicy.Nginx
        && execution.RelaxKonOsUserId == scope.SubjectId && ServerProcessIdentity.Matches(execution.Identity);

    private Observation<NginxInstance> Result(ObservationSourceStatus status, IReadOnlyList<NginxInstance> instances,
        IEnumerable<string> problems) => new(ObservationSummary.Create(clock.GetUtcNow(),
        [new(Source, status, problems.Select(p => new ObservationIssue(Source, p, true)).ToArray())]), instances);

    private static IReadOnlyList<NginxInstance> Resolve(ObservationScope scope, NginxProbePlan plan,
        ISet<string> issues, NginxDirectorySource configs, CancellationToken ct)
    {
        var binaries = new NginxDirectorySource(plan.BinaryRoots);
        return NginxLaunchResolver.Resolve(scope.HostId, plan.Launches, binaries.Identify, configs.Identify, issues, ct);
    }

    public async Task<Observation<NginxInstance>> ObserveAsync(ObservationScope scope, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Authorized(scope)) throw new UnauthorizedAccessException();
        try
        {
            var plan = await catalog.ReadAsync(scope, ct);
            var issues = plan.Issues.ToHashSet(StringComparer.Ordinal);
            var items = Resolve(scope, plan, issues, new NginxDirectorySource(plan.ConfigRoots), ct);
            return Result(items.Count == 0 && issues.Count > 0 ? ObservationSourceStatus.Failed
                : ObservationSourceStatus.Succeeded, items, issues);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            ct.ThrowIfCancellationRequested();
            return Result(ObservationSourceStatus.Failed, [], ["nginx.inventory_unavailable"]);
        }
    }

    public async Task<NginxGraph> InspectAsync(ObservationScope scope, NginxInstance instance, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Authorized(scope)) throw new UnauthorizedAccessException();
        try
        {
            var plan = await catalog.ReadAsync(scope, ct);
            var files = new NginxDirectorySource(plan.ConfigRoots);
            var issues = plan.Issues.ToHashSet(StringComparer.Ordinal);
            var actual = Resolve(scope, plan, issues, files, ct).SingleOrDefault(i => i.Stamp == instance.Stamp);
            if (actual == null) return new(ObservationOutcome.Unavailable, null, [], [], ["nginx.changed"]);
            var graph = await new NginxConfigurationReader(files, clock).ReadGraphAsync(actual.Stamp, actual.Entry, ct);
            if (issues.Count == 0) return graph;
            return graph with
            {
                Outcome = graph.Outcome == ObservationOutcome.Complete ? ObservationOutcome.Partial : graph.Outcome,
                Revision = null, Issues = [.. graph.Issues, .. issues]
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            ct.ThrowIfCancellationRequested();
            return new(ObservationOutcome.Unavailable, null, [], [], ["nginx.inventory_unavailable"]);
        }
    }
}
