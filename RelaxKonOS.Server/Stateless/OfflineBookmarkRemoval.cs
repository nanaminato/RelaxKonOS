using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Protocol.Stateless;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.Storage.Sqlite;

namespace RelaxKonOS.Server.Stateless;

// The only writable data is the approved account's bookmark set and its
// authorization/receipt rows. Never migrate or create a database here.
internal sealed class OfflineBookmarkRemoval(string directory, string id, bool purge)
{
    internal const string Target = BookmarkRemovalReview.Target;
    internal string DatabasePath => Path.Combine(directory, "relaxkonos.db");
    private string? surroundingRevision;
    internal bool Completed { get; private set; }

    private RelaxKonOsDbContext Open(bool writable)
    {
        if (!BrowserApiRoutes.IsUninstallAuthorizationId(id)) throw new InvalidDataException();
        var reader = new PinnedDirectoryReader([directory]);
        reader.IdentifySharedFile(DatabasePath);
        foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
        {
            try { File.GetAttributes(DatabasePath + suffix); }
            catch (FileNotFoundException) { continue; }
            reader.IdentifySharedFile(DatabasePath + suffix);
        }
        var connection = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = writable ? SqliteOpenMode.ReadWrite : SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
            DefaultTimeout = 3
        };
        return new(new DbContextOptionsBuilder<RelaxKonOsDbContext>().UseSqlite(connection.ToString()).Options);
    }

    private static bool CheckSchema(RelaxKonOsDbContext db) =>
        !db.Database.SqlQueryRaw<int>("""
            SELECT 1 AS Value FROM main.sqlite_schema
            WHERE type='trigger' AND tbl_name COLLATE NOCASE IN ('bookmarks','bookmark_removal_receipts','bookmark_uninstall_grants')
            """).Any() &&
        !db.Database.SqlQueryRaw<int>("""
            SELECT 1 AS Value FROM main.sqlite_schema AS t, pragma_foreign_key_list(t.name) AS f
            WHERE t.type='table' AND f."table" COLLATE NOCASE IN ('bookmarks','bookmark_removal_receipts','bookmark_uninstall_grants')
            """).Any();

    private bool Isolated(RelaxKonOsDbContext db, BookmarkUninstall.Grant grant) =>
        !purge || !db.Bookmarks.AsNoTracking().Any(row => row.UserId != grant.Scope.UserId);

    internal BookmarkUninstall.Grant? Inspect(bool requireSealed)
    {
        try
        {
            using var db = Open(false);
            db.Database.OpenConnection();
            using var snapshot = ((SqliteConnection)db.Database.GetDbConnection()).BeginTransaction(deferred: true);
            db.Database.UseTransaction(snapshot);
            IBrowserRepository repository = new SqliteBrowserRepository(db);
            if (BookmarkUninstall.Read(db, id, requireSealed) is not { } grant ||
                !CheckSchema(db) || !Isolated(db, grant) || repository.InspectBookmarks(grant.Scope.UserId) != grant.Inventory ||
                repository.FindBookmarkRemoval(grant.Scope.UserId, grant.Scope.WorkspaceId, grant.PlanId) != null)
                return null;
            return grant;
        }
        catch (Exception ex) when (Unavailable(ex)) { return null; }
    }

    // Allow exactly one known blocker to be resolved by step 6. Do not
    // relax ordinary check-data-purge or discard unrelated ledger drift.
    internal string? ReviewPurge()
    {
        var review = UninstallPlanCoordinator.ReviewPlatformPurge(directory, out var surrounding);
        if (Completed)
            return review.CanExecute && surroundingRevision == surrounding ? review.PlanRevision : null;
        if (review.Blockers is not [{ Code: "uninstall.blocked.nested_retained_directory", ResourceId: Target }])
            return null;
        surroundingRevision ??= surrounding;
        return surroundingRevision == surrounding ? review.PlanRevision : null;
    }

    internal bool Apply(string? expectedRevision, CancellationToken ct)
    {
        if (Completed) return false;
        try
        {
            using var db = Open(true);
            db.Database.OpenConnection();
            IBrowserRepository repository = new SqliteBrowserRepository(db);
            if (BookmarkUninstall.Read(db, id, true) is not { } grant) return false;
            var owner = grant.Scope.UserId;
            var receipt = new BookmarkRemovalReceipt(grant.PlanId, Target, grant.Inventory.Count);
            bool StillApproved() => !ct.IsCancellationRequested && grant.Current(db) &&
                BookmarkUninstall.Read(db, id, true) == grant;
            // RemoveBookmarks holds an immediate write transaction, including
            // the approval consumption and the content-free receipt.
            Completed = repository.RemoveBookmarks(owner, grant.Scope.WorkspaceId, receipt, (inventory, delete) =>
                inventory == grant.Inventory && StillApproved() && CheckSchema(db) && Isolated(db, grant) &&
                (!purge || expectedRevision != null && ReviewPurge() == expectedRevision) &&
                delete() == inventory.Count,
                () => StillApproved() && !db.Bookmarks.AsNoTracking().Any(row => row.UserId == owner) &&
                    BookmarkUninstall.Consume(db, id));
            return Completed;
        }
        catch (Exception ex) when (Unavailable(ex)) { return Completed; }
    }

    private static bool Unavailable(Exception ex) => ex is IOException or InvalidDataException or SqliteException
        or UnauthorizedAccessException or InvalidOperationException or ArgumentException or FormatException
        or System.Text.Json.JsonException or PlatformNotSupportedException or OverflowException;
}
