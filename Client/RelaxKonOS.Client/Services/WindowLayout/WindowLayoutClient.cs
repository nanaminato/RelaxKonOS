using RelaxKonOS.Client.Services.Auth;
using System.Net.Http.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Workspace;

namespace RelaxKonOS.Client.Services.WindowLayout;

public sealed class WindowLayoutClient(HttpClient http, IAuthSession session) : IWindowLayoutClient
{
    public Task<WorkspaceSettingsSnapshot<WorkspaceWindowLayoutDto>> GetAsync(string serverUrl, string accessToken, Guid workspaceId, CancellationToken ct = default)
        => SendAsync<WorkspaceSettingsSnapshot<WorkspaceWindowLayoutDto>>(HttpMethod.Get, serverUrl, accessToken, workspaceId, null, ct);

    public Task<WorkspaceSettingsSnapshot<WorkspaceWindowLayoutDto>> SaveAsync(string serverUrl, string accessToken, Guid workspaceId, WorkspaceSettingsUpdate<WorkspaceWindowLayoutDto> layouts, CancellationToken ct = default)
        => SendAsync<WorkspaceSettingsSnapshot<WorkspaceWindowLayoutDto>>(HttpMethod.Put, serverUrl, accessToken, workspaceId, layouts, ct);

    private Task<T> SendAsync<T>(HttpMethod method, string serverUrl, string accessToken, Guid workspaceId, object? body, CancellationToken ct)
    {
        var route = WorkspaceApiRoutes.WindowLayouts.Replace("{id}", workspaceId.ToString("D"));
        return WorkspaceRequest.SendSettingsAsync(http, session, method, route, serverUrl, workspaceId, accessToken,
            request =>
            {
                if (body is not null) request.Content = JsonContent.Create(body, options: RelaxKonOsJsonOptions.Default);
            }, async (response, token) =>
            {
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadFromJsonAsync<T>(RelaxKonOsJsonOptions.Default, token)
                    ?? throw new InvalidOperationException("The server returned an empty window-layout response.");
            }, ct);
    }
}
