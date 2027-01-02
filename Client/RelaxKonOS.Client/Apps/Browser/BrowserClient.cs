using IBrowserData = RelaxKonOS.AppSDK.IBrowserData;
using System.Net.Http.Json;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Client.Apps.Browser;

/// <summary>IBrowserData 的 typed HttpClient 实现。
/// 不 mutate HttpClient.BaseAddress，每个请求用 <see cref="IAuthSession.EffectiveBaseUrl"/> 构造绝对 URI（避免共享实例并发竞态）。
/// 请求及刷新重试绑定到同一登录和传输地址，切换后丢弃旧结果。
/// 失败读 ProblemDetails 抛 <see cref="RelaxKonOsAuthException"/>（与 <see cref="RelaxKonOsClient"/> / ExplorerClient 同源）。</summary>
public sealed class BrowserClient : IBrowserData
{
    private readonly HttpClient _http;
    private readonly IAuthSession _session;

    public BrowserClient(HttpClient http, IAuthSession session)
    {
        _http = http;
        _session = session;
    }

    public Task<BrowserSettingsDto> GetSettingsAsync(CancellationToken ct = default)
        => SendAsync<BrowserSettingsDto>(HttpMethod.Get, BrowserApiRoutes.Settings, ct: ct);

    private static string RequireAddress(string url) => BrowserAddress.CanSync(url)
        ? url : throw new ArgumentException("Invalid browser address.", nameof(url));

    public Task<BrowserSettingsDto> SaveSettingsAsync(BrowserSettingsDto settings, CancellationToken ct = default)
    {
        if (!string.IsNullOrEmpty(settings.HomePage)) RequireAddress(settings.HomePage);
        return SendAsync<BrowserSettingsDto>(HttpMethod.Put, BrowserApiRoutes.Settings, body: settings, ct: ct);
    }

    public Task<IReadOnlyList<BookmarkDto>> ListBookmarksAsync(int offset = 0, int limit = BrowserQueryLimits.DefaultPageSize, CancellationToken ct = default)
        => SendAsync<IReadOnlyList<BookmarkDto>>(HttpMethod.Get, BrowserApiRoutes.Bookmarks + $"?offset={BrowserQueryLimits.Offset(offset)}&limit={BrowserQueryLimits.PageSize(limit)}", ct: ct);

    public async Task<BookmarkDto?> FindBookmarkAsync(string url, CancellationToken ct = default)
    {
        var result = await SendAsync<BookmarkLookupResult>(HttpMethod.Post, BrowserApiRoutes.BookmarkLookup,
            new BookmarkLookupRequest(RequireAddress(url)), ct);
        if (result.Bookmark is { } item && (item.Url != url || item.Id == Guid.Empty))
            throw new InvalidDataException("Unexpected bookmark result.");
        return result.Bookmark;
    }

    public Task<BookmarkDto> AddBookmarkAsync(string title, string url, CancellationToken ct = default)
        => SendAsync<BookmarkDto>(HttpMethod.Post, BrowserApiRoutes.BookmarksCreate,
            body: new CreateBookmarkRequest(title, RequireAddress(url)), ct: ct);

    public Task DeleteBookmarkAsync(Guid id, CancellationToken ct = default) =>
        DeleteAsync(BrowserApiRoutes.BookmarksDelete.Replace("{id}", id.ToString("D")), ct);

    public Task<BookmarkRemovalReceipt> GetBookmarkRemovalReceiptAsync(string planId, CancellationToken ct = default)
    {
        if (!BrowserApiRoutes.IsRemovalPlanId(planId)) throw new ArgumentException(nameof(planId));
        return WorkspaceRequest.SendAsync(_http, _session, HttpMethod.Get,
            BrowserApiRoutes.RemovalReceipt.Replace("{planId}", planId), null, ReadAsync<BookmarkRemovalReceipt>,
            ct, "browser.error.not_signed_in", "browser.error.control_required", requireControl: true);
    }

    public Task<BrowserBackup> BackupBookmarksAsync(CancellationToken ct = default) =>
        SendAsync<BrowserBackup>(HttpMethod.Post, BrowserApiRoutes.Backup, ct: ct);

