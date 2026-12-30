using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.Server.WebServer;

/// <summary>Closed Nginx package and system-service operations; no executable or argument API.</summary>
public interface IPrivilegedNginxOperations
{
    Task<PrivilegedOperationResult> ApplyWindowsRuntimeAsync(ManagedRuntimeAction action, string? version = null, string? archivePath = null, CancellationToken cancellationToken = default, Guid? nginxReloadId = null);
    Task<PrivilegedOperationResult> RunTrackedReloadAsync(Guid operationId, CancellationToken cancellationToken);
    Task<PrivilegedOperationResult> RunTrackedLifecycleAsync(Guid operationId, NginxSystemServiceAction action, CancellationToken cancellationToken);
    Task<PrivilegedOperationResult> SealPublicationReloadAsync(Guid operationId, CancellationToken cancellationToken);
    Task<PrivilegedOperationResult> RetireReloadReceiptAsync(Guid operationId, CancellationToken cancellationToken);
    Task<PrivilegedOperationResult> QueryReloadReceiptAsync(Guid operationId, CancellationToken cancellationToken, NginxSystemServiceAction? action = null);
    Task<PrivilegedOperationResult> ConfirmServiceIdleAsync(CancellationToken cancellationToken);
    Task<PrivilegedOperationResult> CheckFirstWebsiteAsync(CancellationToken cancellationToken);
    Task<PrivilegedOperationResult> ApplySystemServiceActionAsync(NginxSystemServiceAction action, CancellationToken cancellationToken = default);
    Task<PrivilegedOperationResult> InstallPackageAsync(string? version, CancellationToken cancellationToken = default);
    /// <summary>
    /// Installs exactly the frozen package identity. The Helper re-resolves the package and refuses
    /// when the version, repository or digest moved; there is no rollback for a package transaction.
    /// </summary>
    Task<PrivilegedOperationResult> InstallFrozenPackageAsync(RelaxKonOS.Protocol.ManagedRuntimes.ComponentPackageTarget expectation,
        CancellationToken cancellationToken = default);
    /// <summary>Read-only resolution of the package the host would install. It changes nothing.</summary>
    Task<PrivilegedOperationResult> QueryPackageAsync(CancellationToken cancellationToken = default);
    Task<PrivilegedOperationResult> UninstallPackageAsync(bool defaultManagedStorage, CancellationToken cancellationToken = default);
    Task<PrivilegedOperationResult> TestConfigurationAsync(CancellationToken cancellationToken = default);
    Task<PrivilegedOperationResult> GetRuntimeStatusAsync(CancellationToken cancellationToken = default);
    Task<PrivilegedOperationResult> WriteManagedFileAsync(string path, byte[] content, CancellationToken cancellationToken = default);
    Task<PrivilegedOperationResult> MoveManagedFileAsync(string sourcePath, string destinationPath, bool overwrite, CancellationToken cancellationToken = default);
    Task<PrivilegedOperationResult> DeleteManagedFileAsync(string path, CancellationToken cancellationToken = default);
    Task<PrivilegedOperationResult> GrantStaticSiteReadAccessAsync(string path, CancellationToken cancellationToken = default);
}

