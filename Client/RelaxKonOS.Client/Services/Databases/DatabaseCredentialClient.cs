using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Databases;

namespace RelaxKonOS.Client.Services.Databases;

internal static class DatabaseCredentialClient
{
    internal static Task StageAsync(WorkspaceRequest.Window window, HttpClient http, string route,
        PostgreSqlCredentialRequest value, CancellationToken ct)
    {
        const string unavailable = "database.credential_unavailable";
        if (value.Reference == Guid.Empty || value.InstanceId == Guid.Empty)
            throw new InstallationApiException(unavailable, HttpStatusCode.BadRequest);

        return window.SendOnceAsync(http, HttpMethod.Post, route, value, null, ct, "database.session_changed",
            async (response, token) =>
            {
                if (response.StatusCode == HttpStatusCode.Forbidden)
                {
                    try
                    {
                        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
                        if (problem.RootElement.ValueKind == JsonValueKind.Object &&
                            problem.RootElement.TryGetProperty("title", out var title) && title.ValueKind == JsonValueKind.String &&
                            title.ValueEquals("elevation-required"))
                            throw new InstallationApiException("elevation-required", response.StatusCode);
                    }
                    catch (JsonException) { }
                }
                if (!response.IsSuccessStatusCode)
                    throw new InstallationApiException(unavailable, response.StatusCode);
                if (response.StatusCode == HttpStatusCode.OK && response.Headers.CacheControl?.NoStore == true)
                {
                    try
                    {
                        var receipt = await response.Content.ReadFromJsonAsync<PostgreSqlCredentialReference>(
                            RelaxKonOsJsonOptions.Default, token);
                        if (receipt?.Reference == value.Reference) return true;
                    }
                    catch (JsonException) { }
                }
                throw new InstallationApiException(unavailable, HttpStatusCode.BadGateway);
            }, requireControl: true);
    }
}
