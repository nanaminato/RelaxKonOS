using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.ProxyServer;
using RelaxKonOS.Server.ProxyServer;
using RelaxKonOS.Server.Storage.Sqlite;

namespace RelaxKonOS.Server.Stateless;

internal static class InboundRemovalReceipts
{
    private const string Schema = """
        CREATE TABLE inbound_removal_receipts (
            plan_id TEXT PRIMARY KEY, kind INTEGER NOT NULL CHECK(kind IN (1,2)), record_id TEXT NOT NULL, user_id TEXT NOT NULL, workspace_id TEXT NOT NULL
        ) STRICT
        """;

    private const string SubscriptionSchema = """
        CREATE TABLE inbound_subscription_removal_receipts (
            plan_id TEXT PRIMARY KEY, subscription_id TEXT NOT NULL, user_id TEXT NOT NULL, workspace_id TEXT NOT NULL
        ) STRICT
        """;

    private static bool SubscriptionTableExists(RelaxKonOsDbContext db)
    {
        var definitions = db.Database.SqlQueryRaw<string>("""
            SELECT sql AS Value FROM main.sqlite_schema WHERE name COLLATE NOCASE='inbound_subscription_removal_receipts'
            """).ToArray();
        if (definitions.Length == 0) return false;
        if (definitions is not [SubscriptionSchema]) throw new InvalidDataException();
        return true;
    }

    private static bool Exists(RelaxKonOsDbContext db)
    {
        var definitions = db.Database.SqlQueryRaw<string>("""
            SELECT sql AS Value FROM main.sqlite_schema WHERE name COLLATE NOCASE='inbound_removal_receipts'
            """).ToArray();
        if (definitions.Length == 0) return false;
        if (definitions is not [Schema]) throw new InvalidDataException();
        return true;
    }

    internal static bool Unused(RelaxKonOsDbContext db, string plan) =>
        (!Exists(db) || !db.Database.SqlQuery<int>($"""
            SELECT 1 AS Value FROM main.inbound_removal_receipts WHERE plan_id={plan}
            """).Any()) && (!SubscriptionTableExists(db) || !db.Database.SqlQuery<int>($"""
            SELECT 1 AS Value FROM main.inbound_subscription_removal_receipts WHERE plan_id={plan}
            """).Any());

    // Stage the receipt inside the same transaction as grant consumption.
    // The caller rolls back both records if the encrypted file commit fails.
    internal static bool Stage(RelaxKonOsDbContext db, BusinessUninstall.Grant grant)
    {
        if (grant.Inbound!.Kind == InboundRecordKind.Subscription)
        {
            if (!SubscriptionTableExists(db)) db.Database.ExecuteSqlRaw(SubscriptionSchema);
            return SubscriptionTableExists(db) && db.Database.ExecuteSqlInterpolated($"""
                INSERT INTO main.inbound_subscription_removal_receipts VALUES
                    ({grant.PlanId},{grant.Inbound.RecordId},{grant.Scope.UserId},{grant.Scope.WorkspaceId})
                """) == 1;
        }
        if (!Exists(db)) db.Database.ExecuteSqlRaw(Schema);
        return Exists(db) && db.Database.ExecuteSqlInterpolated($"""
            INSERT INTO main.inbound_removal_receipts VALUES
                ({grant.PlanId},{(int)grant.Inbound!.Kind},{grant.Inbound.RecordId},{grant.Scope.UserId},{grant.Scope.WorkspaceId})
            """) == 1;
    }

    internal static InboundCredentialReceipt? Find(RelaxKonOsDbContext db, BusinessRemovalScope owner, string plan)
    {
        if (!Exists(db)) return null;
        return db.Database.SqlQuery<InboundCredentialReceipt>($"""
            SELECT plan_id AS PlanId, record_id AS CredentialId
            FROM main.inbound_removal_receipts WHERE kind={(int)InboundRecordKind.Credential} AND plan_id={plan} AND user_id={owner.UserId}
                AND workspace_id={owner.WorkspaceId}
            """).SingleOrDefault();
    }

    internal static InboundSubscriptionReceipt? FindSubscription(RelaxKonOsDbContext db, BusinessRemovalScope owner, string plan)
    {
        if (!SubscriptionTableExists(db)) return null;
        return db.Database.SqlQuery<InboundSubscriptionReceipt>($"""
            SELECT plan_id AS PlanId, subscription_id AS SubscriptionId
            FROM main.inbound_subscription_removal_receipts WHERE plan_id={plan} AND user_id={owner.UserId}
                AND workspace_id={owner.WorkspaceId}
            """).SingleOrDefault();
    }

    internal static InboundPrincipalReceipt? FindPrincipal(RelaxKonOsDbContext db, BusinessRemovalScope owner, string plan)
    {
        if (!Exists(db)) return null;
        return db.Database.SqlQuery<InboundPrincipalReceipt>($"""
            SELECT plan_id AS PlanId, record_id AS PrincipalId
            FROM main.inbound_removal_receipts WHERE kind={(int)InboundRecordKind.Principal} AND plan_id={plan} AND user_id={owner.UserId}
                AND workspace_id={owner.WorkspaceId}
            """).SingleOrDefault();
    }
}
