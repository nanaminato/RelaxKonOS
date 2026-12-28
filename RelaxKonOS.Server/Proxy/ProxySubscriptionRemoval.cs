using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Storage;

namespace RelaxKonOS.Server.Proxy;

// Only the subscription row is selected. Configuration files, profiles, prior
// scheduler receipts, policy grants and protection keys have separate owners.
public sealed partial class ProxyRecordRemoval(IHostEnvironment environment, IOptions<StorageOptions> storage,
    ProxyOperationStore operations)
{
    private sealed record Approval(SubscriptionRemovalReview Review, string Revision);
    private sealed record Snapshot(Guid ProfileId, bool Missing, string Revision);
    private static readonly IDataProtector Proofs = new EphemeralDataProtectionProvider()
        .CreateProtector("RelaxKonOS.Proxy.SubscriptionRemoval.v1");

    private SqliteConnection Open(bool write)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(environment.ContentRootPath, storage.Value.DatabasePath),
            Mode = write ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadOnly,
            Pooling = false, DefaultTimeout = 3
        }.ToString());
        try
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "PRAGMA trusted_schema=OFF;";
            command.ExecuteNonQuery();
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    internal IReadOnlyList<OrphanedProxySubscription> Orphans()
    {
        using var db = Open(false);
        using var select = db.CreateCommand();
        select.CommandText = """
            SELECT s.subscription_id,s.profile_id FROM proxy_subscriptions s
            WHERE NOT EXISTS (SELECT 1 FROM proxy_profiles p WHERE p.profile_id=s.profile_id COLLATE NOCASE)
            ORDER BY s.subscription_id
            """;
        using var rows = select.ExecuteReader();
        var items = new List<OrphanedProxySubscription>();
        while (rows.Read()) items.Add(new(rows.GetGuid(0), rows.GetGuid(1)));
        return items;
    }

    internal Task<SubscriptionRemovalReview?> ReviewAsync(Guid id, string scope, CancellationToken ct) =>
        operations.WithIdlePublicationAsync<SubscriptionRemovalReview>(() =>
        {
            using var db = Open(false);
            using var tx = db.BeginTransaction(deferred: true);
            if (Inspect(tx, id) is not { } current) return null;
            var review = new SubscriptionRemovalReview($"uplan-{Guid.NewGuid():N}", id, current.ProfileId,
                current.Missing, DateTimeOffset.UtcNow.AddMinutes(2), "");
            var proof = Proofs.CreateProtector(scope).Protect(JsonSerializer.Serialize(new Approval(review, current.Revision)));
            return review with { Proof = proof };
        }, ct);

    internal async Task<SubscriptionRemovalReceipt?> ApplyAsync(Guid id, string scope, Guid actor,
        SubscriptionRemovalRequest request, Func<bool> authorized, CancellationToken ct)
    {
        var selection = VerifySubscription(id, scope, request);
        if (selection == null) return null;
        return await operations.WithIdlePublicationAsync<SubscriptionRemovalReceipt>(() =>
        {
            using var db = Open(true);
            using var tx = db.BeginTransaction(deferred: false);
            var receipt = RemoveSubscription(tx, selection, actor, authorized, ct);
            if (receipt == null) return null;
            tx.Commit();
            return receipt;
        }, ct);
    }

    internal static ProxyRemovalSelection? VerifySubscription(Guid id, string scope, SubscriptionRemovalRequest request)
    {
        if (request is not { Review: { Proof.Length: > 0 and <= 2048 } review } ||
            request.ConfirmedSubscriptionId != id || review.SubscriptionId != id ||
            review.ExpiresAt <= DateTimeOffset.UtcNow) return null;
        Approval? approval;
        try
        {
            approval = JsonSerializer.Deserialize<Approval>(Proofs.CreateProtector(scope).Unprotect(review.Proof));
        }
        catch (Exception e) when (e is CryptographicException or JsonException or FormatException) { return null; }
        if (approval == null || approval.Review != (review with { Proof = "" })) return null;
        return new(review.PlanId, RecordRemovalDriver.Subscription.Target, id, approval.Revision, review.ExpiresAt);
    }

    internal static SubscriptionRemovalReceipt? RemoveSubscription(SqliteTransaction tx, ProxyRemovalSelection selection,
        Guid actor, Func<bool> authorized, CancellationToken ct)
    {
        var id = selection.RecordId;
        if (actor == Guid.Empty || selection.DataId != RecordRemovalDriver.Subscription.Target ||
            !RelaxKonOS.Protocol.Browser.BrowserApiRoutes.IsRemovalPlanId(selection.PlanId) ||
            Inspect(tx, id) is not { } current) return null;
        var receipt = new SubscriptionRemovalReceipt(selection.PlanId, id, current.ProfileId, current.Missing, DateTimeOffset.UtcNow);
        int Delete()
        {
            using var remove = tx.Connection!.CreateCommand();
            remove.Transaction = tx;
            remove.CommandText = "DELETE FROM proxy_subscriptions WHERE subscription_id=$id";
            remove.Parameters.AddWithValue("$id", id.ToString("D"));
            return remove.ExecuteNonQuery();
        }
        if (!RecordRemovalDriver.Execute(selection.PlanId, selection.ExpiresAt, selection.Revision, current.Revision,
            1, Delete, authorized, ct, RecordRemovalDriver.Subscription)) return null;

        // Same atomic commit as the row deletion. The operation ID can be
        // queried after a lost response or a restart without replaying it.
        using var save = tx.Connection!.CreateCommand();
        save.Transaction = tx;
        save.CommandText = """
            CREATE TABLE IF NOT EXISTS proxy_subscription_removal_receipts (
                plan_id TEXT PRIMARY KEY NOT NULL, subscription_id TEXT NOT NULL UNIQUE,
                profile_id TEXT NOT NULL, profile_missing INTEGER NOT NULL CHECK(profile_missing IN (0,1)),
                actor_id TEXT NOT NULL, removed_at TEXT NOT NULL) STRICT;
            """;
        save.ExecuteNonQuery();
        save.CommandText = """
            INSERT INTO proxy_subscription_removal_receipts
                (plan_id,subscription_id,profile_id,profile_missing,actor_id,removed_at)
            VALUES ($plan,$id,$profile,$missing,$actor,$now)
            """;
        save.Parameters.AddWithValue("$plan", receipt.PlanId);
        save.Parameters.AddWithValue("$id", receipt.SubscriptionId.ToString("D"));
        save.Parameters.AddWithValue("$profile", receipt.ProfileId.ToString("D"));
        save.Parameters.AddWithValue("$missing", receipt.ProfileMissing);
        save.Parameters.AddWithValue("$actor", actor.ToString("D"));
        save.Parameters.AddWithValue("$now", receipt.RemovedAt.ToString("O"));
        if (save.ExecuteNonQuery() != 1 || !authorized() || selection.ExpiresAt <= DateTimeOffset.UtcNow ||
            SubscriptionSchedule.Read().Contains(id)) return null;
        ct.ThrowIfCancellationRequested();
        return receipt;
    }

    internal SubscriptionRemovalReceipt? Find(string planId)
    {
        if (planId.Length != 38 || !planId.StartsWith("uplan-", StringComparison.Ordinal) ||
            !Guid.TryParseExact(planId.AsSpan(6), "N", out _)) return null;
        using var db = Open(false);
        using var select = db.CreateCommand();
        select.CommandText = "SELECT 1 FROM sqlite_schema WHERE type='table' AND name='proxy_subscription_removal_receipts'";
        if (select.ExecuteScalar() == null) return null;
        select.CommandText = """
            SELECT subscription_id,profile_id,profile_missing,removed_at
            FROM proxy_subscription_removal_receipts WHERE plan_id=$plan
            """;
        select.Parameters.AddWithValue("$plan", planId);
        using var row = select.ExecuteReader();
        return row.Read() ? new(planId, row.GetGuid(0), row.GetGuid(1), row.GetBoolean(2),
            DateTimeOffset.ParseExact(row.GetString(3), "O", System.Globalization.CultureInfo.InvariantCulture)) : null;
    }

    private static HashSet<string>? InspectTables(SqliteCommand query, string target, string receipts)
    {
        query.CommandText = """
            SELECT name, type FROM pragma_table_list WHERE schema='main' AND name COLLATE NOCASE IN
                ('proxy_subscriptions','proxy_profiles','proxy_profile_publication','p4_task_claims','proxy_subscription_removal_receipts','proxy_profile_removal_receipts')
            """;
        var tables = new HashSet<string>(StringComparer.Ordinal);
        using (var rows = query.ExecuteReader())
        {
            while (rows.Read())
            {
                var name = rows.GetString(0);
                if (rows.GetString(1) != "table" || name != name.ToLowerInvariant()) return null;
                tables.Add(name);
            }
        }
        if (!tables.IsSupersetOf(["proxy_subscriptions", "proxy_profiles", "proxy_profile_publication"])) return null;
        query.CommandText = """
            SELECT 1 FROM sqlite_schema WHERE type='trigger' AND tbl_name COLLATE NOCASE IN ($target,$receipts)
            UNION ALL
            SELECT 1 FROM pragma_table_list t JOIN pragma_foreign_key_list(t.name) fk
            WHERE t.schema='main' AND t.type='table' AND fk."table" COLLATE NOCASE IN ($target,$receipts)
            LIMIT 1
            """;
        query.Parameters.AddWithValue("$target", target);
        query.Parameters.AddWithValue("$receipts", receipts);
        return query.ExecuteScalar() == null ? tables : null;
    }

    private static Snapshot? Inspect(SqliteTransaction tx, Guid id)
    {
        if (id == Guid.Empty || SubscriptionSchedule.Read().Contains(id)) return null;
        using var query = tx.Connection!.CreateCommand();
        query.Transaction = tx;
        var tables = InspectTables(query, "proxy_subscriptions", "proxy_subscription_removal_receipts");
        if (tables == null) return null;
        var key = id.ToString("D");
        query.Parameters.AddWithValue("$id", key);
        if (tables.Contains("p4_task_claims"))
        {
            query.CommandText = """
                SELECT 1 FROM p4_task_claims WHERE TaskId=$id COLLATE NOCASE
                    AND (State IS NULL OR State COLLATE BINARY NOT IN ('Completed','Failed')) LIMIT 1
                """;
            if (query.ExecuteScalar() != null) return null;
        }

        // Bind all persisted subscription fields, including encrypted source bytes,
        // without unprotecting them. An absent profile is an explicit review state.
        query.CommandText = """
            SELECT p.profile_id AS linked_profile_id, p.revision, p.created_at, p.updated_at, p.name, p.engine_id, s.*
            FROM proxy_subscriptions s LEFT JOIN proxy_profiles p ON p.profile_id=s.profile_id COLLATE NOCASE
            WHERE s.subscription_id=$id COLLATE NOCASE
              AND s.pending_draft_operation_id IS NULL AND s.pending_draft_identity IS NULL
              AND s.pending_draft_previous_identity IS NULL AND s.pending_draft_retrieved_at IS NULL
              AND s.pending_draft_abandoning IS 0 AND (p.profile_id IS NULL OR p.is_active IS 0)
              AND NOT EXISTS (SELECT 1 FROM proxy_profile_publication
                  WHERE profile_id=s.profile_id COLLATE NOCASE)
            """;
        using var row = query.ExecuteReader();
        if (!row.Read() || row.GetString(row.GetOrdinal("subscription_id")) != key) return null;
        var profile = row.GetGuid(row.GetOrdinal("profile_id"));
        var missing = row.IsDBNull(0);
        if (profile == Guid.Empty || !missing && row.GetGuid(0) != profile) return null;
        var values = new object[row.FieldCount];
        row.GetValues(values);
        if (row.Read()) return null;
        var revision = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(values)));
        return new(profile, missing, revision);
    }
}
