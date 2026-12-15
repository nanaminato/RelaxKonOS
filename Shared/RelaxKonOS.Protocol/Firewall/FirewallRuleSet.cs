using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.Firewall;

// ResourceKey is the opaque RuleRef. DisplayNumber cannot address a rule.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FirewallRuleSet(
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? RuleSetRevision,
    [property: JsonRequired] Observation<ObservedResource<FirewallRuleItem>> Rules) : IJsonOnDeserialized
{
    private static bool Token(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitUpper);

    public void OnDeserialized()
    {
        ObservationGuard.Require(Rules?.Summary != null);
        Rules.OnDeserialized();
        Rules.Summary.OnDeserialized();
        var complete = Rules.Summary.Outcome == ObservationOutcome.Complete;
        ObservationGuard.Require((complete ? Token(RuleSetRevision) : RuleSetRevision == null) &&
            Rules.Items.DistinctBy(r => r.ResourceKey).Count() == Rules.Items.Count);
        var position = 0;
        foreach (var row in Rules.Items)
        {
            position++;
            row.OnDeserialized();
            ObservationGuard.Require(Rules.Summary.Sources.Any(s => s.SourceId == row.ProviderId &&
                s.Status == ObservationSourceStatus.Succeeded));
            ObservationGuard.Require(Token(row.ResourceKey) &&
                (complete && !row.Value.Ambiguous ? Token(row.Revision) : row.Revision == null) &&
                row.Actions.Count == 2 && row.Actions.All(a => a.Action is "update" or "remove" &&
                    a.Availability == ActionAvailability.Denied));
            foreach (var action in row.Actions) action.OnDeserialized();
            ObservationGuard.Require(row.ProviderId switch
            {
                "firewall.ufw" => row.Origin == "native" &&
                    row.Value is { DisplayNumber: > 0, Ufw.Family: "IPv4" or "IPv6", Windows: null,
                        Action: "allow" or "deny" or "reject" or "limit", Direction: "in" or "out" or "fwd" } &&
                    (!complete || row.Value.DisplayNumber == position),
                "firewall.windows" => row.Value is { DisplayNumber: null, Ufw: null, Windows: { } windows,
                        Action: "allow" or "deny" or "unknown", Direction: "in" or "out" or "unknown" } &&
                    (!complete || windows is { Enabled: not null, Profiles: <= 7, StoreType: >= 1 and <= 6,
                        HasApplicationConstraint: not null, HasServiceConstraint: not null,
                        Ports: { Protocol: not null, Local: not null, Remote: not null },
                        Addresses: { Local: not null, Remote: not null }, Interfaces: not null, InterfaceType.Types: not null }),
                _ => false
            });
        }
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FirewallRuleItem(int? DisplayNumber, string? DisplayName,
    [property: JsonRequired] string Action, [property: JsonRequired] string Direction,
    [property: JsonRequired] bool Ambiguous, UfwRuleRange? Ufw, WindowsRuleRange? Windows);

public sealed record UfwRuleRange(string Family, string Source, string Destination, string Port,
    string Protocol, string? SourceInterface, string? DestinationInterface);

// Executable paths, package identities, policy store names and native IDs stay in the Host.
public sealed record WindowsRuleRange(bool? Enabled, ushort? Profiles, ushort? StoreType,
    bool? HasApplicationConstraint, bool? HasServiceConstraint, WindowsPortFilter? Ports,
    WindowsAddressFilter? Addresses, WindowsInterfaceFilter? Interfaces, WindowsInterfaceTypeFilter? InterfaceType);
