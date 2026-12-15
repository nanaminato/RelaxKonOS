using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.FileServices;

internal sealed class ShareReadSession(ObservationScopeFactory scopes, SessionValidityService validity,
    IAuthorizationService authorization, IFileServiceManager manager, ShareReferences references)
{
    private async Task<ObservationScope?> CaptureAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        var scope = await scopes.CreateAsync(user, ObservationPolicy.Smb, ct);
        if (scope?.SessionId is not { } session || !long.TryParse(user.FindFirstValue("security_version"), out var version)
            || !validity.IsActiveSession(scope.SubjectId, session, scope.WorkspaceId, scope.DeviceId,
                user.FindFirstValue("amr") ?? "", version)) return null;
        return scope;
    }

    internal async Task<IResult> ReadAsync(HttpContext context, string? shareRef, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        var scope = await CaptureAsync(context.User, ct);
        if (scope == null) return Results.Forbid();
        if (shareRef != null && !references.Valid(scope, shareRef)) return Results.NotFound();

        var live = await manager.ObserveSharesAsync(ct);
        ct.ThrowIfCancellationRequested();
        if (scope != await CaptureAsync(context.User, ct)) return Results.Forbid();
        if (shareRef == null)
        {
            var canManage = (await authorization.AuthorizeAsync(context.User, context, "FileServicesManage")).Succeeded;
            return Results.Ok(references.Bind(scope, FileServiceEndpoints.RestrictShareActions(live, canManage)));
        }

        if (live.Summary.Outcome is ObservationOutcome.Unavailable or ObservationOutcome.Unsupported)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        var item = references.Resolve(scope, shareRef, live);
        if (item == null) return Results.Conflict();
        return Results.Ok(Details(item, shareRef, live.Summary));
    }

    internal static SharePermissionDetails Details(FileShareItem item, string shareRef, ObservationSummary inventory)
    {
        var sources = inventory.Sources.ToList();
        if (item.ShareAcl is null)
            sources.Add(new("share.acl", ObservationSourceStatus.Failed, [new("share.acl", "unknown", true)]));
        else sources.Add(new("share.acl", ObservationSourceStatus.Succeeded, []));
        sources.Add(new("directory.acl", ObservationSourceStatus.Failed, [new("directory.acl", "not_observed", false)]));
        // No complete permission revision until both the directory and share evidence are available.
        return new(shareRef, ObservationSummary.Create(inventory.ObservedAtUtc, sources), item.ShareAcl, null,
            item.Resource.Value.DiskFlags, null, new("permissions.change", ActionAvailability.Unknown, "evidence_incomplete"));
    }
}
