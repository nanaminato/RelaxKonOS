using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Collections.Concurrent;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.SystemMonitor;

namespace RelaxKonOS.Client.Apps.TaskManager;

/// <summary>ITaskManagerClient 的 typed HttpClient 实现（与 BrowserClient / ExplorerClient 同源模式）。
/// 不 mutate HttpClient.BaseAddress，每个请求用 <see cref="IAuthSession.EffectiveBaseUrl"/> 构造绝对 URI。
/// Authorization 头从 <see cref="IAuthSession.Tokens"/> 取；未登录抛 <see cref="InvalidOperationException"/>。
/// 失败读 ProblemDetails 抛 <see cref="RelaxKonOsAuthException"/>。</summary>
public sealed class TaskManagerClient : ITaskManagerClient
{
    private readonly HttpClient _http;
    private readonly IAuthSession _session;
    private readonly ConcurrentDictionary<(string? Service, Guid? Session, int ProcessId, long StartTicks, bool Elevated), Lazy<Task<(byte[] Data, string ContentType)?>>> _processIcons = new();

    public TaskManagerClient(HttpClient http, IAuthSession session)
    {
        _http = http;
        _session = session;
    }

    public Task<PerformanceInfoDto> GetPerformanceInfoAsync(CancellationToken ct = default)
        => SendAsync<PerformanceInfoDto>(HttpMethod.Get, SystemMonitorApiRoutes.PerformanceInfo, ct: ct);

    public Task<PerformanceRealtimeSnapshotDto> GetPerformanceSnapshotAsync(CancellationToken ct = default)
        => SendAsync<PerformanceRealtimeSnapshotDto>(HttpMethod.Get, SystemMonitorApiRoutes.PerformanceSnapshot, ct: ct);

    public Task<IReadOnlyList<PerformanceRealtimeSnapshotDto>> GetPerformanceHistoryAsync(int seconds = 60, CancellationToken ct = default)
        => SendAsync<IReadOnlyList<PerformanceRealtimeSnapshotDto>>(HttpMethod.Get,
            $"{SystemMonitorApiRoutes.PerformanceHistory}?seconds={Math.Clamp(seconds, 1, 60)}", ct: ct);

    public Task<IReadOnlyList<NetworkAddressDto>> GetNetworkAddressesAsync(CancellationToken ct = default)
        => SendAsync<IReadOnlyList<NetworkAddressDto>>(HttpMethod.Get, SystemMonitorApiRoutes.NetworkAddresses, ct: ct);

    public Task<ProcessPageDto> QueryProcessesAsync(int page = 1, int pageSize = 100, string? filter = null,
        string? sort = null, bool descending = true, bool elevated = false, CancellationToken ct = default)
    {
        var query = new List<string>
        {
            "page=" + Math.Max(1, page).ToString(System.Globalization.CultureInfo.InvariantCulture),
            "pageSize=" + Math.Clamp(pageSize, 1, 500).ToString(System.Globalization.CultureInfo.InvariantCulture),
            "direction=" + (descending ? "desc" : "asc"),
            "elevated=" + (elevated ? "true" : "false"),
        };
        if (!string.IsNullOrWhiteSpace(filter)) query.Add("filter=" + Uri.EscapeDataString(filter));
        if (!string.IsNullOrWhiteSpace(sort)) query.Add("sort=" + Uri.EscapeDataString(sort));
        return SendAsync<ProcessPageDto>(HttpMethod.Get, SystemMonitorApiRoutes.ProcessQuery + "?" + string.Join("&", query), ct: ct);
    }

    public Task<KillProcessResultDto> KillProcessAsync(int processId, DateTimeOffset expectedStartTime, bool elevated = false, CancellationToken ct = default)
        => SendAsync<KillProcessResultDto>(HttpMethod.Delete,
            SystemMonitorApiRoutes.ProcessKill.Replace("{id}", processId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            body: new TerminateProcessRequest(expectedStartTime, elevated), ct: ct);

    public async Task<(byte[] Data, string ContentType)?> GetProcessIconAsync(int processId, DateTimeOffset startTime, bool elevated = false, CancellationToken ct = default)
    {
        if (_processIcons.Count > 512) _processIcons.Clear();
        var key = (_session.ServiceId, _session.CurrentSession?.Id, processId, startTime.UtcTicks, elevated);
        var pending = _processIcons.GetOrAdd(key, _ => new Lazy<Task<(byte[] Data, string ContentType)?>>(() => FetchProcessIconAsync(processId, startTime, elevated, ct),
            LazyThreadSafetyMode.ExecutionAndPublication));
        try
        {
            var icon = await pending.Value;
            if (icon is null) _processIcons.TryRemove(new KeyValuePair<(string? Service, Guid? Session, int ProcessId, long StartTicks, bool Elevated), Lazy<Task<(byte[] Data, string ContentType)?>>>(key, pending));
            return icon;
        }
        catch { _processIcons.TryRemove(new KeyValuePair<(string? Service, Guid? Session, int ProcessId, long StartTicks, bool Elevated), Lazy<Task<(byte[] Data, string ContentType)?>>>(key, pending)); throw; }
    }

    private async Task<(byte[] Data, string ContentType)?> FetchProcessIconAsync(int processId, DateTimeOffset startTime, bool elevated, CancellationToken ct)
    {
        var route = SystemMonitorApiRoutes.ProcessIcon.Replace("{id}", processId.ToString(System.Globalization.CultureInfo.InvariantCulture))
            + "?startTime=" + Uri.EscapeDataString(startTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture))
            + "&elevated=" + (elevated ? "true" : "false");
        using var response = await SendRawAsync(HttpMethod.Get, route, ct: ct);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        if (!response.IsSuccessStatusCode) await EnsureSuccessAsync(response, ct);
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (mediaType is not ("image/png" or "image/svg+xml")) return null;
        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        return bytes.Length is > 0 and <= 262_144 ? (bytes, mediaType) : null;
    }

    // ---- helpers（与 BrowserClient 同模式）----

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
            throw new InvalidOperationException(LocalizedText.Get("task_manager.error.not_signed_in"));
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
