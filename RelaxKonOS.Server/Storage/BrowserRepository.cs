using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Server.Domain;

namespace RelaxKonOS.Server.Storage;

/// <summary>浏览器书签与历史记录仓储。按用户隔离。同用户的 URL 唯一约束（bookmark）/ 合并（history）由实现保证。
/// 与 User/Workspace/Device 仓储同模式：InMemory（开发回退）与 Sqlite（默认，持久化）。</summary>
public interface IBrowserRepository
{
    // ── bookmarks ──
    IReadOnlyList<Bookmark> ListBookmarks(Guid userId, int offset, int limit, string? url = null);
    Bookmark UpsertBookmark(Action requireControl, Guid userId, string title, string url);
    IReadOnlyList<Bookmark> SnapshotBookmarks(Guid userId);
    int? MergeBookmarks(Guid userId, IReadOnlyList<CreateBookmarkRequest> entries, Func<bool> mayCommit);
    bool DeleteBookmark(Action requireControl, Guid userId, Guid bookmarkId);
    internal BrowserInventory InspectBookmarks(Guid userId);
    internal bool RemoveBookmarks(Guid userId, Guid workspaceId, BookmarkRemovalReceipt receipt,
        Func<BrowserInventory, Func<int>, bool> execute, Func<bool> canCommit);
    internal BookmarkRemovalReceipt? FindBookmarkRemoval(Guid userId, Guid workspaceId, string planId);

    // ── history ──
    IReadOnlyList<HistoryEntry> ListHistory(Guid userId, int offset, int limit);
    HistoryEntry UpsertHistory(Action requireControl, Guid userId, string title, string url);
    bool DeleteHistory(Action requireControl, Guid userId, Guid entryId);
    internal BrowserInventory InspectHistory(Guid userId);
    internal bool RemoveHistory(Guid userId, Guid workspaceId, HistoryRemovalReceipt receipt,
        Func<BrowserInventory, Func<int>, bool> execute, Func<bool> canCommit);
    internal HistoryRemovalReceipt? FindHistoryRemoval(Guid userId, Guid workspaceId, string planId);
}

/// <summary>内存实现。Singleton。锁内同步两个字典按 (userId, url) 索引。内存实现，重启丢失（与 InMemory 仓储一致）。</summary>
public sealed class InMemoryBrowserRepository : IBrowserRepository
{
    private readonly object _gate = new();
    private readonly Dictionary<string, (Guid User, Guid Workspace, BookmarkRemovalReceipt Receipt)> _removals = new();
    private readonly Dictionary<string, (Guid User, Guid Workspace, HistoryRemovalReceipt Receipt)> _historyRemovals = new();
    private readonly Dictionary<(Guid userId, string url), Bookmark> _bookmarks = new();
    private readonly Dictionary<Guid, Bookmark> _bookmarkById = new();
    private readonly Dictionary<(Guid userId, string url), HistoryEntry> _history = new();
    private readonly Dictionary<Guid, HistoryEntry> _historyById = new();

    public IReadOnlyList<Bookmark> ListBookmarks(Guid userId, int offset, int limit, string? url = null)
    {
        lock (_gate)
        {
            return _bookmarks.Where(kv => kv.Key.userId == userId && (url is null || kv.Key.url == NormalizeUrl(url)))
                     .Select(kv => kv.Value)
                     .OrderBy(b => b.Title, StringComparer.Ordinal)
                     .ThenBy(b => b.Id.ToString("D"), StringComparer.Ordinal)
                     .Skip(BrowserQueryLimits.Offset(offset))
                     .Take(BrowserQueryLimits.PageSize(limit))
                     .Select(Copy)
                     .ToList();
        }
    }

    public IReadOnlyList<Bookmark> SnapshotBookmarks(Guid userId)
    {
        lock (_gate)
            return _bookmarks.Values.Where(b => b.UserId == userId)
                .Take(BrowserBackup.MaximumBookmarks + 1).Select(Copy).ToArray();
    }

