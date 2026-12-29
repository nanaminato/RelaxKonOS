using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.Docker;

/// <summary>Routes for the server-side local Docker integration.</summary>
public static class DockerApiRoutes
{
    private const string V1 = RelaxKonOsEndpoints.ApiVersionPrefix;
    public const string ComposeApply = $"/{V1}/docker/compose/apply";
    public const string ComposeOperation = $"/{V1}/docker/compose/operations/{{operationId:guid}}";
    public const string ComposeSource = $"/{V1}/docker/compose/source";
    public const string ComposeReview = $"/{V1}/docker/compose/review";
    public const string PendingResolutions = $"/{V1}/docker/resolutions/pending";
    public const string ResolutionReview = $"/{V1}/docker/resolutions/review";
    public const string ResolutionApply = $"/{V1}/docker/resolutions/apply";
    public const string Inventory = $"/{V1}/docker/inventory";
    public const string Status = $"/{V1}/docker/status";
    public const string EngineReview = $"/{V1}/docker/engine-changes/review";
    public const string EngineApply = $"/{V1}/docker/engine-changes/apply";
    public const string EngineOperation = $"/{V1}/docker/engine-changes/operations/{{operationId:guid}}";
    public const string Containers = $"/{V1}/docker/containers";
    public const string ContainerById = $"/{V1}/docker/containers/{{id}}";
    public const string ContainerReview = $"/{V1}/docker/container-changes/review";
    public const string ContainerApply = $"/{V1}/docker/container-changes/apply";
    public const string ContainerOperation = $"/{V1}/docker/container-changes/operations/{{operationId:guid}}";
    public const string Images = $"/{V1}/docker/images";
    public const string ImagePullReview = $"/{V1}/docker/image-pulls/review";
    public const string ImagePullApply = $"/{V1}/docker/image-pulls/apply";
    public const string ImagePullOperation = $"/{V1}/docker/image-pulls/operations/{{operationId:guid}}";
    public const string ImageReview = $"/{V1}/docker/image-removals/review";
    public const string ImageApply = $"/{V1}/docker/image-removals/apply";
    public const string ImageOperation = $"/{V1}/docker/image-removals/operations/{{operationId:guid}}";
    public const string Networks = $"/{V1}/docker/networks";
    public const string Volumes = $"/{V1}/docker/volumes";
    public const string VolumeReview = $"/{V1}/docker/volume-changes/review";
    public const string VolumeApply = $"/{V1}/docker/volume-changes/apply";
    public const string VolumeOperation = $"/{V1}/docker/volume-changes/operations/{{operationId:guid}}";
    public const string ContainerCreationReview = $"/{V1}/docker/container-creations/review";
    public const string ContainerCreationApply = $"/{V1}/docker/container-creations/apply";
    public const string ContainerCreationOperation = $"/{V1}/docker/container-creations/operations/{{operationId:guid}}";
    public const string NetworkCreationReview = $"/{V1}/docker/network-creations/review";
    public const string NetworkCreationApply = $"/{V1}/docker/network-creations/apply";
    public const string NetworkCreationOperation = $"/{V1}/docker/network-creations/operations/{{operationId:guid}}";
    public const string NetworkReview = $"/{V1}/docker/network-removals/review";
    public const string NetworkApply = $"/{V1}/docker/network-removals/apply";
    public const string NetworkOperation = $"/{V1}/docker/network-removals/operations/{{operationId:guid}}";
    public const string NetworkById = $"/{V1}/docker/networks/{{id}}";
    public const string VolumeByName = $"/{V1}/docker/volumes/{{name}}";
    public const string ContainerLogs = $"/{V1}/docker/containers/{{id}}/logs";
    public const string ContainerStats = $"/{V1}/docker/containers/{{id}}/stats";
    public const string ImageExport = $"/{V1}/docker/image-exports/{{imageId}}";
    public const string ImageBuildReview = $"/{V1}/docker/image-builds/review";
    public const string ImageBuildApply = $"/{V1}/docker/image-builds/apply";
    public const string ImageBuildOperation = $"/{V1}/docker/image-builds/operations/{{operationId:guid}}";
    public const string ImageImportReview = $"/{V1}/docker/image-imports/review";
    public const string ImageImportApply = $"/{V1}/docker/image-imports/apply";
    public const string ImageImportOperation = $"/{V1}/docker/image-imports/operations/{{operationId:guid}}";
    /// <summary>Parses a definition and answers with the services it would run. Nothing is applied.</summary>
    public const string StackPreview = $"/{V1}/docker/compose/drafts/review";
    public const string Stacks = $"/{V1}/docker/stacks";
    /// <summary>Submits a deployment. Answers <c>202 Accepted</c> with a durable stack operation.</summary>
    public const string StackDeploy = $"/{V1}/docker/compose/drafts/apply";
    /// <summary>Ordered history of one project's operations, newest first.</summary>
    public const string StackOperations = $"/{V1}/docker/stacks/{{name}}/operations";
    /// <summary>The single active operation of one project, or <c>404</c> when it has none.</summary>
    public const string StackActiveOperation = $"/{V1}/docker/stacks/{{name}}/operations/active";
    public const string StackOperationById = $"/{V1}/docker/stack-operations/{{operationId}}";
    /// <summary>Read an existing operation for the current actor and the Idempotency-Key header.
    /// A 404 does not establish that an in-flight submission will never be recorded.</summary>
    public const string StackOperationByRequest = $"/{V1}/docker/stack-operations/by-request";
    public const string StackOperationDiagnostics = $"/{V1}/docker/stack-operations/{{operationId}}/diagnostics";
    public const string StackOperationCancel = $"/{V1}/docker/stack-operations/{{operationId}}/cancel";
    public const string StackServices = $"/{V1}/docker/stacks/{{name}}/services";
    public const string StackDefinition = $"/{V1}/docker/stacks/{{name}}/definition";
    /// <summary>Whole-project lifecycle action. Answers <c>202 Accepted</c> with a durable stack operation.</summary>
    public const string StackAction = $"/{V1}/docker/compose/projects/{{name}}/{{action}}/apply";
    public const string SourceUninstallReview = $"/{V1}/docker/compose/sources/{{name}}/uninstall/review";
    public const string SourceUninstallAuthorize = $"/{V1}/docker/compose/sources/{{name}}/uninstall/authorize";
    public const string SourceUninstallRevoke = $"/{V1}/docker/compose/sources/uninstall/revoke";

    public static bool IsSourceAuthorization(string? id) => id is { Length: 101 } && id[36] == '-' &&
        id.StartsWith("cps-", StringComparison.Ordinal) && id[4..36].All(char.IsAsciiHexDigitLower)
        && id[37..].All(char.IsAsciiHexDigitLower);

    public const string StackActionReview = $"/{V1}/docker/compose/projects/{{name}}/{{action}}/review";

    /// <summary>Builds the canonical read route of one stack operation.</summary>
    public static string StackOperation(Guid operationId) => $"/{V1}/docker/stack-operations/{operationId:D}";

    public static string StackOperationDiagnosticsRoute(Guid operationId) => $"/{V1}/docker/stack-operations/{operationId:D}/diagnostics";

    public static string StackOperationCancelRoute(Guid operationId) => $"/{V1}/docker/stack-operations/{operationId:D}/cancel";
}
