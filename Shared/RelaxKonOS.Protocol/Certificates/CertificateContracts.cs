using System.Text.Json.Serialization;

namespace RelaxKonOS.Protocol.Certificates;

public enum CertificateStatus { Pending, Validating, Issued, Active, Renewing, Failed, Expired, Revoked }
public enum CertificateChallengeType { DirectHttp01, WebRootHttp01, Dns01 }
public enum CertificateKeyAlgorithm { EcdsaP256, Rsa2048 }
public enum CertificateKind { Acme, SelfSigned, Imported }
public enum CertificateOperationState { Queued, Running, Succeeded, Failed, Cancelled }

public sealed record CertificateOrderObservationDto(
    [property: JsonPropertyName("operation")] CertificateOperationDto Operation,
    [property: JsonPropertyName("remoteStatus")] string RemoteStatus);

public sealed record CertificateOrderVerificationDto(CertificateOperationDto Operation, string Status,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FingerprintSha256 = null);

public sealed record CertificateOrderRecoveryPlanDto(CertificateOperationDto Operation, string Status, string? Target = null,
    string? ExpectedActiveVersion = null, string? ExpectedActiveFingerprintSha256 = null,
    string? IssuedFingerprintSha256 = null, string? PlanToken = null);

public sealed record ApplyCertificateOrderRecoveryRequest(string PlanToken, bool Confirmed);
public sealed record CertificateOrderRecoveryResultDto(CertificateOperationDto Operation, string Status, string? FingerprintSha256 = null);

public sealed record CertificateDto(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("primaryDomain")] string PrimaryDomain,
    [property: JsonPropertyName("subjectAlternativeNames")] IReadOnlyList<string> SubjectAlternativeNames,
    [property: JsonPropertyName("issuer")] string? Issuer,
    [property: JsonPropertyName("serialNumber")] string? SerialNumber,
    [property: JsonPropertyName("thumbprint")] string? Thumbprint,
    [property: JsonPropertyName("notBefore")] DateTimeOffset? NotBefore,
    [property: JsonPropertyName("notAfter")] DateTimeOffset? NotAfter,
    [property: JsonPropertyName("status")] CertificateStatus Status,
    [property: JsonPropertyName("challengeType")] CertificateChallengeType ChallengeType,
    [property: JsonPropertyName("keyAlgorithm")] CertificateKeyAlgorithm KeyAlgorithm,
    [property: JsonPropertyName("renewalWindowStart")] DateTimeOffset? RenewalWindowStart,
    [property: JsonPropertyName("renewalWindowEnd")] DateTimeOffset? RenewalWindowEnd,
    [property: JsonPropertyName("lastRenewalAt")] DateTimeOffset? LastRenewalAt,
    [property: JsonPropertyName("lastRenewalProblemCode")] string? LastRenewalProblemCode,
    [property: JsonPropertyName("createdAt")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("updatedAt")] DateTimeOffset UpdatedAt,
    [property: JsonPropertyName("kind")] CertificateKind Kind = CertificateKind.Acme,
    [property: JsonPropertyName("fingerprintSha256")] string? FingerprintSha256 = null,
    [property: JsonPropertyName("renewal")] CertificateRenewalInfoDto? Renewal = null,
    [property: JsonPropertyName("deletionReview")] CertificateDeletionReviewDto? DeletionReview = null);

public sealed record CertificateDeletionReviewDto(
    [property: JsonPropertyName("revision")] string Revision,
    [property: JsonPropertyName("versionCount")] int VersionCount,
    [property: JsonPropertyName("registered")] bool Registered,
    [property: JsonPropertyName("isDefault")] bool IsDefault);

public sealed record CertificateRenewalAttemptDto(
    [property: JsonPropertyName("automatic")] bool Automatic,
    [property: JsonPropertyName("operation")] CertificateOperationDto Operation);

public sealed record CertificateRenewalInfoDto(
    [property: JsonPropertyName("automaticEnabled")] bool AutomaticEnabled,
    [property: JsonPropertyName("consecutiveFailures")] int ConsecutiveFailures,
    [property: JsonPropertyName("retryAfter")] DateTimeOffset? RetryAfter,
    [property: JsonPropertyName("retryExhausted")] bool RetryExhausted,
    [property: JsonPropertyName("attempts")] IReadOnlyList<CertificateRenewalAttemptDto> Attempts);

public sealed record RequestCertificateRequest(
    [property: JsonPropertyName("domains")] IReadOnlyList<string> Domains,
    [property: JsonPropertyName("challengeType")] CertificateChallengeType ChallengeType,
    [property: JsonPropertyName("contactEmail")] string ContactEmail,
    [property: JsonPropertyName("acceptedTerms")] bool AcceptedTerms,
    [property: JsonPropertyName("keyAlgorithm")] CertificateKeyAlgorithm KeyAlgorithm = CertificateKeyAlgorithm.EcdsaP256,
    [property: JsonPropertyName("publicReachabilityConfirmed")] bool PublicReachabilityConfirmed = false);

