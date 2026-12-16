using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.Firewall;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FirewallPolicyProfile([property: JsonRequired] string Profile,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool? Enabled,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Incoming,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Outgoing)
{
    internal bool Valid => Profile is "ufw" or "domain" or "public" or "private" or "unknown" &&
        Incoming is null or "allow" or "deny" or "reject" && Outgoing is null or "allow" or "deny" or "reject" &&
        (Profile == "ufw" || Incoming != "reject" && Outgoing != "reject");

    internal static bool Complete(IReadOnlyList<FirewallPolicyProfile> profiles) =>
        profiles.All(p => p is { Enabled: not null, Incoming: not null, Outgoing: not null }) &&
        (profiles is [{ Profile: "ufw", Enabled: true }] || profiles.Count == 3 &&
            profiles.Select(p => p.Profile).ToHashSet().SetEquals(["domain", "private", "public"]));
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FirewallPolicyObservation([property: JsonRequired] ObservationSummary Summary,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Revision,
    [property: JsonRequired] IReadOnlyList<FirewallPolicyProfile> Profiles,
    [property: JsonRequired] bool CanReview) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        ObservationGuard.Require(Summary != null && Profiles != null && Profiles.All(p => p is { Valid: true }));
        Summary.OnDeserialized();
        ObservationGuard.Require(Revision == null ? !CanReview :
            Summary.Outcome == ObservationOutcome.Complete && Revision.Length == 64 &&
            Revision.All(char.IsAsciiHexDigitUpper) && FirewallPolicyProfile.Complete(Profiles));
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FirewallPolicyReviewResult([property: JsonRequired] FirewallPolicyIntent Change,
    [property: JsonRequired] IReadOnlyList<FirewallPolicyProfile> Before,
    [property: JsonRequired] IReadOnlyList<string> Blockers,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? ReviewId,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset? ExpiresAt) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        ObservationGuard.Require(Change != null && Enum.IsDefined(Change.Action) && Before != null &&
            Before.All(p => p is { Valid: true }) && Blockers != null && Blockers.All(ObservationGuard.Identifier));
        ObservationGuard.Require(Blockers.Count == 0
            ? ReviewId is { Length: > 0 and <= 4096 } && ExpiresAt is { } expiry && expiry != default &&
              expiry.Offset == TimeSpan.Zero && FirewallPolicyProfile.Complete(Before) &&
              Change.ExpectedRevision is { Length: 64 } && Change.ExpectedRevision.All(char.IsAsciiHexDigitUpper)
            : ReviewId == null && ExpiresAt == null);
    }
}
