using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.ServerModule.Docker.Contracts;

namespace RelaxKonOS.Server.Docker;

/// <summary>Structured container lifecycle request. Confirmation is required for irreversible actions.</summary>
public sealed record DockerContainerActionRequest(bool Force = false, bool Confirmed = false);
/// <summary>Docker permits renaming an existing container without recreating it.</summary>
public sealed record DockerContainerUpdateRequest(string Name);

/// <summary>Internal application deployment volume declaration. Never bind this to a Manager route.</summary>
public sealed record ManagedVolumeCreateRequest(string Name, IReadOnlyList<string> Labels);
/// <summary>Internal CLI receipt. Never derive the created container's identity from a name or diagnostics.</summary>
public sealed record DockerContainerCreation(string? ContainerId, string ProblemCode, bool OutcomeUnknown = false)
{
    public bool Success => ContainerId is { Length: 64 } id && id.All(char.IsAsciiHexDigitLower)
        && ProblemCode.Length == 0 && !OutcomeUnknown;

    internal static DockerContainerCreation FromOutput(string output)
    {
        var id = output.TrimEnd('\r', '\n');
        return id.Length == 64 && id.All(char.IsAsciiHexDigitLower)
            ? new(id, string.Empty)
            : new(null, "docker.invalid_create_receipt", OutcomeUnknown: true);
    }
}

public sealed record DockerImageIdentity(string Id, string OperatingSystem, string Architecture, IReadOnlyList<string> RepositoryDigests);

/// <summary>Only archive deployment can issue a build. Neither the directory nor the Dockerfile
/// is a client input. This type has no wire contract.</summary>
public sealed class DeploymentImageBuild
{
    internal DeploymentImageBuild(string root, Guid applicationId, Guid operationId, string imageReference)
    {
        if (applicationId == Guid.Empty || operationId == Guid.Empty) throw new ArgumentException("Missing deployment identity.");
        ContextDirectory = Path.Combine(PathSafety.Normalize(root), $"{applicationId:N}-{operationId:N}");
        ImageReference = imageReference;
    }

    public string ContextDirectory { get; }
    public string ImageReference { get; }
}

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
    Task<DockerContainerCreation> CreateContainerAsync(DockerContainerCreateRequest request, CancellationToken cancellationToken = default);
    Task<DockerOperationResult> UpdateContainerAsync(string id, DockerContainerUpdateRequest request, CancellationToken cancellationToken = default);
    Task<DockerNetworkDetailsDto?> GetNetworkAsync(string id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DockerDeploymentMount>> InspectDeploymentMountsAsync(string containerId, DockerDeploymentSecretMount? secrets, DockerDeploymentPort? port, CancellationToken cancellationToken = default);
    Task<DockerVolumeDetailsDto?> GetVolumeAsync(string name, CancellationToken cancellationToken = default);
    Task<DockerOperationResult> CreateVolumeAsync(ManagedVolumeCreateRequest request, CancellationToken cancellationToken = default);
    Task<DockerOperationResult> DeleteVolumeAsync(string name, bool confirmed, CancellationToken cancellationToken = default);
    Task<DockerContainerLogsDto?> GetContainerLogsAsync(string id, int tail, CancellationToken cancellationToken = default);
    Task<DockerContainerStatsDto?> GetContainerStatsAsync(string id, CancellationToken cancellationToken = default);
    Task<DockerOperationResult> BuildDeploymentImageAsync(DeploymentImageBuild request, CancellationToken cancellationToken = default, Action<string>? onOutput = null);
}