public sealed record CreateSelfSignedCertificateRequest(
    [property: JsonPropertyName("domains")] IReadOnlyList<string> Domains,
    [property: JsonPropertyName("keyAlgorithm")] CertificateKeyAlgorithm KeyAlgorithm = CertificateKeyAlgorithm.EcdsaP256,
    [property: JsonPropertyName("validityDays")] int ValidityDays = 365);

public sealed record CertificatePreflightRequest(
    [property: JsonPropertyName("domains")] IReadOnlyList<string> Domains,
    [property: JsonPropertyName("challengeType")] CertificateChallengeType ChallengeType);

public sealed record DeleteCertificateRequest(
    [property: JsonPropertyName("confirmed"), JsonRequired] bool Confirmed,
    [property: JsonPropertyName("expectedRevision"), JsonRequired] string ExpectedRevision)
{
    public string ElevationTarget(Guid id) => $"certificates/{id:D}/delete/{ExpectedRevision}";

    public static bool ValidElevationTarget(string target) =>
        target.Split('/') is ["certificates", var raw, "delete", { Length: 64 } revision] &&
        Guid.TryParseExact(raw, "D", out var id) && id != Guid.Empty && raw == id.ToString("D") &&
        revision.All(char.IsAsciiHexDigitUpper);
}

public sealed record RevokeCertificateRequest(
    [property: JsonPropertyName("confirmed")] bool Confirmed);

public sealed record CertificateDomainPreflightDto(
    [property: JsonPropertyName("domain")] string Domain,
    [property: JsonPropertyName("ipv4Addresses")] IReadOnlyList<string> Ipv4Addresses,
    [property: JsonPropertyName("ipv6Addresses")] IReadOnlyList<string> Ipv6Addresses,
    [property: JsonPropertyName("problemCode")] string ProblemCode);

public sealed record CertificatePreflightResultDto(
    [property: JsonPropertyName("canProceed")] bool CanProceed,
    [property: JsonPropertyName("port80Available")] bool? Port80Available,
    [property: JsonPropertyName("requiresAdministrator")] bool RequiresAdministrator,
    [property: JsonPropertyName("domains")] IReadOnlyList<CertificateDomainPreflightDto> Domains,
    [property: JsonPropertyName("problemCode")] string ProblemCode,
    [property: JsonPropertyName("requiresPublicReachabilityConfirmation")] bool RequiresPublicReachabilityConfirmation = true);

public sealed record CertificateOperationDto(
    [property: JsonPropertyName("operationId")] Guid OperationId,
    [property: JsonPropertyName("certificateId")] Guid? CertificateId,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("state")] CertificateOperationState State,
    [property: JsonPropertyName("stage")] string Stage,
    [property: JsonPropertyName("problemCode")] string ProblemCode,
    [property: JsonPropertyName("startedAt")] DateTimeOffset? StartedAt,
    [property: JsonPropertyName("completedAt")] DateTimeOffset? CompletedAt);

/// <summary>Host-observed live selector facts. No private material, filesystem paths or claim of client trust.</summary>
public sealed record KestrelCertificateDeploymentDto(
    [property: JsonPropertyName("certificateId")] Guid CertificateId,
    [property: JsonPropertyName("certificateExists")] bool CertificateExists,
    [property: JsonPropertyName("httpsConfigured")] bool HttpsConfigured,
    [property: JsonPropertyName("registered")] bool Registered,
    [property: JsonPropertyName("isDefault")] bool IsDefault,
    [property: JsonPropertyName("hostNames")] IReadOnlyList<string> HostNames,
    [property: JsonPropertyName("fingerprintSha256")] string? FingerprintSha256,
    [property: JsonPropertyName("notBefore")] DateTimeOffset? NotBefore,
    [property: JsonPropertyName("notAfter")] DateTimeOffset? NotAfter,
    [property: JsonPropertyName("observedAt")] DateTimeOffset ObservedAt);

public sealed record CertificateRenewalRunDto(
    [property: JsonPropertyName("runId")] Guid RunId,
    [property: JsonPropertyName("startedAt")] DateTimeOffset StartedAt,
    [property: JsonPropertyName("completedAt")] DateTimeOffset? CompletedAt,
    [property: JsonPropertyName("automatic")] bool Automatic,
    [property: JsonPropertyName("succeeded")] int Succeeded,
    [property: JsonPropertyName("failed")] int Failed,
    [property: JsonPropertyName("pending")] int Pending,
    [property: JsonPropertyName("cancelled")] int Cancelled);
