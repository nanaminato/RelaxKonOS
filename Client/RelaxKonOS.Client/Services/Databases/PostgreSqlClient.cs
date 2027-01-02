using RelaxKonOS.AppSDK;
using System.Net.Http.Json;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Databases;

namespace RelaxKonOS.Client.Services.Databases;

public sealed class PostgreSqlClient(HttpClient http, IAuthSession session) : IServerPostgreSql
{
    private readonly WorkspaceRequest.Window _window = new(session);
    public Task<PostgreSqlState> ReadAsync(CancellationToken ct, Guid? instance = null) => ReadStateAsync(instance is { } id ? PostgreSqlRoutes.State + "?instance=" + id.ToString("D") : PostgreSqlRoutes.State,ct);
    public Task<PostgreSqlState> MaintenancePlanAsync(CancellationToken ct) => ReadStateAsync(PostgreSqlRoutes.MaintenancePlan,ct);
    public Task<PostgreSqlState> MigrationPlanAsync(CancellationToken ct) => ReadStateAsync(PostgreSqlRoutes.MigrationPlan,ct);
    private Task<PostgreSqlState> ReadStateAsync(string route, CancellationToken ct) =>
        _window.SendOnceAsync(http, HttpMethod.Get, route, null, null, ct, "database.session_changed",
            async (response, token) =>
            {
                if (!response.IsSuccessStatusCode)
                {
                    var code = "database.state_unavailable";
                    try
                    {
                        using var problem = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
                        if (problem.RootElement.TryGetProperty("code", out var value) && value.GetString() is { } reported
                            && reported.StartsWith("database.", StringComparison.Ordinal)) code = reported;
                    }
                    catch (System.Text.Json.JsonException) { }
                    throw new InstallationApiException(code, response.StatusCode);
                }
                return await response.Content.ReadFromJsonAsync<PostgreSqlState>(RelaxKonOsJsonOptions.Default, token)
                    ?? throw new InvalidDataException("database.state_unavailable");
            }, requireControl: false);

    public Task StageCredentialAsync(PostgreSqlCredentialRequest value, CancellationToken ct) =>
        DatabaseCredentialClient.StageAsync(_window, http, PostgreSqlRoutes.Credentials, value, ct);
}
