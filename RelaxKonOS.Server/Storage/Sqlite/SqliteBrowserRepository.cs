using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Server.Domain;

namespace RelaxKonOS.Server.Storage.Sqlite;

/// <summary>浏览器书签/历史记录仓储的 EF Core + SQLite 实现。Scoped（依赖 Scoped DbContext）。
/// 对应 InMemoryBrowserRepository。同用户 URL 唯一（bookmark）由唯一索引保证；历史合并通过 Find+Update 实现。</summary>
public sealed class SqliteBrowserRepository : IBrowserRepository
{
    private readonly RelaxKonOsDbContext _db;

    public SqliteBrowserRepository(RelaxKonOsDbContext db) => _db = db;

    // ── bookmarks ──

    public IReadOnlyList<Bookmark> ListBookmarks(Guid userId, int offset, int limit, string? url = null)
        => _db.Bookmarks.AsNoTracking()
                .Where(b => b.UserId == userId && (url == null || b.Url == url.Trim()))
                .OrderBy(b => b.Title)
                .ThenBy(b => b.Id)
                .Skip(BrowserQueryLimits.Offset(offset))
                .Take(BrowserQueryLimits.PageSize(limit))
                .ToList();

    public IReadOnlyList<Bookmark> SnapshotBookmarks(Guid userId) =>
        _db.Bookmarks.AsNoTracking().Where(b => b.UserId == userId)
            .Take(BrowserBackup.MaximumBookmarks + 1).ToList();

    public int? MergeBookmarks(Guid userId, IReadOnlyList<CreateBookmarkRequest> entries, Func<bool> mayCommit)
    {
        using var transaction = _db.Database.BeginTransaction();
        var added = 0;
        foreach (var chunk in entries.Chunk(250))
        {
            var urls = chunk.Select(b => b.Url).ToArray();
            var existing = _db.Bookmarks.Where(b => b.UserId == userId && urls.Contains(b.Url))
                .Select(b => b.Url).ToHashSet(StringComparer.Ordinal);
            var batch = new List<Bookmark>();
            foreach (var item in chunk)
            {
                if (!existing.Add(item.Url)) continue;
                batch.Add(new Bookmark
                {
                    Id = Guid.NewGuid(), UserId = userId, Title = item.Title, Url = item.Url,
                    CreatedAt = DateTimeOffset.UtcNow
                });
                added++;
            }
            _db.Bookmarks.AddRange(batch);
            try { _db.SaveChanges(); }
            finally
            {
                // A refused commit must not leave staged rows attached to this request.
                foreach (var row in batch) _db.Entry(row).State = EntityState.Detached;
            }
        }
        if (!mayCommit()) return null;
        transaction.Commit();
        return added;
    }

    // Check the original controller after acquiring the SQLite writer and staging the change.
    // A denied operation rolls back on disposal and must not remain tracked by this request.
    private void Commit(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction,
        object entity, Action requireControl)
    {
        try
        {
            _db.SaveChanges();
            requireControl();
            transaction.Commit();
        }
        finally { _db.Entry(entity).State = EntityState.Detached; }
    }

    public Bookmark UpsertBookmark(Action requireControl, Guid userId, string title, string url)
    {
        using var transaction = _db.Database.BeginTransaction();
        var normalizedUrl = (url ?? string.Empty).Trim();
        var existing = _db.Bookmarks.FirstOrDefault(b => b.UserId == userId && b.Url == normalizedUrl);
        if (existing is not null)
        {
            if (!string.IsNullOrWhiteSpace(title)) existing.Title = title.Trim();
            Commit(transaction, existing, requireControl);
            return existing;
        }
        var bm = new Bookmark
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Title = string.IsNullOrWhiteSpace(title) ? (normalizedUrl.Length > 0 ? normalizedUrl : "Untitled") : title.Trim(),
            Url = normalizedUrl,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        _db.Bookmarks.Add(bm);
        Commit(transaction, bm, requireControl);
        return bm;
    }

