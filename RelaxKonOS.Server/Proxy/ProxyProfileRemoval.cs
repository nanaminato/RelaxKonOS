using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Server.Stateless;

namespace RelaxKonOS.Server.Proxy;

// The selected resource is the profile record. Stored YAML and engine state
// are independent of this plan and never enter the proof or the receipt.
public sealed partial class ProxyRecordRemoval
{
    private sealed record ProfileApproval(ProfileRemovalReview Review, string Digest);
    private sealed record ProfileSnapshot(string Name, long Revision, string Digest);
    private static readonly IDataProtector ProfileProofs = new EphemeralDataProtectionProvider()
        .CreateProtector("RelaxKonOS.Proxy.ProfileRemoval.v1");

    // Compensation only for the exact unmodified row created by this failed
    // import. Leave an adopted draft for explicit review.
    internal Task RollbackImportAsync(ProxyProfileDto draft) =>
        operations.WithIdlePublicationAsync<ProxyProfileDto>(() =>
        {
            using var db = Open(true);
            using var tx = db.BeginTransaction(deferred: false);
            if (InspectProfile(tx, draft.Id) is not { Revision: 1 } current ||
                draft.IsActive || draft.Revision != 1 || current.Name != draft.Name) return null;
            using var remove = db.CreateCommand();
            remove.Transaction = tx;
            remove.CommandText = """
                DELETE FROM proxy_profiles WHERE profile_id=$id AND engine_id=$engine
                    AND created_at=$created AND updated_at=$created
                """;
            remove.Parameters.AddWithValue("$id", draft.Id.ToString("D"));
            remove.Parameters.AddWithValue("$engine", draft.EngineId);
            remove.Parameters.AddWithValue("$created", draft.CreatedAt.ToString("O"));
            if (remove.ExecuteNonQuery() != 1) return null;
            tx.Commit();
            return draft;
        }, CancellationToken.None);

    internal Task<ProfileRemovalReview?> ReviewProfileAsync(Guid id, string scope, CancellationToken ct) =>
        operations.WithIdlePublicationAsync<ProfileRemovalReview>(() =>
        {
            using var db = Open(false);
            using var tx = db.BeginTransaction(deferred: true);
            if (InspectProfile(tx, id) is not { } current) return null;
            var review = new ProfileRemovalReview($"uplan-{Guid.NewGuid():N}", id, current.Name,
                current.Revision, DateTimeOffset.UtcNow.AddMinutes(2), "");
            var proof = ProfileProofs.CreateProtector(scope).Protect(JsonSerializer.Serialize(new ProfileApproval(review, current.Digest)));
            return review with { Proof = proof };
        }, ct);

    internal async Task<ProfileRemovalReceipt?> ApplyProfileAsync(Guid id, string scope, Guid actor,
        ProfileRemovalRequest request, Func<bool> authorized, CancellationToken ct)
    {
        var selection = VerifyProfile(id, scope, request);
        if (selection == null) return null;
        return await operations.WithIdlePublicationAsync<ProfileRemovalReceipt>(() =>
        {
            using var db = Open(true);
            using var tx = db.BeginTransaction(deferred: false);
            var receipt = RemoveProfile(tx, selection, actor, authorized, ct);
            if (receipt == null) return null;
            tx.Commit();
            return receipt;
        }, ct);
    }

    internal static ProxyRemovalSelection? VerifyProfile(Guid id, string scope, ProfileRemovalRequest request)
    {
        if (request is not { Review: { Proof.Length: > 0 and <= 4096 } review } ||
            request.ConfirmedProfileId != id || review.ProfileId != id ||
            review.ExpiresAt <= DateTimeOffset.UtcNow) return null;
        ProfileApproval? approval;
        try
        {
            approval = JsonSerializer.Deserialize<ProfileApproval>(ProfileProofs.CreateProtector(scope).Unprotect(review.Proof));
        }
        catch (Exception e) when (e is CryptographicException or JsonException or FormatException) { return null; }
        if (approval == null || approval.Review != (review with { Proof = "" })) return null;
        return new(review.PlanId, RecordRemovalDriver.Profile.Target, id, approval.Digest, review.ExpiresAt);
    }

