using System.Security.Claims;
using System.Text.Json;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.UserExecution;
using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Server.Endpoints;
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
    INginxInstanceDiscovery discovery, NginxSiteObservation presenter, IAuthorizationService authorization,
    IPrivilegedOperationTransport? helper = null)
{
    // File permissions alone cannot establish that this device still controls the workspace.
    internal async Task<bool> CanManageAsync(ClaimsPrincipal principal) =>
        (await authorization.AuthorizeAsync(principal, FileAuthorizationPolicies.Write)).Succeeded
        && (await authorization.AuthorizeAsync(principal, WebServerEndpoints.ManagePolicy)).Succeeded;

    internal async Task<ObservationScope?> CaptureAsync(ClaimsPrincipal principal, CancellationToken ct)
    {
        if (!sessions.IsLiveSession(principal)
            || !(await authorization.AuthorizeAsync(principal, WebServerEndpoints.ReadPolicy)).Succeeded) return null;
        var scope = await scopes.CreateAsync(principal, ObservationPolicy.Nginx, ct);
        return scope?.SessionId != null && scope.Execution != null ? scope : null;
    }

    internal static bool ValidInstanceRef(string value) => value is { Length: 67 }
        && value.StartsWith("ni_", StringComparison.Ordinal)
        && value.AsSpan(3).IndexOfAnyExcept("0123456789abcdef") < 0;

    private async Task<IResult> SystemAsync(ObservationScope scope, ClaimsPrincipal principal, string? id,
        bool sites, CancellationToken ct)
    {
        NginxNativeSample? sample = null;
        if (OperatingSystem.IsLinux() || OperatingSystem.IsWindows())
        {
            try
            {
                var result = await helper!.ExecuteAsync(new(PrivilegedOperationKind.NginxObserveSites,
                    OperationId: Guid.NewGuid(), NginxScope: Convert.ToHexStringLower(presenter.Session(scope))), ct);
                if (result.NginxInventory is { } inventory &&
                    result == new PrivilegedOperationResult(true, NginxInventory: inventory))
                {
                    inventory.OnDeserialized();
                    sample = inventory;
                }
            }
            catch (Exception e) when (!ct.IsCancellationRequested && e is IOException or JsonException
                or TimeoutException or OperationCanceledException) { }
        }
        ct.ThrowIfCancellationRequested();
        if (scope != await CaptureAsync(principal, ct)) return Results.Forbid();
        if (sample == null)
        {
            const string source = "nginx.instances";
            return id != null ? Results.StatusCode(StatusCodes.Status503ServiceUnavailable)
                : Results.Ok(new Observation<WebServerInstanceItem>(ObservationSummary.Create(DateTimeOffset.UtcNow,
                    [new(source, ObservationSourceStatus.Failed, [new(source, "nginx.inventory_unavailable", true)])]), []));
        }
        if (id == null) return Results.Ok(sample.Instances);
        if (!sample.Sites.TryGetValue(id, out var graph))
            return MissingInstance(sample.Instances.Summary);
        if (sites && !await CanManageAsync(principal))
            graph = graph with { Items = graph.Items.Select(row => row with
                { Certificate = null, Actions = row.Actions.Where(a => a.Action is not ("previewName" or "previewPort" or "previewNamePort" or "previewCertificate")).ToArray() }).ToArray() };
        if (scope != await CaptureAsync(principal, ct)) return Results.Forbid();
        return sites ? Results.Ok(graph) : Results.Ok(new Observation<WebServerInstanceItem>(
            sample.Instances.Summary, sample.Instances.Items.Where(i => i.InstanceRef == id).ToArray()));
    }

    private static IResult MissingInstance(ObservationSummary summary) =>
        summary.Outcome == ObservationOutcome.Complete ? Results.NotFound()
            : Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

    private bool UseHelper(ObservationScope scope) => helper != null
        && (OperatingSystem.IsLinux() || !ServerProcessIdentity.Matches(scope.Execution!.Identity));

    internal async Task<IResult> ListAsync(ClaimsPrincipal principal, CancellationToken ct, string? instanceRef = null)
    {
        var scope = await CaptureAsync(principal, ct);
        if (scope == null) return Results.Forbid();
        if (instanceRef != null && !ValidInstanceRef(instanceRef)) return Results.NotFound();
        if (UseHelper(scope)) return await SystemAsync(scope, principal, instanceRef, false, ct);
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
            if (items.Length == 0) return MissingInstance(result.Summary);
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
        if (UseHelper(scope)) return await SystemAsync(scope, principal, instanceRef, true, ct);
        var before = await discovery.ObserveAsync(scope, ct);
        ct.ThrowIfCancellationRequested();
        if (scope != await CaptureAsync(principal, ct)) return Results.Forbid();
        var selected = before.Items.SingleOrDefault(i => presenter.InstanceRef(scope, i) == instanceRef);
        if (selected == null) return MissingInstance(before.Summary);
        var graph = await discovery.InspectAsync(scope, selected, ct);
        ct.ThrowIfCancellationRequested();
        if (scope != await CaptureAsync(principal, ct)) return Results.Forbid();
        var after = await discovery.ObserveAsync(scope, ct);
        ct.ThrowIfCancellationRequested();
        if (scope != await CaptureAsync(principal, ct)) return Results.Forbid();
        var current = after.Items.SingleOrDefault(i => presenter.InstanceRef(scope, i) == instanceRef);
        if (current == null && after.Summary.Outcome != ObservationOutcome.Complete)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        if (current == null || current.Diverged != selected.Diverged) return Results.Conflict();
        if (before.Summary.Outcome != ObservationOutcome.Complete || after.Summary.Outcome != ObservationOutcome.Complete)
            graph = graph with
            {
                Issues = [.. graph.Issues, "nginx.instance_incomplete"],
                Revision = null,
                Outcome = graph.Outcome == ObservationOutcome.Complete ? ObservationOutcome.Partial : graph.Outcome
            };
        var mayReview = helper == null && await CanManageAsync(principal);
        if (scope != await CaptureAsync(principal, ct)) return Results.Forbid();
        var response = presenter.Project(scope, selected, graph, ct, mayReview);
        ct.ThrowIfCancellationRequested();
        return Results.Ok(response);
    }
}
