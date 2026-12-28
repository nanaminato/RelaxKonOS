using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.Firewall;

// ResourceKey is the opaque RuleRef. DisplayNumber cannot address a rule.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FirewallRuleSet(
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? RuleSetRevision,
    [property: JsonRequired] ActionDecision Create,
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
        ObservationGuard.Require(Create is { Action: "create" } && (Create.Availability == ActionAvailability.Denied ||
            complete && Create.Availability == ActionAvailability.RequiresConfirmation && Create.ReasonCode == "review_required"));
        Create.OnDeserialized();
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
                    (a.Availability == ActionAvailability.Denied ||
                     a.Availability == ActionAvailability.RequiresConfirmation && a.ReasonCode == "review_required" &&
                     Create.Availability == ActionAvailability.RequiresConfirmation && row.Revision != null &&
                     row.Origin is "native" or "local" && row.Value.EditableSpec() != null)));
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
                        Application: not null, Service: not null,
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
    [property: JsonRequired] bool Ambiguous, UfwRuleRange? Ufw, WindowsRuleRange? Windows)
{
    // Never widen a scope by discarding a restriction the editor cannot represent.
    public FirewallRuleSpec? EditableSpec()
    {
        if (Ambiguous || Direction is not ("in" or "out")) return null;
        if (Ufw is { SourceInterface: null, DestinationInterface: null, Protocol: "tcp" or "udp" or "any" } linux)
            return new(Action, Direction, linux.Protocol, linux.Source == "Anywhere" ? "any" : linux.Source,
                linux.Destination == "Anywhere" ? "any" : linux.Destination, linux.Port);
        if (Windows is not { Enabled: true, StoreType: 1, Profiles: 0 or 7,
                Application: { Restricted: false, Negated: false }, Service: { Restricted: false, Negated: false },
                Ports: { Negated: false, DynamicTransport: 0, Icmp: null or [], Local: [var localPort], Remote: [var remotePort] } ports,
                Addresses: { Negated: false, Local: [var local], Remote: [var remote] },
                Interfaces: { Negated: false, Aliases: ["Any"] },
                InterfaceType: { Negated: false, Types: 0 } } || Action is not ("allow" or "deny")) return null;
        var inbound = Direction == "in";
        static string Normalize(string value) => value is "Any" or "*" ? "any" : value;
        var protocol = ports.Protocol?.ToLowerInvariant();
        if (protocol is not ("tcp" or "udp" or "any") || Normalize(inbound ? remotePort : localPort) != "any") return null;
        var source = Normalize(inbound ? remote : local);
        var destination = Normalize(inbound ? local : remote);
        var port = Normalize(inbound ? localPort : remotePort).Replace('-', ':');
        return WindowsFirewallValidation.IsAddress(source) && WindowsFirewallValidation.IsAddress(destination) &&
            WindowsFirewallValidation.IsPort(port) && (protocol != "any" || port == "any")
            ? new(Action, Direction, protocol, source, destination, port) : null;
    }
}

public sealed record UfwRuleRange(string Family, string Source, string Destination, string Port,
    string Protocol, string? SourceInterface, string? DestinationInterface);

// Executable paths, package identities, policy store names and native IDs stay in the Host.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WindowsIdentityFilter([property: JsonRequired] bool Restricted,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool? Negated);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WindowsRuleRange(bool? Enabled, ushort? Profiles, ushort? StoreType,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] WindowsIdentityFilter? Application,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] WindowsIdentityFilter? Service,
    WindowsPortFilter? Ports,
    WindowsAddressFilter? Addresses, WindowsInterfaceFilter? Interfaces, WindowsInterfaceTypeFilter? InterfaceType);
