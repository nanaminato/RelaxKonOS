using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Firewall;
using RelaxKonOS.Server.Storage;

namespace RelaxKonOS.Server.Firewall;

// These are trusted deployment facts. Session RuleRefs, display names, ports and UFW
// sequence numbers are not durable identities. No native discovery consults this table.
internal sealed record FirewallBinding(string Host, HostPlatformKind Platform, string PolicyScope, string NativeIdentity);
internal sealed record FirewallReferenceTarget(string? RuleRef, FirewallBinding Binding, FirewallNativeState? Current);
internal sealed record FirewallInspection(FirewallChangeEvidence Safety, IReadOnlyList<FirewallReferenceTarget> Targets);
internal sealed record FirewallConsumer(Guid InstallationId, string ApplicationId);
internal sealed record FirewallNativeState(FirewallBinding Binding, string Revision, FirewallRuleSpec Rule, Guid? CreationWitness);
internal sealed record FirewallResponsibility(Guid ReceiptId, FirewallConsumer Initiator, FirewallNativeState? Before,
    FirewallNativeState After, FirewallConsumer[] Consumers, long Generation, bool Drifted);
internal enum FirewallReleaseDecision { Unknown, NotReferenced, Shared, Reused, Drifted, ReviewRemoval }
internal sealed record FirewallReleasePlan(FirewallReleaseDecision Decision, string? Revision, int Remaining);

