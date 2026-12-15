using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.Firewall;
using RelaxKonOS.Server.Observations;
using static RelaxKonOS.Server.Firewall.FirewallOperationPhase;

namespace RelaxKonOS.Server.Firewall;

internal enum FirewallOperationPhase
{
    Prepared, NotDispatched, Dispatching, Unconfirmed, Committed, Verified, RecoveryRequired, Restoring, Restored
}

internal sealed record FirewallOperationRequest(Guid OperationId, FirewallRuleChange Change, string ReviewId);
internal sealed record FirewallTransition(FirewallOperationPhase Phase, DateTimeOffset At, FirewallChecks? Checks);
internal sealed record FirewallReceipt(Guid OperationId, FirewallOperationPhase Phase, DateTimeOffset UpdatedAt, FirewallChecks? Checks);
internal sealed record FirewallOperation(Guid Id, string Owner, string Request, FirewallRecoveryPlan Plan,
    FirewallTransition[] History)
{
    internal FirewallOperationPhase Phase => History[^1].Phase;
    internal bool Pending => Phase is not (Verified or Restored or NotDispatched);
    internal FirewallReceipt Receipt => new(Id, Phase, History[^1].At, History[^1].Checks);
}

// One HostGlobal database owns one firewall policy. Only protected evidence survives a restart.
internal sealed class FirewallOperationJournal(FirewallReferenceLedger store, IDataProtectionProvider protection,
    TimeProvider clock)
{
    private static string Hash(object value) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    private static string Owner(FirewallReadGrant grant)
    {
        var s = grant.Scope;
        if (s.Policy != ObservationPolicy.Firewall || s.SubjectId == Guid.Empty || s.DeviceId == Guid.Empty ||
            s.WorkspaceId == Guid.Empty || grant.Generation == Guid.Empty || string.IsNullOrWhiteSpace(s.HostId))
            throw new UnauthorizedAccessException();
        return Hash(new { s.HostId, s.SubjectId, s.DeviceId, s.WorkspaceId, s.AppId, grant.Platform });
    }

    private static string Request(FirewallOperationRequest request) => Hash(new { request.Change, request.ReviewId });
    private IDataProtector Protector(Guid id, string owner) =>
        protection.CreateProtector("RelaxKonOS.Firewall.RuleOperation.v1", id.ToString("N"), owner);

    internal async Task<FirewallOperation?> FindAsync(FirewallReadGrant grant, Guid id,
        FirewallOperationRequest? request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var owner = Owner(grant);
        using var db = store.Open(false);
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT owner_hash,request_hash,pending,generation,protected_record
            FROM firewall_rule_operations WHERE operation_id=$id
            """;
        command.Parameters.AddWithValue("$id", id.ToString("N"));
        using var row = await command.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct)) return null;
        if (owner != row.GetString(0)) throw new UnauthorizedAccessException();
        var bytes = Protector(id, owner).Unprotect((byte[])row[4]);
        var entry = JsonSerializer.Deserialize<FirewallOperation>(bytes) ?? throw new InvalidDataException();
        if (entry.Id != id || entry.Owner != owner || entry.Request != row.GetString(1) ||
            entry.History is not { Length: > 0 } || entry.History.Length - 1 != row.GetInt64(3) ||
            entry.Pending != row.GetBoolean(2) || entry.Plan.OperationId != id) throw new InvalidDataException();
        if (request != null && (request.OperationId != id || Request(request) != entry.Request))
            throw new FirewallReviewException("firewall.operation_conflict", 409);
        return entry;
    }

    internal async Task<FirewallOperation> ReserveAsync(FirewallReadGrant grant, FirewallOperationRequest request,
        FirewallRecoveryPlan plan, CancellationToken ct)
    {
        if (request.OperationId == Guid.Empty || plan.OperationId != request.OperationId) throw new InvalidDataException();
        var entry = new FirewallOperation(request.OperationId, Owner(grant), Request(request), plan,
            [new(Prepared, clock.GetUtcNow(), null)]);
        if (!await SaveAsync(entry, ct)) throw new FirewallReviewException("firewall.busy_or_duplicate", 409);
        return entry;
    }

    internal async Task<FirewallOperation> AdvanceAsync(FirewallOperation old, FirewallOperationPhase phase,
        FirewallChecks? checks, CancellationToken ct)
    {
        if ((old.Phase, phase) is not ((Prepared, NotDispatched or Dispatching)
            or (Dispatching, Unconfirmed or Committed or NotDispatched)
            or (Unconfirmed, Committed or NotDispatched)
            or (Committed, Verified or RecoveryRequired or Restoring)
            or (Restoring, Restored or RecoveryRequired)
            or (RecoveryRequired, Verified or Restored)) ||
            phase is Verified or Restored && checks?.Passed != true) throw new InvalidOperationException();
        var next = old with { History = [.. old.History, new(phase, clock.GetUtcNow(), checks)] };
        if (!await SaveAsync(next, ct)) throw new FirewallReviewException("firewall.operation_conflict", 409);
        return next;
    }

    private async Task<bool> SaveAsync(FirewallOperation entry, CancellationToken ct)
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
