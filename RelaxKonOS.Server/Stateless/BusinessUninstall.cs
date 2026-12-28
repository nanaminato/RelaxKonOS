using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.Storage.Sqlite;

namespace RelaxKonOS.Server.Stateless;

internal readonly record struct BusinessRemovalScope(Guid UserId, Guid WorkspaceId, Guid DeviceId, Guid SessionId)
{
    internal static BusinessRemovalScope? From(ClaimsPrincipal user)
    {
        if (!Guid.TryParse(user.FindFirstValue("sub") ?? user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ||
            !Guid.TryParse(user.FindFirstValue("sid"), out var session) ||
            !Guid.TryParse(user.FindFirstValue("workspace_id"), out var workspace) ||
            !Guid.TryParse(user.FindFirstValue("device_id"), out var device) ||
            id == Guid.Empty || session == Guid.Empty || workspace == Guid.Empty || device == Guid.Empty) return null;
        return new(id, workspace, device, session);
    }

    internal string Binding => $"{UserId:N}/{WorkspaceId:N}/{DeviceId:N}/{SessionId:N}";
}

// The web process owns session validity. A pending authorization is never
// executable until that process has drained requests and rechecked control.
internal sealed class BusinessUninstall(IDbContextFactory<RelaxKonOsDbContext> factory,
    SessionValidityService validity, ILogger<BusinessUninstall> logger) : IHostedLifecycleService
{
    internal sealed record Grant(string PlanId, BusinessRemovalScope Scope, BookmarkInventory? Inventory,
        ProxyRemovalSelection? Proxy, ProxyUninstallEvidence? Evidence,
        long SecurityVersion, string Method, DateTimeOffset GrantedAt, DateTimeOffset ExpiresAt, string DatabaseStamp)
    {
        internal string Kind => Proxy?.DataId ?? BookmarkRemovalReview.Target;
        internal string Resource => Proxy == null ? Kind : $"{Kind}.{Proxy.RecordId:N}";
        internal string Key => Proxy == null ? $"{Kind}.{Scope.UserId:N}" : Resource;
        internal string Revision => Proxy?.Revision ?? Inventory!.Revision;
        internal bool Matches(RelaxKonOsDbContext db)
        {
            if (Proxy != null)
                return ProxyRecordRemoval.Matches((SqliteTransaction)db.Database.CurrentTransaction!.GetDbTransaction(), Proxy);
            IBrowserRepository browser = new SqliteBrowserRepository(db);
            return browser.InspectBookmarks(Scope.UserId) == Inventory &&
                browser.FindBookmarkRemoval(Scope.UserId, Scope.WorkspaceId, PlanId) == null;
        }

        internal bool Current(RelaxKonOsDbContext db)
        {
            var now = DateTimeOffset.UtcNow;
            var owner = Scope.UserId;
            if (Proxy == null)
            {
                if (Inventory is not { Count: > 0 } || Evidence != null) return false;
            }
            else if (Inventory != null || Proxy.PlanId != PlanId || ExpiresAt > Proxy.ExpiresAt ||
                Proxy.RecordId == Guid.Empty || Kind is not ("proxy.profiles" or "proxy.subscriptions") ||
                Evidence != ProxyUninstallEvidence.Capture(DirectoryOf(db))) return false;
            if (now >= ExpiresAt || GrantedAt > now ||
                !BrowserApiRoutes.IsRemovalPlanId(PlanId) || Stamp(db) != DatabaseStamp ||
                !db.Users.AsNoTracking().Any(u => u.Id == owner && !u.IdentityReviewRequired && u.SecurityVersion == SecurityVersion))
                return false;
            var workspace = db.Workspaces.AsNoTracking().SingleOrDefault(w => w.Id == Scope.WorkspaceId);
            return workspace != null && workspace.UserId == owner && workspace.ControllerDeviceId == Scope.DeviceId &&
                workspace.ControllerGrantedAt == GrantedAt && workspace.ControllerLeaseExpiresAt > now &&
                (Method is "alias" or "system" || Method == "owner-device-key" &&
                    db.OwnerDeviceKeys.AsNoTracking().Any(k => k.Id == Scope.DeviceId && k.UserId == owner && k.RevokedAt == null));
        }
    }

    // Keep only claims needed to recheck control. No bearer tokens, URLs or titles.
    private readonly Dictionary<string, (ClaimsPrincipal Principal, string Id)> pending = [];
    private readonly Lock gate = new();
    private bool stopping;

    private const string Schema = """
        CREATE TABLE business_uninstall_grants (
            id TEXT PRIMARY KEY NOT NULL, plan_id TEXT NOT NULL UNIQUE, user_id TEXT NOT NULL,
            resource TEXT NOT NULL, document TEXT NOT NULL, expires INTEGER NOT NULL, state INTEGER NOT NULL CHECK(state IN (0,1,2))
        ) STRICT
        """;

    private static string DirectoryOf(RelaxKonOsDbContext db) =>
        Path.GetDirectoryName(db.Database.GetDbConnection().DataSource)!;

    internal static string Stamp(RelaxKonOsDbContext db)
    {
        var path = db.Database.GetDbConnection().DataSource;
        if (Path.GetFileName(path) != "relaxkonos.db") throw new InvalidDataException();
        return new PinnedDirectoryReader([Path.GetDirectoryName(path)!]).IdentifySharedFile(path);
    }

    private static bool Exists(RelaxKonOsDbContext db)
    {
        var definitions = db.Database.SqlQueryRaw<string>("""
            SELECT sql AS Value FROM main.sqlite_schema WHERE name COLLATE NOCASE='business_uninstall_grants'
            """).ToArray();
        if (definitions.Length == 0) return false;
        if (definitions is not [Schema] || db.Database.SqlQueryRaw<int>("""
            SELECT 1 AS Value FROM main.sqlite_schema WHERE type='trigger'
                AND tbl_name COLLATE NOCASE='business_uninstall_grants'
            """).Any() || db.Database.SqlQueryRaw<int>("""
            SELECT 1 AS Value FROM main.sqlite_schema AS t, pragma_foreign_key_list(t.name) AS f
            WHERE t.type='table' AND f."table" COLLATE NOCASE='business_uninstall_grants'
            """).Any()) throw new InvalidDataException("Invalid business approval ledger.");
        return true;
    }

    internal void Initialize(RelaxKonOsDbContext db)
    {
        // A restart is not an uninstall. Never inherit authority from a previous web host.
        using var tx = db.Database.BeginTransaction();
        if (Exists(db)) db.Database.ExecuteSqlRaw("DELETE FROM main.business_uninstall_grants");
        tx.Commit();
    }

    public Task StartingAsync(CancellationToken ct) => Task.CompletedTask;
    public Task StartAsync(CancellationToken ct) => Task.CompletedTask;
    public Task StartedAsync(CancellationToken ct) => Task.CompletedTask;
    public Task StoppingAsync(CancellationToken ct) => Task.CompletedTask;
    public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

    // All hosted services, including Kestrel, have stopped. Finish the handoff
    // before ApplicationStopped releases the Windows SCM lifetime.
    public Task StoppedAsync(CancellationToken ct)
    {
        if (!ct.IsCancellationRequested) Seal();
        return Task.CompletedTask;
    }

    private static string Id(Grant grant, string json)
    {
        var prefix = grant.Proxy == null ? "bkm-" :
            (grant.Kind == RecordRemovalDriver.Profile.Target ? "prf-" : "sub-") + grant.Proxy.RecordId.ToString("N") + "-";
        return prefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }

    internal static bool ProxyId(string? id) => id is { Length: 101 } && id[36] == '-' &&
        (id.StartsWith("prf-", StringComparison.Ordinal) || id.StartsWith("sub-", StringComparison.Ordinal)) &&
        id[4..36].All(char.IsAsciiHexDigitLower) && id[37..].All(char.IsAsciiHexDigitLower);

    internal static bool ValidId(string? id) => BrowserApiRoutes.IsUninstallAuthorizationId(id) || ProxyId(id);

    internal static Grant? Read(RelaxKonOsDbContext db, string id, bool requireSealed)
    {
        if (!ValidId(id) || !Exists(db)) return null;
        var state = requireSealed ? 1 : 0;
        var json = db.Database.SqlQuery<string>($"""
            SELECT document AS Value FROM main.business_uninstall_grants
            WHERE id={id} AND state BETWEEN {state} AND 1 AND length(CAST(document AS BLOB)) BETWEEN 1 AND 4096
            """).SingleOrDefault();
        if (json == null) return null;
        var grant = JsonSerializer.Deserialize<Grant>(json);
        return grant != null && Id(grant, json) == id && grant.Current(db) ? grant : null;
    }

    internal static bool Consume(RelaxKonOsDbContext db, string id) =>
        db.Database.ExecuteSqlInterpolated($"DELETE FROM main.business_uninstall_grants WHERE id={id} AND state=1") == 1;

    internal BookmarkUninstallAuthorization? Authorize(BusinessRemovalScope scope, ClaimsPrincipal user,
        BookmarkRemovalRequest request, CancellationToken ct)
    {
        var expected = BookmarkRemoval.Verify(scope, request, uninstall: true);
        if (expected == null) return null;
        var result = Issue(scope, user, request.Review.PlanId, request.Review.ExpiresAt, expected, null, null, ct);
        return result == null ? null : new(request.Review.PlanId, result.Value.Id, expected.Count, result.Value.Expiry);
    }

    internal ProxyUninstallAuthorization? AuthorizeProxy(ClaimsPrincipal user, ProxyRemovalSelection selection,
        string stateDirectory, CancellationToken ct)
    {
        if (BusinessRemovalScope.From(user) is not { } scope) return null;
        var result = Issue(scope, user, selection.PlanId, selection.ExpiresAt, null, selection, stateDirectory, ct);
        return result == null ? null : new(selection.PlanId, selection.DataId, selection.RecordId, result.Value.Id, result.Value.Expiry);
    }

    private (string Id, DateTimeOffset Expiry)? Issue(BusinessRemovalScope scope, ClaimsPrincipal user,
        string plan, DateTimeOffset deadline, BookmarkInventory? expected, ProxyRemovalSelection? proxy, string? state, CancellationToken ct)
    {
        if (BusinessRemovalScope.From(user) != scope || !long.TryParse(user.FindFirstValue("security_version"), out var version) ||
            !long.TryParse(user.FindFirstValue("exp"), out var exp) || exp is <= 0 or > 253402300799) return null;
        var principal = new ClaimsPrincipal(new ClaimsIdentity(user.Claims.Where(c => c.Type is "sub" or ClaimTypes.NameIdentifier
            or "sid" or "workspace_id" or "device_id" or "amr" or "security_version"), "business-uninstall"));
        lock (gate)
        {
            if (stopping || !validity.HasWorkspaceAccess(principal, true)) return null;
            using var db = factory.CreateDbContext();
            using var tx = db.Database.BeginTransaction();
            var workspace = db.Workspaces.AsNoTracking().Single(w => w.Id == scope.WorkspaceId);
            if (workspace.ControllerGrantedAt is not { } granted || workspace.ControllerLeaseExpiresAt is not { } lease)
                return null;
            var expiry = new[] { deadline, DateTimeOffset.FromUnixTimeSeconds(exp), lease }.Min();
            var directory = DirectoryOf(db);
            if (proxy != null && !string.Equals(ProxyUninstallEvidence.StateDirectory(directory), state,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) return null;
            var grant = new Grant(plan, scope, expected, proxy, proxy == null ? null : ProxyUninstallEvidence.Capture(directory),
                version, user.FindFirstValue("amr")!, granted, expiry, Stamp(db));
            if (!grant.Current(db) || !grant.Matches(db)) return null;
            if (!Exists(db)) db.Database.ExecuteSqlRaw(Schema);
            if (!Exists(db)) return null;
            var document = JsonSerializer.Serialize(grant);
            var id = Id(grant, document);
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            db.Database.ExecuteSqlInterpolated($"DELETE FROM main.business_uninstall_grants WHERE expires < {now}");
            // Keep spent review IDs until expiry so cancellation and supersession cannot be replayed.
            db.Database.ExecuteSqlInterpolated($"""
                UPDATE main.business_uninstall_grants SET state=2, document=''
                WHERE resource={grant.Key} AND state<>2
                """);
            if (db.Database.ExecuteSqlInterpolated($"""
                INSERT INTO main.business_uninstall_grants(id,plan_id,user_id,resource,document,expires,state)
                VALUES({id},{grant.PlanId},{scope.UserId},{grant.Key},{document},{expiry.ToUnixTimeSeconds()},0)
                ON CONFLICT DO NOTHING
                """) != 1 || !validity.HasWorkspaceAccess(principal, true) || expiry <= DateTimeOffset.UtcNow) return null;
            ct.ThrowIfCancellationRequested();
            tx.Commit();
            pending[grant.Key] = (principal, id);
            return (id, expiry);
        }
    }

    internal bool Revoke(BusinessRemovalScope scope, ClaimsPrincipal user, string id)
    {
        lock (gate)
        {
            if (stopping || !ValidId(id) || BusinessRemovalScope.From(user) != scope ||
                !validity.HasWorkspaceAccess(user, true)) return false;
            var key = pending.FirstOrDefault(entry => entry.Value.Id == id).Key;
            if (key == null) return false;
            using var db = factory.CreateDbContext();
            using var tx = db.Database.BeginTransaction();
            if (!Exists(db) || db.Database.ExecuteSqlInterpolated($"""
                    UPDATE main.business_uninstall_grants SET state=2, document=''
                    WHERE user_id={scope.UserId} AND id={id} AND state=0
                    """) != 1) return false;
            tx.Commit();
            return pending.Remove(key);
        }
    }

    private void Seal()
    {
        lock (gate)
        {
            stopping = true;
            if (pending.Count == 0) return;
            try
            {
                using var db = factory.CreateDbContext();
                using var tx = db.Database.BeginTransaction();
                foreach (var (key, (principal, id)) in pending)
                {
                    try
                    {
                        if (!validity.HasWorkspaceAccess(principal, true) || Read(db, id, false) is not { } grant ||
                            grant.Scope != BusinessRemovalScope.From(principal) || grant.Key != key || !grant.Matches(db)) continue;
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
                    {
                        logger.LogWarning("Skipped an unreadable uninstall approval.");
                        continue;
                    }
                    db.Database.ExecuteSqlInterpolated($"UPDATE main.business_uninstall_grants SET state=1 WHERE id={id} AND state=0");
                }
                tx.Commit();
            }
            catch (Exception)
            {
                logger.LogWarning("Business uninstall handoff was not confirmed.");
            }
            finally { pending.Clear(); }
        }
    }
}