    internal static ProfileRemovalReceipt? RemoveProfile(SqliteTransaction tx, ProxyRemovalSelection selection,
        Guid actor, Func<bool> authorized, CancellationToken ct)
    {
        var id = selection.RecordId;
        if (actor == Guid.Empty || selection.DataId != RecordRemovalDriver.Profile.Target ||
            !RelaxKonOS.Protocol.Browser.BrowserApiRoutes.IsRemovalPlanId(selection.PlanId) ||
            InspectProfile(tx, id) is not { } current) return null;
        var receipt = new ProfileRemovalReceipt(selection.PlanId, id, current.Revision, DateTimeOffset.UtcNow);
        int Delete()
        {
            using var remove = tx.Connection!.CreateCommand();
            remove.Transaction = tx;
            remove.CommandText = "DELETE FROM proxy_profiles WHERE profile_id=$id";
            remove.Parameters.AddWithValue("$id", id.ToString("D"));
            return remove.ExecuteNonQuery();
        }
        if (!RecordRemovalDriver.Execute(selection.PlanId, selection.ExpiresAt, selection.Revision, current.Digest,
            1, Delete, authorized, ct, RecordRemovalDriver.Profile)) return null;

        using var save = tx.Connection!.CreateCommand();
        save.Transaction = tx;
        save.CommandText = """
            CREATE TABLE IF NOT EXISTS proxy_profile_removal_receipts (
                plan_id TEXT PRIMARY KEY NOT NULL, profile_id TEXT NOT NULL UNIQUE,
                revision INTEGER NOT NULL CHECK(revision>0), actor_id TEXT NOT NULL,
                removed_at TEXT NOT NULL) STRICT;
            """;
        save.ExecuteNonQuery();
        save.CommandText = """
            INSERT INTO proxy_profile_removal_receipts (plan_id,profile_id,revision,actor_id,removed_at)
            VALUES ($plan,$profile,$revision,$actor,$now)
            """;
        save.Parameters.AddWithValue("$plan", receipt.PlanId);
        save.Parameters.AddWithValue("$profile", receipt.ProfileId.ToString("D"));
        save.Parameters.AddWithValue("$revision", receipt.Revision);
        save.Parameters.AddWithValue("$actor", actor.ToString("D"));
        save.Parameters.AddWithValue("$now", receipt.RemovedAt.ToString("O"));
        if (save.ExecuteNonQuery() != 1 || !authorized() || selection.ExpiresAt <= DateTimeOffset.UtcNow) return null;
        ct.ThrowIfCancellationRequested();
        return receipt;
    }

    internal ProfileRemovalReceipt? FindProfile(string planId)
    {
        if (planId.Length != 38 || !planId.StartsWith("uplan-", StringComparison.Ordinal) ||
            !Guid.TryParseExact(planId.AsSpan(6), "N", out _)) return null;
        using var db = Open(false);
        using var select = db.CreateCommand();
        select.CommandText = "SELECT 1 FROM sqlite_schema WHERE type='table' AND name='proxy_profile_removal_receipts'";
        if (select.ExecuteScalar() == null) return null;
        select.CommandText = """
            SELECT profile_id,revision,removed_at
            FROM proxy_profile_removal_receipts WHERE plan_id=$plan
            """;
        select.Parameters.AddWithValue("$plan", planId);
        using var row = select.ExecuteReader();
        return row.Read() ? new(planId, row.GetGuid(0), row.GetInt64(1),
            DateTimeOffset.ParseExact(row.GetString(2), "O", System.Globalization.CultureInfo.InvariantCulture)) : null;
    }

    private static ProfileSnapshot? InspectProfile(SqliteTransaction tx, Guid id)
    {
        if (id == Guid.Empty) return null;
        using var query = tx.Connection!.CreateCommand();
        query.Transaction = tx;
        if (InspectTables(query, "proxy_profiles", "proxy_profile_removal_receipts") == null) return null;
        var key = id.ToString("D");
        query.Parameters.AddWithValue("$id", key);
        query.CommandText = """
            SELECT p.* FROM proxy_profiles p
            WHERE p.profile_id=$id COLLATE NOCASE
              AND NOT EXISTS (SELECT 1 FROM proxy_subscriptions WHERE profile_id=$id COLLATE NOCASE)
              AND NOT EXISTS (SELECT 1 FROM proxy_profile_publication WHERE profile_id=$id COLLATE NOCASE)
            """;
        using var row = query.ExecuteReader();
        if (!row.Read() || row["profile_id"] is not string profile || profile != key ||
            row["engine_id"] is not Mihomo.MihomoEngine.Id || row["is_active"] is not 0L ||
            row["revision"] is not long revision || revision < 1 ||
            row["name"] is not string name || string.IsNullOrWhiteSpace(name) || name.Length > 128) return null;
        var values = new object[row.FieldCount];
        row.GetValues(values);
        if (row.Read()) return null;
        return new(name, revision, Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(values))));
    }
}
