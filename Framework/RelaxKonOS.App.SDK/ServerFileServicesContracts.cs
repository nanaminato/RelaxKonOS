using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;

namespace RelaxKonOS.AppSDK;

/// <summary>One-time host administrator credentials used only to authorize a privileged operation.</summary>
public sealed record HostAdministratorCredentials(string Username, string Password);

public interface IFileServicesAdministratorPrompt
{
    Task<HostAdministratorCredentials?> RequestAsync(IExternalAppWindowHandle owner, string? errorMessage);
}

public interface IServerFileServices
{
    Task<FileServiceStatusDto> GetStatusAsync(CancellationToken ct = default);
    Task<FileServiceCapabilitiesDto> GetCapabilitiesAsync(CancellationToken ct = default);
    Task<Observation<FileShareItem>> ObserveSharesAsync(CancellationToken ct = default);
    Task<ShareChangeResult> ApplyShareChangeAsync(ApplyShareChange request, CancellationToken ct = default);
    Task<IReadOnlyList<Guid>> ListPendingShareOperationsAsync(Guid? after, CancellationToken ct = default);
    Task<ShareChangeResult> GetShareOperationAsync(Guid operationId, CancellationToken ct = default);
    Task<ShareChangePreview> PreviewShareChangeAsync(ShareChangeIntent intent, CancellationToken ct = default);
    Task<ShareChangeResult> ApplySharePermissionsAsync(string shareRef, ApplySharePermissions request, CancellationToken ct = default);
    Task<SharePermissionPreview> PreviewSharePermissionsAsync(string shareRef, SharePermissionIntent intent, CancellationToken ct = default);
    Task<SharePermissionDetails> GetSharePermissionsAsync(string shareRef, CancellationToken ct = default);
    Task<FileServiceConnectionInfoDto> GetConnectionAsync(CancellationToken ct = default);
    Task<FileServiceOperationResultDto> LifecycleAsync(SmbLifecycleAction action, CancellationToken ct = default);
    Task<FileServiceOperationResultDto> CreateShareAsync(UpsertFileShareRequest request, CancellationToken ct = default);
    Task<FileServiceOperationResultDto> UpdateShareAsync(string id, UpsertFileShareRequest request, CancellationToken ct = default);
    Task<IReadOnlyList<FileServiceUserDto>> ListUsersAsync(CancellationToken ct = default);
    Task<FileServiceOperationResultDto> SetUserEnabledAsync(string username, bool enabled, CancellationToken ct = default);
    Task<FileServiceOperationResultDto> SetSambaPasswordAsync(string username, SetSambaPasswordRequest request, CancellationToken ct = default);
    Task<bool> ElevateAsync(HostAdministratorCredentials credentials, CancellationToken ct = default);
}
