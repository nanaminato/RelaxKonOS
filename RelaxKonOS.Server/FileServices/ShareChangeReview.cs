using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.UserExecution;

namespace RelaxKonOS.Server.FileServices;

internal sealed record ShareReviewResult(ShareChangePreview Preview, SharePatchPlan? Plan, ISharePatchPublisher? Publisher,
    ShareCreationPlan? Creation = null) : IResult
{
    public Task ExecuteAsync(HttpContext context) => Results.Ok(Preview).ExecuteAsync(context);
}

internal sealed partial class ShareChangeReview(ShareReadSession reads, IFileServiceManager manager, ShareReferences references,
    IShareDirectoryReader directories, IPrivilegedSmbOperations helper, IAuthorizationService authorization, IEnumerable<ISharePatchPublisher> publishers,
    IEnumerable<ISharePermissionPublisher> permissionPublishers, IWindowsSmbOwnershipLedger? ledger = null,
    IWindowsSmbPlatformAdapter? windows = null)
{
    internal async Task<IResult> PreviewAsync(HttpContext context, ShareChangeIntent intent, CancellationToken ct)
    {
        var result = await EvaluateAsync(context, intent, ct);
        return result is ShareReviewResult review ? Results.Ok(review.Preview) : result;
    }

    internal async Task<IResult> EvaluateAsync(HttpContext context, ShareChangeIntent intent, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        var scope = await reads.CaptureAsync(context.User, ct);
        if (scope == null || !await CanManage()) return Results.Forbid();
        if (!intent.ValidShape()) return Results.BadRequest();
        if (string.IsNullOrWhiteSpace(intent.ExpectedRevision)) return Results.StatusCode(428);
        if (intent.Kind == ShareChangeKind.Create)
            return await EvaluateCreationAsync(context, scope, intent, ct);
        if (!references.Valid(scope, intent.ShareRef)) return Results.NotFound();
        var inventory = await manager.ObserveSharesAsync(ct);
        if (!await Current()) return Results.Forbid();
        if (inventory.Summary.Outcome is ObservationOutcome.Unsupported or ObservationOutcome.Unavailable)
            return Results.StatusCode(503);
        var item = references.Resolve(scope, intent.ShareRef, inventory);
        if (item == null || item.Resource.Revision != intent.ExpectedRevision) return Results.Conflict();
        var share = item.Resource.Value;
        var linux = item.Resource.ProviderId == "samba.disk";
        var blockers = new List<string>();
        var changes = new List<SharePropertyDifference>();
        var remove = intent.Kind == ShareChangeKind.RemoveDefinition;
        if (share.Drifted || item.Ownership == ShareOwnershipEvidence.Pending)
            blockers.Add("reconciliation_required");
        if (remove)
        {
            changes.Add(new("definition", share.Name, null));
            // Linux can authorize an exact external config graph independently of ownership.
            if (!linux) blockers.Add("creation_continuity_unverified");
        }
        else
        {
            if (intent.Patch!.Description is { } description)
            {
                if (description == (share.Description ?? "")) return Results.BadRequest();
                changes.Add(new("description", share.Description, description));
            }
            if (intent.Patch.ReadOnly is { } readOnly)
            {
                if (!linux) return Results.BadRequest();
                var before = share.DiskFlags?.ReadOnly;
                if (before == readOnly) return Results.BadRequest();
                if (before == null) blockers.Add("read_only_unknown");
                changes.Add(new("readOnly", before?.ToString().ToLowerInvariant(), readOnly ? "true" : "false"));
            }
        }
        var directory = await directories.ReadAsync(context.User, scope, share.Path, ct);
        if (!await Current()) return Results.Forbid();
        if (directory == null) blockers.Add("directory_unverified");
        SmbLinuxPatchEvidence? evidence = null;
        if (linux)
        {
            var query = new SmbLinuxPatchQuery(share.Id, intent.ExpectedRevision, intent.Patch?.Description, intent.Patch?.ReadOnly, remove);
            if (!query.IsValid()) return Results.BadRequest();
            var response = await helper.PreviewLinuxPatchAsync(query, Guid.NewGuid(), ct);
            if (!await Current()) return Results.Forbid();
            if (!response.Success) return Results.StatusCode(503);
            try { evidence = LinuxSambaPlatformAdapter.Decode<SmbLinuxPatchEvidence>(response); }
            catch (FormatException) { return Results.StatusCode(503); }
            if (evidence == null || evidence.Blocker == "source_unavailable") return Results.StatusCode(503);
            if (evidence.Blocker is "target_unavailable" or "revision_changed") return Results.Conflict();
            if (evidence.Blocker == "patch_not_isolated") blockers.Add("patch_not_isolated");
            else if (evidence.Blocker != null || !Hash(evidence.BeforeHash) || !Hash(evidence.AfterHash)
                || evidence.BeforeHash == evidence.AfterHash || evidence.ReloadRequired == null)
                return Results.StatusCode(503);
        }

        if (remove && linux && !(evidence is { CandidateValidated: true, ReloadRequired: true } &&
                Hash(evidence.AccessPolicyRevision))) blockers.Add("removal_authorization_required");

        if (inventory.Summary.Outcome != ObservationOutcome.Complete &&
            !(linux && ShareReviewCoverage.CoversSambaDiskProperties(inventory.Summary) &&
                (intent.Patch is { Description.Length: > 0, ReadOnly: null } ||
                 (remove || intent.Patch is { Description: null, ReadOnly: not null }) &&
                 evidence is { CandidateValidated: true } && Hash(evidence.AccessPolicyRevision))))
            blockers.Add("coverage_incomplete");

        SmbWindowsRemarkEvidence? remark = null;
        if (item.Resource.ProviderId == "windows.netshare" && !remove && blockers.Count == 0)
        {
            var query = new SmbWindowsRemarkQuery(share.Name, intent.ExpectedRevision, intent.Patch!.Description!);
            if (!query.IsValid() || string.IsNullOrEmpty(share.Description)) blockers.Add("remark_not_reversible");
            else
            {
                var response = await helper.PreviewWindowsRemarkAsync(query, Guid.NewGuid(), ct);
                if (!await Current()) return Results.Forbid();
                if (response.ProblemCode == PrivilegedProblemCode.Conflict) return Results.Conflict();
                if (!response.Success) return Results.StatusCode(503);
                try { remark = LinuxSambaPlatformAdapter.Decode<SmbWindowsRemarkEvidence>(response); }
                catch (FormatException) { return Results.StatusCode(503); }
                if (remark == null || !Hash(remark.ExpectedAfterRevision) || !Hash(remark.Proof) ||
                    remark.ExpectedAfterRevision == intent.ExpectedRevision) return Results.StatusCode(503);
            }
        }

        SharePatchPlan? plan = null;
        ISharePatchPublisher? publisher = null;
        if (!remove || linux)
        {
            WindowsSmbOwnershipRecord? ownership = null;
            if (share.Managed && item.Resource.ProviderId == "windows.netshare" &&
                item.Ownership == ShareOwnershipEvidence.Recorded && ledger != null && remark != null)
            {
                try { ownership = await ledger.GetAsync(share.Id, ct); }
                catch (Exception error) when (error is FileServiceReadException or Microsoft.Data.Sqlite.SqliteException
                    or IOException or InvalidDataException or UnauthorizedAccessException)
                { ct.ThrowIfCancellationRequested(); return Results.StatusCode(503); }
                if (!await Current()) return Results.Forbid();
                if (ownership is not { HasCreationReceipt: true, ReconciliationRequired: false, PendingOperation: null }
                    || ownership.Id != share.Id || ownership.Name != share.Name || share.Id != share.Name
                    || ownership.PathHash != WindowsSmbOwnershipLedger.PathHash(share.Path)
                    || ownership.SnapshotHash != intent.ExpectedRevision) return Results.Conflict();
            }
            else if (share.Managed || item.Ownership != ShareOwnershipEvidence.NoRecord)
                blockers.Add("ownership_unverified");
            if (blockers.Count == 0 && directory != null)
            {
                publisher = publishers.SingleOrDefault(x => x.ProviderId == item.Resource.ProviderId);
                if (publisher != null)
                {
                    plan = await publisher.PrepareAsync(intent, item, directory, evidence, remark, ct);
                    if (!await Current()) return Results.Forbid();
                    if (plan != null && (plan.Intent != intent || plan.Target != item || plan.Directory != directory ||
                        !Hash(plan.ExpectedAfterRevision) || plan.ExpectedAfterRevision == intent.ExpectedRevision ||
                        !Hash(plan.PlatformProof) || remark != null && (plan.PlatformProof != remark.Proof ||
                        plan.ExpectedAfterRevision != remark.ExpectedAfterRevision))) return Results.StatusCode(503);
                    if (plan != null) plan = plan with
                    {
                        Ownership = ownership,
                        Retained = linux && remove
                            ? inventory.Items.Where(i => i.Resource.Value.Id != share.Id).ToArray() : null
                    };
                }
            }
            if (plan == null) blockers.Add(linux ? "candidate_validation_required" : "remark_preservation_unverified");
        }

        var fresh = await manager.ObserveSharesAsync(ct);
        if (!await Current()) return Results.Forbid();
        if (inventory.Summary.Outcome != fresh.Summary.Outcome ||
            references.Resolve(scope, intent.ShareRef, fresh) == null) return Results.Conflict();
        if (directory != null && directory != await directories.ReadAsync(context.User, scope, share.Path, ct))
            return Results.Conflict();
        if (!await Current()) return Results.Forbid();
        if (!references.Valid(scope, intent.ShareRef)) return Results.Conflict();

        var expires = references.ExpiresAt(intent.ShareRef);
        var id = references.ReviewId(intent, directory, evidence, remark, changes, blockers, plan);
        var preview = new ShareChangePreview(id, expires, changes, linux ? evidence?.ReloadRequired : false,
            remove || intent.Patch?.ReadOnly != null, true, blockers,
            blockers.Count == 0 ? new("apply", ActionAvailability.RequiresConfirmation, "host_elevation")
                : new("apply", ActionAvailability.Denied, blockers[0]));
        return new ShareReviewResult(preview, plan, publisher);

        async Task<bool> CanManage() =>
            (await authorization.AuthorizeAsync(context.User, context, "FileServicesManage")).Succeeded;
        async Task<bool> Current()
        {
            ct.ThrowIfCancellationRequested();
            return scope == await reads.CaptureAsync(context.User, ct) && await CanManage();
        }
    }

    private static bool Hash(string? digest) => digest is { Length: 64 } && digest.All(Uri.IsHexDigit);
}
