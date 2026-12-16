using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.Firewall;

public enum FirewallRuleChangeKind { Create = 1, Update, Remove }

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FirewallRuleSpec([property: JsonRequired] string Action, [property: JsonRequired] string Direction,
    [property: JsonRequired] string Protocol, [property: JsonRequired] string Source,
    [property: JsonRequired] string Destination, [property: JsonRequired] string Port);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FirewallRuleChange(
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<FirewallRuleChangeKind>))] FirewallRuleChangeKind Kind,
    string? ExpectedRuleSetRevision, string? RuleRef, string? ExpectedRevision, FirewallRuleSpec? Desired);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FirewallRuleImpact([property: JsonRequired] string RuleRef,
    [property: JsonRequired] FirewallRuleItem Before);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FirewallRulePreview(
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? ReviewId,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset? ExpiresAt,
    [property: JsonRequired] FirewallRuleChange Change,
    [property: JsonRequired] IReadOnlyList<FirewallRuleImpact> Affected,
    [property: JsonRequired] IReadOnlyList<string> Blockers) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        ObservationGuard.Require(Change != null && Enum.IsDefined(Change.Kind) && Blockers != null &&
            Blockers.All(ObservationGuard.Identifier) && Affected is { Count: <= 2 } &&
            Affected.All(a => a is { Before: not null } && !string.IsNullOrWhiteSpace(a.RuleRef)) &&
            Affected.DistinctBy(a => a.RuleRef).Count() == Affected.Count);
        ObservationGuard.Require(Blockers.Count == 0
            ? ReviewId is { Length: > 0 and <= 4096 } && ExpiresAt is { } expiry && expiry.Offset == TimeSpan.Zero &&
                expiry != default && (Change.Kind == FirewallRuleChangeKind.Create ? Affected.Count == 0 :
                    Affected.Any(a => a.RuleRef == Change.RuleRef))
            : ReviewId == null && ExpiresAt == null);
    }
}