    public Task<BrowserRestoreResult> RestoreBookmarksAsync(BrowserBackup backup, CancellationToken ct = default) =>
        SendAsync<BrowserRestoreResult>(HttpMethod.Post, BrowserApiRoutes.Restore, body: backup, ct: ct);

    public Task<BookmarkRemovalReview> ReviewBookmarkUninstallAsync(CancellationToken ct = default) =>
        SendAsync<BookmarkRemovalReview>(HttpMethod.Post, BrowserApiRoutes.UninstallReview, ct: ct);

    public Task<BookmarkUninstallAuthorization> AuthorizeBookmarkUninstallAsync(BookmarkRemovalRequest request, CancellationToken ct = default) =>
        SendAsync<BookmarkUninstallAuthorization>(HttpMethod.Post, BrowserApiRoutes.UninstallAuthorize, request, ct);

    public Task RevokeBookmarkUninstallAsync(string authorizationId, CancellationToken ct = default)
    {
        if (!BrowserApiRoutes.IsUninstallAuthorizationId(authorizationId)) throw new ArgumentException(nameof(authorizationId));
        return SendBoundAsync(HttpMethod.Post, BrowserApiRoutes.UninstallRevoke, new RevokeUninstallRequest(authorizationId),
            async (response, token) =>
            {
                await EnsureSuccessAsync(response, token);
                UninstallResponse.Require(response, System.Net.HttpStatusCode.NoContent);
                return true;
            }, ct);
    }

    public Task<HistoryRemovalReview> ReviewHistoryUninstallAsync(CancellationToken ct = default) =>
        SendAsync<HistoryRemovalReview>(HttpMethod.Post, BrowserApiRoutes.HistoryUninstallReview, ct: ct);

    public Task<HistoryUninstallAuthorization> AuthorizeHistoryUninstallAsync(HistoryRemovalRequest request, CancellationToken ct = default) =>
        SendAsync<HistoryUninstallAuthorization>(HttpMethod.Post, BrowserApiRoutes.HistoryUninstallAuthorize, request, ct);

    public Task RevokeHistoryUninstallAsync(string authorizationId, CancellationToken ct = default)
    {
        if (!BrowserApiRoutes.IsHistoryUninstallAuthorizationId(authorizationId)) throw new ArgumentException(nameof(authorizationId));
        return SendBoundAsync(HttpMethod.Post, BrowserApiRoutes.HistoryUninstallRevoke, new RevokeUninstallRequest(authorizationId),
            async (response, token) =>
            {
                await EnsureSuccessAsync(response, token);
                UninstallResponse.Require(response, System.Net.HttpStatusCode.NoContent);
                return true;
            }, ct);
    }

    public Task<BookmarkRemovalReview> ReviewBookmarkRemovalAsync(CancellationToken ct = default) =>
        SendAsync<BookmarkRemovalReview>(HttpMethod.Post, BrowserApiRoutes.RemovalReview, ct: ct);

    public Task<BookmarkRemovalReceipt> RemoveBookmarksAsync(BookmarkRemovalRequest request, CancellationToken ct = default) =>
        SendAsync<BookmarkRemovalReceipt>(HttpMethod.Post, BrowserApiRoutes.RemovalApply, body: request, ct: ct);

    public Task<IReadOnlyList<HistoryEntryDto>> ListHistoryAsync(int offset = 0, int limit = BrowserQueryLimits.DefaultPageSize, CancellationToken ct = default)
        => SendAsync<IReadOnlyList<HistoryEntryDto>>(HttpMethod.Get, BrowserApiRoutes.History + $"?offset={BrowserQueryLimits.Offset(offset)}&limit={BrowserQueryLimits.PageSize(limit)}", ct: ct);

    public Task<HistoryEntryDto> RecordVisitAsync(string title, string url, CancellationToken ct = default)
        => SendAsync<HistoryEntryDto>(HttpMethod.Post, BrowserApiRoutes.HistoryCreate,
            body: new CreateHistoryEntryRequest(title, RequireAddress(url)), ct: ct);

    public Task DeleteHistoryAsync(Guid id, CancellationToken ct = default) =>
        DeleteAsync(BrowserApiRoutes.HistoryDelete.Replace("{id}", id.ToString("D")), ct);

