using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.GatewayProxy;

// Recorded describes historical receipts only. NoRecords is not proof that nothing changed.
public enum SquidJournalState { Unknown, NoRecords, Recorded, Pending, Conflict }
public enum SquidPublicationMatch { Unknown, Previous, Candidate, Identical, Diverged }
public enum SquidMarkerState { Unknown, Missing, Present }

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SquidRecoveryEvidence(
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<SquidJournalState>))] SquidJournalState Journal,
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<SquidMarkerState>))] SquidMarkerState Marker)
    : IJsonOnDeserialized
{
    public void OnDeserialized() => ObservationGuard.Require(Enum.IsDefined(Journal) && Enum.IsDefined(Marker));
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SquidRecoveryInventory(
    [property: JsonRequired] SquidRecoveryEvidence Publication,
    [property: JsonRequired] SquidRecoveryEvidence Lifecycle,
    [property: JsonRequired] SquidRecoveryEvidence Account,
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<SquidPublicationMatch>))]
    SquidPublicationMatch CurrentFile,
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<SquidMarkerState>))]
    SquidMarkerState Listener) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        ObservationGuard.Require(Publication != null && Lifecycle != null && Account != null &&
            Enum.IsDefined(CurrentFile) && Enum.IsDefined(Listener) &&
            (CurrentFile == SquidPublicationMatch.Unknown || Publication.Journal == SquidJournalState.Pending));
        Publication.OnDeserialized();
        Lifecycle.OnDeserialized();
        Account.OnDeserialized();
    }
}
