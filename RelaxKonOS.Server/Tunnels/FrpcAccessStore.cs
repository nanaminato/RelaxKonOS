using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Storage.Sqlite;

namespace RelaxKonOS.Server.Tunnels;

[Flags]
internal enum FrpcAccess { Read = 1, Bind = 2, Publish = 4, Stop = 8, Logs = 16 }
internal sealed record FrpcGrantRow(Guid Generation, int Rights, long Expires);
internal sealed record FrpcBindingRow(Guid Id, Guid ProfileId, long ProfileRevision, Guid Generation);
internal sealed record FrpcAssignment(ObservationScope Recipient, FrpcTarget Target, FrpcAccess Access, DateTimeOffset Expires)
{
    internal Guid RequestId { get; init; } = Guid.NewGuid();
}

// Scoped to one request. No implicit schema bootstrap, grant by profile id, or native side effects.
internal sealed partial class FrpcAccessStore(RelaxKonOsDbContext db, TimeProvider clock)
{
    private const FrpcAccess All = FrpcAccess.Read | FrpcAccess.Bind | FrpcAccess.Publish | FrpcAccess.Stop | FrpcAccess.Logs;

    // sqlite_schema omits IF NOT EXISTS and the terminating semicolon.
    private const string ProfileLinkTrigger = """
        CREATE TRIGGER frpc_remove_profile_link AFTER DELETE ON tunnel_server_profiles
        BEGIN
            DELETE FROM frpc_bindings WHERE ProfileId=OLD.Id;
        END
        """;

    internal Task ProvisionAsync(CancellationToken ct) => db.Database.ExecuteSqlRawAsync("""
        CREATE TABLE IF NOT EXISTS tunnel_removal_receipts (
            OperationId TEXT PRIMARY KEY NOT NULL, SubjectId TEXT NOT NULL, WorkspaceId TEXT NOT NULL,
            DefinitionId TEXT NOT NULL, Revision INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS tunnel_profile_removal_receipts (
            OperationId TEXT PRIMARY KEY NOT NULL, SubjectId TEXT NOT NULL, WorkspaceId TEXT NOT NULL,
            ProfileId TEXT NOT NULL, Revision INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS frpc_grants (
            Generation TEXT PRIMARY KEY NOT NULL, Principal TEXT NOT NULL, Owner INTEGER NOT NULL,
            Service TEXT NOT NULL, Rights INTEGER NOT NULL, Expires INTEGER NOT NULL,
            UNIQUE(Principal,Owner,Service));
        CREATE TABLE IF NOT EXISTS frpc_issuance (
            Principal TEXT NOT NULL, RequestId TEXT NOT NULL, Generation TEXT NOT NULL, Expires INTEGER NOT NULL,
            PRIMARY KEY(Principal,RequestId));
        CREATE TABLE IF NOT EXISTS frpc_bindings (
            Id TEXT PRIMARY KEY NOT NULL, Generation TEXT NOT NULL UNIQUE,
            Principal TEXT NOT NULL, ProfileId TEXT NOT NULL, ProfileRevision INTEGER NOT NULL,
            UNIQUE(Principal,ProfileId),
            FOREIGN KEY(Generation) REFERENCES frpc_grants(Generation) ON DELETE CASCADE,
            FOREIGN KEY(ProfileId) REFERENCES tunnel_server_profiles(Id) ON DELETE CASCADE);
        CREATE TABLE IF NOT EXISTS frpc_publications (
            Id TEXT PRIMARY KEY NOT NULL, Principal TEXT NOT NULL, Generation TEXT NOT NULL,
            Owner INTEGER NOT NULL, Service TEXT NOT NULL, ProfileId TEXT NOT NULL,
            ReviewHash TEXT NOT NULL, Expires INTEGER NOT NULL, State TEXT NOT NULL
            CHECK(State IN ('Ready','Pending','Rejected','Verified','Restored')));
        CREATE UNIQUE INDEX IF NOT EXISTS frpc_pending_target ON frpc_publications(Owner,Service) WHERE State='Pending';
        CREATE UNIQUE INDEX IF NOT EXISTS frpc_pending_draft ON frpc_publications(ProfileId) WHERE State='Pending';
        """ + "\n" + ProfileLinkTrigger.Replace("CREATE TRIGGER ", "CREATE TRIGGER IF NOT EXISTS ") + ";", ct);

