using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.Server.FileServices;

public interface IPrivilegedSmbOperations
{
    Task<PrivilegedOperationResult> DetectAsync(Guid operationId, CancellationToken ct);
    Task<PrivilegedOperationResult> InstallAsync(Guid operationId, CancellationToken ct);
    Task<PrivilegedOperationResult> ServiceAsync(SmbServiceAction action, Guid operationId, CancellationToken ct);
    Task<PrivilegedOperationResult> ReadManagedConfigurationAsync(Guid operationId, CancellationToken ct);
    Task<PrivilegedOperationResult> ObserveWindowsSharesAsync(Guid operationId, CancellationToken ct);
    Task<PrivilegedOperationResult> ApplyWindowsPermissionsAsync(SmbWindowsPermissionWrite write, Guid operationId, CancellationToken ct);
    Task<PrivilegedOperationResult> PreviewWindowsPermissionsAsync(SmbWindowsPermissionsQuery query, Guid operationId, CancellationToken ct);
    Task<PrivilegedOperationResult> PreviewWindowsRemarkAsync(SmbWindowsRemarkQuery query, Guid operationId, CancellationToken ct);
    Task<PrivilegedOperationResult> PreviewLinuxPatchAsync(SmbLinuxPatchQuery query, Guid operationId, CancellationToken ct);
    Task<PrivilegedOperationResult> ObserveLinuxSharesAsync(Guid operationId, CancellationToken ct);
    Task<PrivilegedOperationResult> ReadUsersAsync(Guid operationId, CancellationToken ct);
    Task<PrivilegedOperationResult> ChangeLinuxShareAsync(SmbLinuxShareChange change, Guid operationId, CancellationToken ct);
    Task<PrivilegedOperationResult> PreviewWindowsCreationAsync(SmbManagedShareRequest share, Guid operationId, CancellationToken ct);
    Task<PrivilegedOperationResult> CreateWindowsShareAsync(SmbManagedShareRequest share, SmbWindowsCreationEvidence evidence, Guid operationId, CancellationToken ct);
    Task<PrivilegedOperationResult> SetUserEnabledAsync(string username, bool enabled, Guid operationId, CancellationToken ct);
    Task<PrivilegedOperationResult> SetUserPasswordAsync(string username, string password, Guid operationId, CancellationToken ct);
}

public sealed class PrivilegedSmbOperations(RelaxKonOS.Server.Privileged.IPrivilegedOperationTransport transport) : IPrivilegedSmbOperations
{
    private Task<PrivilegedOperationResult> Run(PrivilegedOperationRequest request, CancellationToken ct) => transport.ExecuteAsync(request, ct);
    public Task<PrivilegedOperationResult> DetectAsync(Guid id, CancellationToken ct) => Run(new PrivilegedOperationRequest(PrivilegedOperationKind.SmbDetect, OperationId: id), ct);
    public Task<PrivilegedOperationResult> InstallAsync(Guid id, CancellationToken ct) => Run(new PrivilegedOperationRequest(PrivilegedOperationKind.SmbPackageInstall, OperationId: id), ct);
    public Task<PrivilegedOperationResult> ServiceAsync(SmbServiceAction action, Guid id, CancellationToken ct) => Run(new PrivilegedOperationRequest(PrivilegedOperationKind.SmbServiceAction, SmbServiceAction: action, OperationId: id), ct);
    public Task<PrivilegedOperationResult> ReadManagedConfigurationAsync(Guid id, CancellationToken ct) => Run(new PrivilegedOperationRequest(PrivilegedOperationKind.SmbReadManagedConfiguration, OperationId: id), ct);
    public Task<PrivilegedOperationResult> ObserveWindowsSharesAsync(Guid id, CancellationToken ct) => Run(new PrivilegedOperationRequest(PrivilegedOperationKind.SmbObserveWindowsShares, OperationId: id), ct);
    public Task<PrivilegedOperationResult> ApplyWindowsPermissionsAsync(SmbWindowsPermissionWrite write, Guid operationId, CancellationToken ct) =>
        Run(new PrivilegedOperationRequest(PrivilegedOperationKind.SmbApplyWindowsPermissions, SmbWindowsPermissionWrite: write, OperationId: operationId), ct);
    public Task<PrivilegedOperationResult> PreviewWindowsPermissionsAsync(SmbWindowsPermissionsQuery query, Guid operationId, CancellationToken ct) =>
        Run(new PrivilegedOperationRequest(PrivilegedOperationKind.SmbPreviewWindowsPermissions, SmbWindowsPermissions: query, OperationId: operationId), ct);
    public Task<PrivilegedOperationResult> PreviewWindowsRemarkAsync(SmbWindowsRemarkQuery query, Guid operationId, CancellationToken ct) =>
        Run(new PrivilegedOperationRequest(PrivilegedOperationKind.SmbPreviewWindowsRemark, SmbWindowsRemark: query, OperationId: operationId), ct);
    public Task<PrivilegedOperationResult> PreviewLinuxPatchAsync(SmbLinuxPatchQuery query, Guid operationId, CancellationToken ct) =>
        Run(new PrivilegedOperationRequest(PrivilegedOperationKind.SmbPreviewLinuxPatch, SmbLinuxPatch: query, OperationId: operationId), ct);
    public Task<PrivilegedOperationResult> ObserveLinuxSharesAsync(Guid id, CancellationToken ct) => Run(new PrivilegedOperationRequest(PrivilegedOperationKind.SmbObserveLinuxShares, OperationId: id), ct);
    public Task<PrivilegedOperationResult> ReadUsersAsync(Guid id, CancellationToken ct) => Run(new PrivilegedOperationRequest(PrivilegedOperationKind.SmbReadUsers, OperationId: id), ct);
    public Task<PrivilegedOperationResult> ChangeLinuxShareAsync(SmbLinuxShareChange change, Guid id, CancellationToken ct) => Run(new PrivilegedOperationRequest(PrivilegedOperationKind.SmbChangeLinuxShare, SmbLinuxChange: change, OperationId: id), ct);
    public Task<PrivilegedOperationResult> PreviewWindowsCreationAsync(SmbManagedShareRequest share, Guid id, CancellationToken ct) =>
        Run(new PrivilegedOperationRequest(PrivilegedOperationKind.SmbPreviewWindowsCreation, SmbShare: share, OperationId: id), ct);
    public Task<PrivilegedOperationResult> CreateWindowsShareAsync(SmbManagedShareRequest share, SmbWindowsCreationEvidence evidence, Guid id, CancellationToken ct) => Run(new PrivilegedOperationRequest(PrivilegedOperationKind.SmbCreateWindowsShare, SmbShare: share, SmbCreationEvidence: evidence, OperationId: id), ct);
    public Task<PrivilegedOperationResult> SetUserEnabledAsync(string username, bool enabled, Guid id, CancellationToken ct) => Run(new PrivilegedOperationRequest(PrivilegedOperationKind.SmbSetUserEnabled, SmbUsername: username, SmbUserEnabled: enabled, OperationId: id), ct);
    public Task<PrivilegedOperationResult> SetUserPasswordAsync(string username, string password, Guid id, CancellationToken ct) => Run(new PrivilegedOperationRequest(PrivilegedOperationKind.SmbSetUserPassword, SmbUsername: username, SmbPassword: password, OperationId: id), ct);
}
