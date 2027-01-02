using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.AppSettings;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Client.Services.AppSettings;

/// <summary>Direct client for built-in apps and host-mediated client for external app contexts.</summary>
public interface IAppSettingsClient
{
    Task<AppSettingsDocumentDto?> GetAsync(string appId, AppSettingsScope scope, string key = "default", CancellationToken cancellationToken = default);
    Task<AppSettingsDocumentDto> SaveAsync(string appId, AppSettingsScope scope, string key, JsonElement value,
        int schemaVersion = 1, long? expectedRevision = null, CancellationToken cancellationToken = default);
    Task ClearAsync(string appId, CancellationToken cancellationToken = default);
}

public sealed class AppSettingsClient(HttpClient http, IAuthSession session) : IAppSettingsClient
{
    public Task<AppSettingsDocumentDto?> GetAsync(string appId, AppSettingsScope scope, string key = "default", CancellationToken cancellationToken = default) =>
        SendAsync<AppSettingsDocumentDto?>(HttpMethod.Get, DocumentRoute(appId, scope, key), null,
            async (response, ct) => response.StatusCode == HttpStatusCode.NotFound ? null : await ReadAsync(response, ct),
            cancellationToken);

    public Task<AppSettingsDocumentDto> SaveAsync(string appId, AppSettingsScope scope, string key, JsonElement value,
        int schemaVersion = 1, long? expectedRevision = null, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Put, DocumentRoute(appId, scope, key), request =>
        {
            request.Content = JsonContent.Create(new PutAppSettingsRequest(value, schemaVersion), options: RelaxKonOsJsonOptions.Default);
            if (expectedRevision is { } revision)
                request.Headers.IfMatch.Add(new EntityTagHeaderValue($"\"{revision}\""));
        }, ReadAsync, cancellationToken);

    public Task ClearAsync(string appId, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Delete, AppSettingsApiRoutes.Application.Replace("{appId}", Uri.EscapeDataString(appId)), null,
            async (response, ct) =>
            {
                await EnsureSuccessAsync(response, ct);
                return true;
            }, cancellationToken);

    private static string DocumentRoute(string appId, AppSettingsScope scope, string key) =>
        AppSettingsApiRoutes.Document.Replace("{appId}", Uri.EscapeDataString(appId))
            .Replace("{scope}", scope.ToString().ToLowerInvariant())
            .Replace("{key}", Uri.EscapeDataString(key));

    private Task<T> SendAsync<T>(HttpMethod method, string route, Action<HttpRequestMessage>? configure,
        Func<HttpResponseMessage, CancellationToken, Task<T>> read, CancellationToken ct) =>
        WorkspaceRequest.SendAsync(http, session, method, route, (request, _) => configure?.Invoke(request), read, ct,
            "common.app_settings_session_changed", "common.app_settings_control_required");

    private static async Task<AppSettingsDocumentDto> ReadAsync(HttpResponseMessage response, CancellationToken ct)
    {
        await EnsureSuccessAsync(response, ct);
        return await response.Content.ReadFromJsonAsync<AppSettingsDocumentDto>(RelaxKonOsJsonOptions.Default, ct)
            ?? throw new InvalidOperationException("The server returned an empty application settings document.");
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode) return;
        var detail = await response.Content.ReadAsStringAsync(cancellationToken);
        throw new HttpRequestException(string.IsNullOrWhiteSpace(detail)
            ? $"Application settings request failed with HTTP {(int)response.StatusCode}."
            : detail, null, response.StatusCode);
    }
}
