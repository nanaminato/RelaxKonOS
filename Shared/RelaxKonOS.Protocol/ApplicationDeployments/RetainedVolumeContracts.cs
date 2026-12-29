using System.Text.Json.Serialization;

namespace RelaxKonOS.Protocol.ApplicationDeployments;

[JsonConverter(typeof(JsonStringEnumConverter<RetainedVolumeOutcome>))]
public enum RetainedVolumeOutcome { Unverified, Rejected, Removed }

public sealed record RetainedVolumeReceipt(string PlanId, Guid ApplicationId, string Key,
    RetainedVolumeOutcome Outcome, DateTimeOffset RecordedAt);

public sealed record RetainedVolumeDto(Guid ApplicationId, string Key, string Name,
    string InstanceRemovalPlanId, DateTimeOffset RetiredAt, RetainedVolumeReceipt? LastAttempt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RetainedVolumeReview(string PlanId, Guid ApplicationId, string Key, string Name,
    string InstanceRemovalPlanId, DateTimeOffset ExpiresAt, string Proof)
{
    public override string ToString() => nameof(RetainedVolumeReview);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RetainedVolumeRequest(RetainedVolumeReview Review, Guid ConfirmedApplicationId, string ConfirmedVolumeName);
