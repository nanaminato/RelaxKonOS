using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.UserExecution;
using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.FileServices;

internal sealed partial class ShareReadSession(ObservationScopeFactory scopes, SessionValidityService validity,
    IAuthorizationService authorization, IFileServiceManager manager, ShareReferences references, IShareDirectoryReader directories)
{
    // Scope equality alone cannot detect replacement with a principal for the same login.
    private static readonly object RequestActor = new();

    internal Task<ObservationScope?> CaptureManagementAsync(HttpContext context, CancellationToken ct) =>
        CaptureAsync(context, ct, manage: true);

    internal async Task<ObservationScope?> CaptureAsync(HttpContext context, CancellationToken ct, bool manage = false)
    {
        var user = context.User;
        if (context.Items.TryGetValue(RequestActor, out var original) && !ReferenceEquals(user, original))
            return null;
        if (manage && (!(await authorization.AuthorizeAsync(user, context, "FileServicesRead")).Succeeded ||
            !(await authorization.AuthorizeAsync(user, context, "FileServicesManage")).Succeeded))
            return null;
        var scope = await scopes.CreateAsync(user, ObservationPolicy.Smb, ct);
        if (scope?.SessionId is not { } session || !long.TryParse(user.FindFirstValue("security_version"), out var version)
            || !validity.IsActiveSession(scope.SubjectId, session, scope.WorkspaceId, scope.DeviceId,
                user.FindFirstValue("amr") ?? "", version) || !ReferenceEquals(user, context.User)) return null;
        context.Items[RequestActor] = user;
        return scope;
    }

    internal async Task<IResult> PendingAsync(HttpContext context, ShareOperationJournal journal,
        Guid? after, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        var scope = await CaptureManagementAsync(context, ct);
        if (scope == null)
            return Results.Forbid();
        if (after == Guid.Empty) return Results.BadRequest();
        IReadOnlyList<Guid> ids;
        try { ids = await journal.PendingAsync(scope, after, ct); }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or CryptographicException
            or InvalidOperationException or IOException or InvalidDataException or JsonException)
        {
            return Results.StatusCode(503);
        }
        if (scope != await CaptureManagementAsync(context, ct))
            return Results.Forbid();
        return Results.Ok(ids);
    }

    internal async Task<IResult> OperationAsync(HttpContext context, ShareOperationJournal journal,
        Guid operationId, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        var scope = await CaptureManagementAsync(context, ct);
        if (scope == null)
            return Results.Forbid();
        if (operationId == Guid.Empty) return Results.BadRequest();
        ShareChangeResult? result;
        try
        {
            var entry = await journal.FindAsync(scope, operationId, ct);
            result = entry == null ? null : await journal.DescribeAsync(entry, manager.ObserveSharesAsync, ct);
        }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or CryptographicException
            or InvalidOperationException or IOException or InvalidDataException or JsonException)
        {
            return Results.StatusCode(503);
        }
        if (scope != await CaptureManagementAsync(context, ct))
            return Results.Forbid();
        if (result == null) return Results.NotFound();
        return result.Stage is ShareOperationStage.Prepared or ShareOperationStage.Dispatching or ShareOperationStage.NativeCommitted
            ? Results.Accepted(FileServiceApiRoutes.Operation(operationId), result) : Results.Ok(result);
    }

    internal async Task<IResult> ReadAsync(HttpContext context, string? shareRef, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        var scope = await CaptureAsync(context, ct);
        if (scope == null) return Results.Forbid();
        if (shareRef != null && !references.Valid(scope, shareRef)) return Results.NotFound();

        var live = await manager.ObserveSharesAsync(ct);
        ct.ThrowIfCancellationRequested();
        if (scope != await CaptureAsync(context, ct)) return Results.Forbid();
        if (shareRef == null)
        {
            var actor = context.User;
            var canManage = (await authorization.AuthorizeAsync(actor, context, "FileServicesManage")).Succeeded;
            if (scope != await CaptureAsync(context, ct)) return Results.Forbid();
            return Results.Ok(references.Bind(scope, FileServiceEndpoints.RestrictShareActions(live, canManage)));
        }

        if (live.Summary.Outcome is ObservationOutcome.Unavailable or ObservationOutcome.Unsupported)
            return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
        var item = references.Resolve(scope, shareRef, live);
        if (item == null) return Results.Conflict();
        var directory = await directories.ReadAsync(context.User, scope, item.Resource.Value.Path, ct);
        if (scope != await CaptureAsync(context, ct)) return Results.Forbid();
        if (directory != null)
        {
            var fresh = await manager.ObserveSharesAsync(ct);
            if (scope != await CaptureAsync(context, ct)) return Results.Forbid();
            item = references.Resolve(scope, shareRef, fresh);
            if (item == null) return Results.Conflict();
            var verified = await directories.ReadAsync(context.User, scope, item.Resource.Value.Path, ct);
            if (scope != await CaptureAsync(context, ct)) return Results.Forbid();
            if (verified != directory) return Results.Conflict();
            live = fresh;
        }
        if (!references.Valid(scope, shareRef)) return Results.NotFound();
        return Results.Ok(Details(item, shareRef, live.Summary, directory));
    }

    internal static SharePermissionDetails Details(FileShareItem item, string shareRef, ObservationSummary inventory, DirectorySecurityEvidence? directory)
    {
        var sources = inventory.Sources.ToList();
        if (item.ShareAcl is null)
            sources.Add(new("share.acl", ObservationSourceStatus.Failed, [new("share.acl", "unknown", true)]));
        else sources.Add(new("share.acl", ObservationSourceStatus.Succeeded, []));
        sources.Add(directory == null
            ? new("directory.acl", ObservationSourceStatus.Failed, [new("directory.acl", "not_observed", false)])
            : new("directory.acl", ObservationSourceStatus.Succeeded, []));
        var summary = ObservationSummary.Create(inventory.ObservedAtUtc, sources);
        var revision = summary.Outcome == ObservationOutcome.Complete && item.Resource.Revision != null && directory != null
            ? Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
                new[] { "smb-permissions-1", item.Resource.Revision, directory.Identity, directory.Revision })))
            : null;
        return new(shareRef, summary, item.ShareAcl, directory?.Windows, item.Resource.Value.DiskFlags, revision,
            revision == null ? new("permissions.change", ActionAvailability.Unknown, "evidence_incomplete")
                : new("permissions.change", ActionAvailability.Denied, "review_required"), directory?.Unix);
    }
}
