using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.WebServers;

// The revision belongs to the configuration graph even when no server block exists.
// A creation reference only selects a proposed insertion point. It grants no write access.
public sealed record WebServerSiteObservation(
    [property: JsonRequired] ObservationSummary Summary,
    [property: JsonRequired] IReadOnlyList<WebServerSiteItem> Items,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Revision,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? CreateTargetRef) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        new Observation<WebServerSiteItem>(Summary, Items).OnDeserialized();
        ObservationGuard.Require(Items.DistinctBy(item => item.SiteRef).Count() == Items.Count
            && Items.All(item => item.Revision == Revision)
            && (Revision == null
                ? CreateTargetRef == null && Items.All(item => !item.Actions.Any(a =>
                    a.Action != "read" && a.Availability == ActionAvailability.Allowed))
                : Summary.Outcome == ObservationOutcome.Complete && Revision.Length == 64
                    && Revision.All(char.IsAsciiHexDigitLower)
                    && (CreateTargetRef == null || WebServerSiteField.Reference(CreateTargetRef, "nc_"))));
    }
}
