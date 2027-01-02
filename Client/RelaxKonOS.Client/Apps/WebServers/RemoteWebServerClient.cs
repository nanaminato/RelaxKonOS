using RelaxKonOS.AppSDK;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Protocol.Installations;

namespace RelaxKonOS.Client.Apps.WebServers;

public interface IHostWebServers : IServerWebServers
{
    Task<CurrentNginxDto> SelectCurrentNginxAsync(CurrentNginxDto request, CancellationToken cancellationToken = default);
}

/// <summary>
/// Reads bind to the original workspace. Only server-keyed operations permit a refresh retry.
/// </summary>
public sealed class RemoteWebServerClient(HttpClient http, IAuthSession session) : IHostWebServers
{
    public Task<IReadOnlyList<NginxRetainedInventory>> ListRetainedNginxAsync(CancellationToken token = default) =>
        SendAsync<IReadOnlyList<NginxRetainedInventory>>(HttpMethod.Get, WebServerApiRoutes.RetainedInventory, null, null, token, retention: true);

    public Task<NginxRetainedReview> ReviewRetainedNginxAsync(Guid id, CancellationToken token = default) =>
        SendAsync<NginxRetainedReview>(HttpMethod.Post, WebServerApiRoutes.WebServers + WebServerApiRoutes.RetainedReview.Replace("{id:guid}", id.ToString("D")), null, null, token, retention: true);

    public Task<NginxRetainedAuthorization> AuthorizeRetainedNginxAsync(Guid id, AuthorizeNginxRetention request, CancellationToken token = default) =>
        SendAsync<NginxRetainedAuthorization>(HttpMethod.Post, WebServerApiRoutes.WebServers + WebServerApiRoutes.RetainedAuthorize.Replace("{id:guid}", id.ToString("D")), request, null, token, retention: true);

    public Task<bool> RevokeRetainedNginxAsync(RevokeNginxRetention request, CancellationToken token = default) =>
        SendAsync<bool>(HttpMethod.Post, WebServerApiRoutes.WebServers + WebServerApiRoutes.RetainedRevoke, request, null, token, retention: true);

    public Task<NginxRetainedRemovalReceipt?> GetRetainedNginxReceiptAsync(string plan, CancellationToken token = default) =>
        SendAsync<NginxRetainedRemovalReceipt?>(HttpMethod.Get, WebServerApiRoutes.WebServers + WebServerApiRoutes.RetainedReceipt.Replace("{plan}", WebUtility.UrlEncode(plan)), null, null, token, retention: true);

    public Task<CurrentNginxDto> GetCurrentNginxAsync(CancellationToken cancellationToken = default)
        => SendAsync<CurrentNginxDto>(HttpMethod.Get, WebServerApiRoutes.CurrentNginx, null, null, cancellationToken);
    public Task<CurrentNginxDto> SelectCurrentNginxAsync(CurrentNginxDto request, CancellationToken cancellationToken = default)
        => SendAsync<CurrentNginxDto>(HttpMethod.Put, WebServerApiRoutes.CurrentNginx, request, null, cancellationToken);

    public Task<IReadOnlyList<WebServerDto>> ListAsync(CancellationToken cancellationToken = default)
        => SendAsync<IReadOnlyList<WebServerDto>>(HttpMethod.Get, WebServerApiRoutes.WebServers, null, null, cancellationToken);

    public Task<IReadOnlyList<WebServerIntegrationCandidateDto>> ListIntegrationCandidatesAsync(CancellationToken cancellationToken = default)
        => SendAsync<IReadOnlyList<WebServerIntegrationCandidateDto>>(HttpMethod.Get, WebServerApiRoutes.IntegrationCandidates, null, null, cancellationToken);

    public Task<WebServerStatusDto?> GetStatusAsync(string id, CancellationToken cancellationToken = default)
        => SendAsync<WebServerStatusDto?>(HttpMethod.Get, WebServerApiRoutes.Status.Replace("{id}", WebUtility.UrlEncode(id)), null, null, cancellationToken, allowMissing: true);

