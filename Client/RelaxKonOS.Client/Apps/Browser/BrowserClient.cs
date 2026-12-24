using IBrowserData = RelaxKonOS.AppSDK.IBrowserData;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Client.Apps.Browser;

/// <summary>IBrowserData 的 typed HttpClient 实现。
/// 不 mutate HttpClient.BaseAddress，每个请求用 <see cref="IAuthSession.EffectiveBaseUrl"/> 构造绝对 URI（避免共享实例并发竞态）。
/// Authorization 头从 <see cref="IAuthSession.Tokens"/> 取；未登录抛 <see cref="InvalidOperationException"/>。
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

    public Task<BrowserSettingsDto> SaveSettingsAsync(BrowserSettingsDto settings, CancellationToken ct = default)
        => SendAsync<BrowserSettingsDto>(HttpMethod.Put, BrowserApiRoutes.Settings, body: settings, ct: ct);

    public Task<IReadOnlyList<BookmarkDto>> ListBookmarksAsync(int offset = 0, int limit = BrowserQueryLimits.DefaultPageSize, string? url = null, CancellationToken ct = default)
        => SendAsync<IReadOnlyList<BookmarkDto>>(HttpMethod.Get, BrowserApiRoutes.Bookmarks + $"?offset={BrowserQueryLimits.Offset(offset)}&limit={BrowserQueryLimits.PageSize(limit)}" + (url is null ? "" : "&url=" + Uri.EscapeDataString(url)), ct: ct);

    public Task<BookmarkDto> AddBookmarkAsync(string title, string url, CancellationToken ct = default)
        => SendAsync<BookmarkDto>(HttpMethod.Post, BrowserApiRoutes.BookmarksCreate,
            body: new CreateBookmarkRequest(title, url), ct: ct);

    public async Task DeleteBookmarkAsync(Guid id, CancellationToken ct = default)
    {
        using var resp = await SendRawAsync(HttpMethod.Delete,
            BrowserApiRoutes.BookmarksDelete.Replace("{id}", id.ToString("D")), ct: ct);
        await EnsureSuccessAsync(resp, ct);
    }

    public Task<BrowserBackup> BackupBookmarksAsync(CancellationToken ct = default) =>
        SendAsync<BrowserBackup>(HttpMethod.Post, BrowserApiRoutes.Backup, ct: ct);

    public Task<BrowserRestoreResult> RestoreBookmarksAsync(BrowserBackup backup, CancellationToken ct = default) =>
        SendAsync<BrowserRestoreResult>(HttpMethod.Post, BrowserApiRoutes.Restore, body: backup, ct: ct);

    public async Task ClearBookmarksAsync(CancellationToken ct = default)
    {
        using var resp = await SendRawAsync(HttpMethod.Delete, BrowserApiRoutes.BookmarksClear, ct: ct);
        await EnsureSuccessAsync(resp, ct);
    }

    public Task<IReadOnlyList<HistoryEntryDto>> ListHistoryAsync(int offset = 0, int limit = BrowserQueryLimits.DefaultPageSize, CancellationToken ct = default)
        => SendAsync<IReadOnlyList<HistoryEntryDto>>(HttpMethod.Get, BrowserApiRoutes.History + $"?offset={BrowserQueryLimits.Offset(offset)}&limit={BrowserQueryLimits.PageSize(limit)}", ct: ct);

    public Task<HistoryEntryDto> RecordVisitAsync(string title, string url, CancellationToken ct = default)
        => SendAsync<HistoryEntryDto>(HttpMethod.Post, BrowserApiRoutes.HistoryCreate,
            body: new CreateHistoryEntryRequest(title, url), ct: ct);

    public async Task DeleteHistoryAsync(Guid id, CancellationToken ct = default)
    {
        using var resp = await SendRawAsync(HttpMethod.Delete,
            BrowserApiRoutes.HistoryDelete.Replace("{id}", id.ToString("D")), ct: ct);
        await EnsureSuccessAsync(resp, ct);
    }

    public async Task ClearHistoryAsync(CancellationToken ct = default)
    {
        using var resp = await SendRawAsync(HttpMethod.Delete, BrowserApiRoutes.HistoryClear, ct: ct);
        await EnsureSuccessAsync(resp, ct);
    }

    // ---- helpers（与 ExplorerClient 同模式，保持一致的错误处理与 query 拼接）----

    private async Task<T> SendAsync<T>(HttpMethod method, string route,
        (string Key, string? Value)? query = null, object? body = null, CancellationToken ct = default)
    {
        using var resp = await SendRawAsync(method, route, query, body, ct);
        return await ReadAsync<T>(resp, ct);
    }

    private async Task<HttpResponseMessage> SendRawAsync(HttpMethod method, string route,
        (string Key, string? Value)? query = null, object? body = null, CancellationToken ct = default)
    {
        var serverUrl = RequireSession();
        using var req = new HttpRequestMessage(method, BuildUri(serverUrl, route, query));
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _session.Tokens!.AccessToken);
        if (body is not null)
            req.Content = JsonContent.Create(body, options: RelaxKonOsJsonOptions.Default);
        return await _http.SendAsync(req, ct);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage resp, CancellationToken ct)
    {
        if (!resp.IsSuccessStatusCode) await EnsureSuccessAsync(resp, ct);
        return await resp.Content.ReadFromJsonAsync<T>(RelaxKonOsJsonOptions.Default, ct)
            ?? throw new RelaxKonOsAuthException(NoBodyProblem());
    }

    private string RequireSession()
    {
        if (_session.State != AuthSessionState.Authenticated || _session.Tokens is null || _session.EffectiveBaseUrl is null)
            throw new InvalidOperationException(LocalizedText.Get("browser.error.not_signed_in"));
        return _session.EffectiveBaseUrl;
    }

    private static Uri BuildUri(string serverUrl, string route, (string Key, string? Value)? query = null)
    {
        var baseUri = new Uri(serverUrl, UriKind.Absolute);
        var uri = new Uri(baseUri, route.TrimStart('/'));
        if (query is null || string.IsNullOrEmpty(query.Value.Value)) return uri;
        var qb = Uri.EscapeDataString(query.Value.Key) + "=" + Uri.EscapeDataString(query.Value.Value!);
        return new UriBuilder(uri) { Query = qb }.Uri;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        if (resp.IsSuccessStatusCode) return;
        ProblemDetails? problem = null;
        try { problem = await resp.Content.ReadFromJsonAsync<ProblemDetails>(RelaxKonOsJsonOptions.Default, ct); }
        catch { /* 非 JSON 错误体回退通用错误 */ }
        throw problem is null
            ? new RelaxKonOsAuthException(new ProblemDetails(
                "https://relaxkonos.app/problems/http-error", $"HTTP {(int)resp.StatusCode}",
                (int)resp.StatusCode, resp.ReasonPhrase, null))
            : new RelaxKonOsAuthException(problem);
    }

    private static ProblemDetails NoBodyProblem()
        => new("https://relaxkonos.app/problems/empty-response", LocalizedText.Get("common.error.empty_response_title"), 500, LocalizedText.Get("common.error.empty_response_detail"), null);
}
