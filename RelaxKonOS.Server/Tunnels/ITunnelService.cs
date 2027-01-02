using RelaxKonOS.Protocol.Tunnels;

namespace RelaxKonOS.Server.Tunnels;

public interface ITunnelService
{
    Task<IReadOnlyList<TunnelServerProfileDto>> ListProfilesAsync(string userId, bool includeCredentials, CancellationToken cancellationToken);
    Task<TunnelRuntimeMode?> GetRuntimeModeAsync(Guid id, string userId, CancellationToken ct);
    Task<TunnelServerProfileDto?> GetProfileAsync(Guid id, string userId, CancellationToken cancellationToken);
    Task<TunnelServerProfileDto> UpsertProfileAsync(Guid? id, UpsertTunnelServerProfileRequest request, string userId, Func<Task<bool>> canCommit, CancellationToken cancellationToken);
    Task SetProfileTokenAsync(Guid id, SetTunnelProfileTokenRequest request, string userId, Func<Task<bool>> canCommit, CancellationToken cancellationToken);
    Task<IReadOnlyList<TunnelDefinitionDto>> ListTunnelsAsync(string userId, CancellationToken cancellationToken);
    Task<TunnelDefinitionDto?> GetTunnelAsync(Guid id, string userId, CancellationToken cancellationToken);
    Task<TunnelDefinitionDto> UpsertTunnelAsync(Guid? id, UpsertTunnelDefinitionRequest request, string userId, Func<Task<bool>> canCommit, CancellationToken cancellationToken);
}