    public Task<HistoryRemovalReview> ReviewHistoryRemovalAsync(CancellationToken ct = default) =>
        SendAsync<HistoryRemovalReview>(HttpMethod.Post, BrowserApiRoutes.HistoryRemovalReview, ct: ct);

    public Task<HistoryRemovalReceipt> RemoveHistoryAsync(HistoryRemovalRequest request, CancellationToken ct = default) =>
        SendAsync<HistoryRemovalReceipt>(HttpMethod.Post, BrowserApiRoutes.HistoryRemovalApply, body: request, ct: ct);

    public Task<HistoryRemovalReceipt> GetHistoryRemovalReceiptAsync(string planId, CancellationToken ct = default)
    {
        if (!BrowserApiRoutes.IsRemovalPlanId(planId)) throw new ArgumentException(nameof(planId));
        return WorkspaceRequest.SendAsync(_http, _session, HttpMethod.Get,
            BrowserApiRoutes.HistoryRemovalReceipt.Replace("{planId}", planId), null, (response, token) =>
            {
                if (response.IsSuccessStatusCode) UninstallResponse.Require(response);
                return ReadAsync<HistoryRemovalReceipt>(response, token);
            },
            ct, "browser.error.not_signed_in", "browser.error.control_required", requireControl: true);
    }

    private Task DeleteAsync(string route, CancellationToken ct) =>
        SendBoundAsync(HttpMethod.Delete, route, null, async (response, token) =>
        {
            await EnsureSuccessAsync(response, token);
            return true;
        }, ct);

    private Task<T> SendAsync<T>(HttpMethod method, string route, object? body = null, CancellationToken ct = default) =>
        SendBoundAsync(method, route, body, (response, token) =>
        {
            if (response.IsSuccessStatusCode && route is BrowserApiRoutes.UninstallReview or BrowserApiRoutes.UninstallAuthorize
                or BrowserApiRoutes.HistoryUninstallReview or BrowserApiRoutes.HistoryUninstallAuthorize
                or BrowserApiRoutes.HistoryRemovalReview or BrowserApiRoutes.HistoryRemovalApply)
                UninstallResponse.Require(response);
            return ReadAsync<T>(response, token);
        }, ct);

    private Task<T> SendBoundAsync<T>(HttpMethod method, string route, object? body,
        Func<HttpResponseMessage, CancellationToken, Task<T>> read, CancellationToken ct) =>
        WorkspaceRequest.SendAsync(_http, _session, method, route, (request, _) =>
        {
            if (method != HttpMethod.Get) AuthenticatedHttpHandler.PreventReplay(request);
            if (body is not null) request.Content = JsonContent.Create(body, options: RelaxKonOsJsonOptions.Default);
        }, read, ct, "browser.error.not_signed_in", "browser.error.control_required",
            readOnlyPost: route == BrowserApiRoutes.BookmarkLookup);

    private static async Task<T> ReadAsync<T>(HttpResponseMessage resp, CancellationToken ct)
    {
        if (!resp.IsSuccessStatusCode) await EnsureSuccessAsync(resp, ct);
        return await resp.Content.ReadFromJsonAsync<T>(RelaxKonOsJsonOptions.Default, ct)
            ?? throw new RelaxKonOsAuthException(NoBodyProblem());
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        if (resp.IsSuccessStatusCode) return;
        ProblemDetails? problem = null;
        try { problem = await resp.Content.ReadFromJsonAsync<ProblemDetails>(RelaxKonOsJsonOptions.Default, ct); }
        catch { /* 非 JSON 错误体回退通用错误 */ }
        throw problem is null || problem.Status != (int)resp.StatusCode || string.IsNullOrWhiteSpace(problem.Type) ||
            string.IsNullOrWhiteSpace(problem.Title)
            ? new RelaxKonOsAuthException(new ProblemDetails(
                "https://relaxkonos.app/problems/http-error", $"HTTP {(int)resp.StatusCode}",
                (int)resp.StatusCode, resp.ReasonPhrase, null))
            : new RelaxKonOsAuthException(problem);
    }

    private static ProblemDetails NoBodyProblem()
        => new("https://relaxkonos.app/problems/empty-response", LocalizedText.Get("common.error.empty_response_title"), 500, LocalizedText.Get("common.error.empty_response_detail"), null);
}
