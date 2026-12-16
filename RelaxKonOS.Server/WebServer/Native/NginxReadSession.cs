using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Server.Files;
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

internal sealed class NginxReadSession(ObservationScopeFactory scopes, SessionValidityService sessions,
    INginxInstanceDiscovery discovery, NginxSiteObservation presenter, IAuthorizationService authorization)
{
    internal async Task<ObservationScope?> CaptureAsync(ClaimsPrincipal principal, CancellationToken ct)
    {
        if (!sessions.IsLiveSession(principal)) return null;
        var scope = await scopes.CreateAsync(principal, ObservationPolicy.Nginx, ct);
        return scope?.SessionId != null && scope.Execution != null ? scope : null;
    }

    internal static bool ValidInstanceRef(string value) => value is { Length: 67 }
        && value.StartsWith("ni_", StringComparison.Ordinal)
        && value.AsSpan(3).IndexOfAnyExcept("0123456789abcdef") < 0;

    internal async Task<IResult> ListAsync(ClaimsPrincipal principal, CancellationToken ct, string? instanceRef = null)
    {
        var scope = await CaptureAsync(principal, ct);
        if (scope == null) return Results.Forbid();
        var result = await discovery.ObserveAsync(scope, ct);
        ct.ThrowIfCancellationRequested();
        if (scope != await CaptureAsync(principal, ct)) return Results.Forbid();
        var items = result.Items.Select(i => new WebServerInstanceItem(presenter.InstanceRef(scope, i),
            i.Evidence.Select(e => e.Kind.ToString()).Distinct(StringComparer.Ordinal).ToArray(), i.Diverged, i.ProcessState,
            [new("read", ActionAvailability.Allowed, null),
                new("configure", ActionAvailability.Denied, "nginx.review_required"),
                new("reload", ActionAvailability.Denied, "nginx.control_unverified")])).ToArray();
        if (instanceRef != null)
        {
            items = items.Where(i => i.InstanceRef == instanceRef).ToArray();
            if (items.Length == 0) return Results.NotFound();
        }
        return Results.Ok(new Observation<WebServerInstanceItem>(result.Summary, items));
    }

    internal async Task<NginxInstance?> ResolveCompleteAsync(ObservationScope scope, string instanceRef, CancellationToken ct)
    {
        var inventory = await discovery.ObserveAsync(scope, ct);
        return inventory.Summary.Outcome == ObservationOutcome.Complete
            ? inventory.Items.SingleOrDefault(i => !i.Diverged && i.Prefix != null && i.ProcessState != WebServerProcessState.Unknown
                && presenter.InstanceRef(scope, i) == instanceRef) : null;
    }

    internal async Task<IResult> SitesAsync(string instanceRef, ClaimsPrincipal principal, CancellationToken ct)
    {
        if (!ValidInstanceRef(instanceRef)) return Results.NotFound();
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
        var mayReview = (await authorization.AuthorizeAsync(principal, FileAuthorizationPolicies.Write)).Succeeded;
        if (scope != await CaptureAsync(principal, ct)) return Results.Forbid();
        var response = presenter.Project(scope, selected, graph, ct, mayReview);
        ct.ThrowIfCancellationRequested();
        return Results.Ok(response);
    }
}