    private static string Principal(ObservationScope s)
    {
        if (s.Policy != ObservationPolicy.Tunnels || string.IsNullOrWhiteSpace(s.HostId) ||
            s.SubjectId == Guid.Empty || s.WorkspaceId == Guid.Empty || s.DeviceId == Guid.Empty ||
            s.SessionId is not Guid session || session == Guid.Empty || s.AppId != null && string.IsNullOrWhiteSpace(s.AppId))
            throw new UnauthorizedAccessException();
        // Session liveness is checked separately. A new session gets new instance references.
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
            { s.HostId, s.SubjectId, s.WorkspaceId, s.DeviceId, s.AppId })));
    }

    private static Guid TargetId(FrpcTarget target) =>
        Enum.IsDefined(target.Owner) && Guid.TryParseExact(target.Service, "N", out var id) &&
        id != Guid.Empty && id.ToString("N") == target.Service ? id : throw new UnauthorizedAccessException();

    private Task AuditAsync(ObservationScope actor, string action, Guid target, CancellationToken ct) =>
        AuditAsync(actor.SubjectId, action, target, ct);

    private Task AuditAsync(Guid actor, string action, Guid target, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO tunnel_audit_entries (Id,ActorUserId,Action,TargetId,Result,CreatedAt)
            VALUES ({Guid.NewGuid()},{actor.ToString("D")},{action},{target},{"succeeded"},{clock.GetUtcNow()})
            """, ct);

    private async Task<FrpcGrantRow?> GrantAsync(ObservationScope scope, FrpcTarget target, CancellationToken ct)
    {
        var principal = Principal(scope);
        TargetId(target);
        var grant = await db.Database.SqlQuery<FrpcGrantRow>($"""
            SELECT Generation,Rights,Expires FROM frpc_grants
            WHERE Principal={principal} AND Owner={(int)target.Owner} AND Service={target.Service}
            """).SingleOrDefaultAsync(ct);
        if (grant == null || grant.Generation == Guid.Empty || grant.Expires <= clock.GetUtcNow().ToUnixTimeSeconds() ||
            (grant.Rights & ~(int)All) != 0 || (grant.Rights & (int)FrpcAccess.Read) == 0) return null;
        return grant;
    }

    internal async Task<FrpcReadGrant?> AuthorizeAsync(ObservationScope scope, FrpcTarget target, CancellationToken ct)
    {
        var grant = await GrantAsync(scope, target, ct);
        return grant == null ? null : new(scope, target, grant.Generation);
    }

    internal async Task<Guid?> AssignAsync(ObservationScope admin, FrpcAssignment assignment,
        Func<ObservationScope, FrpcAssignment, CancellationToken, Task<bool>> permitted, CancellationToken ct)
    {
        Principal(admin);
        var principal = Principal(assignment.Recipient);
        var target = assignment.Target;
        var id = TargetId(target);
        var rights = assignment.Access;
        var expiry = assignment.Expires.ToUnixTimeSeconds();
        if (admin.HostId != assignment.Recipient.HostId || (rights & ~All) != 0 || !rights.HasFlag(FrpcAccess.Read) ||
            expiry <= clock.GetUtcNow().ToUnixTimeSeconds() || !await permitted(admin, assignment, ct)) return null;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        if (expiry <= now || assignment.RequestId == Guid.Empty) return null;
        // Keep the request tombstone after revocation. A still-live elevation cannot recreate access.
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM frpc_issuance WHERE Expires<={now}", ct);
        var prior = await db.Database.SqlQuery<Guid>($"""
            SELECT Generation AS Value FROM frpc_issuance
            WHERE Principal={principal} AND RequestId={assignment.RequestId}
            """).SingleOrDefaultAsync(ct);
        if (prior != Guid.Empty)
        {
            var current = await GrantAsync(assignment.Recipient, target, ct);
            return current?.Generation == prior && current.Rights == (int)rights && current.Expires == expiry &&
                await permitted(admin, assignment, ct) ? prior : null;
        }
        if ((await TargetsAsync(assignment.Recipient, ct)).Count >= 64) return null;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM frpc_bindings WHERE Generation IN
                (SELECT Generation FROM frpc_grants WHERE Principal={principal} AND Owner={(int)target.Owner}
                 AND Service={target.Service} AND Expires<={now})
            """, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM frpc_grants WHERE Principal={principal} AND Owner={(int)target.Owner}
                AND Service={target.Service} AND Expires<={now}
            """, ct);
        var generation = Guid.NewGuid();
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO frpc_grants (Generation,Principal,Owner,Service,Rights,Expires)
            VALUES ({generation},{principal},{(int)target.Owner},{target.Service},{(int)rights},{expiry})
            ON CONFLICT(Principal,Owner,Service) DO NOTHING
            """, ct);
        if (inserted != 1 || !await permitted(admin, assignment, ct)) return null;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO frpc_issuance (Principal,RequestId,Generation,Expires)
            VALUES ({principal},{assignment.RequestId},{generation},{expiry})
            """, ct);
        await AuditAsync(admin, "frpc.grant", id, ct);
        await tx.CommitAsync(ct);
        return generation;
    }

    internal async Task<bool> RevokeAsync(ObservationScope admin, ObservationScope recipient, FrpcTarget target,
        Guid generation, Func<ObservationScope, ObservationScope, FrpcTarget, CancellationToken, Task<bool>> permitted,
        CancellationToken ct)
    {
        Principal(admin);
        var principal = Principal(recipient);
        var id = TargetId(target);
        if (admin.HostId != recipient.HostId || generation == Guid.Empty || !await permitted(admin, recipient, target, ct)) return false;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var deleted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM frpc_grants WHERE Generation={generation} AND Principal={principal}
                AND Owner={(int)target.Owner} AND Service={target.Service}
            """, ct);
        if (deleted != 1 || !await permitted(admin, recipient, target, ct)) return false;
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM frpc_bindings WHERE Generation={generation}", ct);
        await AuditAsync(admin, "frpc.revoke", id, ct);
        await tx.CommitAsync(ct);
        return true;
    }
}
