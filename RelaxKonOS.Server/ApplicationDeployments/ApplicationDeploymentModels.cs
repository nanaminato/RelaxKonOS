using RelaxKonOS.Protocol.ApplicationDeployments;

namespace RelaxKonOS.Server.ApplicationDeployments;

/// <summary>Domain failure carrying a stable problem code. Status codes follow the existing REST convention.</summary>
/// <param name="Diagnostics">Raw output of the step that failed. It travels on the exception so the
/// coordinator — which owns the ledger and its sanitizer — can persist it, letting the service stay
/// free of any dependency on the store.</param>
/// <param name="DiagnosticsTruncated">Set when the head of that output was already dropped before it
/// got here, so the persisted record does not present a tail as the whole log.</param>
public sealed class ApplicationDeploymentException(string problemCode, int statusCode = 409,
    IReadOnlyList<string>? diagnostics = null, bool diagnosticsTruncated = false) : Exception(problemCode)
{
    public string ProblemCode { get; } = problemCode;
    public int StatusCode { get; } = statusCode;
    public IReadOnlyList<string>? Diagnostics { get; } = diagnostics;
    public bool DiagnosticsTruncated { get; } = diagnosticsTruncated;
}

/// <param name="Progress">Verified in-stage work. Null means no reliable denominator exists, and the
/// operation must not fabricate a cumulative percentage.</param>
public sealed record ApplicationDeploymentProgress(DeploymentStage Stage, int? Progress = null, bool Cancellable = false)
{
    // Only a persisted catalog entry can supply the target. Never infer it from the
    // current application after activation, compensation or another deployment.
    internal string? CandidateContainerId { get; init; }
    private (Guid ApplicationId, Guid Id, int Number)? Target { get; init; }

    internal static ApplicationDeploymentProgress Creating(RevisionRecord revision, bool cancellable) =>
        new(DeploymentStage.Creating, Cancellable: cancellable)
        {
            Target = (revision.ApplicationId, revision.Id, revision.Number)
        };

    internal static ApplicationDeploymentProgress Deactivating(RevisionRecord revision) =>
        new(DeploymentStage.Deactivating) { Target = (revision.ApplicationId, revision.Id, revision.Number) };

    internal DeploymentOperationDto ApplyTo(DeploymentOperationDto operation)
    {
        if (Target is { } target && (target.ApplicationId != operation.ApplicationId || target.Id == Guid.Empty
            || target.Number <= 0 || operation.TargetRevisionId is { } id && id != target.Id
            || operation.TargetRevisionNumber is { } number && number != target.Number))
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ResourceConflict);
        return operation with
        {
            Stage = Stage, Progress = Progress, Cancellable = Cancellable,
            TargetRevisionId = Target?.Id ?? operation.TargetRevisionId,
            TargetRevisionNumber = Target?.Number ?? operation.TargetRevisionNumber
        };
    }
}

public interface IApplicationDeploymentProgress
{
    Task ReportAsync(ApplicationDeploymentProgress progress, CancellationToken cancellationToken = default);
}

public sealed record ApplicationDeploymentRecovery(DeploymentOperationState State, string? ProblemCode = null, string? RecoveryProblemCode = null);

/// <summary>
/// Bounded, operator-editable deployment settings. Base images are version-line tags rather than
/// <c>latest</c>; the concrete image identity of every published revision is recorded separately.
/// </summary>
public sealed class ApplicationDeploymentOptions
{
    internal const string DefaultDirectoryName = "application-deployments";

    /// <summary>ContentRoot-relative root for the ledgers, the staged archives, the build contexts, and the
    /// materialized secret mount sources.</summary>
    public string RootDirectory { get; set; } = "data/" + DefaultDirectoryName;
    /// <summary>Optional pre-existing, private absolute directory for the protected ledger and mount sources.</summary>
    public string? SecretDirectory { get; set; }
    public long MaximumArchiveBytes { get; set; } = 512L * 1024 * 1024;
    public long MaximumExpandedBytes { get; set; } = 2L * 1024 * 1024 * 1024;
    public int MaximumArchiveEntries { get; set; } = 20000;
    public int MaximumPathDepth { get; set; } = 32;
    public int StagingLifetimeMinutes { get; set; } = 20;
    public int MaximumRevisionsPerApplication { get; set; } = 20;
    public int HealthCheckTimeoutSeconds { get; set; } = 180;
    public int HealthCheckIntervalSeconds { get; set; } = 2;
    public int StopTimeoutSeconds { get; set; } = 20;
    public int MaximumConcurrentOperations { get; set; } = 4;
    public bool EnableManagedComposePreview { get; set; }
    public double DefaultCpuCores { get; set; } = 1;
    public long DefaultMemoryBytes { get; set; } = 512L * 1024 * 1024;
    public int DefaultPidsLimit { get; set; } = 512;
    public string DefaultLogDriver { get; set; } = "json-file";
    public string DefaultLogMaxSize { get; set; } = "10m";
    public int DefaultLogMaxFiles { get; set; } = 3;
    public string JavaBaseImage { get; set; } = "eclipse-temurin:21-jre";
    public string DotNetWebBaseImage { get; set; } = "mcr.microsoft.com/dotnet/aspnet:10.0";
    public string DotNetWorkerBaseImage { get; set; } = "mcr.microsoft.com/dotnet/runtime:10.0";
    public string DotNetSelfContainedBaseImage { get; set; } = "mcr.microsoft.com/dotnet/runtime-deps:10.0";
    public string PythonBaseImage { get; set; } = "python:3.12-slim";
}

