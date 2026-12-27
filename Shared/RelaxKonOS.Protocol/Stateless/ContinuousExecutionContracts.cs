using System.Text.Json;
using System.Text.Json.Serialization;

namespace RelaxKonOS.Protocol.Stateless;

public enum ContinuousTaskDomain
{
    CertificateRenewal = 1,
    DatabaseBackup = 2,
    SubscriptionUpdate = 3,
    ProxyCredentialExpiry = 4,
    GuardianWorkload = 5,
    GuardianScript = 6,
    EventAlertWatch = 7
}

public enum TaskHandoffDisposition { Continue = 1, HandedOff = 2, ConfirmedPaused = 3, Blocked = 4 }
public enum TaskHandoffStage { Idle = 0, Frozen = 1, VerifiedBatch = 2, Activated = 3, Reconcile = 4 }

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ContinuousTaskDescriptor(
    [property: JsonRequired] Guid TaskId,
    [property: JsonRequired] ContinuousTaskDomain Domain,
    [property: JsonRequired] string ExecutorId,
    [property: JsonRequired] string RunAsIdentity,
    [property: JsonRequired] string TriggerRule,
    [property: JsonRequired] DateTimeOffset NextDueAtUtc,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? SecretRef,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset? LastSucceededAtUtc,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? FailureNotificationPath,
    [property: JsonRequired] bool SecurityMandatory,
    [property: JsonRequired] TaskHandoffDisposition Disposition) : IJsonOnDeserialized
{
    internal static bool ValidExecutor(string? id) =>
        !string.IsNullOrWhiteSpace(id) && id.Length <= 128 && id == id.Trim() && !id.Any(char.IsControl);

    public void OnDeserialized()
    {
        if (TaskId == Guid.Empty || !Enum.IsDefined(Domain) || !Enum.IsDefined(Disposition) ||
            !ValidExecutor(ExecutorId) ||
            Domain == ContinuousTaskDomain.ProxyCredentialExpiry && !SecurityMandatory ||
            string.IsNullOrWhiteSpace(RunAsIdentity) || RunAsIdentity.Length > 128 ||
            string.IsNullOrWhiteSpace(TriggerRule) || TriggerRule.Length > 256 ||
            SecurityMandatory && Disposition == TaskHandoffDisposition.ConfirmedPaused)
            throw new JsonException();
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TaskHandoffRequest(
    [property: JsonRequired] Guid TaskId,
    [property: JsonRequired] string FromExecutorId,
    [property: JsonRequired] string ToExecutorId,
    [property: JsonRequired] TaskHandoffDisposition RequestedDisposition) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        if (TaskId == Guid.Empty || !ContinuousTaskDescriptor.ValidExecutor(FromExecutorId))
            throw new JsonException();
        if (RequestedDisposition == TaskHandoffDisposition.HandedOff)
        {
            if (!ContinuousTaskDescriptor.ValidExecutor(ToExecutorId) || FromExecutorId == ToExecutorId)
                throw new JsonException();
        }
        else if (RequestedDisposition != TaskHandoffDisposition.ConfirmedPaused || ToExecutorId != string.Empty)
            throw new JsonException();
    }
}

public sealed record TaskHandoffReceipt(
    [property: JsonRequired] Guid TaskId,
    [property: JsonRequired] TaskHandoffStage Stage,
    [property: JsonRequired] TaskHandoffDisposition Disposition,
    [property: JsonRequired] string ActiveExecutorId,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? BlockReason);

public sealed record BusinessStateBundleManifest(
    [property: JsonRequired] Guid BundleId,
    [property: JsonRequired] string Domain,
    [property: JsonRequired] string HostId,
    [property: JsonRequired] Guid SubjectId,
    [property: JsonRequired] DateTimeOffset CreatedAtUtc,
    [property: JsonRequired] string KeyFingerprint,
    [property: JsonRequired] string PayloadDigest,
    [property: JsonRequired] long RevocationWatermark,
    [property: JsonRequired] int SchemaVersion) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        if (BundleId == Guid.Empty || string.IsNullOrWhiteSpace(Domain) || string.IsNullOrWhiteSpace(HostId) ||
            SubjectId == Guid.Empty || SchemaVersion != 1 || RevocationWatermark < 0 ||
            CreatedAtUtc == default || CreatedAtUtc.Offset != TimeSpan.Zero ||
            KeyFingerprint is not { Length: 64 } || !KeyFingerprint.All(char.IsAsciiHexDigitUpper) ||
            PayloadDigest is not { Length: 64 } || !PayloadDigest.All(char.IsAsciiHexDigitUpper))
            throw new JsonException();
    }
}
