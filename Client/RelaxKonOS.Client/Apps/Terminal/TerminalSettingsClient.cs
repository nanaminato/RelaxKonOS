using RelaxKonOS.Client.Services.Auth;
using System.Net.Http.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Workspace;

namespace RelaxKonOS.Client.Apps.Terminal;

public sealed class TerminalSettingsClient : ITerminalSettingsClient
{
    private readonly HttpClient _http;
    private readonly IAuthSession _session;

    private readonly RelaxKonOS.Client.Services.PresentationSettingsChanges _changes;
    public TerminalSettingsClient(HttpClient http, IAuthSession session, RelaxKonOS.Client.Services.PresentationSettingsChanges changes)
    {
        _http = http;
        _session = session;
        _changes = changes;
    }

    public Task<WorkspaceSettingsSnapshot<TerminalSettingsDto>> GetAsync(
        string serverUrl, string accessToken, Guid workspaceId, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, serverUrl, accessToken, workspaceId, null, ct);

    public Task<WorkspaceSettingsSnapshot<TerminalSettingsDto>> SaveAsync(
        string serverUrl, string accessToken, Guid workspaceId, WorkspaceSettingsUpdate<TerminalSettingsDto> settings, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Put, serverUrl, accessToken, workspaceId, settings, ct);

    private async Task<WorkspaceSettingsSnapshot<TerminalSettingsDto>> SendAsync(
        HttpMethod method, string serverUrl, string accessToken, Guid workspaceId,
        WorkspaceSettingsUpdate<TerminalSettingsDto>? content, CancellationToken ct)
    {
        var route = WorkspaceApiRoutes.TerminalSettings.Replace("{id}", workspaceId.ToString());
        var saved = await WorkspaceRequest.SendSettingsAsync(_http, _session, method, route, serverUrl, workspaceId, accessToken,
            request =>
            {
                if (content is not null) request.Content = JsonContent.Create(content, options: RelaxKonOsJsonOptions.Default);
            }, async (response, token) =>
            {
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadFromJsonAsync<WorkspaceSettingsSnapshot<TerminalSettingsDto>>(RelaxKonOsJsonOptions.Default, token)
                    ?? throw new InvalidOperationException("Server returned no terminal settings.");
            }, ct);
        ct.ThrowIfCancellationRequested();
        if (saved.Value is null || saved.Revision < 0 || (content is not null && saved.Revision <= content.ExpectedRevision))
            throw new InvalidDataException("Invalid terminal settings receipt.");
        if (method == HttpMethod.Put) _changes.Publish(new Uri(serverUrl).GetLeftPart(UriPartial.Authority), workspaceId, saved);
        return saved;
    }
}
