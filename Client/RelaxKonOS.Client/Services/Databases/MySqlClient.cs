using System.Net.Http.Json;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Databases;

namespace RelaxKonOS.Client.Services.Databases;

public sealed class MySqlClient(HttpClient http, IAuthSession session) : IServerMySql
{
    private readonly WorkspaceRequest.Window _window = new(session);

    public Task<MySqlState?> ReadAsync(CancellationToken cancellationToken) =>
        _window.SendOnceAsync(http, HttpMethod.Get, MySqlRoutes.State, null, null, cancellationToken,
            "database.session_changed", async (response, token) =>
            {
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadFromJsonAsync<MySqlState>(RelaxKonOsJsonOptions.Default, token);
            }, requireControl: false);

    public Task StageCredentialAsync(PostgreSqlCredentialRequest value, CancellationToken cancellationToken) =>
        DatabaseCredentialClient.StageAsync(_window, http, MySqlRoutes.Credentials, value, cancellationToken);
}
