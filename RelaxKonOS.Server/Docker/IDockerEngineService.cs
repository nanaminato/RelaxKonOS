using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.ServerModule.Docker.Contracts;

namespace RelaxKonOS.Server.Docker;

/// <summary>Structured container lifecycle request. Confirmation is required for irreversible actions.</summary>
public sealed record DockerContainerActionRequest(bool Force = false, bool Confirmed = false);
/// <summary>Docker permits renaming an existing container without recreating it.</summary>
public sealed record DockerContainerUpdateRequest(string Name);

public sealed record DockerImageIdentity(string Id, string OperatingSystem, string Architecture, IReadOnlyList<string> RepositoryDigests);

/// <summary>The only server boundary allowed to invoke the host's local Docker CLI/transport.</summary>
public interface IDockerEngineService
{
    Task<DockerStatusDto> GetStatusAsync(CancellationToken cancellationToken = default);
    Task<bool> UsesLocalComposeEndpointAsync(CancellationToken cancellationToken = default);
    /// <summary>Returns null when the daemon is unreachable or does not report proxy information.</summary>
    Task<DockerEngineProxyState?> GetProxyStateAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DockerContainerDto>> ListContainersAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DockerImageDto>> ListImagesAsync(CancellationToken cancellationToken = default);
    Task<DockerImageIdentity?> InspectImageAsync(string imageReference, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DockerNetworkDto>> ListNetworksAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DockerVolumeDto>> ListVolumesAsync(CancellationToken cancellationToken = default);
    Task<DockerContainerDetailsDto?> GetContainerAsync(string id, CancellationToken cancellationToken = default);
    Task<DockerOperationResult> ApplyContainerActionAsync(string containerId, string action, DockerContainerActionRequest request, CancellationToken cancellationToken = default);
    Task<DockerOperationResult> PullImageAsync(DockerImageOperationRequest request, string? resolvedImageReference = null, CancellationToken cancellationToken = default, Action<string>? onOutput = null);
    Task<DockerOperationResult> DeleteImageAsync(string imageId, DockerImageOperationRequest request, CancellationToken cancellationToken = default);
    Task<DockerOperationResult> CreateContainerAsync(DockerContainerCreateRequest request, CancellationToken cancellationToken = default);
    Task<DockerOperationResult> UpdateContainerAsync(string id, DockerContainerUpdateRequest request, CancellationToken cancellationToken = default);
    Task<DockerNetworkDetailsDto?> GetNetworkAsync(string id, CancellationToken cancellationToken = default);
    Task<DockerVolumeDetailsDto?> GetVolumeAsync(string name, CancellationToken cancellationToken = default);
    Task<DockerOperationResult> CreateNetworkAsync(DockerNetworkCreateRequest request, CancellationToken cancellationToken = default);
    Task<DockerOperationResult> CreateVolumeAsync(DockerVolumeCreateRequest request, CancellationToken cancellationToken = default);
    Task<DockerOperationResult> DeleteNetworkAsync(string id, bool confirmed, CancellationToken cancellationToken = default);
    Task<DockerOperationResult> DeleteVolumeAsync(string name, bool confirmed, CancellationToken cancellationToken = default);
    Task<DockerContainerLogsDto?> GetContainerLogsAsync(string id, int tail, CancellationToken cancellationToken = default);
    Task<DockerContainerStatsDto?> GetContainerStatsAsync(string id, CancellationToken cancellationToken = default);
    /// <param name="includeBuildOutput">Returns the build's own stdout/stderr to the caller. It defaults
    /// to false because build output can echo Dockerfile content and build arguments, so only a caller
    /// that owns the context being built may ask for it.</param>
    Task<DockerOperationResult> BuildImageAsync(DockerBuildRequest request, bool includeBuildOutput = false, CancellationToken cancellationToken = default, Action<string>? onOutput = null);
    Task<DockerImageArchiveDto?> ExportImageAsync(string imageId, CancellationToken cancellationToken = default);
    Task<DockerOperationResult> ImportImageAsync(DockerImageArchiveDto archive, CancellationToken cancellationToken = default);
}
