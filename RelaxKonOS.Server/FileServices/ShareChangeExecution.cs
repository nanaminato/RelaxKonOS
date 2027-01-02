using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.UserExecution;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Privileged;

namespace RelaxKonOS.Server.FileServices;

internal sealed record SharePatchPlan(ShareChangeIntent Intent, FileShareItem Target, DirectorySecurityEvidence Directory,
    string ExpectedAfterRevision, string PlatformProof, WindowsSmbOwnershipRecord? Ownership = null,
    SmbLinuxPatchCommand? Samba = null, IReadOnlyList<FileShareItem>? Retained = null);

internal sealed record SharePatchReceipt(ShareWriteOutcome Outcome, string? PublishedRevision = null);

internal enum ShareWriteOutcome { Conflict, Rejected, Committed, Compensated, CommittedUnverified, Unknown }

// Only a verified platform implementation can attest a publication plan. The execution side
// must compare all native evidence again; a successful HTTP preview is never a write grant.
internal interface ISharePatchPublisher
{
    string ProviderId { get; }
    Task<SharePatchPlan?> PrepareAsync(ShareChangeIntent intent, FileShareItem target, DirectorySecurityEvidence directory,
        SmbLinuxPatchEvidence? candidate, SmbWindowsRemarkEvidence? remark, CancellationToken ct);
    Task<SharePatchReceipt> PublishAsync(SharePatchPlan plan, Guid operation);
    Task<ShareVerificationState> VerifyAsync(SharePatchPlan plan, Guid operation);
}

