using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.UserExecution;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Privileged;

namespace RelaxKonOS.Server.FileServices;

internal sealed record SharePatchPlan(ShareChangeIntent Intent, FileShareItem Target, DirectorySecurityEvidence Directory,
    string ExpectedAfterRevision, string PlatformProof, WindowsSmbOwnershipRecord? Ownership = null);

internal enum ShareWriteOutcome { Conflict, Rejected, Committed, Unknown }

// Only a verified platform implementation can attest a publication plan. The execution side
// must compare all native evidence again; a successful HTTP preview is never a write grant.
internal interface ISharePatchPublisher
{
    string ProviderId { get; }
    Task<SharePatchPlan?> PrepareAsync(ShareChangeIntent intent, FileShareItem target, DirectorySecurityEvidence directory,
        SmbLinuxPatchEvidence? candidate, SmbWindowsRemarkEvidence? remark, CancellationToken ct);
    Task<ShareWriteOutcome> PublishAsync(SharePatchPlan plan, Guid operation);
    Task<ShareVerificationState> VerifyAsync(SharePatchPlan plan, Guid operation);
}

internal sealed class ShareChangeExecution(ShareReadSession reads, ShareChangeReview reviews,
    ShareOperationJournal journal, IAuthorizationService authorization, IHostElevationSessionStore elevations,
    IFileServiceAudit audit, IFileServiceManager manager, IShareDirectoryReader directories, ShareReferences references, IWindowsSmbOwnershipLedger? ledger = null)
{
    internal async Task<IResult> ApplyAsync(HttpContext context, ApplyShareChange request, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (request.OperationId == Guid.Empty || !request.Intent.ValidShape()) return Results.BadRequest();
        if (string.IsNullOrWhiteSpace(request.Intent.ExpectedRevision)) return Results.StatusCode(428);
        var scope = await reads.CaptureAsync(context.User, ct);
        if (scope == null || !await ManageAsync(context)) return Results.Forbid();
        await FileServiceManager.SmbGate.WaitAsync(ct);
        try
        {
            if (scope != await reads.CaptureAsync(context.User, ct) || !await ManageAsync(context)) return Results.Forbid();
            var existing = await journal.FindAsync(scope, request.OperationId, ct);
            if (existing != null)
            {
                if (!ShareOperationJournal.SameIntent(existing, request)) return Results.Conflict();
                return await reads.OperationAsync(context, journal, request.OperationId, ct);
            }
            if (!Elevated(context.User)) return ElevationRequired();
            var reviewed = await reviews.EvaluateAsync(context, request.Intent, ct);
            if (reviewed is not ShareReviewResult accepted) return reviewed;
            if (accepted.Preview.ReviewId != request.ReviewId) return Results.Conflict();
            if (accepted.Preview.Blockers.Count != 0 || accepted.Plan == null || accepted.Publisher == null)
                return Results.Conflict(accepted.Preview);
            if (scope != await reads.CaptureAsync(context.User, ct) || !await ManageAsync(context)) return Results.Forbid();
            if (!Elevated(context.User)) return ElevationRequired();
            if (!await audit.AvailableAsync(ct))
                return Results.Problem(statusCode: 503, extensions: new Dictionary<string, object?>
                    { ["problemCode"] = FileServiceProblemCodes.AuditUnavailable });
            var target = accepted.Plan.Target.Resource;
            var recovery = new ShareRecovery(target.ProviderId, target.Value.Name, target.Value.Description,
                target.Value.DiskFlags?.ReadOnly, target.Revision!, accepted.Plan.ExpectedAfterRevision);
            var reservation = await journal.ReserveAsync(scope, request.OperationId, request.Intent, request.ReviewId, recovery, ct);
            if (reservation.Status == ShareReservation.Replay)
                return await reads.OperationAsync(context, journal, request.OperationId, ct);
            if (reservation.Status != ShareReservation.Accepted) return Results.Conflict();
            // Receipt ownership has transferred. Do not allow a disconnected client to cancel
            // the native operation or the final evidence/audit writes.
            var entry = await ExecuteAsync(context, scope, reservation.Entry!, accepted.Plan, accepted.Publisher);
            if (scope != await reads.CaptureAsync(context.User, CancellationToken.None) || !await ManageAsync(context))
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

    private async Task<ShareJournalEntry> ExecuteAsync(HttpContext context, ObservationScope scope, ShareJournalEntry entry,
        SharePatchPlan plan, ISharePatchPublisher publisher)
    {
        var id = entry.Result.OperationId;
        var ct = CancellationToken.None;
        var ledgerState = plan.Ownership == null ? ShareRecordState.NotRequired : ShareRecordState.Pending;
        entry = await journal.AdvanceAsync(entry, entry.Result with
        {
            Stage = ShareOperationStage.Dispatching, NativeCommitted = null, LedgerState = ledgerState
        }, ct);
        ShareWriteOutcome outcome;
        try
        {
            var authorized = scope == await reads.CaptureAsync(context.User, ct) && await ManageAsync(context) &&
                Elevated(context.User) && references.Valid(scope, plan.Intent.ShareRef);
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
                var stillAuthorized = plan.Ownership == null ||
                    scope == await reads.CaptureAsync(context.User, ct) && await ManageAsync(context) &&
                    Elevated(context.User) && references.Valid(scope, plan.Intent.ShareRef) &&
                    await directories.ReadAsync(context.User, scope, plan.Target.Resource.Value.Path, ct) == plan.Directory;
                outcome = stillAuthorized ? await publisher.PublishAsync(plan, id) : ShareWriteOutcome.Rejected;
            }
        }
        catch (Exception) { outcome = ShareWriteOutcome.Unknown; }

        var verification = ShareVerificationState.Unknown;
        if (outcome == ShareWriteOutcome.Committed)
        {
            entry = await journal.AdvanceAsync(entry, entry.Result with
                { Stage = ShareOperationStage.NativeCommitted, NativeCommitted = true }, ct);
            try
            {
                var current = await manager.ObserveSharesAsync(ct);
                var original = plan.Target.Resource;
                var after = current.Items.SingleOrDefault(x => x.Resource.ProviderId == original.ProviderId &&
                    x.Resource.Value.Id == original.Value.Id);
                var directory = await directories.ReadAsync(context.User, scope, original.Value.Path, ct);
                verification = current.Summary.Outcome == ObservationOutcome.Complete && after != null &&
                    (plan.Ownership == null
                        ? !after.Resource.Value.Managed && !after.Resource.Value.Drifted && after.Ownership == plan.Target.Ownership
                        : after.Resource.Value.Managed && after.Ownership == ShareOwnershipEvidence.Pending &&
                          await ledger!.GetAsync(original.Value.Id, ct) ==
                              (plan.Ownership with { PendingOperation = id, ReconciliationRequired = true })) &&
                    after.Resource.Value.Name == original.Value.Name && after.Resource.Value.Path == original.Value.Path &&
                    after.Resource.Revision == plan.ExpectedAfterRevision && directory == plan.Directory
                    ? await publisher.VerifyAsync(plan, id) : ShareVerificationState.Failed;
            }
            catch (Exception) { verification = ShareVerificationState.Unknown; }
        }
        var stage = outcome switch
        {
            ShareWriteOutcome.Conflict => ShareOperationStage.Conflict,
            ShareWriteOutcome.Rejected => ShareOperationStage.Rejected,
            ShareWriteOutcome.Committed when verification == ShareVerificationState.Verified => ShareOperationStage.Verified,
            ShareWriteOutcome.Committed when verification == ShareVerificationState.ConfigurationOnly => ShareOperationStage.ConfigurationOnly,
            ShareWriteOutcome.Committed => ShareOperationStage.ReconciliationRequired,
            _ => ShareOperationStage.Unknown
        };
        if (ledgerState == ShareRecordState.Pending && outcome is ShareWriteOutcome.Conflict or ShareWriteOutcome.Rejected)
            stage = ShareOperationStage.ReconciliationRequired;
        var auditState = ShareRecordState.Recorded;
        try
        {
            var success = stage is ShareOperationStage.Verified or ShareOperationStage.ConfigurationOnly;
            await audit.WriteAsync(context.User, plan.Ownership == null ? "share-patch" : "share-patch-native",
                entry.Target + "." + entry.IntentDigest,
                success, success ? null : "smb." + stage.ToString().ToLowerInvariant(), id, ct);
        }
        catch (Exception)
        {
            auditState = ShareRecordState.Failed;
            stage = ShareOperationStage.ReconciliationRequired;
        }
        // Never release the ownership marker on an ambiguous write, failed verification or audit gap.
        if (plan.Ownership is { } owned && stage is ShareOperationStage.Verified or ShareOperationStage.ConfigurationOnly)
        {
            try
            {
                ledgerState = await ledger!.TryCompleteAsync(owned.Name, id, plan.ExpectedAfterRevision, ct)
                    ? ShareRecordState.Recorded : ShareRecordState.Failed;
            }
            catch (Exception) { ledgerState = ShareRecordState.Failed; }
            if (ledgerState != ShareRecordState.Recorded) stage = ShareOperationStage.ReconciliationRequired;
            try
            {
                var recorded = ledgerState == ShareRecordState.Recorded;
                await audit.WriteAsync(context.User, "share-patch", entry.Target + "." + entry.IntentDigest,
                    recorded, recorded ? null : "smb.ledger_failed", id, ct);
            }
            catch (Exception)
            {
                auditState = ShareRecordState.Failed;
                stage = ShareOperationStage.ReconciliationRequired;
            }
        }
        return await journal.AdvanceAsync(entry, entry.Result with
        {
            NativeCommitted = outcome == ShareWriteOutcome.Unknown ? null : outcome == ShareWriteOutcome.Committed,
            Stage = stage, LedgerState = ledgerState, AuditState = auditState, VerificationState = verification
        }, ct);
    }

    private async Task<bool> ManageAsync(HttpContext context) =>
        (await authorization.AuthorizeAsync(context.User, context, "FileServicesManage")).Succeeded;
    private bool Elevated(ClaimsPrincipal principal) => elevations.IsGranted(principal, HostElevationCapability.SmbManage, "smb:managed");
    private static IResult ElevationRequired() => Results.Problem(statusCode: 403,
        extensions: new Dictionary<string, object?> { ["problemCode"] = FileServiceProblemCodes.ElevationRequired });
}
