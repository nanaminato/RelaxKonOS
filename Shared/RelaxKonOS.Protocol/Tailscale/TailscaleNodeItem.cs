using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.Tailscale;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TailscaleNodeItem(
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<TailscaleNodeState>))] TailscaleNodeState State,
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<TailscaleServiceState>))] TailscaleServiceState Service,
    [property: JsonRequired] bool IdentitiesRestricted,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? ScopeRef,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Version,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] TailscalePeerDto? Self,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Network,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] TailscaleAccountDto? Account,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] IReadOnlyList<TailscalePeerDto>? Peers)
    : IJsonOnDeserialized
{
    public override string ToString() => $"TailscaleNodeItem {State}";

    public void OnDeserialized()
    {
        ObservationGuard.Require(Enum.IsDefined(State) && Enum.IsDefined(Service));
        ObservationGuard.Require(ScopeRef == null || !IdentitiesRestricted && ScopeRef.Length == 64 &&
            ScopeRef.All(char.IsAsciiHexDigitUpper) && State is TailscaleNodeState.Connected or
                TailscaleNodeState.Offline or TailscaleNodeState.NeedsLogin);
        var signedIn = State is TailscaleNodeState.Connected or TailscaleNodeState.Offline or TailscaleNodeState.Expired;
        if (signedIn || State is TailscaleNodeState.NeedsLogin or TailscaleNodeState.Starting or TailscaleNodeState.NeedsMachineAuth)
            ObservationGuard.Require(Service == TailscaleServiceState.Running && !string.IsNullOrWhiteSpace(Version));
        if (IdentitiesRestricted || !signedIn)
        {
            ObservationGuard.Require(Self == null && Network == null && Account == null && Peers == null);
            return;
        }
        ObservationGuard.Require(Self != null && !string.IsNullOrWhiteSpace(Self.Id) && !string.IsNullOrWhiteSpace(Network) &&
            Self.Expired == (State == TailscaleNodeState.Expired) && (State != TailscaleNodeState.Connected || Self.Online));
        var ids = new HashSet<string>(StringComparer.Ordinal) { Self.Id };
        ObservationGuard.Require(Peers == null || Peers.All(p =>
            p != null && !string.IsNullOrWhiteSpace(p.Id) && ids.Add(p.Id)));
    }
}