internal sealed partial class ShareChangeExecution(ShareReadSession reads, ShareChangeReview reviews,
    ShareOperationJournal journal, IHostElevationSessionStore elevations,
    IFileServiceAudit audit, IFileServiceManager manager, IShareDirectoryReader directories, ShareReferences references, IWindowsSmbOwnershipLedger? ledger = null)
{
    private abstract record Submission(ShareRecovery Recovery);
    private sealed record CreationSubmission(ShareCreationPlan Plan) : Submission(new ShareRecovery(
        "windows.netshare", Plan.Share.Name, null, null, Plan.Intent.ExpectedRevision!, Plan.Evidence.Fingerprint, Creating: true,
        CreationPathHash: WindowsSmbOwnershipLedger.PathHash(Plan.Share.Path)));

    private sealed record Publication(string ShareRef, FileShareItem Target, DirectorySecurityEvidence Directory,
        string ExpectedAfterRevision, WindowsSmbOwnershipRecord? Ownership, string AuditAction,
        Func<Guid, Task<SharePatchReceipt>> Publish, Func<Guid, Task<ShareVerificationState>> Verify, Func<FileShareItem, bool>? CheckReadback = null,
        IReadOnlyList<PriorShareGrant>? PriorGrants = null, SmbLinuxPatchCommand? Samba = null,
        IReadOnlyList<FileShareItem>? Retained = null) : Submission(new ShareRecovery(
            Target.Resource.ProviderId, Target.Resource.Value.Name,
            PriorGrants == null ? Target.Resource.Value.Description : null,
            PriorGrants == null ? Target.Resource.Value.DiskFlags?.ReadOnly : null,
            Target.Resource.Revision!, ExpectedAfterRevision, PriorGrants));

    internal async Task<IResult> ApplyPermissionsAsync(HttpContext context, string shareRef,
        ApplySharePermissions request, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (request.OperationId == Guid.Empty || !SmbWindowsPermissionsQuery.ValidChanges(request.Intent.Changes))
            return Results.BadRequest();
        if (string.IsNullOrWhiteSpace(request.Intent.ExpectedRevision) ||
            string.IsNullOrWhiteSpace(request.Intent.PermissionRevision)) return Results.StatusCode(428);
        return await ApplyReviewedAsync(context, request.OperationId,
            ShareOperationJournal.PermissionDigest(shareRef, request), async () =>
            {
                var reviewed = await reviews.EvaluatePermissionsAsync(context, shareRef, request.Intent, ct);
                if (reviewed is not PermissionReviewResult accepted) return (reviewed, null);
                if (accepted.Preview.ReviewId != request.ReviewId) return (Results.Conflict(), null);
                if (accepted.Publisher == null || accepted.Preview.Apply.Availability != ActionAvailability.RequiresConfirmation)
                    return (Results.Conflict(accepted.Preview), null);
                var plan = accepted.Plan;
                return (null, new Publication(shareRef, plan.Target, plan.Directory, plan.Evidence.After,
                    plan.Ownership, "share-permissions", async id => new(await accepted.Publisher.PublishAsync(plan, id)),
                    id => accepted.Publisher.VerifyAsync(plan, id), plan.MatchesReadback,
                    plan.Intent.Changes.Select(change => new PriorShareGrant(change.Sid, change.Before)).ToArray()));
            }, ct);
    }

    internal async Task<IResult> ApplyAsync(HttpContext context, ApplyShareChange request, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (request.OperationId == Guid.Empty || !request.Intent.ValidShape()) return Results.BadRequest();
        if (string.IsNullOrWhiteSpace(request.Intent.ExpectedRevision)) return Results.StatusCode(428);
        return await ApplyReviewedAsync(context, request.OperationId,
            ShareOperationJournal.PatchDigest(request.Intent, request.ReviewId), async () =>
            {
                var reviewed = await reviews.EvaluateAsync(context, request.Intent, ct);
                if (reviewed is not ShareReviewResult accepted) return (reviewed, null);
                if (accepted.Preview.ReviewId != request.ReviewId) return (Results.Conflict(), null);
                if (accepted.Creation is { } creation && accepted.Preview.Blockers.Count == 0 &&
                    accepted.Preview.Apply.Availability == ActionAvailability.RequiresConfirmation)
                    return (null, new CreationSubmission(creation));
                if (accepted.Preview.Blockers.Count != 0 || accepted.Plan == null || accepted.Publisher == null)
                    return (Results.Conflict(accepted.Preview), null);
                var plan = accepted.Plan;
                return (null, new Publication(plan.Intent.ShareRef, plan.Target, plan.Directory, plan.ExpectedAfterRevision,
                    plan.Ownership, plan.Samba?.Query.RemoveDefinition == true ? "share-remove-definition" : "share-patch",
                    id => accepted.Publisher.PublishAsync(plan, id),
                    id => accepted.Publisher.VerifyAsync(plan, id), Samba: plan.Samba, Retained: plan.Retained));
            }, ct);
    }

    private async Task<IResult> ApplyReviewedAsync(HttpContext context, Guid operationId, string digest,
        Func<Task<(IResult? Error, Submission? Plan)>> evaluate, CancellationToken ct)
    {
        var scope = await reads.CaptureManagementAsync(context, ct);
        if (scope == null) return Results.Forbid();
        async Task<IResult> ReplayAsync()
        {
            var result = await reads.OperationAsync(context, journal, operationId, ct);
            return scope == await reads.CaptureManagementAsync(context, ct) ? result : Results.Forbid();
        }

        await FileServiceManager.SmbGate.WaitAsync(ct);
        try
        {
            if (scope != await reads.CaptureManagementAsync(context, ct)) return Results.Forbid();
            var existing = await journal.FindAsync(scope, operationId, ct);
            if (scope != await reads.CaptureManagementAsync(context, ct)) return Results.Forbid();
            if (existing != null)
            {
                if (existing.IntentDigest != digest) return Results.Conflict();
                return await ReplayAsync();
            }
            if (!Elevated(context.User)) return ElevationRequired();
            var (error, plan) = await evaluate();
            if (scope != await reads.CaptureManagementAsync(context, ct)) return Results.Forbid();
            if (error != null) return error;
            if (plan == null) return Results.Conflict();
            if (!Elevated(context.User)) return ElevationRequired();
            if (!await audit.AvailableAsync(ct))
                return Results.Problem(statusCode: 503, extensions: new Dictionary<string, object?>
                    { ["problemCode"] = FileServiceProblemCodes.AuditUnavailable });
            // Opening the audit store can block. A refused caller must not
            // consume the operation ID or freeze the target with a reservation.
            if (scope != await reads.CaptureManagementAsync(context, ct)) return Results.Forbid();
            if (!Elevated(context.User)) return ElevationRequired();
            ct.ThrowIfCancellationRequested();
            var actor = context.User;
            var reservation = await journal.ReserveReviewedAsync(scope, operationId, digest, plan.Recovery, ct);
            if (reservation.Status == ShareReservation.Replay)
                return await ReplayAsync();
            if (reservation.Status != ShareReservation.Accepted) return Results.Conflict();
            // Receipt ownership has transferred. Do not allow a disconnected client to cancel
            // the native operation or the final evidence/audit writes.
            var entry = plan switch
            {
                CreationSubmission create => await ExecuteCreationAsync(context, actor, scope, reservation.Entry!, create.Plan),
                Publication publish => await ExecuteAsync(context, actor, scope, reservation.Entry!, publish),
                _ => throw new InvalidOperationException()
            };
            if (scope != await reads.CaptureManagementAsync(context, CancellationToken.None))
                return Results.Forbid();
            return Results.Ok(entry.Result);
        }
        catch (Exception e) when (e is SqliteException or IOException or CryptographicException or InvalidDataException
            or InvalidOperationException or JsonException or FileServiceReadException)
        {
            return Results.StatusCode(503);
        }
        finally { FileServiceManager.SmbGate.Release(); }
    }

    private async Task<ShareJournalEntry> ExecuteAsync(HttpContext context, ClaimsPrincipal actor, ObservationScope scope, ShareJournalEntry entry,
        Publication plan)
    {
        var id = entry.Result.OperationId;
        var ct = CancellationToken.None;
        var ledgerState = plan.Ownership == null ? ShareRecordState.NotRequired : ShareRecordState.Pending;
        var pending = plan.Ownership is { } owner
            ? owner with { PendingOperation = id, ReconciliationRequired = true } : null;
        entry = await journal.AdvanceAsync(entry, entry.Result with
        {
            Stage = ShareOperationStage.Dispatching, NativeCommitted = null, LedgerState = ledgerState
        }, ct);
        var releaseUnsent = false;
        ShareWriteOutcome outcome;
        string? publishedRevision = null;
        try
        {
            var authorized = scope == await reads.CaptureManagementAsync(context, ct) &&
                Elevated(context.User) && references.Valid(scope, plan.ShareRef);
            if (!authorized)
            {
                ledgerState = ShareRecordState.NotRequired;
                outcome = ShareWriteOutcome.Rejected;
            }
            else if (plan.Ownership is { } record && (ledger == null || !await ledger.TryBeginChangeAsync(record, id, ct)))
            {
                ledgerState = ShareRecordState.NotRequired;
                outcome = ShareWriteOutcome.Conflict;
            }
            else
            {
                // The durable ownership reservation may have waited on SQLite.
                var stillAuthorized = scope == await reads.CaptureManagementAsync(context, ct) &&
                    Elevated(context.User) && references.Valid(scope, plan.ShareRef) &&
                    await directories.ReadAsync(context.User, scope, plan.Target.Resource.Value.Path, ct) == plan.Directory &&
                    (pending == null || await ledger!.GetAsync(pending.Id, ct) == pending) &&
                    scope == await reads.CaptureManagementAsync(context, ct) &&
                    Elevated(context.User) && references.Valid(scope, plan.ShareRef);
                releaseUnsent = !stillAuthorized && pending != null;
                var receipt = stillAuthorized ? await plan.Publish(id) : new SharePatchReceipt(ShareWriteOutcome.Rejected);
                outcome = receipt.Outcome;
                if (plan.Samba != null) publishedRevision = receipt.PublishedRevision;
            }
        }
        catch (Exception) { outcome = ShareWriteOutcome.Unknown; }

        var verification = ShareVerificationState.Unknown;
        var compensated = outcome == ShareWriteOutcome.Compensated;
        var committed = outcome is ShareWriteOutcome.Committed or ShareWriteOutcome.Compensated or ShareWriteOutcome.CommittedUnverified;
        var expected = publishedRevision ?? (compensated ? plan.Target.Resource.Revision! : plan.ExpectedAfterRevision);
        if (committed)
        {
            if (publishedRevision != null && entry.Recovery != null)
                entry = entry with { Recovery = entry.Recovery with { ExpectedAfterDigest = publishedRevision } };
            entry = await journal.AdvanceAsync(entry, entry.Result with
                { Stage = ShareOperationStage.NativeCommitted, NativeCommitted = true }, ct);
            try
            {
                var current = await manager.ObserveSharesAsync(ct);
                var original = plan.Target.Resource;
                var after = current.Items.SingleOrDefault(x => x.Resource.ProviderId == original.ProviderId &&
                    x.Resource.Value.Id == original.Value.Id);
                var directory = await directories.ReadAsync(actor, scope, original.Value.Path, ct);
                var removed = !compensated && plan.Samba?.Query.RemoveDefinition == true;
                var matches = removed
                    ? publishedRevision != null && after == null && directory == plan.Directory &&
                      plan.Retained != null && ShareObservations.MatchesRetained(plan.Retained, current, publishedRevision)
                    : (current.Summary.Outcome == ObservationOutcome.Complete ||
                        plan.Samba != null && publishedRevision != null && ShareReviewCoverage.CoversSambaDiskProperties(current.Summary))
                    && after != null && (plan.Samba == null ||
                        after.Resource.Value.Description == (compensated ? original.Value.Description :
                            plan.Samba.Query.Description ?? original.Value.Description)
                        && after.Resource.Value.DiskFlags == (!compensated && plan.Samba.Query.ReadOnly is bool requested
                            && original.Value.DiskFlags is { } flags ? flags with { ReadOnly = requested } : original.Value.DiskFlags)) &&
                    (plan.Ownership == null
                        ? !after.Resource.Value.Managed && !after.Resource.Value.Drifted && after.Ownership == plan.Target.Ownership
                        : after.Resource.Value.Managed && after.Ownership == ShareOwnershipEvidence.Pending &&
                          await ledger!.GetAsync(original.Value.Id, ct) == pending) &&
                    after.Resource.Value.Name == original.Value.Name && after.Resource.Value.Path == original.Value.Path &&
                    after.Resource.Revision == expected && directory == plan.Directory &&
                    (compensated ? after.Resource.Value.Permissions.SequenceEqual(original.Value.Permissions)
                        : plan.CheckReadback == null || plan.CheckReadback(after));
                verification = !matches || outcome == ShareWriteOutcome.CommittedUnverified
                    ? ShareVerificationState.Failed
                    : compensated ? ShareVerificationState.Verified : await plan.Verify(id);
            }
            catch (Exception) { verification = ShareVerificationState.Unknown; }
        }
        return await FinishAsync(actor, entry, plan.AuditAction, pending, expected,
            ledgerState, outcome, verification, releaseUnsent);
    }

    private async Task<ShareJournalEntry> FinishAsync(ClaimsPrincipal actor, ShareJournalEntry entry,
        string action, WindowsSmbOwnershipRecord? reservation, string expected, ShareRecordState ledgerState,
        ShareWriteOutcome outcome, ShareVerificationState verification, bool releaseUnsent)
    {
        var id = entry.Result.OperationId;
        var ct = CancellationToken.None;
        var compensated = outcome == ShareWriteOutcome.Compensated;
        var committed = outcome is ShareWriteOutcome.Committed or ShareWriteOutcome.Compensated or ShareWriteOutcome.CommittedUnverified;
        var stage = outcome switch
        {
            ShareWriteOutcome.Conflict => ShareOperationStage.Conflict,
            ShareWriteOutcome.Rejected => ShareOperationStage.Rejected,
            ShareWriteOutcome.Committed when verification == ShareVerificationState.Verified => ShareOperationStage.Verified,
            ShareWriteOutcome.Committed when verification == ShareVerificationState.ConfigurationOnly => ShareOperationStage.ConfigurationOnly,
            ShareWriteOutcome.Compensated when verification == ShareVerificationState.Verified => ShareOperationStage.Compensated,
            ShareWriteOutcome.Compensated or ShareWriteOutcome.CommittedUnverified or ShareWriteOutcome.Committed =>
                ShareOperationStage.ReconciliationRequired,
            _ => ShareOperationStage.Unknown
        };
        if (!releaseUnsent && ledgerState == ShareRecordState.Pending && outcome is ShareWriteOutcome.Conflict or ShareWriteOutcome.Rejected)
            stage = ShareOperationStage.ReconciliationRequired;
        var auditState = ShareRecordState.Recorded;
        try
        {
            var success = stage is ShareOperationStage.Verified or ShareOperationStage.ConfigurationOnly;
            await audit.WriteAsync(actor, reservation == null ? action : action + "-native",
                entry.Target + "." + entry.IntentDigest,
                success, success ? null : "smb." + stage.ToString().ToLowerInvariant(), id, ct);
        }
        catch (Exception)
        {
            auditState = ShareRecordState.Failed;
            stage = ShareOperationStage.ReconciliationRequired;
        }
        // Only this invocation can prove it never called the publisher. A
        // rejection returned by the publisher is not sufficient evidence.
        if (releaseUnsent && reservation != null &&
            stage is ShareOperationStage.Rejected or ShareOperationStage.Conflict)
        {
            try
            {
                if (reservation.PendingOperation == id && await ledger!.TryReleaseUnsentAsync(reservation, ct))
                    ledgerState = ShareRecordState.NotRequired;
                else stage = ShareOperationStage.ReconciliationRequired;
            }
            catch (Exception) { stage = ShareOperationStage.ReconciliationRequired; }
        }
        // Never release the ownership marker on an ambiguous write, failed verification or audit gap.
        if (reservation != null && stage is ShareOperationStage.Verified or ShareOperationStage.ConfigurationOnly or ShareOperationStage.Compensated)
        {
            try
            {
                ledgerState = reservation.PendingOperation == id && await ledger!.TryCompleteAsync(reservation, expected, ct)
                    ? ShareRecordState.Recorded : ShareRecordState.Failed;
            }
            catch (Exception) { ledgerState = ShareRecordState.Failed; }
            if (ledgerState != ShareRecordState.Recorded) stage = ShareOperationStage.ReconciliationRequired;
            try
            {
                var recorded = ledgerState == ShareRecordState.Recorded;
                await audit.WriteAsync(actor, action, entry.Target + "." + entry.IntentDigest,
                    recorded && !compensated, !recorded ? "smb.ledger_failed" : compensated ? "smb.compensated" : null, id, ct);
            }
            catch (Exception)
            {
                auditState = ShareRecordState.Failed;
                stage = ShareOperationStage.ReconciliationRequired;
            }
        }
        return await journal.AdvanceAsync(entry, entry.Result with
        {
            NativeCommitted = outcome == ShareWriteOutcome.Unknown ? null : committed,
            Stage = stage, LedgerState = ledgerState, AuditState = auditState, VerificationState = verification
        }, ct);
    }

    private bool Elevated(ClaimsPrincipal principal) => elevations.IsGranted(principal, HostElevationCapability.SmbManage, "smb:managed");
    private static IResult ElevationRequired() => Results.Problem(statusCode: 403,
        extensions: new Dictionary<string, object?> { ["problemCode"] = FileServiceProblemCodes.ElevationRequired });
}
