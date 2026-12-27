using RelaxKonOS.Client.Services.Diagnostics;
using System.Net.Http.Json;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Workspace;

namespace RelaxKonOS.Client.Services.WorkspaceSettings;

/// <summary><see cref="IWorkspaceSettingsService"/> 的 typed HttpClient 实现。
/// 不 mutate <c>HttpClient.BaseAddress</c>，每个请求用绝对 URI（避免共享实例并发竞态）。
/// 失败读 ProblemDetails 抛 <see cref="RelaxKonOsAuthException"/>（与 BrowserClient/ExplorerClient 同源）。</summary>
public sealed class WorkspaceSettingsService : IWorkspaceSettingsService
{
    private readonly HttpClient _http;
    private readonly IAuthSession _session;
    private readonly ShellSettings _settings;

    public WorkspaceSettingsService(HttpClient http, IAuthSession session, ShellSettings settings)
    {
        _http = http;
        _session = session;
        _settings = settings;
    }

    public Task<WorkspacePreferencesDto> GetAsync(string serverUrl, string accessToken, Guid workspaceId, CancellationToken ct = default)
        => SendAsync<WorkspacePreferencesDto>(HttpMethod.Get, serverUrl, accessToken, workspaceId, null, ct);

    public async Task<WorkspacePreferencesDto> SaveAsync(string serverUrl, string accessToken, Guid workspaceId, WorkspacePreferencesDto preferences, CancellationToken ct = default)
    {
        var serviceId = _session.ServiceId;
        var sessionId = _session.CurrentSession?.Id;
        var isCurrentTarget = _session.State == AuthSessionState.Authenticated
            && _session.EffectiveBaseUrl == serverUrl && _session.CurrentWorkspace?.Id == workspaceId;
        var saved = await SendAsync<WorkspacePreferencesDto>(HttpMethod.Put, serverUrl, accessToken, workspaceId, preferences, ct);
        // Access tokens can rotate while the authenticated handler sends the request. Acknowledge
        // by stable login identity, while rejecting responses from an earlier login/workspace.
        if (isCurrentTarget && serviceId is not null && _session.State == AuthSessionState.Authenticated
            && _session.ServiceId == serviceId && _session.CurrentSession?.Id == sessionId
            && _session.CurrentWorkspace?.Id == workspaceId)
            _settings.AcknowledgePreferences(preferences.Revision, saved.Revision);
        return saved;
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string serverUrl, string accessToken, Guid workspaceId, object? body, CancellationToken ct)
    {
        var route = WorkspaceApiRoutes.Preferences.Replace("{id}", workspaceId.ToString("D"));
        var requestId = Guid.NewGuid();
        TaskbarPreviewDiagnostics.Record("pin.http.begin", new { requestId, method = method.Method, workspaceId, revision = (body as WorkspacePreferencesDto)?.Revision });
        LanguageSwitchDiagnostics.Record("http.begin", new { requestId, method = method.Method, workspaceId, language = (body as WorkspacePreferencesDto)?.Language, revision = (body as WorkspacePreferencesDto)?.Revision });
        Guid? correlationId = null;
        try
        {
            return await WorkspaceRequest.SendSettingsAsync(_http, _session, method, route, serverUrl, workspaceId, accessToken,
                request =>
                {
                    if (body is not null) request.Content = JsonContent.Create(body, options: RelaxKonOsJsonOptions.Default);
                }, async (resp, token) =>
                {
                    if (resp.Headers.TryGetValues("X-RelaxKonOS-Correlation-Id", out var values)
                        && Guid.TryParse(values.FirstOrDefault(), out var id)) correlationId = id;
                    TaskbarPreviewDiagnostics.Record("pin.http.completed", new { requestId, status = (int)resp.StatusCode, correlationId });
                    LanguageSwitchDiagnostics.Record("http.completed", new { requestId, status = (int)resp.StatusCode, correlationId });
                    if (!resp.IsSuccessStatusCode) await EnsureSuccessAsync(resp, token);
                    return await resp.Content.ReadFromJsonAsync<T>(RelaxKonOsJsonOptions.Default, token)
                        ?? throw new RelaxKonOsAuthException(NoBodyProblem());
                }, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            TaskbarPreviewDiagnostics.Record("pin.http.failed", new { requestId, correlationId, failure = WorkspacePreferencesDiagnostics.Classify(exception).ToString(), exceptionType = exception.GetType().Name, httpStatus = (exception as RelaxKonOsAuthException)?.Status });
            WorkspacePreferencesDiagnostics.Record(method == HttpMethod.Put ? "save" : "load",
                workspaceId, (body as WorkspacePreferencesDto)?.Revision, exception, correlationId);
            throw;
        }
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        ProblemDetails? problem = null;
        try { problem = await resp.Content.ReadFromJsonAsync<ProblemDetails>(RelaxKonOsJsonOptions.Default, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (System.Text.Json.JsonException) { /* 非 JSON 错误体回退通用错误 */ }
        catch (NotSupportedException) { /* 非 JSON 错误体回退通用错误 */ }
        throw problem is null || string.IsNullOrWhiteSpace(problem.Title)
            ? new RelaxKonOsAuthException(new ProblemDetails(
                "https://relaxkonos.app/problems/http-error", $"HTTP {(int)resp.StatusCode}",
                (int)resp.StatusCode, resp.ReasonPhrase, null))
            : new RelaxKonOsAuthException(problem with { Status = (int)resp.StatusCode });
    }

    private static ProblemDetails NoBodyProblem()
        => new("https://relaxkonos.app/problems/empty-response", LocalizedText.Get("common.error.empty_response_title"), 500, LocalizedText.Get("common.error.empty_response_detail"), null);
}
