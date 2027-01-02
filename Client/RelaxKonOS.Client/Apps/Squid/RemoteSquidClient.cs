using RelaxKonOS.AppSDK;
using System.Net.Http.Json;
using System.Text.Json;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.GatewayProxy;
using RelaxKonOS.Protocol.Proxy;

namespace RelaxKonOS.Client.Apps.Squid;

/// <summary>One window captures its login; a stale window never sends mutations to another host.</summary>
public sealed class RemoteSquidClient(HttpClient http, IAuthSession session) : IServerSquid
{
    private readonly WorkspaceRequest.Window _window = new(session);
    public bool CanManage => _window.Current(true);
    public Task<SquidAccount[]> ReadAccountsAsync(CancellationToken ct) => SendAsync<SquidAccount[]>(HttpMethod.Get, GatewayProxyRoutes.Accounts, null, null, ct);
    public Task<SquidConfigurationSnapshot> ReadAsync(CancellationToken ct) => SendAsync<SquidConfigurationSnapshot>(HttpMethod.Get, GatewayProxyRoutes.Configuration, null, null, ct);
    public Task<SquidConfigurationPreview> PreviewAsync(SquidConfiguration value, CancellationToken ct) => SendAsync<SquidConfigurationPreview>(HttpMethod.Post, GatewayProxyRoutes.Preview, value, null, ct);
    public Task<SquidNativeValidation> ValidateAsync(SquidConfiguration value, CancellationToken ct) => SendAsync<SquidNativeValidation>(HttpMethod.Post, GatewayProxyRoutes.Validate, value, null, ct);
    public Task<ProxyOperationAcceptedDto> ChangeAccountAsync(SquidAccountMutation request, string key, CancellationToken ct) =>
        SendAsync<ProxyOperationAcceptedDto>(HttpMethod.Post, GatewayProxyRoutes.Accounts, request, key, ct);
    public Task<ProxyOperationAcceptedDto> RunLifecycleAsync(SquidLifecycleRequest request, string key, CancellationToken ct) =>
        SendAsync<ProxyOperationAcceptedDto>(HttpMethod.Post, GatewayProxyRoutes.Lifecycle, request, key, ct);
    public Task<ProxyOperationDto> OperationAsync(Guid id, CancellationToken ct) => SendAsync<ProxyOperationDto>(HttpMethod.Get, ProxyApiRoutes.Proxy + "/operations/" + id, null, null, ct, requireControl: true);
    private Task<T> SendAsync<T>(HttpMethod method, string route, object? body, string? key, CancellationToken ct,
        bool requireControl = false) =>
        _window.SendOnceAsync(http, method, route, body, key, ct, "squid.session.changed", ReadResponseAsync<T>, requireControl);

    private static async Task<T> ReadResponseAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        if (!response.IsSuccessStatusCode)
        {
            var code = "squid.request.failed";
            try
            {
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                foreach (var field in new[] { "problemCode", "title" })
                    if (json.RootElement.TryGetProperty(field, out var value) && value.GetString() is { } text) { code = text; break; }
            }
            catch (JsonException) { }
            throw new HttpRequestException(code, null, response.StatusCode);
        }
        return await response.Content.ReadFromJsonAsync<T>(RelaxKonOsJsonOptions.Default, ct) ?? throw new InvalidDataException("squid.response.invalid");
    }
}
