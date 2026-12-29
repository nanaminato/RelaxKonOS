using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.AppSDK;

/// <summary>The client could not authorize the operation and sent no deployment request.</summary>
public sealed class ComposeAuthorizationException(Exception? inner = null)
    : UnauthorizedAccessException("Compose dispatch was not authorized.", inner);

/// <summary>Docker resource inventory and operations for the captured server session.</summary>
public interface IServerDockerResources
{
    Task<DockerProxyStatusDto> GetProxyStatusAsync(CancellationToken cancellationToken = default);
    Task<DockerChangeReview<DockerEngineChange>> ReviewEngineChangeAsync(DockerEngineChange request, CancellationToken cancellationToken = default);
    Task<DockerChangeReceipt> ApplyEngineChangeAsync(DockerChangeCommit<DockerEngineChange> request, CancellationToken cancellationToken = default);
    Task<DockerChangeReceipt> GetEngineOperationAsync(Guid operationId, CancellationToken cancellationToken = default);
    Task<ComposeSourceReference> SelectComposeSourceAsync(SelectComposeSource request, CancellationToken cancellationToken = default);
    Task<ComposeReceipt> ApplyReviewedComposeAsync(ApplyReviewedCompose request, CancellationToken cancellationToken = default);
    Task<ComposeReceipt> GetReviewedComposeOperationAsync(Guid operationId, CancellationToken cancellationToken = default);
    Task<ComposePreview> ReviewComposeSourceAsync(ReviewComposeSource request, CancellationToken cancellationToken = default);
    Task<DockerInventorySnapshot> ObserveInventoryAsync(CancellationToken cancellationToken = default);
    Task<DockerStatusDto> GetStatusAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DockerContainerDto>> ListContainersAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DockerImageDto>> ListImagesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DockerNetworkDto>> ListNetworksAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DockerVolumeDto>> ListVolumesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DockerStackDto>> ListStacksAsync(CancellationToken cancellationToken = default);
    Task<DockerContainerDetailsDto?> GetContainerAsync(string id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DockerStackServiceDto>> ListStackServicesAsync(string name, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DockerResolutionTarget>> ListPendingResolutionsAsync(CancellationToken cancellationToken = default);
    Task<DockerChangeReview<DockerResolution>> ReviewResolutionAsync(DockerResolutionTarget target, CancellationToken cancellationToken = default);
    Task<DockerChangeReceipt> ApplyResolutionAsync(DockerChangeCommit<DockerResolution> request, CancellationToken cancellationToken = default);

    Task<DockerChangeReview<DockerContainerChange>> ReviewContainerChangeAsync(DockerContainerChange request, CancellationToken cancellationToken = default);
    Task<DockerChangeReceipt> ApplyContainerChangeAsync(DockerChangeCommit<DockerContainerChange> request, CancellationToken cancellationToken = default);
    Task<DockerChangeReceipt> GetContainerOperationAsync(Guid operationId, CancellationToken cancellationToken = default);
    /// <summary>Parses a definition and returns what it would run. Nothing is applied.</summary>
    Task<DockerStackPreviewDto> PreviewStackAsync(DockerStackDefinitionDto definition, CancellationToken cancellationToken = default);
    /// <summary>Submits a deployment. The server answers with a durable operation, not with the result.</summary>
    Task<DockerStackOperationDto> DeployStackAsync(DockerStackDeployRequest request, string idempotencyKey, CancellationToken cancellationToken = default);
    Task<DockerSourceUninstallReview> ReviewSourceUninstallAsync(string name, CancellationToken cancellationToken = default);
    Task<DockerSourceUninstallAuthorization> AuthorizeSourceUninstallAsync(string name, DockerSourceUninstallRequest request, CancellationToken cancellationToken = default);
    Task RevokeSourceUninstallAsync(string authorizationId, CancellationToken cancellationToken = default);
    Task<DockerStackActionReview> ReviewStackActionAsync(string name, DockerStackOperationKind action, CancellationToken cancellationToken = default);
    Task<DockerStackOperationDto> ApplyStackActionAsync(string name, DockerStackOperationKind action, DockerStackActionRequest request, string idempotencyKey, CancellationToken cancellationToken = default);
    Task<DockerStackOperationDto?> GetStackOperationAsync(Guid operationId, CancellationToken cancellationToken = default);
    Task<DockerStackOperationDto?> GetStackOperationByRequestAsync(string requestKey, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DockerStackOperationDto>> ListStackOperationsAsync(string name, int limit = 20, CancellationToken cancellationToken = default);
    Task<DockerStackOperationDiagnosticsDto?> GetStackOperationDiagnosticsAsync(Guid operationId, CancellationToken cancellationToken = default);
    Task<DockerStackOperationDto> CancelStackOperationAsync(Guid operationId, string idempotencyKey, CancellationToken cancellationToken = default);
    Task<DockerImageImport> ExportImageAsync(string imageId, CancellationToken cancellationToken = default);
    Task<DockerImageBuildReview> ReviewImageBuildAsync(DockerImageBuild request, CancellationToken cancellationToken = default);
    Task<DockerChangeReceipt> ApplyImageBuildAsync(DockerChangeCommit<DockerImageBuild> request, CancellationToken cancellationToken = default);
    Task<DockerChangeReceipt> GetImageBuildOperationAsync(Guid operationId, CancellationToken cancellationToken = default);

    Task<DockerImageImportReview> ReviewImageImportAsync(DockerImageImport request, CancellationToken cancellationToken = default);
    Task<DockerChangeReceipt> ApplyImageImportAsync(DockerChangeCommit<DockerImageImport> request, CancellationToken cancellationToken = default);
    Task<DockerChangeReceipt> GetImageImportOperationAsync(Guid operationId, CancellationToken cancellationToken = default);

    Task<DockerChangeReview<DockerImageOperationRequest>> ReviewImagePullAsync(DockerImageOperationRequest request, CancellationToken cancellationToken = default);
    Task<DockerChangeReceipt> ApplyImagePullAsync(DockerChangeCommit<DockerImageOperationRequest> request, CancellationToken cancellationToken = default);
    Task<DockerChangeReceipt> GetImagePullOperationAsync(Guid operationId, CancellationToken cancellationToken = default);

    Task<DockerChangeReview<DockerImageRemoval>> ReviewImageRemovalAsync(DockerImageRemoval request, CancellationToken cancellationToken = default);
    Task<DockerChangeReceipt> ApplyImageRemovalAsync(DockerChangeCommit<DockerImageRemoval> request, CancellationToken cancellationToken = default);
    Task<DockerChangeReceipt> GetImageOperationAsync(Guid operationId, CancellationToken cancellationToken = default);
    Task<DockerContainerCreationReview> ReviewContainerCreationAsync(DockerContainerCreateRequest request, CancellationToken cancellationToken = default);
    Task<DockerChangeReceipt> ApplyContainerCreationAsync(DockerChangeCommit<DockerContainerCreateRequest> request, CancellationToken cancellationToken = default);
    Task<DockerChangeReceipt> GetContainerCreationOperationAsync(Guid operationId, CancellationToken cancellationToken = default);
    Task<DockerStackDefinitionDto?> GetStackDefinitionAsync(string name, CancellationToken cancellationToken = default);
    Task<DockerChangeReview<DockerNetworkCreateRequest>> ReviewNetworkCreationAsync(DockerNetworkCreateRequest request, CancellationToken cancellationToken = default);
    Task<DockerChangeReceipt> ApplyNetworkCreationAsync(DockerChangeCommit<DockerNetworkCreateRequest> request, CancellationToken cancellationToken = default);
    Task<DockerChangeReceipt> GetNetworkCreationOperationAsync(Guid operationId, CancellationToken cancellationToken = default);
    Task<DockerChangeReview<DockerVolumeChange>> ReviewVolumeAsync(DockerVolumeChange request, CancellationToken cancellationToken = default);
    Task<DockerChangeReceipt> ApplyVolumeAsync(DockerChangeCommit<DockerVolumeChange> request, CancellationToken cancellationToken = default);
    Task<DockerChangeReceipt> GetVolumeOperationAsync(Guid operationId, CancellationToken cancellationToken = default);
    Task<DockerNetworkDetailsDto?> GetNetworkAsync(string id, CancellationToken cancellationToken = default);
    Task<DockerVolumeDetailsDto?> GetVolumeAsync(string name, CancellationToken cancellationToken = default);
    Task<DockerChangeReview<DockerNetworkRemoval>> ReviewNetworkRemovalAsync(DockerNetworkRemoval request, CancellationToken cancellationToken = default);
    Task<DockerChangeReceipt> ApplyNetworkRemovalAsync(DockerChangeCommit<DockerNetworkRemoval> request, CancellationToken cancellationToken = default);
    Task<DockerChangeReceipt> GetNetworkOperationAsync(Guid operationId, CancellationToken cancellationToken = default);
    Task<DockerContainerLogsDto?> GetContainerLogsAsync(string id, int tail = 200, CancellationToken cancellationToken = default);
    Task<DockerContainerStatsDto?> GetContainerStatsAsync(string id, CancellationToken cancellationToken = default);
}

/// <summary>
/// A stack request the server refused, carrying its stable problem code. A rejected Compose definition
/// (an unsupported feature, a missing variable, a changed document) must be explained from that code
/// instead of being collapsed into a generic transport error.
/// </summary>
public sealed class DockerStackRequestException(string problemCode) : Exception(problemCode)
{
    public string ProblemCode { get; } = problemCode;
}
