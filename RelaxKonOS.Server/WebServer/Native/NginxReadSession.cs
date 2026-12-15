using System.Security.Claims;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.WebServer.Native;

// This boundary accepts no path, executable, OS account or launch arguments from the client.
internal interface INginxInstanceDiscovery
{
    Task<Observation<NginxInstance>> ObserveAsync(ObservationScope scope, CancellationToken ct);
    Task<NginxGraph> InspectAsync(ObservationScope scope, NginxInstance instance, CancellationToken ct);
}

internal sealed record NginxInstanceSummary(string InstanceRef, IReadOnlyList<string> Sources, bool Diverged);

internal sealed class NginxReadSession(ObservationScopeFactory scopes, SessionValidityService sessions,
    INginxInstanceDiscovery discovery, NginxSiteObservation presenter)
{
    private async Task<ObservationScope?> CaptureAsync(ClaimsPrincipal principal, CancellationToken ct)
    {
        if (!sessions.IsLiveSession(principal)) return null;
        var scope = await scopes.CreateAsync(principal, ObservationPolicy.Nginx, ct);
        return scope?.SessionId != null && scope.Execution != null ? scope : null;
    }

    internal async Task<IResult> ListAsync(ClaimsPrincipal principal, CancellationToken ct)
    {
        var scope = await CaptureAsync(principal, ct);
        if (scope == null) return Results.Forbid();
        var result = await discovery.ObserveAsync(scope, ct);
        ct.ThrowIfCancellationRequested();
        if (scope != await CaptureAsync(principal, ct)) return Results.Forbid();
        var items = result.Items.Select(i => new NginxInstanceSummary(presenter.InstanceRef(scope, i),
            i.Evidence.Select(e => e.Kind.ToString()).Distinct(StringComparer.Ordinal).ToArray(), i.Diverged)).ToArray();
        return Results.Ok(new Observation<NginxInstanceSummary>(result.Summary, items));
    }

    internal async Task<IResult> SitesAsync(string instanceRef, ClaimsPrincipal principal, CancellationToken ct)
    {
        if (instanceRef is not { Length: 67 } || !instanceRef.StartsWith("ni_", StringComparison.Ordinal)
            || instanceRef.AsSpan(3).IndexOfAnyExcept("0123456789abcdef") >= 0) return Results.NotFound();
        var scope = await CaptureAsync(principal, ct);
        if (scope == null) return Results.Forbid();
        var before = await discovery.ObserveAsync(scope, ct);
        var selected = before.Items.SingleOrDefault(i => presenter.InstanceRef(scope, i) == instanceRef);
        if (selected == null) return Results.NotFound();
        if (scope != await CaptureAsync(principal, ct)) return Results.Forbid();
        var graph = await discovery.InspectAsync(scope, selected, ct);
        ct.ThrowIfCancellationRequested();
        if (scope != await CaptureAsync(principal, ct)) return Results.Forbid();
        var after = await discovery.ObserveAsync(scope, ct);
        ct.ThrowIfCancellationRequested();
        if (scope != await CaptureAsync(principal, ct)) return Results.Forbid();
        var current = after.Items.SingleOrDefault(i => presenter.InstanceRef(scope, i) == instanceRef);
        if (current == null || current.Diverged != selected.Diverged) return Results.Conflict();
        if (before.Summary.Outcome != ObservationOutcome.Complete || after.Summary.Outcome != ObservationOutcome.Complete)
            graph = graph with
            {
                Issues = [.. graph.Issues, "nginx.instance_incomplete"],
                Revision = null,
                Outcome = graph.Outcome == ObservationOutcome.Complete ? ObservationOutcome.Partial : graph.Outcome
            };
        var response = presenter.Project(scope, selected, graph, ct);
        ct.ThrowIfCancellationRequested();
        return Results.Ok(response);
    }
}
