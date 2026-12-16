using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.GatewayProxy;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SquidConfigurationObservation(
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<SquidServiceState>))] SquidServiceState Service,
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<SquidAuthenticationSource>))] SquidAuthenticationSource Authentication,
    [property: JsonRequired] Observation<ObservedResource<SquidDirectiveItem>> Directives,
    string? InstanceRef = null, string? Revision = null) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        static bool Digest(string? s) => s is { Length: 64 } && s.All(char.IsAsciiHexDigitUpper);
        ObservationGuard.Require(Directives != null && Directives.Summary != null && Directives.Items is { Count: <= 2048 });
        Directives.OnDeserialized();
        Directives.Summary.OnDeserialized();
        var known = Service is SquidServiceState.Running or SquidServiceState.Stopped;
        ObservationGuard.Require(Enum.IsDefined(Service) && Enum.IsDefined(Authentication) &&
            (known ? Digest(InstanceRef) && Directives.Summary.Outcome is ObservationOutcome.Complete or ObservationOutcome.Partial
                : InstanceRef == null && Revision == null && Directives.Items.Count == 0 &&
                    Authentication == SquidAuthenticationSource.Unknown && Directives.Summary.Outcome == (Service switch
                    {
                        SquidServiceState.Unsupported => ObservationOutcome.Unsupported,
                        SquidServiceState.Absent => ObservationOutcome.Complete,
                        _ => ObservationOutcome.Unavailable
                    })) &&
            (Revision == null ? !known || Directives.Summary.Outcome == ObservationOutcome.Partial : Digest(Revision)));
        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < Directives.Items.Count; i++)
        {
            var item = Directives.Items[i];
            item.OnDeserialized();
            item.Value.OnDeserialized();
            ObservationGuard.Require(item.ProviderId == "squid.native" && item.Origin == "native" &&
                Digest(item.ResourceKey) && keys.Add(item.ResourceKey) && item.Revision == Revision &&
                item.Value.Order == i + 1 && item.Actions is [{ Action: "edit", Availability: ActionAvailability.Denied }, ..]);
            foreach (var action in item.Actions) action.OnDeserialized();
            if (item.Actions.Count > 1)
                ObservationGuard.Require(item.Actions is [_, { Action: "preview", Availability: ActionAvailability.Allowed }] &&
                    Revision != null && Directives.Summary.Outcome == ObservationOutcome.Complete &&
                    item.Value is { Kind: SquidDirectiveKind.Listener, Category: "http_port", Port: >= 1024 } &&
                    Directives.Items.Count(row => row.Value.Kind == SquidDirectiveKind.Listener) == 1);
        }
    }
}
