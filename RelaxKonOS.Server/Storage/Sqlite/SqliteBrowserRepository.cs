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

    public int MergeBookmarks(Guid userId, IReadOnlyList<CreateBookmarkRequest> entries)
    {
        using var transaction = _db.Database.BeginTransaction();
        var added = 0;
        foreach (var chunk in entries.Chunk(250))
        {
            var urls = chunk.Select(b => b.Url).ToArray();
            var existing = _db.Bookmarks.Where(b => b.UserId == userId && urls.Contains(b.Url))
                .Select(b => b.Url).ToHashSet(StringComparer.Ordinal);
            foreach (var item in chunk)
            {
                if (!existing.Add(item.Url)) continue;
                _db.Bookmarks.Add(new Bookmark
                {
                    Id = Guid.NewGuid(), UserId = userId, Title = item.Title, Url = item.Url,
                    CreatedAt = DateTimeOffset.UtcNow
                });
                added++;
            }
            _db.SaveChanges();
        }
        transaction.Commit();
        return added;
    }

    public Bookmark UpsertBookmark(Guid userId, string title, string url)
    {
        var normalizedUrl = (url ?? string.Empty).Trim();
        var existing = _db.Bookmarks.FirstOrDefault(b => b.UserId == userId && b.Url == normalizedUrl);
        if (existing is not null)
        {
            if (!string.IsNullOrWhiteSpace(title)) existing.Title = title.Trim();
            _db.SaveChanges();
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
        _db.SaveChanges();
        return bm;
    }

    public bool DeleteBookmark(Guid userId, Guid bookmarkId)
    {
        var bm = _db.Bookmarks.FirstOrDefault(b => b.Id == bookmarkId && b.UserId == userId);
        if (bm is null) return false;
        _db.Bookmarks.Remove(bm);
        _db.SaveChanges();
        return true;
    }

    BookmarkInventory IBrowserRepository.InspectBookmarks(Guid userId) => Inventory(userId);

    private BookmarkInventory Inventory(Guid userId) => BookmarkInventory.Measure(
        _db.Bookmarks.AsNoTracking().Where(b => b.UserId == userId).OrderBy(b => b.Id).AsEnumerable());

    bool IBrowserRepository.RemoveBookmarks(Guid userId, Func<BookmarkInventory, Func<int>, bool> execute)
    {
        // EF SQLite starts an immediate transaction. Check the revision and delete
        // inside the same write reservation, including the entire unloaded tail.
        using var transaction = _db.Database.BeginTransaction();
        if (!execute(Inventory(userId), () => _db.Bookmarks.Where(b => b.UserId == userId).ExecuteDelete()))
            return false;
        transaction.Commit();
        return true;
    }

    // ── history ──

    public IReadOnlyList<HistoryEntry> ListHistory(Guid userId, int offset, int limit)
        => _db.History.FromSqlInterpolated($"""
            SELECT * FROM "history_entries"
            WHERE "UserId" = {userId}
            ORDER BY "LastVisitedAt" DESC, "Id" DESC
            LIMIT {BrowserQueryLimits.PageSize(limit)} OFFSET {BrowserQueryLimits.Offset(offset)}
            """)
            .AsNoTracking()
            .ToList();

    public HistoryEntry UpsertHistory(Guid userId, string title, string url)
    {
        var normalizedUrl = (url ?? string.Empty).Trim();
        var now = DateTimeOffset.UtcNow;
        var existing = _db.History.FirstOrDefault(h => h.UserId == userId && h.Url == normalizedUrl);
        if (existing is not null)
        {
            existing.VisitCount++;
            existing.LastVisitedAt = now;
            if (!string.IsNullOrWhiteSpace(title)) existing.Title = title.Trim();
            _db.SaveChanges();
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
        _db.SaveChanges();
        return h;
    }

    public bool DeleteHistory(Guid userId, Guid entryId)
    {
        var h = _db.History.FirstOrDefault(x => x.Id == entryId && x.UserId == userId);
        if (h is null) return false;
        _db.History.Remove(h);
        _db.SaveChanges();
        return true;
    }

    public int ClearHistory(Guid userId)
    {
        var rows = _db.History.Where(h => h.UserId == userId).ExecuteDelete();
        return rows;
    }
}
