using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.Docker;

public enum EngineResourceKind { Container = 1, Image, Network, Volume }

public sealed record DockerResourceItem(
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<EngineResourceKind>))] EngineResourceKind Kind,
    [property: JsonRequired] string Name,
    [property: JsonRequired] string State,
    [property: JsonRequired] IReadOnlyList<string> VolumeConsumers,
    [property: JsonRequired] bool HasComposeHint);

public sealed record DockerProjectMember(
    [property: JsonRequired] string ContainerRef,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Service,
    [property: JsonRequired] string State);

public sealed record DockerProjectItem(
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Name,
    [property: JsonRequired] IReadOnlyList<DockerProjectMember> Members,
    [property: JsonRequired] bool AssociationConflict,
    [property: JsonRequired] IReadOnlyList<string> MissingInputs);

// Both projections come from the same Engine read. Refuse orphan references and mixed snapshots.
public sealed record DockerInventorySnapshot(
    [property: JsonRequired] Observation<ObservedResource<DockerResourceItem>> Resources,
    [property: JsonRequired] Observation<ObservedResource<DockerProjectItem>> Projects) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        ObservationGuard.Require(Resources != null && Projects != null &&
            Resources.Summary.ObservedAtUtc == Projects.Summary.ObservedAtUtc);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var containers = new Dictionary<string, DockerResourceItem>(StringComparer.Ordinal);
        foreach (var row in Resources.Items)
        {
            var value = row.Value;
            ObservationGuard.Require(row.ProviderId == "docker.engine" && keys.Add(row.ResourceKey) &&
                Enum.IsDefined(value.Kind) && !string.IsNullOrWhiteSpace(value.Name) && value.State != null &&
                value.VolumeConsumers != null && (value.Kind == EngineResourceKind.Volume || value.VolumeConsumers.Count == 0) &&
                (!value.HasComposeHint || value.Kind == EngineResourceKind.Container));
            if (value.Kind == EngineResourceKind.Container) containers.Add(row.ResourceKey, value);
        }
        foreach (var row in Resources.Items)
        {
            var refs = row.Value.VolumeConsumers;
            ObservationGuard.Require(refs.Distinct().Count() == refs.Count &&
                refs.All(key => key != null && containers.ContainsKey(key)));
        }
        var assigned = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in Projects.Items)
        {
            var value = row.Value;
            ObservationGuard.Require(row.ProviderId == "docker.compose" && keys.Add(row.ResourceKey) &&
                value.Members is { Count: > 0 } && value.MissingInputs != null &&
                value.MissingInputs.All(ObservationGuard.Identifier) &&
                (value.AssociationConflict || !string.IsNullOrWhiteSpace(value.Name)));
            foreach (var member in value.Members)
                ObservationGuard.Require(member != null && member.ContainerRef != null && assigned.Add(member.ContainerRef) &&
                    containers.TryGetValue(member.ContainerRef, out var container) && container.HasComposeHint &&
                    container.State == member.State && (value.AssociationConflict || !string.IsNullOrWhiteSpace(member.Service)));
        }
        ObservationGuard.Require(containers.Count(c => c.Value.HasComposeHint) == assigned.Count);
    }
}