internal sealed class FirewallReferenceLedger(IConfiguration configuration, IHostEnvironment environment,
    IDataProtectionProvider protection)
{
    private readonly StorageOptions storage = configuration.GetSection("Storage").Get<StorageOptions>() ?? new();

    internal SqliteConnection Open(bool write)
    {
        if (StorageOptions.ResolveProvider(storage.Provider) != "sqlite") throw new InvalidOperationException("Firewall storage unavailable.");
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.GetFullPath(storage.DatabasePath, environment.ContentRootPath),
            Mode = write ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString());
        try { db.Open(); return db; }
        catch { db.Dispose(); throw; }
    }

    internal async Task<bool> HasResponsibilitiesAsync(CancellationToken ct)
    {
        using var db = Open(false);
        using var command = db.CreateCommand();
        command.CommandText = "SELECT 1 FROM firewall_rule_responsibilities LIMIT 1";
        return await command.ExecuteScalarAsync(ct) != null;
    }

    private static string Hash(object value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    private IDataProtector Protector(string key) => protection.CreateProtector("RelaxKonOS.Firewall.Responsibility.v1", key);

    private static void Validate(FirewallBinding binding)
    {
        if (string.IsNullOrWhiteSpace(binding.Host) || !Enum.IsDefined(binding.Platform) ||
            string.IsNullOrWhiteSpace(binding.PolicyScope) || string.IsNullOrWhiteSpace(binding.NativeIdentity))
            throw new InvalidDataException();
    }

    private static void Validate(FirewallConsumer owner)
    {
        if (owner.InstallationId == Guid.Empty || owner.ApplicationId is not { Length: > 0 and <= 128 } ||
            !owner.ApplicationId.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')) throw new InvalidDataException();
    }

    private static void Validate(FirewallResponsibility entry)
    {
        Validate(entry.After.Binding);
        Validate(entry.Initiator);
        if (entry.ReceiptId == Guid.Empty || entry.After.Revision is not { Length: 64 } revision ||
            !revision.All(char.IsAsciiHexDigitUpper) || entry.After.Rule == null || entry.Generation < 0 ||
            entry.Consumers.Length > 4096 || entry.Consumers.Distinct().Count() != entry.Consumers.Length)
            throw new InvalidDataException();
        foreach (var consumer in entry.Consumers) Validate(consumer);
        // Creation must have an independent native witness. Reuse cannot modify or adopt the rule.
        if (entry.Before == null ? entry.After.CreationWitness != entry.ReceiptId : entry.Before != entry.After)
            throw new InvalidDataException();
    }

    internal async Task<FirewallResponsibility?> ReadAsync(FirewallBinding binding, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var db = Open(false);
        return await ReadAsync(db, null, binding, ct);
    }

    private async Task<FirewallResponsibility?> ReadAsync(SqliteConnection db, SqliteTransaction? transaction,
        FirewallBinding binding, CancellationToken ct)
    {
        Validate(binding);
        var key = Hash(binding);
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT receipt_id,generation,protected_record FROM firewall_rule_responsibilities WHERE binding_hash=$key
            """;
        command.Parameters.AddWithValue("$key", key);
        using var row = await command.ExecuteReaderAsync(ct);
        if (!await row.ReadAsync(ct)) return null;
        var entry = JsonSerializer.Deserialize<FirewallResponsibility>(Protector(key).Unprotect((byte[])row[2]))
            ?? throw new InvalidDataException();
        Validate(entry);
        if (entry.After.Binding != binding || entry.ReceiptId.ToString("N") != row.GetString(0) ||
            entry.Generation != row.GetInt64(1)) throw new InvalidDataException();
        return entry;
    }

    // Combine the host's coverage of other deployment sources with one consistent SQLite snapshot.
    // Missing coverage, a lost creation receipt or an unreadable journal must never prove zero references.
    internal async Task<FirewallChangeEvidence?> InspectAsync(FirewallReadGrant grant, FirewallRuleChange change,
        FirewallInspection? inspection, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (inspection == null) return null;
        var safety = inspection.Safety;
        var targets = inspection.Targets;
        var blocked = safety with { ReferenceRevision = null, Referenced = true };
        if (string.IsNullOrWhiteSpace(safety.ReferenceRevision) ||
            targets.Count != (safety.CompanionRef == null ? 1 : 2) || targets[0].RuleRef != change.RuleRef ||
            targets.Count == 2 && (targets[1].RuleRef != safety.CompanionRef || targets[0].Binding == targets[1].Binding))
            return blocked;
        try
        {
            using var db = Open(false);
            using var transaction = db.BeginTransaction(deferred: true);
            var revisions = new List<string> { safety.ReferenceRevision };
            foreach (var target in targets)
            {
                var binding = target.Binding;
                if (binding.Host != grant.Scope.HostId || binding.Platform != grant.Platform ||
                    target.Current != null && target.Current.Binding != binding ||
                    (change.Kind == FirewallRuleChangeKind.Create) != (target.Current == null)) return blocked;
                var entry = await ReadAsync(db, transaction, binding, ct);
                if (entry == null)
                {
                    if (target.Current?.CreationWitness != null) return blocked;
                }
                else if (entry.Consumers.Length > 0 || entry.Drifted || entry.After != target.Current) return blocked;
                revisions.Add(Hash(new { binding, target.Current, entry }));
            }
            transaction.Commit();
            return safety with { ReferenceRevision = Hash(revisions) };
        }
        catch (Exception error) when (error is SqliteException or CryptographicException or InvalidDataException or
            JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ct.ThrowIfCancellationRequested();
            return blocked;
        }
    }

    internal Task<bool> RecordAsync(Guid receiptId, FirewallConsumer owner, FirewallNativeState? before,
        FirewallNativeState after, CancellationToken ct) =>
        SaveAsync(new(receiptId, owner, before, after, [owner], 0, false), ct);

    internal async Task<bool> AddReferenceAsync(FirewallConsumer consumer, FirewallNativeState current,
        string expectedRevision, CancellationToken ct)
    {
        Validate(consumer);
        var entry = await ReadAsync(current.Binding, ct);
        if (entry == null || entry.Drifted || entry.After != current || Revision(entry) != expectedRevision ||
            entry.Consumers.Contains(consumer) || entry.Consumers.Length >= 4096) return false;
        return await SaveAsync(entry with { Consumers = [.. entry.Consumers, consumer],
            Generation = checked(entry.Generation + 1) }, ct);
    }

    internal static string Revision(FirewallResponsibility entry) => Hash(entry);

    internal async Task<FirewallReleasePlan> PreviewReleaseAsync(FirewallBinding binding, FirewallConsumer consumer,
        FirewallNativeState? current, CancellationToken ct)
    {
        Validate(consumer);
        var entry = await ReadAsync(binding, ct);
        return Plan(entry, consumer, current);
    }

    private static FirewallReleasePlan Plan(FirewallResponsibility? entry, FirewallConsumer consumer,
        FirewallNativeState? current)
    {
        if (entry == null) return new(FirewallReleaseDecision.Unknown, null, 0);
        var revision = Revision(entry);
        if (!entry.Consumers.Contains(consumer)) return new(FirewallReleaseDecision.NotReferenced, revision, entry.Consumers.Length);
        var remaining = entry.Consumers.Length - 1;
        var decision = entry.Drifted || current != entry.After ? FirewallReleaseDecision.Drifted :
            remaining > 0 ? FirewallReleaseDecision.Shared :
            entry.Before != null ? FirewallReleaseDecision.Reused : FirewallReleaseDecision.ReviewRemoval;
        return new(decision, revision, remaining);
    }

    // Only withdraws a deployment reference. It never removes a native rule. A last-reference
    // candidate needs another native comparison under the actual mutation lock.
    internal async Task<FirewallReleasePlan?> ReleaseAsync(FirewallBinding binding, FirewallConsumer consumer,
        FirewallNativeState? current, FirewallReleasePlan expected, CancellationToken ct)
    {
        Validate(consumer);
        var entry = await ReadAsync(binding, ct);
        var actual = Plan(entry, consumer, current);
        if (entry == null || actual != expected || !entry.Consumers.Contains(consumer)) return null;
        var next = entry with
        {
            Consumers = entry.Consumers.Where(c => c != consumer).ToArray(),
            Generation = checked(entry.Generation + 1),
            Drifted = actual.Decision == FirewallReleaseDecision.Drifted
        };
        return await SaveAsync(next, ct) ? actual with { Revision = Revision(next) } : null;
    }

    internal async Task<bool> CanReviewRemovalAsync(FirewallNativeState current, string expectedRevision, CancellationToken ct)
    {
        var entry = await ReadAsync(current.Binding, ct);
        return entry is { Before: null, Drifted: false, Consumers.Length: 0 } && entry.After == current &&
            Revision(entry) == expectedRevision;
    }

    private async Task<bool> SaveAsync(FirewallResponsibility entry, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Validate(entry);
        var key = Hash(entry.After.Binding);
        var bytes = Protector(key).Protect(JsonSerializer.SerializeToUtf8Bytes(entry));
        using var db = Open(true);
        using var command = db.CreateCommand();
        command.CommandText = entry.Generation == 0
            ? """
              INSERT INTO firewall_rule_responsibilities(binding_hash,receipt_id,generation,protected_record)
              SELECT $key,$id,$generation,$record WHERE NOT EXISTS(SELECT 1 FROM firewall_rule_operations WHERE pending=1)
              ON CONFLICT DO NOTHING
              """
            : """
              UPDATE firewall_rule_responsibilities SET generation=$generation,protected_record=$record
              WHERE binding_hash=$key AND receipt_id=$id AND generation=$generation-1
                AND NOT EXISTS(SELECT 1 FROM firewall_rule_operations WHERE pending=1)
              """;
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$id", entry.ReceiptId.ToString("N"));
        command.Parameters.AddWithValue("$generation", entry.Generation);
        command.Parameters.AddWithValue("$record", bytes);
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }
}
