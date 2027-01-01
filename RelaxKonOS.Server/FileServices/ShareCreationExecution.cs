using System.Security.Claims;
using Microsoft.AspNetCore.Http.HttpResults;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.FileServices;

internal sealed partial class ShareChangeExecution
{
    private async Task<ShareJournalEntry> ExecuteCreationAsync(HttpContext context, ClaimsPrincipal actor, ObservationScope scope,
        ShareJournalEntry entry, ShareCreationPlan plan)
    {
        var ct = CancellationToken.None;
        var id = entry.Result.OperationId;
        var share = plan.Share;
        var revision = plan.Intent.ExpectedRevision!;
        var fingerprint = plan.Evidence.Fingerprint;
        var pathHash = WindowsSmbOwnershipLedger.PathHash(share.Path);
        var reservation = new WindowsSmbOwnershipRecord(share.Name, share.Name, pathHash, "", true, id, null, id);
        var releaseUnsent = false;
        var state = ShareRecordState.NotRequired;
        var outcome = ShareWriteOutcome.Rejected;
        var verification = ShareVerificationState.Unknown;
        entry = await journal.AdvanceAsync(entry, entry.Result with
        {
            Stage = ShareOperationStage.Dispatching, NativeCommitted = null
        }, ct);

        async Task<bool> Authorized() => scope == await reads.CaptureManagementAsync(context, ct) &&
            Elevated(context.User) &&
            references.ResolveCreation(scope, plan.Intent.ShareRef, revision, plan.Intent.Creation!.DirectoryRef) == plan.Target;

        async Task<ShareWriteOutcome> Dispatch()
        {
            if (ledger == null || !await Authorized()) return ShareWriteOutcome.Rejected;
            if (await reads.CheckCreationAsync(context, scope, plan.Target.Location, revision, plan.Target, ct)
                is not NoContent || !await Authorized()) return ShareWriteOutcome.Conflict;

            // A failure after reservation may leave a durable marker. Never delete or adopt by name.
            state = ShareRecordState.Pending;
            if (!await ledger.TryReserveCreationAsync(share.Name, pathHash, id, ct))
            {
                state = ShareRecordState.NotRequired;
                return ShareWriteOutcome.Conflict;
            }
            if (!await Authorized())
            {
                releaseUnsent = true;
                return ShareWriteOutcome.Rejected;
            }
            var parent = await new WindowsSmbFileServiceProvider(plan.Platform, ledger).ObserveParentAsync(reservation, ct);
            var currentRevision = ShareReferences.CreationRevision(parent, share.Name);
            if (currentRevision != revision)
            {
                // A different valid parent still proves the name is free. A collision,
                // missing evidence or a replaced reservation yields no revision.
                releaseUnsent = currentRevision != null;
                return ShareWriteOutcome.Conflict;
            }
            if (!await Authorized() || await directories.ReadAsync(actor, scope, share.Path, ct) != plan.Target.Directory ||
                await ledger.GetAsync(share.Name, ct) != reservation || !await Authorized())
            {
                releaseUnsent = true;
                return ShareWriteOutcome.Rejected;
            }

            var written = await plan.Platform.CreateShareAsync(share, plan.Evidence, id, ct);
            if (written.Operation.OperationId != id || !written.Operation.Succeeded)
                return ShareWriteOutcome.Unknown;
            return written.Fingerprint == fingerprint ? ShareWriteOutcome.Committed : ShareWriteOutcome.CommittedUnverified;
        }

        try { outcome = await Dispatch(); }
        catch (Exception) { outcome = ShareWriteOutcome.Unknown; }
        if (outcome is ShareWriteOutcome.Committed or ShareWriteOutcome.CommittedUnverified)
        {
            entry = await journal.AdvanceAsync(entry, entry.Result with
                { Stage = ShareOperationStage.NativeCommitted, NativeCommitted = true }, ct);
            try
            {
                var current = await manager.ObserveSharesAsync(ct);
                var after = current.Items.SingleOrDefault(item => item.Resource.ProviderId == "windows.netshare" &&
                    string.Equals(item.Resource.Value.Name, share.Name, StringComparison.OrdinalIgnoreCase));
                var directory = await directories.ReadAsync(actor, scope, share.Path, ct);
                verification = outcome == ShareWriteOutcome.Committed && current.Summary.Outcome == ObservationOutcome.Complete &&
                    after is { Ownership: ShareOwnershipEvidence.Pending, Resource.Value.Managed: false } &&
                    after.Resource.Value.Name == share.Name && after.Resource.Value.Path == share.Path &&
                    after.Resource.Revision == fingerprint && directory == plan.Target.Directory &&
                    await ledger!.GetAsync(share.Name, ct) == reservation
                    ? ShareVerificationState.ConfigurationOnly : ShareVerificationState.Failed;
            }
            catch (Exception) { verification = ShareVerificationState.Unknown; }
        }
        return await FinishAsync(actor, entry, "share-create", reservation, fingerprint, state, outcome, verification, releaseUnsent);
    }
}
