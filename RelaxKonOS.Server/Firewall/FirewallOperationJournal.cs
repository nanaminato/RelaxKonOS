using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.Firewall;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Storage;
using static RelaxKonOS.Protocol.Firewall.FirewallOperationPhase;

namespace RelaxKonOS.Server.Firewall;

internal sealed record FirewallTransition(FirewallOperationPhase Phase, DateTimeOffset At, FirewallChecks? Checks);
internal sealed record FirewallOperation<TApproval>(Guid Id, string Owner, string Request, FirewallRecoveryPlan<TApproval> Plan,
    FirewallTransition[] History)
{
    internal FirewallOperationPhase Phase => History[^1].Phase;
    internal bool RestorationStarted => History.Any(h => h.Phase == Restoring);
    internal bool Pending => Phase is not (Verified or Restored or NotDispatched);
    internal FirewallReceipt Receipt => new(Id, Phase, History[^1].At, History[^1].Checks is { } checks
        ? new(checks.AllowedPath, checks.DeniedPath, checks.ManagementPath) : null);
}

// One HostGlobal database owns one firewall policy. Only protected evidence survives a restart.
internal sealed class FirewallOperationJournal<TApproval>(FirewallReferenceLedger store, IDataProtectionProvider protection,
    TimeProvider clock) where TApproval : IVerifiedFirewallChange
{
    private static string Hash(object value) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    private static string Owner(FirewallReadGrant grant)
    {
        var s = grant.Scope;
        if (s.Policy != ObservationPolicy.Firewall || s.SubjectId == Guid.Empty || s.DeviceId == Guid.Empty ||
            s.WorkspaceId == Guid.Empty || grant.Generation == Guid.Empty || string.IsNullOrWhiteSpace(s.HostId))
            throw new UnauthorizedAccessException();
        var owner = Hash(new { s.HostId, s.SubjectId, s.DeviceId, s.WorkspaceId, s.AppId, grant.Platform });
        return typeof(TApproval) == typeof(VerifiedFirewallPolicy) ? Hash(new { PolicyOwner = owner }) : owner;
    }

    // A review is consumed exactly once, even if the caller changes the operation ID.
    private static string Request(IFirewallOperationRequest request) => request switch
    {
        FirewallOperationRequest rule when typeof(TApproval) == typeof(VerifiedFirewallChange) =>
            Hash(new { rule.Change, rule.ReviewId }),
        FirewallPolicyRequest policy when typeof(TApproval) == typeof(VerifiedFirewallPolicy) =>
            Hash(new { Policy = policy.Change, policy.ReviewId }),
        _ => throw new InvalidDataException()
    };
    private IDataProtector Protector(Guid id, string owner) =>
        protection.CreateProtector(typeof(TApproval) == typeof(VerifiedFirewallPolicy)
            ? "RelaxKonOS.Firewall.PolicyOperation.v1" : "RelaxKonOS.Firewall.RuleOperation.v1", id.ToString("N"), owner);

    internal async Task<FirewallOperation<TApproval>?> FindAsync(FirewallReadGrant grant, Guid id,
        IFirewallOperationRequest? request, CancellationToken ct) =>
        await ReadAsync(id, Owner(grant), request, ct);

    // Operator-selected host maintenance. No receipt is exported, no user grant is
    // manufactured and neither apply nor rollback may be invoked from this path.
    internal async Task<bool> RecheckRestoredAsync(Guid id, IConditionalFirewallHost<TApproval> host, CancellationToken ct)
    {
        if (id == Guid.Empty) return false;
        using var lease = HostOperationLease.TryEnter("Firewall", id, 200);
        if (lease == null) return false;
        var entry = await ReadAsync(id, null, null, ct);
        if (entry == null || !entry.Pending || entry.Phase is not
            (Dispatching or Unconfirmed or Committed or Restoring or RecoveryRequired)) return false;
        var plan = entry.Plan;
        var receipt = await host.ReadReceiptAsync(plan, ct);
        if (receipt == null || receipt.OperationId != id ||
            string.IsNullOrWhiteSpace(receipt.RecoveryRevision) || receipt.RecoveryRevision != plan.Approved.RecoveryRevision ||
            string.IsNullOrWhiteSpace(receipt.NativeRevision) || receipt.NativeRevision != plan.Approved.NativeRevision)
            return false;
        if (receipt.Outcome == FirewallNativeOutcome.RemovalObserved)
        {
            // A separate, explicitly read-only Windows console verified the
            // original Unknown record and a unique native create/delete pair.
            if (entry.Phase is not (Dispatching or Unconfirmed or Restoring) ||
                plan.Approved is not VerifiedFirewallChange { Change.Kind: FirewallRuleChangeKind.Create } ||
                receipt.CreatedAt is not { } created || receipt.RemovedAt is not { } removed ||
                entry.History.Single(h => h.Phase == Dispatching).At > created ||
                created >= removed || removed > clock.GetUtcNow()) return false;
        }
        else if (receipt.Outcome != FirewallNativeOutcome.Restored) return false;
        var checks = await host.CheckAsync(plan, true, ct);
        if (!checks.Passed || checks.NativeRevision != receipt.NativeRevision) return false;
        if (!entry.RestorationStarted) entry = await AdvanceAsync(entry, Restoring, null, ct);
        await AdvanceAsync(entry, Restored, checks, ct);
        return true;
    }

    private async Task<FirewallOperation<TApproval>?> ReadAsync(Guid id, string? expectedOwner,
        IFirewallOperationRequest? request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var db = store.Open(false);
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT owner_hash,request_hash,pending,generation,protected_record
            FROM firewall_rule_operations WHERE operation_id=$id
            """;
        command.Parameters.AddWithValue("$id", id.ToString("N"));
        using var row = await command.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct)) return null;
        var owner = row.GetString(0);
        if (expectedOwner != null && expectedOwner != owner) throw new UnauthorizedAccessException();
        var bytes = Protector(id, owner).Unprotect((byte[])row[4]);
        var entry = JsonSerializer.Deserialize<FirewallOperation<TApproval>>(bytes) ?? throw new InvalidDataException();
        if (entry.Id != id || entry.Owner != owner || entry.Request != row.GetString(1) ||
            entry.History is not { Length: > 0 } || entry.History.Length - 1 != row.GetInt64(3) ||
            entry.Pending != row.GetBoolean(2) || entry.Plan.OperationId != id) throw new InvalidDataException();
        if (request != null && (request.OperationId != id || Request(request) != entry.Request))
            throw new FirewallReviewException("firewall.operation_conflict", 409);
        return entry;
    }

    internal async Task<FirewallOperation<TApproval>> ReserveAsync(FirewallReadGrant grant, IFirewallOperationRequest request,
        FirewallRecoveryPlan<TApproval> plan, CancellationToken ct)
    {
        if (request.OperationId == Guid.Empty || plan.OperationId != request.OperationId) throw new InvalidDataException();
        var entry = new FirewallOperation<TApproval>(request.OperationId, Owner(grant), Request(request), plan,
            [new(Prepared, clock.GetUtcNow(), null)]);
        if (!await SaveAsync(entry, ct)) throw new FirewallReviewException("firewall.busy_or_duplicate", 409);
        return entry;
    }

    internal async Task<FirewallOperation<TApproval>> AdvanceAsync(FirewallOperation<TApproval> old, FirewallOperationPhase phase,
        FirewallChecks? checks, CancellationToken ct)
    {
        if ((old.Phase, phase) is not ((Prepared, NotDispatched or Dispatching)
            or (Dispatching, Unconfirmed or Committed or NotDispatched or Restoring)
            or (Unconfirmed, Committed or NotDispatched or Restoring)
            or (Committed, Verified or RecoveryRequired or Restoring)
            or (Restoring, Restored or RecoveryRequired)
            or (RecoveryRequired, Verified or Restored or Restoring)) ||
            phase is Restoring or Verified && old.RestorationStarted ||
            phase == Restored && !old.RestorationStarted ||
            phase is Verified or Restored && checks?.Passed != true) throw new InvalidOperationException();
        var next = old with { History = [.. old.History, new(phase, clock.GetUtcNow(), checks)] };
        if (!await SaveAsync(next, ct)) throw new FirewallReviewException("firewall.operation_conflict", 409);
        return next;
    }

    private async Task<bool> SaveAsync(FirewallOperation<TApproval> entry, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var bytes = Protector(entry.Id, entry.Owner).Protect(JsonSerializer.SerializeToUtf8Bytes(entry));
        using var db = store.Open(true);
        using var command = db.CreateCommand();
        command.CommandText = entry.History.Length == 1
            ? """
              INSERT INTO firewall_rule_operations(operation_id,owner_hash,request_hash,pending,generation,protected_record)
              VALUES($id,$owner,$request,$pending,$generation,$record) ON CONFLICT DO NOTHING
              """
            : """
              UPDATE firewall_rule_operations SET generation=$generation,pending=$pending,protected_record=$record
              WHERE operation_id=$id AND owner_hash=$owner AND request_hash=$request AND pending=1 AND generation=$generation-1
              """;
        command.Parameters.AddWithValue("$id", entry.Id.ToString("N"));
        command.Parameters.AddWithValue("$owner", entry.Owner);
        command.Parameters.AddWithValue("$request", entry.Request);
        command.Parameters.AddWithValue("$pending", entry.Pending);
        command.Parameters.AddWithValue("$generation", entry.History.Length - 1);
        command.Parameters.AddWithValue("$record", bytes);
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }
}
