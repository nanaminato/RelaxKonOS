using System.Security.Cryptography;
using System.Text;
using RelaxKonOS.Server.WebServer.Native;
using RelaxKonOS.Protocol.WebServers;

namespace RelaxKonOS.Server.WebServer;

internal enum NativeSiteStage
{
    Preparing, Switching, Switched, Reloading, Reloaded, Restoring, RestoredDisk, RestoringService,
    Rejected, ValidationFailed, Conflict, Verified, DiskVerified, Restored, RecoveryRequired
}

// Only digests go into the ordinary journal. The executor holds the protected snapshot under
// the operation id, including ACLs, owner, attributes and the original file contents.
internal sealed record NativeSiteProof(string FileHash, string OriginalHash, string CandidateHash,
    string GraphHash, bool Running)
{
    private static string Hash(ReadOnlySpan<byte> input) => Convert.ToHexStringLower(SHA256.HashData(input));
    internal static NativeSiteProof From(NginxPlannedChange plan) =>
        new(Hash(Encoding.UTF8.GetBytes(plan.Patch.Origin.Identity)), Hash(plan.Patch.Origin.Syntax.Source.Span),
            Hash(plan.Patch.Candidate.Span), plan.GraphRevision, plan.Preview.RequiresReload);

    internal bool IsCandidate(ReadOnlySpan<byte> bytes) => CandidateHash == Hash(bytes);
    internal bool Matches(NginxFileImage image) => FileHash == Hash(Encoding.UTF8.GetBytes(image.Identity))
        && OriginalHash == Hash(image.Bytes);
}
internal sealed record NativeSiteCheckpoint(string RequestHash, NativeSiteStage Stage,
    NativeSiteProof? Proof = null, NativeSiteStage? InterruptedAt = null,
    bool? Switched = null, bool? ValidationPassed = null, bool? ReloadConfirmed = null, bool? ProbePassed = null);

internal sealed partial class WebServerOperationStore
{
    // A session-scoped reference cannot serve as a host-wide lock key. Serialize native changes
    // against all writers until independent instance identities can be proved after recovery.
    private bool HasActiveSiteChange() => _operations.Values.Any(op =>
        op is { SiteChange: not null, State: WebServerOperationState.Running });

    private static PersistedOperation RecoverSiteChange(PersistedOperation op) => op.SiteChange!.Stage switch
    {
        NativeSiteStage.Preparing => WithSiteStage(op, NativeSiteStage.Rejected),
        NativeSiteStage.RecoveryRequired => op,
        _ => WithSiteStage(op, NativeSiteStage.RecoveryRequired)
    };

    private static WebServerOperationState SiteState(NativeSiteStage stage) => stage switch
    {
        NativeSiteStage.DiskVerified or NativeSiteStage.Verified => WebServerOperationState.Succeeded,
        NativeSiteStage.Rejected or NativeSiteStage.ValidationFailed or NativeSiteStage.Conflict or NativeSiteStage.Restored => WebServerOperationState.Failed,
        _ => WebServerOperationState.Running
    };

    private static PersistedOperation WithSiteStage(PersistedOperation op, NativeSiteStage stage)
    {
        var state = SiteState(stage);
        var code = stage switch
        {
            NativeSiteStage.Rejected => "nginx.rejected",
            NativeSiteStage.ValidationFailed => "nginx.validation_failed",
            NativeSiteStage.Conflict => "nginx.changed",
            NativeSiteStage.Restored => "nginx.restored",
            NativeSiteStage.RecoveryRequired => "nginx.recovery_required",
            _ => ""
        };
        var checkpoint = op.SiteChange!;
        return op with
        {
            Stage = "site-" + stage.ToString().ToLowerInvariant(), State = state, ProblemCode = code,
            CompletedAt = state == WebServerOperationState.Running ? null : DateTimeOffset.UtcNow,
            SiteChange = checkpoint with { Stage = stage,
                InterruptedAt = stage == NativeSiteStage.RecoveryRequired ? checkpoint.Stage : null }
        };
    }

    internal async Task<NativeSiteCheckpoint?> ReadSiteChangeAsync(Guid id, string actor, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            RequireReady();
            return _operations.TryGetValue(id, out var op) && op.Actor == actor ? op.SiteChange : null;
        }
        finally { _gate.Release(); }
    }

    private async Task PersistSiteAsync(PersistedOperation operation)
    {
        _operations[operation.OperationId] = operation;
        try { await SaveAsync(CancellationToken.None); }
        catch
        {
            // The file and the journal may disagree. Suppress even in-memory success until
            // startup has replayed the durable ledger to the journal.
            _ready = false;
            throw;
        }
    }

    private async Task<NativeSiteCheckpoint?> ExistingSiteAsync(Guid id, string actor, string instance,
        string requestHash, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            RequireReady();
            return ExistingSite(id, actor, instance, requestHash);
        }
        finally { _gate.Release(); }
    }

    private NativeSiteCheckpoint? ExistingSite(Guid id, string actor, string instance, string requestHash)
    {
        if (!_operations.TryGetValue(id, out var op)) return null;
        if (op.Actor != actor || op.InstanceId != instance || op.SiteChange?.RequestHash != requestHash)
            throw new InvalidOperationException("nginx.operation_conflict");
        return op.SiteChange;
    }

    private async Task<NativeSiteCheckpoint?> AdmitSiteAsync(Guid id, string actor, string instance,
        string requestHash, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            RequireReady();
            if (ExistingSite(id, actor, instance, requestHash) is { } prior) return prior;
            if (_operations.Values.Any(item => item.State is WebServerOperationState.Queued or WebServerOperationState.Running
                || item.ProblemCode is NativeRecoveryRequired or IntegrationCleanupRequired))
                throw new InvalidOperationException("nginx.busy");
            var key = $"native-site:{id:N}";
            _byIdempotency.Add(key, id);
            await PersistSiteAsync(new(id, key, instance, "native-site", actor, WebServerOperationState.Running,
                "site-preparing", "", null, DateTimeOffset.UtcNow, null,
                SiteChange: new(requestHash, NativeSiteStage.Preparing)));
            return null;
        }
        finally { _gate.Release(); }
    }

    private async Task<NativeSiteCheckpoint> RecordSiteAsync(Guid id, NativeSiteStage stage, NativeSiteProof? proof = null,
        bool? validation = null, bool? reload = null, bool? probe = null)
    {
        await _gate.WaitAsync(CancellationToken.None);
        try
        {
            RequireReady();
            var op = _operations[id];
            if (op.State != WebServerOperationState.Running || op.SiteChange == null)
                throw new InvalidOperationException("nginx.operation_conflict");
            var prior = op.SiteChange;
            op = op with
            {
                SiteChange = prior with
                {
                    Proof = proof ?? prior.Proof,
                    Switched = stage switch
                    {
                        NativeSiteStage.Switched => true,
                        NativeSiteStage.Rejected or NativeSiteStage.ValidationFailed or NativeSiteStage.Conflict => false,
                        _ => prior.Switched
                    },
                    ValidationPassed = validation ?? prior.ValidationPassed,
                    ReloadConfirmed = reload ?? prior.ReloadConfirmed,
                    ProbePassed = probe ?? prior.ProbePassed
                }
            };
            var updated = WithSiteStage(op, stage);
            await PersistSiteAsync(updated);
            return updated.SiteChange!;
        }
        finally { _gate.Release(); }
    }
}
