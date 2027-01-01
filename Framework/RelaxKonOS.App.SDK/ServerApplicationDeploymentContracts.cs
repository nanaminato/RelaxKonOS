using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.BackupRecovery;

namespace RelaxKonOS.AppSDK;

/// <summary>
/// Typed client for the server's application-deployment domain. Every mutating call carries an
/// idempotency key, and every long action answers with a durable operation that this client can poll
/// after a reconnect instead of relying on an in-flight HTTP request.
/// </summary>
public interface IServerApplicationDeployments
{
    Task<IReadOnlyList<ApplicationDeploymentTemplateDto>> ListTemplatesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ApplicationCatalogTemplateDto>> ListCatalogAsync(CancellationToken cancellationToken = default);
    Task<CatalogApplicationTopologyDto> PreviewCatalogTopologyAsync(string templateId, string templateVersion, int hostPort,
        CancellationToken cancellationToken = default);
    Task<CatalogApplicationInstallDto> InstallCatalogAsync(InstallCatalogApplicationRequest request, string key, CancellationToken cancellationToken = default);
    Task<ApplicationImageTagsDto> ListImageTagsAsync(string repository, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ApplicationDto>> ListApplicationsAsync(CancellationToken cancellationToken = default);
    Task<ApplicationDeploymentSnapshotDto?> GetSnapshotAsync(Guid applicationId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BackupManifestDto>> ListDefinitionBackupsAsync(Guid applicationId, CancellationToken cancellationToken = default);
    Task<DefinitionBackupRemovalReview> ReviewDefinitionBackupUninstallAsync(Guid backupId, CancellationToken cancellationToken = default);
    Task<DefinitionBackupUninstallAuthorization> AuthorizeDefinitionBackupUninstallAsync(Guid backupId, DefinitionBackupRemovalRequest request, CancellationToken cancellationToken = default);
    Task RevokeDefinitionBackupUninstallAsync(string authorizationId, CancellationToken cancellationToken = default);
    Task<DefinitionBackupRemovalReview> ReviewDefinitionBackupRemovalAsync(Guid backupId, CancellationToken cancellationToken = default);
    Task<DefinitionBackupRemovalReceipt> ApplyDefinitionBackupRemovalAsync(Guid backupId, DefinitionBackupRemovalRequest request, CancellationToken cancellationToken = default);
    Task<DefinitionBackupRemovalReceipt> GetDefinitionBackupRemovalReceiptAsync(Guid backupId, string planId, CancellationToken cancellationToken = default);
    Task<DeploymentDescriptorBackup> ExportDescriptorAsync(Guid applicationId, CancellationToken cancellationToken = default);
    Task<ApplicationDto> RestoreDescriptorAsync(Guid applicationId, RestoreDeploymentDescriptorRequest request, string idempotencyKey, CancellationToken cancellationToken = default);
    Task<ApplicationDto> CreateApplicationAsync(CreateApplicationRequest request, string idempotencyKey, CancellationToken cancellationToken = default);
    Task<ApplicationDto> UpdateApplicationAsync(Guid applicationId, UpdateApplicationRequest request, string idempotencyKey, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ApplicationRevisionDto>> ListRevisionsAsync(Guid applicationId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DeploymentOperationDto>> ListOperationsAsync(Guid applicationId, int limit = 50, CancellationToken cancellationToken = default);
    Task<DeploymentLogDto> GetLogsAsync(Guid applicationId, int tail = 200, CancellationToken cancellationToken = default);
    /// <summary>Output of the step that produced an operation's outcome, or null when it recorded none.
    /// It is what turns a bare "build failed" into something an operator can act on.</summary>
    Task<DeploymentOperationDiagnosticsDto?> GetOperationDiagnosticsAsync(Guid operationId, CancellationToken cancellationToken = default);

    Task<DeploymentOperationDto> DeployAsync(Guid applicationId, DeployApplicationRequest request, string idempotencyKey, CancellationToken cancellationToken = default);
    Task<CatalogApplicationUpdatePreviewDto> PreviewCatalogUpdateAsync(Guid applicationId, string templateVersion, CancellationToken cancellationToken = default);
    Task<DeploymentOperationDto> UpdateCatalogAsync(Guid applicationId, UpdateCatalogApplicationRequest request, string idempotencyKey, CancellationToken cancellationToken = default);
    Task<DeploymentOperationDto> RollbackAsync(Guid applicationId, RollbackApplicationRequest request, string idempotencyKey, CancellationToken cancellationToken = default);
    Task<CatalogRemovalReview> ReviewCatalogUninstallAsync(Guid applicationId, CancellationToken cancellationToken = default);
    Task<CatalogUninstallAuthorization> AuthorizeCatalogUninstallAsync(Guid applicationId, CatalogRemovalRequest request, CancellationToken cancellationToken = default);
    Task RevokeCatalogUninstallAsync(string authorizationId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<RetainedVolumeDto>> ListRetainedVolumesAsync(CancellationToken cancellationToken = default);
    Task<RetainedVolumeReview> ReviewRetainedVolumeAsync(Guid applicationId, string key, CancellationToken cancellationToken = default);
    Task<RetainedVolumeReceipt> ApplyRetainedVolumeAsync(Guid applicationId, string key, RetainedVolumeRequest request, CancellationToken cancellationToken = default);
    Task<RetainedVolumeReceipt> GetRetainedVolumeReceiptAsync(Guid applicationId, string key, string planId, CancellationToken cancellationToken = default);
    Task<CatalogRemovalReview> ReviewCatalogRemovalAsync(Guid applicationId, CancellationToken cancellationToken = default);
    Task<CatalogRemovalReceipt> ApplyCatalogRemovalAsync(Guid applicationId, CatalogRemovalRequest request, CancellationToken cancellationToken = default);
    Task<CatalogRemovalReceipt> GetCatalogRemovalReceiptAsync(Guid applicationId, string planId, CancellationToken cancellationToken = default);
    Task<DeploymentOperationDto> ReinstallCatalogAsync(Guid applicationId, ReinstallCatalogApplicationRequest request, string idempotencyKey, CancellationToken cancellationToken = default);
    Task<DeploymentOperationDto> LifecycleAsync(Guid applicationId, string action, ApplicationLifecycleRequest request, string idempotencyKey, CancellationToken cancellationToken = default);
    Task<DeploymentOperationDto> DeleteAsync(Guid applicationId, DeleteApplicationRequest request, string idempotencyKey, CancellationToken cancellationToken = default);

    Task<DeploymentOperationDto?> GetOperationAsync(Guid operationId, CancellationToken cancellationToken = default);
    Task<DeploymentOperationDto?> GetActiveOperationAsync(Guid applicationId, CancellationToken cancellationToken = default);
    Task<DeploymentOperationDto> CancelOperationAsync(Guid operationId, string idempotencyKey, CancellationToken cancellationToken = default);

    /// <summary>Stages an archive and returns the reference the deployment request carries.</summary>
    /// <summary>Progress is delivered on the calling synchronization context when present.
    /// Use a synchronous receiver so permission checks remain adjacent to publication.</summary>
    Task<DeploymentStagedFileDto> UploadArchiveAsync(string fileName, Stream content, IProgress<DeploymentUploadProgress>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>Log and connection callbacks run on the captured synchronization context when present.
    /// A revoked grant invalidates the subscription even if permission is later granted again.</summary>
    IAsyncDisposable WatchLogs(Guid operationId, Action<RelaxKonOS.Protocol.Hubs.DeploymentLiveLogSnapshot> receive, Action<DeploymentLogConnectionState> connectionChanged, CancellationToken cancellationToken = default);
    /// <summary>Registers a file that already exists on the server. The host path never leaves this call.</summary>
    Task<DeploymentStagedFileDto> CreateFileReferenceAsync(string path, CancellationToken cancellationToken = default);
}

/// <summary>AccessEnded is terminal. Clear the visible tail and start a new observation only after authorization.</summary>
public enum DeploymentLogConnectionState { Connecting, Live, AccessEnded }

public sealed record DeploymentUploadProgress(long Bytes, long? TotalBytes, TimeSpan Elapsed);

/// <summary>A failure carrying the server's stable problem code, which the UI localizes.</summary>
public sealed class ApplicationDeploymentClientException(string problemCode, int statusCode) : Exception(problemCode)
{
    public string ProblemCode { get; } = problemCode;
    public int StatusCode { get; } = statusCode;
}
