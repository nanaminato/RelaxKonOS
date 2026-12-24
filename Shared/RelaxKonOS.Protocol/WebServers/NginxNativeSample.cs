using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.WebServers;

// Helper IPC only. The two HTTP collections are projected separately.
public sealed record NginxNativeSample(
    [property: JsonRequired] Observation<WebServerInstanceItem> Instances,
    [property: JsonRequired] IReadOnlyDictionary<string, WebServerSiteObservation> Sites) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        ObservationGuard.Require(Instances != null && Sites != null);
        Instances.OnDeserialized();
        ObservationGuard.Require(Instances.Items.Select(i => i.InstanceRef).Distinct().Count() == Instances.Items.Count
            && Sites.Count == Instances.Items.Count
            && Instances.Items.All(i => Sites.TryGetValue(i.InstanceRef, out var sites) && sites != null)
            && (Instances.Summary.Outcome == ObservationOutcome.Complete || Sites.Values.All(v => v.Revision == null)));
        foreach (var sites in Sites.Values) sites.OnDeserialized();
    }
}