    public Task<WebServerConfigTestResultDto?> TestConfigurationAsync(string id, CancellationToken cancellationToken = default)
        => SendAsync<WebServerConfigTestResultDto?>(HttpMethod.Post, WebServerApiRoutes.TestConfiguration.Replace("{id}", WebUtility.UrlEncode(id)), null, null, cancellationToken, allowMissing: true);

    public Task<WebServerInstallCatalogDto?> GetManagedInstallCatalogAsync(CancellationToken cancellationToken = default) =>
        SendAsync<WebServerInstallCatalogDto?>(HttpMethod.Get, WebServerApiRoutes.ManagedInstallCatalog, null, null, cancellationToken, allowMissing: true);
    public Task<WebServerInstallDownloadDto?> GetManagedInstallDownloadAsync(string version, CancellationToken cancellationToken = default) =>
        SendAsync<WebServerInstallDownloadDto?>(HttpMethod.Get, WebServerApiRoutes.ManagedInstallDownload + "?version=" + Uri.EscapeDataString(version), null, null, cancellationToken, allowMissing: true);
    public Task<WebServerOperationDto?> IntegrateCandidateAsync(string candidateId, IntegrateWebServerRequest request, CancellationToken cancellationToken = default)
        => SendAsync<WebServerOperationDto?>(HttpMethod.Post, WebServerApiRoutes.IntegrateCandidate.Replace("{candidateId}", WebUtility.UrlEncode(candidateId)), request, NewKey(), cancellationToken, allowMissing: true);

    public Task<WebServerOperationDto?> ApplyLifecycleAsync(string id, WebServerLifecycleAction action, CancellationToken cancellationToken = default)
        => SendAsync<WebServerOperationDto?>(HttpMethod.Post, WebServerApiRoutes.Lifecycle.Replace("{id}", WebUtility.UrlEncode(id)).Replace("{action}", action.ToString().ToLowerInvariant()), null, NewKey(), cancellationToken, allowMissing: true);

    public Task<WebServerOperationDto?> ReloadAsync(string id, CancellationToken cancellationToken = default)
        => SendAsync<WebServerOperationDto?>(HttpMethod.Post, WebServerApiRoutes.Reload.Replace("{id}", WebUtility.UrlEncode(id)), null, NewKey(), cancellationToken, allowMissing: true);

    public Task<WebServerOperationDto?> GetOperationAsync(Guid operationId, CancellationToken cancellationToken = default)
        => SendAsync<WebServerOperationDto?>(HttpMethod.Get, WebServerApiRoutes.Operations.Replace("{operationId}", operationId.ToString("N")), null, null, cancellationToken, allowMissing: true);

    public Task<WebServerOperationDto?> CancelOperationAsync(Guid operationId, CancellationToken cancellationToken = default)
        => SendAsync<WebServerOperationDto?>(HttpMethod.Post, WebServerApiRoutes.CancelOperation.Replace("{operationId}", operationId.ToString("N")), null, null, cancellationToken, allowMissing: true);

    public Task<NginxPublicationRecords?> ListPublicationsAsync(string id, CancellationToken cancellationToken = default) =>
        SendAsync<NginxPublicationRecords?>(HttpMethod.Get, WebServerApiRoutes.Publications.Replace("{id}", WebUtility.UrlEncode(id)), null, null, cancellationToken, allowMissing: true);
    public Task<NginxPublicationReview?> PreviewPublicationAsync(string id, NginxPublicationIntent request, CancellationToken cancellationToken = default) =>
        SendAsync<NginxPublicationReview?>(HttpMethod.Post, WebServerApiRoutes.PublicationReview.Replace("{id}", WebUtility.UrlEncode(id)), request, null, cancellationToken, allowMissing: true);
    private static string PublicationReceiptRoute(string id, Guid operationId) =>
        WebServerApiRoutes.PublicationReceipt.Replace("{id}", WebUtility.UrlEncode(id)).Replace("{operationId}", operationId.ToString("D"));