public sealed class PrivilegedNginxOperations(RelaxKonOS.Server.Privileged.IPrivilegedOperationTransport transport) : IPrivilegedNginxOperations
{
    public Task<PrivilegedOperationResult> ApplyWindowsRuntimeAsync(ManagedRuntimeAction action, string? version = null, string? archivePath = null, CancellationToken cancellationToken = default, Guid? nginxReloadId = null) =>
        ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.ManagedRuntime,
            ManagedRuntime: new ManagedRuntimeRequest(ManagedRuntime.Nginx, action, version, ArchivePath: archivePath, NginxReloadId: nginxReloadId)), cancellationToken);
    public Task<PrivilegedOperationResult> RunTrackedReloadAsync(Guid operationId, CancellationToken cancellationToken) =>
        ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.NginxTrackedReload, OperationId: operationId), cancellationToken);

    public Task<PrivilegedOperationResult> RunTrackedLifecycleAsync(Guid operationId, NginxSystemServiceAction action, CancellationToken cancellationToken) =>
        ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.NginxTrackedLifecycle, OperationId: operationId, NginxServiceAction: action), cancellationToken);

    public Task<PrivilegedOperationResult> SealPublicationReloadAsync(Guid operationId, CancellationToken cancellationToken) =>
        ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.NginxSealPublicationReload, OperationId: operationId), cancellationToken);

    public Task<PrivilegedOperationResult> RetireReloadReceiptAsync(Guid operationId, CancellationToken cancellationToken) =>
        ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.NginxRetireReloadReceipt, OperationId: operationId), cancellationToken);

    public Task<PrivilegedOperationResult> QueryReloadReceiptAsync(Guid operationId, CancellationToken cancellationToken, NginxSystemServiceAction? action = null) =>
        ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.NginxReloadReceipt, OperationId: operationId, NginxServiceAction: action), cancellationToken);

    public Task<PrivilegedOperationResult> ConfirmServiceIdleAsync(CancellationToken cancellationToken) =>
        ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.NginxServiceIdle), cancellationToken);

    public Task<PrivilegedOperationResult> CheckFirstWebsiteAsync(CancellationToken cancellationToken) =>
        ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.NginxFirstWebsiteCheck), cancellationToken);

    public Task<PrivilegedOperationResult> ApplySystemServiceActionAsync(NginxSystemServiceAction action, CancellationToken cancellationToken = default) =>
        ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.NginxSystemServiceAction, NginxServiceAction: action), cancellationToken);
    public Task<PrivilegedOperationResult> InstallPackageAsync(string? version, CancellationToken cancellationToken = default) =>
        ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.NginxPackageInstall, PackageVersion: version), cancellationToken);
    public Task<PrivilegedOperationResult> InstallFrozenPackageAsync(RelaxKonOS.Protocol.ManagedRuntimes.ComponentPackageTarget expectation,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.ComponentPackageInstall,
            ComponentId: "nginx", OperationId: RelaxKonOS.Server.Installations.InstallationExecutionContext.Progress.Value?.OperationId,
            PackageExpectation: expectation), cancellationToken);
    public Task<PrivilegedOperationResult> UninstallPackageAsync(bool defaultManagedStorage, CancellationToken cancellationToken = default) =>
        ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.NginxPackageUninstall,
            NginxManagedStorage: defaultManagedStorage), cancellationToken);
    public Task<PrivilegedOperationResult> QueryPackageAsync(CancellationToken cancellationToken = default) =>
        ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.ComponentPackageQuery, ComponentId: "nginx"), cancellationToken);
    public Task<PrivilegedOperationResult> TestConfigurationAsync(CancellationToken cancellationToken = default) =>
        ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.NginxConfigurationTest), cancellationToken);
    public Task<PrivilegedOperationResult> GetRuntimeStatusAsync(CancellationToken cancellationToken = default) =>
        ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.NginxRuntimeStatus), cancellationToken);
    public Task<PrivilegedOperationResult> WriteManagedFileAsync(string path, byte[] content, CancellationToken cancellationToken = default) =>
        ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.NginxWriteManagedFile, Path: path, ContentBase64: Convert.ToBase64String(content)), cancellationToken);
    public Task<PrivilegedOperationResult> MoveManagedFileAsync(string sourcePath, string destinationPath, bool overwrite, CancellationToken cancellationToken = default) =>
        ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.NginxMoveManagedFile, Path: sourcePath, DestinationPath: destinationPath, Overwrite: overwrite), cancellationToken);
    public Task<PrivilegedOperationResult> DeleteManagedFileAsync(string path, CancellationToken cancellationToken = default) =>
        ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.NginxDeleteManagedFile, Path: path), cancellationToken);
    public Task<PrivilegedOperationResult> GrantStaticSiteReadAccessAsync(string path, CancellationToken cancellationToken = default) =>
        ExecuteAsync(new PrivilegedOperationRequest(PrivilegedOperationKind.NginxGrantStaticSiteReadAccess, Path: path), cancellationToken);

    private Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request, CancellationToken cancellationToken) =>
        transport.ExecuteAsync(request, cancellationToken);
}