    public int? MergeBookmarks(Guid userId, IReadOnlyList<CreateBookmarkRequest> entries, Func<bool> mayCommit)
    {
        lock (_gate)
        {
            var pending = entries.DistinctBy(item => NormalizeUrl(item.Url))
                .Where(item => !_bookmarks.ContainsKey((userId, NormalizeUrl(item.Url)))).ToArray();
            if (!mayCommit()) return null;
            foreach (var item in pending) UpsertBookmarkLocked(userId, item.Title, item.Url);
            return pending.Length;
        }
    }

    public Bookmark UpsertBookmark(Action requireControl, Guid userId, string title, string url)
    {
        lock (_gate)
        {
            requireControl();
            return UpsertBookmarkLocked(userId, title, url);
        }
    }

    private Bookmark UpsertBookmarkLocked(Guid userId, string title, string url)
    {
        (Guid userId, string url) key = (userId, NormalizeUrl(url));
        if (_bookmarks.TryGetValue(key, out var existing))
        {
            // 同 URL：更新 Title（不重置 CreatedAt）
            existing.Title = string.IsNullOrWhiteSpace(title) ? existing.Title : title.Trim();
            return Copy(existing);
        }
        var bm = new Bookmark
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Title = DeriveTitle(title, url),
            Url = key.url,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        _bookmarks[key] = bm;
        _bookmarkById[bm.Id] = bm;
        return Copy(bm);
    }

    public bool DeleteBookmark(Action requireControl, Guid userId, Guid bookmarkId)
    {
        lock (_gate)
        {
            requireControl();
            if (!_bookmarkById.TryGetValue(bookmarkId, out var bm) || bm.UserId != userId) return false;
            _bookmarkById.Remove(bookmarkId);
            _bookmarks.Remove((userId, bm.Url), out _);
            return true;
        }
    }

    BrowserInventory IBrowserRepository.InspectBookmarks(Guid userId)
    {
        lock (_gate) return Inventory(userId);
    }

    private BrowserInventory Inventory(Guid userId) =>
        BrowserInventory.Measure(_bookmarks.Values.Where(b => b.UserId == userId).OrderBy(b => b.Id));

    bool IBrowserRepository.RemoveBookmarks(Guid userId, Guid workspaceId, BookmarkRemovalReceipt receipt,
        Func<BrowserInventory, Func<int>, bool> execute, Func<bool> canCommit)
    {
        lock (_gate)
        {
            if (_removals.ContainsKey(receipt.PlanId)) return false;
            // Stage the selected records until both the coordinator and the
            // final authorization check have succeeded under the same lock.
            var rows = _bookmarks.Values.Where(b => b.UserId == userId).OrderBy(b => b.Id).ToArray();
            var staged = false;
            if (rows.Length != receipt.Removed ||
                !execute(BrowserInventory.Measure(rows), () => { staged = true; return rows.Length; }) ||
                !staged || !canCommit()) return false;
            _removals.Add(receipt.PlanId, (userId, workspaceId, receipt));
            foreach (var row in rows)
            {
                _bookmarkById.Remove(row.Id);
                _bookmarks.Remove((userId, row.Url));
            }
            return true;
        }
    }

    BookmarkRemovalReceipt? IBrowserRepository.FindBookmarkRemoval(Guid userId, Guid workspaceId, string planId)
    {
        lock (_gate)
            return _removals.TryGetValue(planId, out var entry) && entry.User == userId && entry.Workspace == workspaceId
                ? entry.Receipt : null;
    }

    public IReadOnlyList<HistoryEntry> ListHistory(Guid userId, int offset, int limit)
    {
        lock (_gate)
        {
            return _history.Where(kv => kv.Key.userId == userId)
                   .Select(kv => kv.Value)
                   .OrderByDescending(h => h.LastVisitedAt)
                   .ThenByDescending(h => h.Id.ToString("D"), StringComparer.Ordinal)
                   .Skip(BrowserQueryLimits.Offset(offset))
                   .Take(BrowserQueryLimits.PageSize(limit))
                   .Select(Copy)
                   .ToList();
        }
    }

