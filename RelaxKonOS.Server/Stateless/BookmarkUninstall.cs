using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.Storage.Sqlite;

namespace RelaxKonOS.Server.Stateless;

// The web process owns session validity. A pending authorization is never
// executable until that process has drained requests and rechecked control.
internal sealed class BookmarkUninstall(IDbContextFactory<RelaxKonOsDbContext> factory,
    SessionValidityService validity, ILogger<BookmarkUninstall> logger) : IHostedLifecycleService
{
    internal sealed record Grant(string PlanId, BookmarkRemovalScope Scope, BookmarkInventory Inventory,
        long SecurityVersion, string Method, DateTimeOffset GrantedAt, DateTimeOffset ExpiresAt, string DatabaseStamp)
    {
        internal bool Current(RelaxKonOsDbContext db)
        {
            var now = DateTimeOffset.UtcNow;
            var owner = Scope.UserId;
            if (now >= ExpiresAt || GrantedAt > now || Inventory.Count <= 0 ||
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
    private readonly Dictionary<Guid, (ClaimsPrincipal Principal, string Id)> pending = [];
    private readonly Lock gate = new();
    private bool stopping;

    private const string Schema = """
        CREATE TABLE bookmark_uninstall_grants (
            id TEXT PRIMARY KEY NOT NULL, plan_id TEXT NOT NULL UNIQUE, user_id TEXT NOT NULL,
            document TEXT NOT NULL, expires INTEGER NOT NULL, state INTEGER NOT NULL CHECK(state IN (0,1,2))
        ) STRICT
        """;

    internal static string Stamp(RelaxKonOsDbContext db)
    {
        var path = db.Database.GetDbConnection().DataSource;
        if (Path.GetFileName(path) != "relaxkonos.db") throw new InvalidDataException();
        return new PinnedDirectoryReader([Path.GetDirectoryName(path)!]).IdentifySharedFile(path);
    }

    private static bool Exists(RelaxKonOsDbContext db)
    {
        var definitions = db.Database.SqlQueryRaw<string>("""
            SELECT sql AS Value FROM main.sqlite_schema WHERE name COLLATE NOCASE='bookmark_uninstall_grants'
            """).ToArray();
        if (definitions.Length == 0) return false;
        if (definitions is not [Schema] || db.Database.SqlQueryRaw<int>("""
            SELECT 1 AS Value FROM main.sqlite_schema WHERE type='trigger'
                AND tbl_name COLLATE NOCASE='bookmark_uninstall_grants'
            """).Any()) throw new InvalidDataException("Invalid bookmark approval ledger.");
        return true;
    }

    internal void Initialize(RelaxKonOsDbContext db)
    {
        // A restart is not an uninstall. Never inherit authority from a previous web host.
        using var tx = db.Database.BeginTransaction();
        if (Exists(db)) db.Database.ExecuteSqlRaw("DELETE FROM main.bookmark_uninstall_grants");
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

    internal static bool ValidId(string id) => id is { Length: 68 } && id.StartsWith("bkm-", StringComparison.Ordinal)
        && id[4..].All(char.IsAsciiHexDigitLower);

    private static string Id(string json) => "bkm-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));

    internal static Grant? Read(RelaxKonOsDbContext db, string id, bool requireSealed)
    {
        if (!ValidId(id) || !Exists(db)) return null;
        var state = requireSealed ? 1 : 0;
        var json = db.Database.SqlQuery<string>($"""
            SELECT document AS Value FROM main.bookmark_uninstall_grants
            WHERE id={id} AND state BETWEEN {state} AND 1 AND length(CAST(document AS BLOB)) BETWEEN 1 AND 4096
            """).SingleOrDefault();
        if (json == null || Id(json) != id) return null;
        var grant = JsonSerializer.Deserialize<Grant>(json);
        return grant is { Inventory: not null } && grant.Current(db) ? grant : null;
    }

    internal static bool Consume(RelaxKonOsDbContext db, string id) =>
        db.Database.ExecuteSqlInterpolated($"DELETE FROM main.bookmark_uninstall_grants WHERE id={id} AND state=1") == 1;

    internal BookmarkUninstallAuthorization? Authorize(BookmarkRemovalScope scope, ClaimsPrincipal user,
        BookmarkRemovalRequest request, CancellationToken ct)
    {
        var expected = BookmarkRemoval.Verify(scope, request, uninstall: true);
        if (expected == null || !long.TryParse(user.FindFirstValue("security_version"), out var version) ||
            !long.TryParse(user.FindFirstValue("exp"), out var exp) || exp is <= 0 or > 253402300799) return null;
        var principal = new ClaimsPrincipal(new ClaimsIdentity(user.Claims.Where(c => c.Type is "sub" or ClaimTypes.NameIdentifier
            or "sid" or "workspace_id" or "device_id" or "amr" or "security_version"), "bookmark-uninstall"));
        lock (gate)
        {
            if (stopping || !validity.HasWorkspaceAccess(principal, true)) return null;
            using var db = factory.CreateDbContext();
            using var tx = db.Database.BeginTransaction();
            var workspace = db.Workspaces.AsNoTracking().Single(w => w.Id == scope.WorkspaceId);
            if (workspace.ControllerGrantedAt is not { } granted || workspace.ControllerLeaseExpiresAt is not { } lease)
                return null;
            var expiry = new[] { request.Review.ExpiresAt, DateTimeOffset.FromUnixTimeSeconds(exp), lease }.Min();
            var grant = new Grant(request.Review.PlanId, scope, expected, version, user.FindFirstValue("amr")!,
                granted, expiry, Stamp(db));
            IBrowserRepository repository = new SqliteBrowserRepository(db);
            if (!grant.Current(db) || repository.InspectBookmarks(scope.UserId) != expected) return null;
            if (!Exists(db)) db.Database.ExecuteSqlRaw(Schema);
            if (!Exists(db)) return null;
            var document = JsonSerializer.Serialize(grant);
            var id = Id(document);
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            db.Database.ExecuteSqlInterpolated($"DELETE FROM main.bookmark_uninstall_grants WHERE expires < {now}");
            // Keep spent review IDs until expiry so cancellation and supersession cannot be replayed.
            db.Database.ExecuteSqlInterpolated($"""
                UPDATE main.bookmark_uninstall_grants SET state=2, document=''
                WHERE user_id={scope.UserId} AND state<>2
                """);
            if (db.Database.ExecuteSqlInterpolated($"""
                INSERT INTO main.bookmark_uninstall_grants(id,plan_id,user_id,document,expires,state)
                VALUES({id},{grant.PlanId},{scope.UserId},{document},{expiry.ToUnixTimeSeconds()},0)
                ON CONFLICT DO NOTHING
                """) != 1 || !validity.HasWorkspaceAccess(principal, true) || expiry <= DateTimeOffset.UtcNow) return null;
            ct.ThrowIfCancellationRequested();
            tx.Commit();
            pending[scope.UserId] = (principal, id);
            return new(grant.PlanId, id, expected.Count, expiry);
        }
    }

    internal bool Revoke(BookmarkRemovalScope scope, ClaimsPrincipal user, string id)
    {
        lock (gate)
        {
            if (stopping || !pending.TryGetValue(scope.UserId, out var value) || value.Id != id ||
                !validity.HasWorkspaceAccess(user, true)) return false;
            using var db = factory.CreateDbContext();
            using var tx = db.Database.BeginTransaction();
            if (!Exists(db) || db.Database.ExecuteSqlInterpolated($"""
                    UPDATE main.bookmark_uninstall_grants SET state=2, document=''
                    WHERE user_id={scope.UserId} AND id={id} AND state=0
                    """) != 1) return false;
            tx.Commit();
            return pending.Remove(scope.UserId);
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
                IBrowserRepository repository = new SqliteBrowserRepository(db);
                foreach (var (userId, (principal, id)) in pending)
                {
                    if (!validity.HasWorkspaceAccess(principal, true) || Read(db, id, false) is not { } grant ||
                        grant.Scope.UserId != userId || repository.InspectBookmarks(userId) != grant.Inventory) continue;
                    db.Database.ExecuteSqlInterpolated($"UPDATE main.bookmark_uninstall_grants SET state=1 WHERE id={id} AND state=0");
                }
                tx.Commit();
            }
            catch (Exception)
            {
                logger.LogWarning("Bookmark uninstall handoff was not confirmed.");
            }
            finally { pending.Clear(); }
        }
    }
}
