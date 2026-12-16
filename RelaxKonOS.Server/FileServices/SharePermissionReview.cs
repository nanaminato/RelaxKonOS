using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.Server.FileServices;

internal sealed record SharePermissionPlan(string ShareRef, SharePermissionIntent Intent, FileShareItem Target,
    RelaxKonOS.Protocol.UserExecution.DirectorySecurityEvidence Directory, WindowsSmbOwnershipRecord Ownership,
    SmbWindowsPermissionsEvidence Evidence, IReadOnlyList<FileSharePermissionDto> ExpectedGrants)
{
    internal bool MatchesReadback(FileShareItem after)
    {
        var share = after.Resource.Value;
        return after is { SharePermissionsReadable: true,
                ShareAcl: { Kind: ShareAclKind.Present, HasDeny: false, HasInherited: false } } &&
            share.Description == Target.Resource.Value.Description && share.Enabled == Target.Resource.Value.Enabled &&
            !share.GuestAllowed && share.ReadOnly == ExpectedGrants.All(p => p.Access == FileShareAccess.Read) &&
            share.Permissions.SequenceEqual(ExpectedGrants);
    }

    internal static FileSharePermissionDto[]? Expected(FileShareDto share, SharePermissionIntent intent)
    {
        if (share.GuestAllowed || share.Permissions.Count is 0 or > 128) return null;
        var grants = new Dictionary<string, FileShareAccess>(StringComparer.Ordinal);
        foreach (var grant in share.Permissions)
            if (!grants.TryAdd(grant.Principal, grant.Access)) return null;
        foreach (var change in intent.Changes)
        {
            FileShareAccess? previous = grants.TryGetValue(change.Sid, out var access) ? access : null;
            if (previous != change.Before) return null;
            if (change.After is { } next) grants[change.Sid] = next;
            else grants.Remove(change.Sid);
        }
        return grants.Count is 0 or > 128 ? null : grants.OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new FileSharePermissionDto(g.Key, g.Value)).ToArray();
    }
}

internal interface ISharePermissionPublisher
{
    Task<ShareWriteOutcome> PublishAsync(SharePermissionPlan plan, Guid operation);
    Task<ShareVerificationState> VerifyAsync(SharePermissionPlan plan, Guid operation);
}

internal sealed record PermissionReviewResult(SharePermissionPreview Preview, SharePermissionPlan Plan,
    ISharePermissionPublisher? Publisher) : IResult
{
    public Task ExecuteAsync(HttpContext context) => Results.Ok(Preview).ExecuteAsync(context);
}

internal sealed partial class ShareChangeReview
{
    internal async Task<IResult> PreviewPermissionsAsync(HttpContext context, string shareRef,
        SharePermissionIntent intent, CancellationToken ct)
    {
        var result = await EvaluatePermissionsAsync(context, shareRef, intent, ct);
        return result is PermissionReviewResult review ? Results.Ok(review.Preview) : result;
    }

