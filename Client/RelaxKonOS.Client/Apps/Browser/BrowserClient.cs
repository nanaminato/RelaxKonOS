using IBrowserData = RelaxKonOS.AppSDK.IBrowserData;
using RelaxKonOS.Protocol.Workspace;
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

    public Task<BrowserSettingsDto> SaveSettingsAsync(BrowserSettingsDto settings, CancellationToken ct = default)
        => SendAsync<BrowserSettingsDto>(HttpMethod.Put, BrowserApiRoutes.Settings, body: settings, ct: ct);

    public Task<IReadOnlyList<BookmarkDto>> ListBookmarksAsync(int offset = 0, int limit = BrowserQueryLimits.DefaultPageSize, string? url = null, CancellationToken ct = default)
        => SendAsync<IReadOnlyList<BookmarkDto>>(HttpMethod.Get, BrowserApiRoutes.Bookmarks + $"?offset={BrowserQueryLimits.Offset(offset)}&limit={BrowserQueryLimits.PageSize(limit)}" + (url is null ? "" : "&url=" + Uri.EscapeDataString(url)), ct: ct);

    public Task<BookmarkDto> AddBookmarkAsync(string title, string url, CancellationToken ct = default)
        => SendAsync<BookmarkDto>(HttpMethod.Post, BrowserApiRoutes.BookmarksCreate,
            body: new CreateBookmarkRequest(title, url), ct: ct);

    public Task DeleteBookmarkAsync(Guid id, CancellationToken ct = default) =>
        DeleteAsync(BrowserApiRoutes.BookmarksDelete.Replace("{id}", id.ToString("D")), ct);

    public Task<BrowserBackup> BackupBookmarksAsync(CancellationToken ct = default) =>
        SendAsync<BrowserBackup>(HttpMethod.Post, BrowserApiRoutes.Backup, ct: ct);

    public Task<BrowserRestoreResult> RestoreBookmarksAsync(BrowserBackup backup, CancellationToken ct = default) =>
        SendAsync<BrowserRestoreResult>(HttpMethod.Post, BrowserApiRoutes.Restore, body: backup, ct: ct);

    public Task ClearBookmarksAsync(CancellationToken ct = default) =>
        DeleteAsync(BrowserApiRoutes.BookmarksClear, ct);

    public Task<IReadOnlyList<HistoryEntryDto>> ListHistoryAsync(int offset = 0, int limit = BrowserQueryLimits.DefaultPageSize, CancellationToken ct = default)
        => SendAsync<IReadOnlyList<HistoryEntryDto>>(HttpMethod.Get, BrowserApiRoutes.History + $"?offset={BrowserQueryLimits.Offset(offset)}&limit={BrowserQueryLimits.PageSize(limit)}", ct: ct);

    public Task<HistoryEntryDto> RecordVisitAsync(string title, string url, CancellationToken ct = default)
        => SendAsync<HistoryEntryDto>(HttpMethod.Post, BrowserApiRoutes.HistoryCreate,
            body: new CreateHistoryEntryRequest(title, url), ct: ct);

    public Task DeleteHistoryAsync(Guid id, CancellationToken ct = default) =>
        DeleteAsync(BrowserApiRoutes.HistoryDelete.Replace("{id}", id.ToString("D")), ct);

    public Task ClearHistoryAsync(CancellationToken ct = default) =>
        DeleteAsync(BrowserApiRoutes.HistoryClear, ct);

    private Task DeleteAsync(string route, CancellationToken ct) =>
        SendBoundAsync(HttpMethod.Delete, route, null, async (response, token) =>
        {
            await EnsureSuccessAsync(response, token);
            return true;
        }, ct);

    private Task<T> SendAsync<T>(HttpMethod method, string route, object? body = null, CancellationToken ct = default) =>
        SendBoundAsync(method, route, body, ReadAsync<T>, ct);

    private async Task<T> SendBoundAsync<T>(HttpMethod method, string route, object? body,
        Func<HttpResponseMessage, CancellationToken, Task<T>> read, CancellationToken ct)
    {
        var login = _session.CurrentSession;
        var service = _session.ServiceId;
        var origin = _session.EffectiveBaseUrl;
        bool Current() => login is not null && _session.State == AuthSessionState.Authenticated &&
            ReferenceEquals(_session.CurrentSession, login) && _session.ServiceId == service &&
            _session.EffectiveBaseUrl == origin && _session.CurrentUser?.Id == login.UserId &&
            _session.CurrentDevice?.Id == login.DeviceId && _session.CurrentWorkspace?.Id == login.WorkspaceId &&
            (method == HttpMethod.Get || _session.AssignedRole == DeviceRole.Controller);
        void Check()
        {
            ct.ThrowIfCancellationRequested();
            if (!Current()) throw new InvalidOperationException(LocalizedText.Get("browser.error.not_signed_in"));
        }

        if (method != HttpMethod.Get && _session.State == AuthSessionState.Authenticated &&
            _session.AssignedRole != DeviceRole.Controller)
            throw new InvalidOperationException(LocalizedText.Get("browser.error.control_required"));
        Check();
        if (string.IsNullOrWhiteSpace(service) || string.IsNullOrWhiteSpace(origin))
            throw new InvalidOperationException(LocalizedText.Get("browser.error.not_signed_in"));
        using var request = new HttpRequestMessage(method, new Uri(new Uri(origin, UriKind.Absolute), route.TrimStart('/')));
        AuthenticatedHttpHandler.BindLogin(request, _session, Current);
        if (body is not null) request.Content = JsonContent.Create(body, options: RelaxKonOsJsonOptions.Default);
        Check();
        using var response = await _http.SendAsync(request, ct);
        Check();
        var result = await read(response, ct);
        Check();
        return result;
    }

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
        throw problem is null
            ? new RelaxKonOsAuthException(new ProblemDetails(
                "https://relaxkonos.app/problems/http-error", $"HTTP {(int)resp.StatusCode}",
                (int)resp.StatusCode, resp.ReasonPhrase, null))
            : new RelaxKonOsAuthException(problem);
    }

    private static ProblemDetails NoBodyProblem()
        => new("https://relaxkonos.app/problems/empty-response", LocalizedText.Get("common.error.empty_response_title"), 500, LocalizedText.Get("common.error.empty_response_detail"), null);
}
