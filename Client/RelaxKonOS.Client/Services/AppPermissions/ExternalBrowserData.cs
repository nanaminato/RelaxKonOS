using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Browser;

namespace RelaxKonOS.Client.Services.AppPermissions;

internal sealed class ExternalBrowserData(IBrowserData client, ExternalServerConnection connection) : IBrowserData
{
    public Task<BrowserSettingsDto> GetSettingsAsync(CancellationToken ct) =>
        RunAsync(() => client.GetSettingsAsync(ct), ct);

    public Task<BrowserSettingsDto> SaveSettingsAsync(BrowserSettingsDto settings, CancellationToken ct) =>
        RunAsync(() => client.SaveSettingsAsync(settings, ct), ct);

    public Task<IReadOnlyList<BookmarkDto>> ListBookmarksAsync(int offset, int limit, CancellationToken ct) =>
        RunAsync(() => client.ListBookmarksAsync(offset, limit, ct), ct);

    public Task<BookmarkDto?> FindBookmarkAsync(string url, CancellationToken ct) =>
        RunAsync(() => client.FindBookmarkAsync(url, ct), ct);

    public Task<BookmarkDto> AddBookmarkAsync(string title, string url, CancellationToken ct) =>
        RunAsync(() => client.AddBookmarkAsync(title, url, ct), ct);

    public Task DeleteBookmarkAsync(Guid id, CancellationToken ct) =>
        RunAsync(() => client.DeleteBookmarkAsync(id, ct), ct);

    public Task<BookmarkRemovalReview> ReviewBookmarkUninstallAsync(CancellationToken ct) =>
        RunAsync(() => client.ReviewBookmarkUninstallAsync(ct), ct);

    public Task<BookmarkUninstallAuthorization> AuthorizeBookmarkUninstallAsync(BookmarkRemovalRequest request, CancellationToken ct) =>
        RunAsync(() => client.AuthorizeBookmarkUninstallAsync(request, ct), ct);

    public Task RevokeBookmarkUninstallAsync(string authorizationId, CancellationToken ct) =>
        RunAsync(() => client.RevokeBookmarkUninstallAsync(authorizationId, ct), ct);

    public Task<HistoryRemovalReview> ReviewHistoryUninstallAsync(CancellationToken ct) =>
        RunAsync(() => client.ReviewHistoryUninstallAsync(ct), ct);

    public Task<HistoryUninstallAuthorization> AuthorizeHistoryUninstallAsync(HistoryRemovalRequest request, CancellationToken ct) =>
        RunAsync(() => client.AuthorizeHistoryUninstallAsync(request, ct), ct);

    public Task RevokeHistoryUninstallAsync(string authorizationId, CancellationToken ct) =>
        RunAsync(() => client.RevokeHistoryUninstallAsync(authorizationId, ct), ct);

    public Task<BookmarkRemovalReview> ReviewBookmarkRemovalAsync(CancellationToken ct) =>
        RunAsync(() => client.ReviewBookmarkRemovalAsync(ct), ct);

    public Task<BookmarkRemovalReceipt> RemoveBookmarksAsync(BookmarkRemovalRequest request, CancellationToken ct) =>
        RunAsync(() => client.RemoveBookmarksAsync(request, ct), ct);

    public Task<BookmarkRemovalReceipt> GetBookmarkRemovalReceiptAsync(string planId, CancellationToken ct) =>
        RunAsync(() => client.GetBookmarkRemovalReceiptAsync(planId, ct), ct);

    public Task<BrowserBackup> BackupBookmarksAsync(CancellationToken ct) =>
        RunAsync(() => client.BackupBookmarksAsync(ct), ct);

    public Task<BrowserRestoreResult> RestoreBookmarksAsync(BrowserBackup backup, CancellationToken ct) =>
        RunAsync(() => client.RestoreBookmarksAsync(backup, ct), ct);

    public Task<IReadOnlyList<HistoryEntryDto>> ListHistoryAsync(int offset, int limit, CancellationToken ct) =>
        RunAsync(() => client.ListHistoryAsync(offset, limit, ct), ct);

    public Task<HistoryEntryDto> RecordVisitAsync(string title, string url, CancellationToken ct) =>
        RunAsync(() => client.RecordVisitAsync(title, url, ct), ct);

    public Task DeleteHistoryAsync(Guid id, CancellationToken ct) =>
        RunAsync(() => client.DeleteHistoryAsync(id, ct), ct);

    public Task<HistoryRemovalReview> ReviewHistoryRemovalAsync(CancellationToken ct) =>
        RunAsync(() => client.ReviewHistoryRemovalAsync(ct), ct);

    public Task<HistoryRemovalReceipt> RemoveHistoryAsync(HistoryRemovalRequest request, CancellationToken ct) =>
        RunAsync(() => client.RemoveHistoryAsync(request, ct), ct);

    public Task<HistoryRemovalReceipt> GetHistoryRemovalReceiptAsync(string planId, CancellationToken ct) =>
        RunAsync(() => client.GetHistoryRemovalReceiptAsync(planId, ct), ct);

    private async Task<T> RunAsync<T>(Func<Task<T>> operation, CancellationToken ct)
    {
        CheckConnection(ct);
        var result = await operation();
        CheckConnection(ct);
        return result;
    }

    private async Task RunAsync(Func<Task> operation, CancellationToken ct)
    {
        CheckConnection(ct);
        await operation();
        CheckConnection(ct);
    }

    private void CheckConnection(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!connection.IsCurrent) throw new InvalidOperationException("The application's browser session has changed.");
    }
}