    public bool DeleteBookmark(Action requireControl, Guid userId, Guid bookmarkId)
    {
        using var transaction = _db.Database.BeginTransaction();
        var bm = _db.Bookmarks.FirstOrDefault(b => b.Id == bookmarkId && b.UserId == userId);
        if (bm is null) return false;
        _db.Bookmarks.Remove(bm);
        Commit(transaction, bm, requireControl);
        return true;
    }

    BrowserInventory IBrowserRepository.InspectBookmarks(Guid userId) => Inventory(userId);

    private BrowserInventory Inventory(Guid userId) => BrowserInventory.Measure(
        _db.Bookmarks.AsNoTracking().Where(b => b.UserId == userId).OrderBy(b => b.Id).AsEnumerable());

    // This host-local table contains completed operations only. Losing an HTTP
    // response must not require another deletion or a persistent review secret.
    private const string ReceiptSchema = """
        CREATE TABLE bookmark_removal_receipts (
            plan_id TEXT PRIMARY KEY NOT NULL, user_id TEXT NOT NULL,
            workspace_id TEXT NOT NULL, removed INTEGER NOT NULL CHECK(removed BETWEEN 1 AND 2147483647)
        ) STRICT
        """;

    private const string HistoryReceiptSchema = """
        CREATE TABLE history_removal_receipts (
            plan_id TEXT PRIMARY KEY NOT NULL, user_id TEXT NOT NULL,
            workspace_id TEXT NOT NULL, removed INTEGER NOT NULL CHECK(removed BETWEEN 1 AND 2147483647)
        ) STRICT
        """;

    private bool HasReceiptTable(string table, string schema)
    {
        var definitions = _db.Database.SqlQuery<string>($"""
            SELECT sql AS Value FROM main.sqlite_schema WHERE name COLLATE NOCASE = {table}
            """).ToArray();
        if (definitions.Length == 0) return false;
        if (definitions.Length != 1 || definitions[0] != schema) throw new InvalidDataException("Invalid browser receipt table.");
        return true;
    }

    private bool IsIsolated(string records, string receipts) =>
        !_db.Database.SqlQuery<int>($"""
            SELECT 1 AS Value FROM main.sqlite_schema WHERE type='trigger'
                AND tbl_name COLLATE NOCASE IN ({records}, {receipts})
            """).Any() &&
        !_db.Database.SqlQuery<int>($"""
            SELECT 1 AS Value FROM main.sqlite_schema AS t, pragma_foreign_key_list(t.name) AS f
            WHERE t.type='table' AND f."table" COLLATE NOCASE IN ({records}, {receipts})
            """).Any();

    bool IBrowserRepository.RemoveBookmarks(Guid userId, Guid workspaceId, BookmarkRemovalReceipt receipt,
        Func<BrowserInventory, Func<int>, bool> execute, Func<bool> canCommit)
    {
        using var transaction = _db.Database.BeginTransaction();
        if (!HasReceiptTable("bookmark_removal_receipts", ReceiptSchema)) _db.Database.ExecuteSqlRaw(ReceiptSchema);
        if (!IsIsolated("bookmarks", "bookmark_removal_receipts")) return false;

        if (!execute(Inventory(userId), () => _db.Bookmarks.Where(b => b.UserId == userId).ExecuteDelete()))
            return false;

        var written = _db.Database.ExecuteSqlInterpolated($"""
            INSERT INTO main.bookmark_removal_receipts(plan_id, user_id, workspace_id, removed)
            VALUES ({receipt.PlanId}, {userId}, {workspaceId}, {receipt.Removed})
            ON CONFLICT(plan_id) DO NOTHING
            """);
        if (written != 1 || !canCommit()) return false;
        transaction.Commit();
        return true;
    }

    BookmarkRemovalReceipt? IBrowserRepository.FindBookmarkRemoval(Guid userId, Guid workspaceId, string planId)
    {
        if (!HasReceiptTable("bookmark_removal_receipts", ReceiptSchema)) return null;
        var count = _db.Database.SqlQuery<int>($"""
            SELECT removed AS Value FROM main.bookmark_removal_receipts
            WHERE plan_id={planId} AND user_id={userId} AND workspace_id={workspaceId}
            """).SingleOrDefault();
        return count > 0 ? new(planId, BookmarkRemovalReview.Target, count) : null;
    }

