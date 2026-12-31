using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.Tunnels;

internal sealed record FrpcBindIntent(Guid ProfileId, long ProfileRevision, string InstanceRef, string Revision);

internal sealed partial class FrpcAccessStore
{
    internal sealed record MonitoringBinding(Guid Id, long Expires)
    {
        internal bool Expired(TimeProvider time) => Expires <= time.GetUtcNow().ToUnixTimeSeconds();
    }

    // The system monitor has its own host-configured pair of IDs. A binding is
    // additional evidence for a separate native service, never a discovery API.
    internal async Task<MonitoringBinding?> MonitoringBindingAsync(Guid profile, Guid service, FrpcOwner owner, CancellationToken ct)
    {
        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        var matches = await db.Database.SqlQuery<MonitoringBinding>($"""
            SELECT b.Id, g.Expires FROM frpc_bindings b
            JOIN frpc_grants g ON b.Generation=g.Generation AND b.Principal=g.Principal
            WHERE b.ProfileId={profile} AND g.Service={service.ToString("N")} AND g.Owner={(int)owner}
                AND g.Expires>{now} AND (g.Rights & {(int)FrpcAccess.Read})!=0
                AND (g.Rights & {(int)~All})=0 AND g.Generation!={Guid.Empty}
            """).Take(2).ToListAsync(ct);
        // Waiting for SQLite can outlive the grant used in the WHERE clause.
        return matches is [var binding] && binding.Id != Guid.Empty &&
            !binding.Expired(clock) ? binding : null;
    }

    // This association is only a link to a service. Every operation still requires
    // a current grant, a fresh native reference and its own operation-specific permission.
    internal async Task<FrpcBindingRow?> BindingAsync(ObservationScope scope, FrpcTarget target, CancellationToken ct)
    {
        var principal = Principal(scope);
        var grant = await GrantAsync(scope, target, ct);
        if (grant == null) return null;
        var user = scope.SubjectId.ToString("D");
        return await db.Database.SqlQuery<FrpcBindingRow>($"""
            SELECT b.Id,b.ProfileId,b.ProfileRevision,b.Generation FROM frpc_bindings b
            JOIN tunnel_server_profiles p ON p.Id=b.ProfileId
            JOIN frpc_grants g ON g.Generation=b.Generation AND g.Principal=b.Principal
            WHERE b.Generation={grant.Generation} AND b.Principal={principal} AND p.UserId={user}
            """).SingleOrDefaultAsync(ct);
    }

    internal async Task<Guid?> BindAsync(ObservationScope scope, FrpcTarget target, FrpcBindIntent intent,
        FrpcObserver observer, Func<CancellationToken, Task<bool>> canManage, CancellationToken ct)
    {
        var principal = Principal(scope);
        var user = scope.SubjectId.ToString("D");
        if (intent.ProfileId == Guid.Empty || intent.ProfileRevision <= 0 ||
            intent.InstanceRef is not { Length: 64 } || intent.Revision is not { Length: 64 } ||
            !await canManage(ct)) return null;
        var grant = await GrantAsync(scope, target, ct);
        if (grant == null || (grant.Rights & (int)FrpcAccess.Bind) == 0) return null;
        Task<bool> OwnDraft() => db.TunnelServerProfiles.AsNoTracking().AnyAsync(p =>
            p.Id == intent.ProfileId && p.UserId == user && p.Revision == intent.ProfileRevision, ct);
        if (!await OwnDraft()) return null;

        // Do not hold a SQLite writer lock across Helper I/O.
        var current = await observer.ReadAsync(scope, target, AuthorizeAsync, intent.InstanceRef, ct);
        if (current == null || current.Instance.InstanceRef != intent.InstanceRef ||
            current.Instance.Revision != intent.Revision || current.Instance.Owner != target.Owner) return null;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await OwnDraft() || await GrantAsync(scope, target, ct) != grant) return null;
        var id = Guid.NewGuid();
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO frpc_bindings (Id,Generation,Principal,ProfileId,ProfileRevision)
            VALUES ({id},{grant.Generation},{principal},{intent.ProfileId},{intent.ProfileRevision})
            ON CONFLICT DO NOTHING
            """, ct);
        if (inserted != 1 || !await canManage(ct) || grant.Expires <= clock.GetUtcNow().ToUnixTimeSeconds()) return null;
        await AuditAsync(scope, "frpc.bind", id, ct);
        await tx.CommitAsync(ct);
        return id;
    }

    internal async Task<bool> UnbindAsync(ObservationScope scope, FrpcTarget target, Guid binding,
        Func<CancellationToken, Task<bool>> canManage, CancellationToken ct)
    {
        var principal = Principal(scope);
        if (binding == Guid.Empty || !await canManage(ct)) return false;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var grant = await GrantAsync(scope, target, ct);
        if (grant == null || (grant.Rights & (int)FrpcAccess.Bind) == 0) return false;
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM frpc_bindings WHERE Id={binding} AND Generation={grant.Generation} AND Principal={principal}
            """, ct);
        if (changed != 1 || !await canManage(ct) || grant.Expires <= clock.GetUtcNow().ToUnixTimeSeconds()) return false;
        await AuditAsync(scope, "frpc.unbind", binding, ct);
        await tx.CommitAsync(ct);
        return true;
    }
}