    public HistoryEntry UpsertHistory(Action requireControl, Guid userId, string title, string url)
    {
        lock (_gate)
        {
            requireControl();
            (Guid userId, string url) key = (userId, NormalizeUrl(url));
            var now = DateTimeOffset.UtcNow;
            if (_history.TryGetValue(key, out var existing))
            {
                existing.VisitCount++;
                existing.LastVisitedAt = now;
                if (!string.IsNullOrWhiteSpace(title)) existing.Title = title.Trim();
                return Copy(existing);
            }
            var h = new HistoryEntry
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                Title = DeriveTitle(title, url),
                Url = key.url,
                VisitCount = 1,
                FirstVisitedAt = now,
                LastVisitedAt = now,
            };
            _history[key] = h;
            _historyById[h.Id] = h;
            return Copy(h);
        }
    }

    public bool DeleteHistory(Action requireControl, Guid userId, Guid entryId)
    {
        lock (_gate)
        {
            requireControl();
            if (!_historyById.TryGetValue(entryId, out var h) || h.UserId != userId) return false;
            _historyById.Remove(entryId);
            _history.Remove((userId, h.Url), out _);
            return true;
        }
    }

    BrowserInventory IBrowserRepository.InspectHistory(Guid userId)
    {
        lock (_gate) return HistoryInventory(userId);
    }

    private BrowserInventory HistoryInventory(Guid userId) =>
        BrowserInventory.Measure(_history.Values.Where(b => b.UserId == userId).OrderBy(b => b.Id));

    bool IBrowserRepository.RemoveHistory(Guid userId, Guid workspaceId, HistoryRemovalReceipt receipt,
        Func<BrowserInventory, Func<int>, bool> execute, Func<bool> canCommit)
    {
        lock (_gate)
        {
            if (_historyRemovals.ContainsKey(receipt.PlanId)) return false;
            // Stage the selected records until both the coordinator and the
            // final authorization check have succeeded under the same lock.
            var rows = _history.Values.Where(b => b.UserId == userId).OrderBy(b => b.Id).ToArray();
            var staged = false;
            if (rows.Length != receipt.Removed ||
                !execute(BrowserInventory.Measure(rows), () => { staged = true; return rows.Length; }) ||
                !staged || !canCommit()) return false;
            _historyRemovals.Add(receipt.PlanId, (userId, workspaceId, receipt));
            foreach (var row in rows)
            {
                _historyById.Remove(row.Id);
                _history.Remove((userId, row.Url));
            }
            return true;
        }
    }

    HistoryRemovalReceipt? IBrowserRepository.FindHistoryRemoval(Guid userId, Guid workspaceId, string planId)
    {
        lock (_gate)
            return _historyRemovals.TryGetValue(planId, out var entry) && entry.User == userId && entry.Workspace == workspaceId
                ? entry.Receipt : null;
    }

    private static Bookmark Copy(Bookmark value) => new()
    {
        Id = value.Id, UserId = value.UserId, Title = value.Title, Url = value.Url, CreatedAt = value.CreatedAt
    };

    private static HistoryEntry Copy(HistoryEntry value) => new()
    {
        Id = value.Id, UserId = value.UserId, Title = value.Title, Url = value.Url,
        VisitCount = value.VisitCount, FirstVisitedAt = value.FirstVisitedAt, LastVisitedAt = value.LastVisitedAt
    };

    private static string NormalizeUrl(string url) => (url ?? string.Empty).Trim();

    private static string DeriveTitle(string title, string url)
        => string.IsNullOrWhiteSpace(title) ? (url?.Trim() ?? "Untitled") : title.Trim();
}

// Count and hash the entire account, including unloaded pages. Neither the
// browser backup limit nor display ordering determines the deletion scope.
internal sealed record BrowserInventory(int Count, string Revision)
{
    internal static BrowserInventory Measure<T>(IEnumerable<T> ordered)
    {
        using var digest = System.Security.Cryptography.IncrementalHash.CreateHash(
            System.Security.Cryptography.HashAlgorithmName.SHA256);
        var count = 0;
        foreach (var row in ordered)
        {
            digest.AppendData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(row));
            count = checked(count + 1);
        }
        return new(count, Convert.ToHexString(digest.GetHashAndReset()));
    }
}
