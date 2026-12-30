using System.Text.Json.Serialization;

namespace RelaxKonOS.Protocol.Git;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GitBuildCredentialRequest(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("token")] string Token);

public sealed record GitBuildCredentialDto(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("name")] string Name);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GitBuildResolveRequest(
    [property: JsonPropertyName("repositoryUrl")] string RepositoryUrl,
    [property: JsonPropertyName("reference")] string Reference,
    [property: JsonPropertyName("credentialId")] Guid? CredentialId = null);

public sealed record GitBuildResolvedDto(
    [property: JsonPropertyName("repositoryUrl")] string RepositoryUrl,
    [property: JsonPropertyName("reference")] string Reference,
    [property: JsonPropertyName("commitSha")] string CommitSha);

public sealed record GitBuildRefDto(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("commitSha")] string CommitSha);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GitBuildRequest(
    [property: JsonPropertyName("repositoryUrl")] string RepositoryUrl,
    [property: JsonPropertyName("reference")] string Reference,
    [property: JsonPropertyName("commitSha")] string CommitSha,
    [property: JsonPropertyName("contextDirectory")] string ContextDirectory,
    [property: JsonPropertyName("dockerfile")] string Dockerfile,
    [property: JsonPropertyName("credentialId")] Guid? CredentialId = null);

public sealed record GitBuildOperationDto(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("repositoryUrl")] string RepositoryUrl,
    [property: JsonPropertyName("reference")] string Reference,
    [property: JsonPropertyName("commitSha")] string CommitSha,
    [property: JsonPropertyName("contextDirectory")] string ContextDirectory,
    [property: JsonPropertyName("dockerfile")] string Dockerfile,
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("problemCode")] string? ProblemCode,
    [property: JsonPropertyName("imageReference")] string? ImageReference,
    [property: JsonPropertyName("imageId")] string? ImageId,
    [property: JsonPropertyName("createdAt")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("finishedAt")] DateTimeOffset? FinishedAt,
    [property: JsonPropertyName("logs")] IReadOnlyList<string> Logs);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GitCredentialRemovalReview(
    [property: JsonPropertyName("planId")] string PlanId,
    [property: JsonPropertyName("dataId")] string DataId,
    [property: JsonPropertyName("credentialId")] Guid CredentialId,
    [property: JsonPropertyName("expiresAt")] DateTimeOffset ExpiresAt,
    [property: JsonPropertyName("proof")] string Proof)
{
    public const string Target = "git.credentials";
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GitCredentialRemovalRequest(
    [property: JsonPropertyName("review")] GitCredentialRemovalReview Review,
    [property: JsonPropertyName("confirmedDataId")] string ConfirmedDataId,
    [property: JsonPropertyName("confirmedCredentialId")] Guid ConfirmedCredentialId);

public sealed record GitCredentialRemovalReceipt(
    [property: JsonPropertyName("planId")] string PlanId,
    [property: JsonPropertyName("dataId")] string DataId,
    [property: JsonPropertyName("credentialId")] Guid CredentialId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GitHistoryRemovalReview(
    [property: JsonPropertyName("planId")] string PlanId,
    [property: JsonPropertyName("dataId")] string DataId,
    [property: JsonPropertyName("operationId")] Guid OperationId,
    [property: JsonPropertyName("expiresAt")] DateTimeOffset ExpiresAt,
    [property: JsonPropertyName("proof")] string Proof)
{
    public const string Target = "git.history";
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GitHistoryRemovalRequest(
    [property: JsonPropertyName("review")] GitHistoryRemovalReview Review,
    [property: JsonPropertyName("confirmedDataId")] string ConfirmedDataId,
    [property: JsonPropertyName("confirmedOperationId")] Guid ConfirmedOperationId);

public sealed record GitHistoryRemovalReceipt(
    [property: JsonPropertyName("planId")] string PlanId,
    [property: JsonPropertyName("dataId")] string DataId,
    [property: JsonPropertyName("operationId")] Guid OperationId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GitBuildUninstallTarget(
    [property: JsonPropertyName("dataId")] string DataId,
    [property: JsonPropertyName("recordId")] Guid RecordId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GitBuildUninstallReview(
    [property: JsonPropertyName("planId")] string PlanId,
    [property: JsonPropertyName("target")] GitBuildUninstallTarget Target,
    [property: JsonPropertyName("expiresAt")] DateTimeOffset ExpiresAt,
    [property: JsonPropertyName("proof")] string Proof);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GitBuildUninstallRequest(
    [property: JsonPropertyName("review")] GitBuildUninstallReview Review,
    [property: JsonPropertyName("confirmedTarget")] GitBuildUninstallTarget ConfirmedTarget);

public sealed record GitBuildUninstallAuthorization(
    [property: JsonPropertyName("planId")] string PlanId,
    [property: JsonPropertyName("target")] GitBuildUninstallTarget Target,
    [property: JsonPropertyName("authorizationId")] string AuthorizationId,
    [property: JsonPropertyName("expiresAt")] DateTimeOffset ExpiresAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GitBuildUninstallRevoke([property: JsonPropertyName("authorizationId")] string AuthorizationId);