    public Task<NginxPublicationReceipt?> GetPublicationReceiptAsync(string id, Guid operationId, CancellationToken cancellationToken = default) =>
        SendAsync<NginxPublicationReceipt?>(HttpMethod.Get, PublicationReceiptRoute(id, operationId), null, null, cancellationToken, allowMissing: true);

    public Task<NginxPublicationReceipt?> AcknowledgePublicationAsync(string id, Guid operationId, AcknowledgeNginxPublication request, CancellationToken cancellationToken = default) =>
        SendAsync<NginxPublicationReceipt?>(HttpMethod.Post, PublicationReceiptRoute(id, operationId) + "/acknowledge", request, null, cancellationToken, allowMissing: true);

    public Task<NginxPublicationResult?> CommitPublicationAsync(string id, NginxPublicationCommit request, CancellationToken cancellationToken = default) =>
        SendAsync<NginxPublicationResult?>(HttpMethod.Post, WebServerApiRoutes.PublicationCommit.Replace("{id}", WebUtility.UrlEncode(id)), request, null, cancellationToken, allowMissing: true);

    private static string NewKey() => Guid.NewGuid().ToString("N");

    private Task<T> SendAsync<T>(HttpMethod method, string route, object? body, string? idempotencyKey,
        CancellationToken cancellationToken, bool retention = false, bool allowMissing = false) =>
        WorkspaceRequest.SendAsync<T>(http, session, method, route, (request, _) =>
        {
            if (retention && request.RequestUri?.Scheme != Uri.UriSchemeHttps)
                throw new InvalidOperationException("Nginx retention requires HTTPS.");
            var tokens = session.Tokens ?? throw new InvalidOperationException("RelaxKonOS session is not authenticated.");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
            if (body is not null) request.Content = JsonContent.Create(body, options: RelaxKonOsJsonOptions.Default);
            if (idempotencyKey != null) request.Headers.Add("Idempotency-Key", idempotencyKey);
            else if (method != HttpMethod.Get) AuthenticatedHttpHandler.PreventReplay(request);
        }, (response, token) => ReadAsync<T>(response, retention, allowMissing, token), cancellationToken,
            "common.workspace_session_changed", "common.workspace_control_required", requireControl: retention);

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, bool retention, bool allowMissing, CancellationToken cancellationToken)
    {
        if (retention)
        {
            if (typeof(T) == typeof(bool) && response.StatusCode == HttpStatusCode.NoContent)
                return (T)(object)true;
            if (typeof(T) == typeof(NginxRetainedRemovalReceipt) && response.StatusCode == HttpStatusCode.NotFound)
                return default!;
            if (response.StatusCode != HttpStatusCode.OK || typeof(T) == typeof(bool))
                throw new WebServerApiException(FallbackProblemCode(response.StatusCode), response.StatusCode);
        }
        if (response.StatusCode == HttpStatusCode.NotFound && allowMissing)
            return default!;
        if (!response.IsSuccessStatusCode)
        {
            throw new WebServerApiException(await ReadProblemCodeAsync(response, cancellationToken)
                ?? FallbackProblemCode(response.StatusCode), response.StatusCode);
        }
        return await response.Content.ReadFromJsonAsync<T>(RelaxKonOsJsonOptions.Default, cancellationToken)
            ?? throw new InvalidOperationException("RelaxKonOS returned an empty response.");
    }

    /// <summary>
    /// Error responses normally carry a problemCode JSON object. A proxy, an older server, or a
    /// connection aborted after the status line can still yield an empty/non-JSON error body; that
    /// must not hide the original HTTP failure behind a JSON parsing exception.
    /// </summary>
    private static async Task<string?> ReadProblemCodeAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var payload = await response.Content.ReadAsStringAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(payload)) return null;
        try
        {
            return JsonSerializer.Deserialize<WebServerProblemDetails>(payload, RelaxKonOsJsonOptions.Default)?.ProblemCode;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string FallbackProblemCode(HttpStatusCode statusCode)
        => $"webserver.http_{(int)statusCode}";

    private sealed record WebServerProblemDetails(string? ProblemCode);
}
