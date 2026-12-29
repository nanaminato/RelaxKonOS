using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.BackupRecovery;
using RelaxKonOS.Server.Stateless;

namespace RelaxKonOS.Server.BackupRecovery;

internal sealed partial class BackupRecoveryManifestStore
{
    private sealed record RemovalRecord(string PlanId, Guid BackupId, Guid ApplicationId, Guid UserId, Guid WorkspaceId,
        string Reference, DateTimeOffset CommittedAt);
    private sealed record Approval(DefinitionBackupRemovalReview Review, string Revision);
    private static readonly IDataProtector Proofs = new EphemeralDataProtectionProvider()
        .CreateProtector("RelaxKonOS.DefinitionBackup.Removal.v1");
    private static readonly RecordRemovalDriver.Selection Selection = new(BackupUninstallSelection.Kind,
        "relaxkonos.application-deployments", "Retire the reviewed definition backup only. Preserve the source application.");
    private readonly HashSet<Guid> _restoring = [];

    private static BackupRecoveryException RemovalConflict() => new(BackupRecoveryProblemCodes.RemovalConflict);

    private bool ValidRemovals() => _ledger.Removals is { } records &&
        records.All(r => RelaxKonOS.Protocol.Browser.BrowserApiRoutes.IsRemovalPlanId(r.PlanId)
            && r.UserId != Guid.Empty && r.WorkspaceId != Guid.Empty && r.BackupId != Guid.Empty
            && r.ApplicationId != Guid.Empty && ValidReference(r.Reference) && r.CommittedAt != default)
        && records.Select(r => r.PlanId).Distinct().Count() == records.Length
        && records.Select(r => r.BackupId).Distinct().Count() == records.Length
        && records.Select(r => r.Reference).Distinct().Count() == records.Length
        && !records.Select(r => r.BackupId).Intersect(_ledger.Entries.Select(e => e.Manifest.BackupId)).Any()
        && !records.Select(r => r.Reference).Intersect(_ledger.Entries.Select(e => e.IdempotencyReference)).Any();

    internal IDisposable ReserveRestore(Guid backupId)
    {
        lock (_gate)
        {
            EnsureAvailable();
            if (!_restoring.Add(backupId)) throw RemovalConflict();
            return new Reservation(this, backupId);
        }
    }

    private sealed class Reservation(BackupRecoveryManifestStore owner, Guid id) : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            lock (owner._gate)
            {
                if (!_disposed) owner._restoring.Remove(id);
                _disposed = true;
            }
        }
    }

    private (BackupManifestEntry Entry, string Revision) Inspect(Guid id, BackupRecoveryObjectStore objects)
    {
        EnsureAvailable();
        CheckCurrent();
        var entry = _ledger.Entries.SingleOrDefault(e => e.Manifest.BackupId == id);
        if (_restoring.Contains(id) || entry?.Manifest.State != BackupRecoveryOperationState.Verified ||
            !objects.Matches(id, entry.EncryptedObjects.Single())) throw RemovalConflict();
        return (entry, RemovalRevision(entry));
    }

    internal DefinitionBackupRemovalReview ReviewRemoval(Guid id, BusinessRemovalScope scope, BackupRecoveryObjectStore objects, bool uninstall = false)
    {
        lock (_gate)
        {
            var (entry, revision) = Inspect(id, objects);
            var review = new DefinitionBackupRemovalReview($"uplan-{Guid.NewGuid():N}", id, entry.Manifest.ApplicationId,
                entry.Manifest.VerifiedAt!.Value, entry.Manifest.Objects.Single().Length, DateTimeOffset.UtcNow.AddMinutes(2), "");
            return review with { Proof = Protector(scope, uninstall).Protect(
                JsonSerializer.Serialize(new Approval(review, revision), Json)) };
        }
    }

    private static IDataProtector Protector(BusinessRemovalScope scope, bool uninstall) =>
        Proofs.CreateProtector(uninstall ? "uninstall" : "immediate").CreateProtector(scope.Binding);

    private static Approval VerifyRemoval(Guid id, BusinessRemovalScope scope, DefinitionBackupRemovalRequest request, bool uninstall)
    {
        if (request is not { Review: { Proof.Length: > 0 and <= 4096 } review } ||
            request.ConfirmedBackupId != id || review.BackupId != id || review.ExpiresAt <= DateTimeOffset.UtcNow)
            throw RemovalConflict();
        Approval? approval;
        try
        {
            approval = JsonSerializer.Deserialize<Approval>(Protector(scope, uninstall).Unprotect(review.Proof), Json);
        }
        catch (Exception error) when (error is CryptographicException or FormatException or JsonException) { throw RemovalConflict(); }
        if (approval?.Review != (review with { Proof = "" })) throw RemovalConflict();
        return approval;
    }

    internal async Task<DefinitionBackupRemovalReceipt> ApplyRemovalAsync(Guid id, BusinessRemovalScope scope,
        DefinitionBackupRemovalRequest request, BackupRecoveryObjectStore objects, Func<bool> authorized, CancellationToken ct)
    {
        var approval = VerifyRemoval(id, scope, request, uninstall: false);
        var review = approval.Review;
        lock (_gate)
        {
            ct.ThrowIfCancellationRequested();
            var (entry, revision) = Inspect(id, objects);
            var obj = entry.EncryptedObjects.Single();
            int Retire()
            {
                if (!objects.Matches(id, obj) || !authorized() || DateTimeOffset.UtcNow >= review.ExpiresAt) return 0;
                ct.ThrowIfCancellationRequested();
                CommitRemoval(review.PlanId, scope, entry);
                return 1;
            }
            if (!RecordRemovalDriver.Execute(review.PlanId, review.ExpiresAt, approval.Revision, revision, 1,
                Retire, authorized, ct, Selection)) throw RemovalConflict();
        }

        // The authorization was committed. Cancellation must not erase its receipt or
        // allow a retry to select another object. Do not drain unrelated retirements.
        await objects.ReconcileAsync(this, CancellationToken.None, id);
        return RemovalReceipt(id, review.PlanId, scope) ?? throw RemovalConflict();
    }

    private void CommitRemoval(string planId, BusinessRemovalScope scope, BackupManifestEntry entry)
    {
        var id = entry.Manifest.BackupId;
        var obj = entry.EncryptedObjects.Single();
        var record = new RemovalRecord(planId, id, entry.Manifest.ApplicationId, scope.UserId,
            scope.WorkspaceId, entry.IdempotencyReference, DateTimeOffset.UtcNow);
        Commit(new Ledger([.. _ledger.Entries.Where(e => e.Manifest.BackupId != id)],
            [.. _ledger.Retirements, new BackupRetirement(id, obj.PathStamp, obj.CiphertextSha256)],
            [.. _ledger.Removals, record]));
    }

    internal DefinitionBackupRemovalReceipt? RemovalReceipt(Guid id, string planId, BusinessRemovalScope scope)
    {
        lock (_gate)
        {
            EnsureAvailable();
            CheckCurrent();
            var record = _ledger.Removals.SingleOrDefault(r => r.PlanId == planId && r.BackupId == id &&
                r.UserId == scope.UserId && r.WorkspaceId == scope.WorkspaceId);
            return record == null ? null : new(record.PlanId, id, record.ApplicationId, record.CommittedAt,
                _ledger.Retirements.Any(x => x.BackupId == id));
        }
    }
}
