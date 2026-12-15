using static RelaxKonOS.Server.WebServer.NativeSiteStage;

namespace RelaxKonOS.Server.WebServer;

// A trusted executor obtains these receipts from protected storage by operation id.
// The original graph revision uses the original physical identity. A replacement can
// have a new identity, so compare against its own post-exchange receipt, not the overlay.
internal sealed record SiteDiskEvidence(string FileHash, string ContentHash, string GraphHash);
internal sealed record SiteRecoveryEvidence(Guid OperationId, NativeSiteProof Snapshot,
    SiteDiskEvidence Current, SiteDiskEvidence? Exchange, SiteDiskEvidence? Compensation,
    bool SecurityVerified, bool Running, bool EntryValid, bool Quiescent,
    SiteReload Reload, string? ReloadGraphHash, bool? RoutesVerified);

internal interface INativeSiteRecovery
{
    // Read only. Require a stable, complete graph, exact instance, target and service evidence.
    // Quiescent excludes outstanding exchange, reload or compensation dispatches.
    Task<SiteRecoveryEvidence?> InspectAsync(Guid operationId, NativeSiteProof proof, NativeSiteStage interruptedAt, CancellationToken ct);
}

internal sealed partial class WebServerOperationStore
{
    private async Task<PersistedOperation> InspectSiteRecoveryAsync(PersistedOperation op, CancellationToken ct)
    {
        var pending = RecoverSiteChange(op);
        if (_siteRecovery == null || pending.SiteChange is not
            { Stage: RecoveryRequired, Proof: { } proof, InterruptedAt: { } stage } checkpoint) return pending;
        SiteRecoveryEvidence? evidence;
        try
        {
            evidence = await _siteRecovery.InspectAsync(op.OperationId, proof, stage, ct);
            ct.ThrowIfCancellationRequested();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException
            or NotSupportedException or TimeoutException or System.Security.Cryptography.CryptographicException
            or System.Text.Json.JsonException)
        {
            ct.ThrowIfCancellationRequested();
            return pending;
        }
        if (evidence is not { SecurityVerified: true, EntryValid: true, Quiescent: true }
            || evidence.OperationId != op.OperationId || evidence.Snapshot != proof || evidence.Running != proof.Running
            || !Hash(evidence.Current.FileHash) || !Hash(evidence.Current.GraphHash)
            || !Hash(proof.OriginalHash) || !Hash(proof.CandidateHash) || proof.OriginalHash == proof.CandidateHash)
            return pending;

        PersistedOperation Finish(NativeSiteStage outcome, NativeSiteCheckpoint final) =>
            WithSiteStage(pending with { SiteChange = final }, outcome);

        var original = new SiteDiskEvidence(proof.FileHash, proof.OriginalHash, proof.GraphHash);
        var confirmed = evidence.Reload == SiteReload.Confirmed && evidence.RoutesVerified == true
            && evidence.ReloadGraphHash == evidence.Current.GraphHash;
        if (stage == Switching && evidence.Exchange == null && evidence.Compensation == null
            && evidence.Current == original)
            return Finish(Rejected, checkpoint with { Switched = false });

        if (evidence.Exchange is not { } applied || applied.ContentHash != proof.CandidateHash
            || !Hash(applied.FileHash) || !Hash(applied.GraphHash)) return pending;
        if (stage is Restoring or RestoredDisk or RestoringService)
        {
            if (evidence.Compensation != evidence.Current || evidence.Current.ContentHash != proof.OriginalHash)
                return pending;
            if (proof.Running && (stage != RestoringService || !confirmed)) return pending;
            return Finish(Restored, checkpoint with { Switched = true });
        }

        if (evidence.Compensation != null || evidence.Current != applied) return pending;
        if (!proof.Running && stage is Switching or Switched)
            return Finish(DiskVerified, checkpoint with { Switched = true, ValidationPassed = true });
        if (proof.Running && stage is Reloading or Reloaded && confirmed)
            return Finish(Verified, checkpoint with
            {
                Switched = true, ValidationPassed = true, ReloadConfirmed = true, ProbePassed = true
            });
        return pending;

        static bool Hash(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitLower);
    }
}
