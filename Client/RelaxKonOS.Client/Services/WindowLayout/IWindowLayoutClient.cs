using RelaxKonOS.Protocol.Workspace;

namespace RelaxKonOS.Client.Services.WindowLayout;

public interface IWindowLayoutClient
{
    Task<WorkspaceSettingsSnapshot<WorkspaceWindowLayoutDto>> GetAsync(string serverUrl, string accessToken, Guid workspaceId, CancellationToken ct = default);
    Task<WorkspaceSettingsSnapshot<WorkspaceWindowLayoutDto>> SaveAsync(string serverUrl, string accessToken, Guid workspaceId, WorkspaceSettingsUpdate<WorkspaceWindowLayoutDto> layouts, CancellationToken ct = default);
}
