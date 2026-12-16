using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.WebServer.Native;

// Only an execution authority with host-wide inventory can supply this context.
// User-filtered discovery cannot prove that another instance does not include a file.
internal sealed record NginxReviewContext(INginxInstanceDiscovery Inventory, INginxSource Source,
    string PlanStamp, bool RequiresReload, IReadOnlyList<NginxRouteCheck> Checks,
    Func<string, bool> AllowsUpstream, Func<NginxHttpSite, bool> MayDelete);

internal interface INginxReviewAuthority
{
    Task<NginxReviewContext?> AuthorizeAsync(ObservationScope scope, string instanceRef,
        SiteChangeIntent intent, CancellationToken ct);
}

internal sealed class NginxPreviewSession(NginxReadSession reads, IAuthorizationService authorization,
    INginxReviewAuthority authority, NginxSiteObservation presenter, NginxChangePlanner planner, NginxSiteDirectories directories)
{
    internal async Task CheckAsync(ClaimsPrincipal user, ObservationScope scope, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (scope != await reads.CaptureAsync(user, ct)
            || !(await authorization.AuthorizeAsync(user, FileAuthorizationPolicies.Write)).Succeeded)
            throw new UnauthorizedAccessException();
    }

    internal async Task<NginxPlannedChange> EvaluateAsync(ClaimsPrincipal user, ObservationScope scope,
        string instanceRef, SiteChangeIntent intent, string? review, CancellationToken ct)
    {
        await CheckAsync(user, scope, ct);
        var context = await authority.AuthorizeAsync(scope, instanceRef, intent, ct)
            ?? throw new UnauthorizedAccessException();
        var inventory = await context.Inventory.ObserveAsync(scope, ct);
        if (inventory.Summary.Outcome != ObservationOutcome.Complete) throw new InvalidOperationException();
        var target = inventory.Items.SingleOrDefault(i => presenter.InstanceRef(scope, i) == instanceRef)
            ?? throw new UnauthorizedAccessException();
        var graphs = new Dictionary<string, NginxGraph>(StringComparer.Ordinal);
        foreach (var instance in inventory.Items)
        {
            await CheckAsync(user, scope, ct);
            graphs.Add(instance.Stamp, await context.Inventory.InspectAsync(scope, instance, ct));
        }
        var coverage = NginxFileCoverage.Build(inventory, graphs, target, ct)
            ?? throw new InvalidOperationException();
        await CheckAsync(user, scope, ct);
        var grant = new NginxEditGrant(context.PlanStamp, coverage, context.RequiresReload, context.Checks,
            await directories.ResolveAsync(user, scope, target, instanceRef, intent, ct),
            context.AllowsUpstream, context.MayDelete);
        var result = await planner.PlanAsync(scope, target, context.Source, grant, intent, review, ct);
        await CheckAsync(user, scope, ct);
        return result;
    }

    internal async Task<IResult> PreviewAsync(string id, SiteChangeIntent intent, ClaimsPrincipal user, CancellationToken ct)
    {
        if (intent.ExpectedRevision == null) return Results.StatusCode(StatusCodes.Status428PreconditionRequired);
        if (!NginxReadSession.ValidInstanceRef(id) || !intent.IsValid()) return Results.BadRequest();
        var scope = await reads.CaptureAsync(user, ct);
        if (scope == null) return Results.Forbid();
        try
        {
            var draft = await EvaluateAsync(user, scope, id, intent, null, ct);
            var verified = await EvaluateAsync(user, scope, id, intent, draft.Preview.ReviewId, ct);
            return Results.Ok(verified.Preview);
        }
        catch (UnauthorizedAccessException) { return Results.StatusCode(StatusCodes.Status403Forbidden); }
        catch (ArgumentException) { return Results.BadRequest(); }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or InvalidDataException)
        {
            return Results.Conflict();
        }
    }
}
