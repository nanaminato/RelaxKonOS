using RelaxKonOS.Protocol.Browser;

namespace RelaxKonOS.AppSDK;

public sealed record BrowserLocalPaths(string WebViewDirectory, string DiagnosticsLogPath);

/// <summary>Server-backed personal browser data for the authenticated workspace.</summary>
public interface IBrowserData
{
    // ── persistent browser settings ──
    Task<BrowserSettingsDto> GetSettingsAsync(CancellationToken ct = default);
    Task<BrowserSettingsDto> SaveSettingsAsync(BrowserSettingsDto settings, CancellationToken ct = default);

    // ── bookmarks ──
    Task<IReadOnlyList<BookmarkDto>> ListBookmarksAsync(int offset = 0, int limit = BrowserQueryLimits.DefaultPageSize, CancellationToken ct = default);
    Task<BookmarkDto?> FindBookmarkAsync(string url, CancellationToken ct = default);
    Task<BookmarkDto> AddBookmarkAsync(string title, string url, CancellationToken ct = default);
    Task DeleteBookmarkAsync(Guid id, CancellationToken ct = default);
    Task<BookmarkRemovalReview> ReviewBookmarkUninstallAsync(CancellationToken ct = default);
    Task<BookmarkUninstallAuthorization> AuthorizeBookmarkUninstallAsync(BookmarkRemovalRequest request, CancellationToken ct = default);
    Task RevokeBookmarkUninstallAsync(string authorizationId, CancellationToken ct = default);
    Task<HistoryRemovalReview> ReviewHistoryUninstallAsync(CancellationToken ct = default);
    Task<HistoryUninstallAuthorization> AuthorizeHistoryUninstallAsync(HistoryRemovalRequest request, CancellationToken ct = default);
    Task RevokeHistoryUninstallAsync(string authorizationId, CancellationToken ct = default);
    Task<BookmarkRemovalReview> ReviewBookmarkRemovalAsync(CancellationToken ct = default);
    Task<BookmarkRemovalReceipt> RemoveBookmarksAsync(BookmarkRemovalRequest request, CancellationToken ct = default);
    Task<BookmarkRemovalReceipt> GetBookmarkRemovalReceiptAsync(string planId, CancellationToken ct = default);
    Task<BrowserBackup> BackupBookmarksAsync(CancellationToken ct = default);
    Task<BrowserRestoreResult> RestoreBookmarksAsync(BrowserBackup backup, CancellationToken ct = default);

    // ── history ──
    Task<IReadOnlyList<HistoryEntryDto>> ListHistoryAsync(int offset = 0, int limit = BrowserQueryLimits.DefaultPageSize, CancellationToken ct = default);
    Task<HistoryEntryDto> RecordVisitAsync(string title, string url, CancellationToken ct = default);
    Task DeleteHistoryAsync(Guid id, CancellationToken ct = default);
    Task<HistoryRemovalReview> ReviewHistoryRemovalAsync(CancellationToken ct = default);
    Task<HistoryRemovalReceipt> RemoveHistoryAsync(HistoryRemovalRequest request, CancellationToken ct = default);
    Task<HistoryRemovalReceipt> GetHistoryRemovalReceiptAsync(string planId, CancellationToken ct = default);
}
