using System.Text.Json.Serialization;

namespace RelaxKonOS.Protocol.BackupRecovery;

/// <summary>Durable state of a server-side backup or recovery operation.</summary>
public enum BackupRecoveryOperationState
{
    Queued,
    Running,
    Verified,
    Failed,
    Interrupted,
}

/// <summary>Objects that a backup manifest can name. A value is never inferred from a file suffix.</summary>
public enum BackupObjectKind
{
    ApplicationDefinition,
    ApplicationRevision,
    ManagedVolume,
    Database,
}

/// <summary>Secret-free description of one encrypted backup object.</summary>
public sealed record BackupObjectDto(
    [property: JsonPropertyName("kind")] BackupObjectKind Kind,
    [property: JsonPropertyName("reference")] string Reference,
    [property: JsonPropertyName("consistencyMethod")] string ConsistencyMethod,
    [property: JsonPropertyName("length")] long Length,
    [property: JsonPropertyName("sha256")] string Sha256);

/// <summary>
/// An immutable backup manifest projection. The encrypted data key is intentionally absent: only a
/// key identifier and algorithm reach a client or a diagnostic surface.
/// </summary>
public sealed record BackupManifestDto(
    [property: JsonPropertyName("backupId")] Guid BackupId,
    [property: JsonPropertyName("operationId")] Guid OperationId,
    [property: JsonPropertyName("applicationId")] Guid ApplicationId,
    [property: JsonPropertyName("revisionId")] Guid? RevisionId,
    [property: JsonPropertyName("state")] BackupRecoveryOperationState State,
    [property: JsonPropertyName("keyId")] string KeyId,
    [property: JsonPropertyName("encryptionAlgorithm")] string EncryptionAlgorithm,
    [property: JsonPropertyName("objects")] IReadOnlyList<BackupObjectDto> Objects,
    [property: JsonPropertyName("createdAt")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("verifiedAt")] DateTimeOffset? VerifiedAt = null,
    [property: JsonPropertyName("problemCode")] string? ProblemCode = null);

/// <summary>Server capability projection. An unavailable recovery key domain never permits a write.</summary>
public sealed record BackupRecoveryAvailabilityDto(
    [property: JsonPropertyName("available")] bool Available,
    [property: JsonPropertyName("keyId")] string? KeyId = null);

/// <summary>Read-only restore admission result. A false value never authorizes a fallback restore.</summary>
public sealed record BackupRestorePreflightDto(
    [property: JsonPropertyName("backupId")] Guid BackupId,
    [property: JsonPropertyName("sourceApplicationId")] Guid SourceApplicationId,
    [property: JsonPropertyName("suggestedApplicationName")] string? SuggestedApplicationName,
    [property: JsonPropertyName("createsNewInstance")] bool CreatesNewInstance,
    [property: JsonPropertyName("canRestore")] bool CanRestore,
    [property: JsonPropertyName("blockers")] IReadOnlyList<string> Blockers,
    [property: JsonPropertyName("restoreProof")] string? RestoreProof)
{
    public override string ToString() => $"Definition preflight {BackupId} (eligible={CanRestore})";
}

/// <summary>
/// Explicit request to materialize an admissible definition backup as a new, stopped application.
/// It never authorizes replacing the source application, its volumes or its secret bindings.
/// </summary>
public sealed record RestoreApplicationDefinitionRequest(
    [property: JsonPropertyName("newApplicationName")] string NewApplicationName,
    [property: JsonPropertyName("restoreProof")] string RestoreProof,
    [property: JsonPropertyName("confirmed")] bool Confirmed = false)
{
    public override string ToString() => "Definition restore request";
}

/// <summary>Encrypted deployment descriptor. Contains no installation-local recovery key.</summary>
public sealed record DeploymentDescriptorBackup([property: JsonPropertyName("data")] byte[] Data)
{
    public const int MaximumBytes = 2 * 1024 * 1024;
}

public sealed record RestoreDeploymentDescriptorRequest(
    [property: JsonPropertyName("data")] byte[] Data,
    [property: JsonPropertyName("confirmed")] bool Confirmed = false);

/// <summary>Two-minute review of a single verified definition backup, scoped to the current controller.</summary>
public sealed record DefinitionBackupRemovalReview(
    [property: JsonPropertyName("planId")] string PlanId,
    [property: JsonPropertyName("backupId")] Guid BackupId,
    [property: JsonPropertyName("applicationId")] Guid ApplicationId,
    [property: JsonPropertyName("verifiedAt")] DateTimeOffset VerifiedAt,
    [property: JsonPropertyName("length")] long Length,
    [property: JsonPropertyName("expiresAt")] DateTimeOffset ExpiresAt,
    [property: JsonPropertyName("proof")] string Proof)
{
    public override string ToString() => $"{PlanId} / {BackupId:D}";
}

public sealed record DefinitionBackupRemovalRequest(
    [property: JsonPropertyName("review")] DefinitionBackupRemovalReview Review,
    [property: JsonPropertyName("confirmedBackupId")] Guid ConfirmedBackupId);

/// <summary>Object cleanup may still be pending after the manifest has been retired.</summary>
public sealed record DefinitionBackupRemovalReceipt(
    [property: JsonPropertyName("planId")] string PlanId,
    [property: JsonPropertyName("backupId")] Guid BackupId,
    [property: JsonPropertyName("applicationId")] Guid ApplicationId,
    [property: JsonPropertyName("committedAt")] DateTimeOffset CommittedAt,
    [property: JsonPropertyName("cleanupPending")] bool CleanupPending);

/// <summary>One sealed-at-shutdown approval for a verified local definition store.</summary>
public sealed record DefinitionBackupUninstallAuthorization(
    [property: JsonPropertyName("planId")] string PlanId,
    [property: JsonPropertyName("backupId")] Guid BackupId,
    [property: JsonPropertyName("authorizationId")] string AuthorizationId,
    [property: JsonPropertyName("expiresAt")] DateTimeOffset ExpiresAt)
{
    public override string ToString() => $"{PlanId} / {BackupId:D}";
}