/// <summary>An operator-managed named volume. Only RelaxKonOS-managed names are ever accepted.</summary>
internal sealed record ApplicationVolumeRecord(string Name, string ContainerPath, bool ReadOnly);

/// <summary>
/// One container environment entry. A secret entry keeps only its protected-store version here; the
/// value itself never enters the catalog, a revision snapshot, the operation ledger, or an audit record.
/// </summary>
internal sealed record ApplicationConfigRecord(string Name, bool IsSecret, int SecretVersion, string? Value);

/// <summary>The mutable deployment definition of one application.</summary>
internal sealed record ApplicationRecord(
    Guid Id,
    string Name,
    string OwnerReference,
    ApplicationSourceKind SourceKind,
    ApplicationWorkloadKind WorkloadKind,
    ApplicationDesiredState DesiredState,
    ApplicationReadinessLevel ReadinessLevel,
    string? HealthCheckPath,
    int ContainerPort,
    int? HostPort,
    string BindAddress,
    ApplicationResourceLimitsDto Limits,
    ApplicationVolumeRecord[] Volumes,
    ApplicationConfigRecord[] Configuration,
    Guid? CurrentRevisionId,
    string? ContainerName,
    string? ContainerId,
    string? SiteInstanceId,
    string? SiteId,
    string? Domain,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? LastDeployedAt,
    string? CatalogTemplateId = null,
    string? CatalogTemplateVersion = null,
    bool ManagedCompose = false,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    DeploymentSiteBinding? PublishedRoute = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? ManagedComposeProof = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    string? RetainedEngine = null);

/// <summary>
/// An immutable published version. It binds the observed image identity, the start definition, and
/// the configuration snapshot so a rollback never has to re-derive them.
/// </summary>
internal sealed record RevisionRecord(
    Guid Id,
    Guid ApplicationId,
    int Number,
    ApplicationSourceKind SourceKind,
    string TemplateVersion,
    string InputReference,
    string ImageReference,
    string? ImageId,
    string? Platform,
    string? BaseImage,
    ApplicationWorkloadKind WorkloadKind,
    ApplicationReadinessLevel ReadinessLevel,
    string? HealthCheckPath,
    string EntryPoint,
    string[] Arguments,
    int ContainerPort,
    int? HostPort,
    string BindAddress,
    ApplicationResourceLimitsDto Limits,
    ApplicationVolumeRecord[] Volumes,
    ApplicationConfigRecord[] Configuration,
    string? SiteId,
    string CreatedByReference,
    DateTimeOffset CreatedAt,
    string? CatalogTemplateId = null,
    string? CatalogTemplateVersion = null,
    Guid? GitBuildId = null,
    string? GitRepositoryUrl = null,
    string? GitReference = null,
    string? GitCommitSha = null,
    string? GitContextDirectory = null,
    string? GitDockerfile = null,
    ManagedServiceImage[]? ManagedImages = null);

internal sealed record ManagedServiceImage(string Service, string ImageReference, string ImageId);

/// <summary>
/// The validated, typed deployment input produced by a template. It is never a raw client payload:
/// every member has already been bounded and checked against the selected template.
/// </summary>
internal sealed record DeploymentPlan(
    ApplicationSourceKind SourceKind,
    string TemplateVersion,
    string ImageReference,
    string? BaseImage,
    string? ArchiveReferenceId,
    string? RuntimeVersion,
    string? ProgramEntry,
    string[] Arguments,
    bool SelfContained);

/// <summary>
/// Describes a deployment source template and validates input before build or container operations.
/// </summary>
internal interface IApplicationTemplate
{
    ApplicationSourceKind Kind { get; }
    string TemplateVersion { get; }
    ApplicationDeploymentTemplateDto Describe(ApplicationDeploymentOptions options);

    /// <summary>Validates the shape of the source input before any file is touched.</summary>
    DeploymentPlan Validate(DeploymentSourceInputDto source, ApplicationRecord definition, ApplicationDeploymentOptions options, string inputReference);
}
