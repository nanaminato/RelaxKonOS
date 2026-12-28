using RelaxKonOS.Protocol.Tunnels;

namespace RelaxKonOS.AppSDK;

public interface IServerTunnels
{
    Task<IReadOnlyList<TunnelServerProfileDto>> ListProfilesAsync(CancellationToken cancellationToken = default);
    Task<TunnelServerProfileDto?> GetProfileAsync(Guid profileId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TunnelDefinitionDto>> ListAsync(CancellationToken cancellationToken = default);
    Task<TunnelRuntimeDto> GetRuntimeAsync(CancellationToken cancellationToken = default);
    Task<TunnelRuntimeDownloadDto?> GetManagedRuntimeDownloadAsync(string version, CancellationToken cancellationToken = default);
    Task<TunnelServerProfileDto> CreateProfileAsync(UpsertTunnelServerProfileRequest request, CancellationToken cancellationToken = default);
    Task<TunnelServerProfileDto> UpdateProfileAsync(Guid profileId, UpsertTunnelServerProfileRequest request, CancellationToken cancellationToken = default);
    Task SetProfileTokenAsync(Guid profileId, SetTunnelProfileTokenRequest request, CancellationToken cancellationToken = default);
    Task<TunnelDefinitionDto> CreateTunnelAsync(UpsertTunnelDefinitionRequest request, CancellationToken cancellationToken = default);
    Task<TunnelDefinitionDto> UpdateTunnelAsync(Guid tunnelId, UpsertTunnelDefinitionRequest request, CancellationToken cancellationToken = default);
    Task<TunnelRemovalReview> ReviewUninstallAsync(ReviewTunnelRemovalRequest target, CancellationToken cancellationToken = default);
    Task<TunnelUninstallAuthorization> AuthorizeUninstallAsync(ApplyTunnelRemovalRequest request, CancellationToken cancellationToken = default);
    Task RevokeUninstallAsync(string authorizationId, CancellationToken cancellationToken = default);
    Task<TunnelRemovalReceipt> GetRemovalReceiptAsync(Guid operationId, CancellationToken cancellationToken = default);

    Task RemoveRecordAsync(ReviewTunnelRemovalRequest target, string confirmedDataId, CancellationToken cancellationToken = default);
    Task<TunnelOperationResultDto> ApplyAsync(Guid profileId, CancellationToken cancellationToken = default);
    Task<TunnelOperationResultDto> StopAsync(Guid profileId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TunnelLogEntryDto>> GetLogsAsync(Guid profileId, CancellationToken cancellationToken = default);
    Task<TunnelRuntimeDto> DetectExternalRuntimeAsync(string executablePath, CancellationToken cancellationToken = default);
    Task<ManagedFrpsConfigurationDto> GetManagedFrpsAsync(CancellationToken cancellationToken = default);
    Task<ManagedFrpsConfigurationDto> GetManagedFrpsForEditingAsync(CancellationToken cancellationToken = default);
    Task<ManagedFrpsConfigurationDto> UpdateManagedFrpsAsync(UpdateManagedFrpsConfigurationRequest request, CancellationToken cancellationToken = default);
    Task<TunnelOperationResultDto> StartManagedFrpsAsync(CancellationToken cancellationToken = default);
    Task<TunnelOperationResultDto> StopManagedFrpsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TunnelLogEntryDto>> GetManagedFrpsLogsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TunnelAuditEntryDto>> GetManagedFrpsAuditAsync(CancellationToken cancellationToken = default);
}

public sealed class TunnelRequestException(string problemCode) : Exception(problemCode)
{
    public string ProblemCode { get; } = problemCode;
}