    internal async Task<IResult> EvaluatePermissionsAsync(HttpContext context, string shareRef,
        SharePermissionIntent intent, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        var scope = await reads.CaptureAsync(context.User, ct);
        if (scope == null || !await Authorized()) return Results.Forbid();
        if (!SmbWindowsPermissionsQuery.ValidChanges(intent.Changes)) return Results.BadRequest();
        if (string.IsNullOrWhiteSpace(intent.ExpectedRevision) || string.IsNullOrWhiteSpace(intent.PermissionRevision))
            return Results.StatusCode(428);
        if (!Hash(intent.ExpectedRevision) || !Hash(intent.PermissionRevision)) return Results.BadRequest();
        if (!references.Valid(scope, shareRef)) return Results.NotFound();
        var caps = await manager.GetCapabilitiesAsync(ct);
        if (!await Current()) return Results.Forbid();
        if (!caps.Supported || !caps.NativeSharesSupported || !caps.SharePermissionReadSupported ||
            !caps.SharePermissionChangeSupported) return Results.Forbid();
        if (ledger == null) return Results.StatusCode(503);

        var inventory = await manager.ObserveSharesAsync(ct);
        if (!await Current()) return Results.Forbid();
        if (inventory.Summary.Outcome != ObservationOutcome.Complete) return Results.StatusCode(503);
        var target = references.Resolve(scope, shareRef, inventory);
        if (!Eligible(target) || target == null) return Results.Conflict();
        var share = target.Resource.Value;
        var expected = SharePermissionPlan.Expected(share, intent);
        if (expected == null) return Results.Conflict();
        var directory = await directories.ReadAsync(context.User, scope, share.Path, ct);
        if (!await Current()) return Results.Forbid();
        if (directory?.Windows == null || ShareReadSession.Details(target, shareRef, inventory.Summary, directory)
                .PermissionRevision != intent.PermissionRevision) return Results.Conflict();

        try
        {
            var owner = await ledger.GetAsync(share.Id, ct);
            if (!await Current()) return Results.Forbid();
            if (owner is not { HasCreationReceipt: true, ReconciliationRequired: false, PendingOperation: null }
                || owner.Id != share.Id || owner.Name != share.Name || share.Id != share.Name ||
                owner.PathHash != WindowsSmbOwnershipLedger.PathHash(share.Path) ||
                owner.SnapshotHash != intent.ExpectedRevision) return Results.Conflict();

            var query = new SmbWindowsPermissionsQuery(share.Name, intent.ExpectedRevision, intent.Changes);
            if (!query.IsValid()) return Results.BadRequest();
            var response = await helper.PreviewWindowsPermissionsAsync(query, Guid.NewGuid(), ct);
            if (!await Current()) return Results.Forbid();
            if (response.ProblemCode == PrivilegedProblemCode.Conflict) return Results.Conflict();
            if (!response.Success) return Results.StatusCode(503);
            var evidence = LinuxSambaPlatformAdapter.Decode<SmbWindowsPermissionsEvidence>(response);
            if (evidence == null || evidence.Before != intent.ExpectedRevision || !Hash(evidence.Proof) || !Hash(evidence.After) ||
                evidence.After == evidence.Before) return Results.StatusCode(503);

            var fresh = await manager.ObserveSharesAsync(ct);
            if (!await Current()) return Results.Forbid();
            if (fresh.Summary.Outcome != ObservationOutcome.Complete || !Eligible(references.Resolve(scope, shareRef, fresh)))
                return Results.Conflict();
            if (directory != await directories.ReadAsync(context.User, scope, share.Path, ct)) return Results.Conflict();
            if (!await Current()) return Results.Forbid();
            if (owner != await ledger.GetAsync(share.Id, ct) || caps != await manager.GetCapabilitiesAsync(ct))
                return Results.Conflict();
            if (!await Current()) return Results.Forbid();
            if (!references.Valid(scope, shareRef)) return Results.Conflict();
            var publisher = permissionPublishers.SingleOrDefault();
            var apply = publisher == null
                ? new ActionDecision("apply", ActionAvailability.Denied, "permission_publication_unverified")
                : new ActionDecision("apply", ActionAvailability.RequiresConfirmation, "host_elevation");
            var preview = new SharePermissionPreview(references.PermissionReviewId(shareRef, intent, owner, evidence, apply),
                references.ExpiresAt(shareRef), intent, apply);
            return new PermissionReviewResult(preview, new(shareRef, intent, target, directory, owner, evidence, expected), publisher);
        }
        catch (Exception error) when (error is FileServiceReadException or Microsoft.Data.Sqlite.SqliteException
            or IOException or InvalidDataException or UnauthorizedAccessException or FormatException)
        {
            ct.ThrowIfCancellationRequested();
            return Results.StatusCode(503);
        }

        bool Eligible(FileShareItem? item) => item is
            { Ownership: ShareOwnershipEvidence.Recorded, SharePermissionsReadable: true,
              ShareAcl: { Kind: ShareAclKind.Present, HasDeny: false, HasInherited: false },
              Resource: { ProviderId: "windows.netshare", Value: { Managed: true, Drifted: false } } }
            && item.Resource.Revision == intent.ExpectedRevision &&
            item.Resource.Actions.Any(a => a.Action == "edit" && a.Availability == ActionAvailability.RequiresConfirmation);

        async Task<bool> Authorized() =>
            (await authorization.AuthorizeAsync(context.User, context, "FileServicesRead")).Succeeded &&
            (await authorization.AuthorizeAsync(context.User, context, "FileServicesManage")).Succeeded;
        async Task<bool> Current()
        {
            ct.ThrowIfCancellationRequested();
            return scope == await reads.CaptureAsync(context.User, ct) && await Authorized();
        }
    }
}