    public IReadOnlyList<HistoryEntry> ListHistory(Guid userId, int offset, int limit)
        => _db.History.FromSqlInterpolated($"""
            SELECT * FROM "history_entries"
            WHERE "UserId" = {userId}
            ORDER BY "LastVisitedAt" DESC, "Id" DESC
            LIMIT {BrowserQueryLimits.PageSize(limit)} OFFSET {BrowserQueryLimits.Offset(offset)}
            """)
            .AsNoTracking()
            .ToList();

    public HistoryEntry UpsertHistory(Action requireControl, Guid userId, string title, string url)
    {
        using var transaction = _db.Database.BeginTransaction();
        var normalizedUrl = (url ?? string.Empty).Trim();
        var now = DateTimeOffset.UtcNow;
        var existing = _db.History.FirstOrDefault(h => h.UserId == userId && h.Url == normalizedUrl);
        if (existing is not null)
        {
            existing.VisitCount++;
            existing.LastVisitedAt = now;
            if (!string.IsNullOrWhiteSpace(title)) existing.Title = title.Trim();
            Commit(transaction, existing, requireControl);
            return existing;
        }
        var h = new HistoryEntry
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Title = string.IsNullOrWhiteSpace(title) ? (normalizedUrl.Length > 0 ? normalizedUrl : "Untitled") : title.Trim(),
            Url = normalizedUrl,
            VisitCount = 1,
            FirstVisitedAt = now,
            LastVisitedAt = now,
        };
        _db.History.Add(h);
        Commit(transaction, h, requireControl);
        return h;
    }

    public bool DeleteHistory(Action requireControl, Guid userId, Guid entryId)
    {
        using var transaction = _db.Database.BeginTransaction();
        var h = _db.History.FirstOrDefault(x => x.Id == entryId && x.UserId == userId);
        if (h is null) return false;
        _db.History.Remove(h);
        Commit(transaction, h, requireControl);
        return true;
    }

    BrowserInventory IBrowserRepository.InspectHistory(Guid userId) => InspectHistory(userId);

    private BrowserInventory InspectHistory(Guid userId) => BrowserInventory.Measure(
        _db.History.AsNoTracking().Where(h => h.UserId == userId).OrderBy(h => h.Id).AsEnumerable());

    bool IBrowserRepository.RemoveHistory(Guid userId, Guid workspaceId, HistoryRemovalReceipt receipt,
        Func<BrowserInventory, Func<int>, bool> execute, Func<bool> canCommit)
    {
        using var transaction = _db.Database.BeginTransaction();
        if (!HasReceiptTable("history_removal_receipts", HistoryReceiptSchema)) _db.Database.ExecuteSqlRaw(HistoryReceiptSchema);
        if (!IsIsolated("history_entries", "history_removal_receipts")) return false;

        if (!execute(InspectHistory(userId), () => _db.History.Where(b => b.UserId == userId).ExecuteDelete()))
            return false;

        var written = _db.Database.ExecuteSqlInterpolated($"""
            INSERT INTO main.history_removal_receipts(plan_id, user_id, workspace_id, removed)
            VALUES ({receipt.PlanId}, {userId}, {workspaceId}, {receipt.Removed})
            ON CONFLICT(plan_id) DO NOTHING
            """);
        if (written != 1 || _db.History.AsNoTracking().Any(h => h.UserId == userId) || !canCommit()) return false;
        transaction.Commit();
        return true;
    }

    HistoryRemovalReceipt? IBrowserRepository.FindHistoryRemoval(Guid userId, Guid workspaceId, string planId)
    {
        if (!HasReceiptTable("history_removal_receipts", HistoryReceiptSchema)) return null;
        var count = _db.Database.SqlQuery<int>($"""
            SELECT removed AS Value FROM main.history_removal_receipts
            WHERE plan_id={planId} AND user_id={userId} AND workspace_id={workspaceId}
            """).SingleOrDefault();
        return count > 0 ? new(planId, HistoryRemovalReview.Target, count) : null;
    }
}
