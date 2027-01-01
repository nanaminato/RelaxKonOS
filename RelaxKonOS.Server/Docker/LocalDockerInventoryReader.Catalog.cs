using System.Globalization;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.EventAlerts;

namespace RelaxKonOS.Server.Docker;

internal sealed partial class LocalDockerInventoryReader
{
    private CatalogRows? catalog;

    internal static async Task<DockerResourceCatalog?> CatalogAsync(DockerReadGrant grant, DockerApiHealth? health,
        CancellationToken ct)
    {
        using var reader = Open(grant.Endpoint, trackProcess: health != null);
        return await reader.ReadCatalogAsync(grant, health, ct);
    }

    internal async Task<DockerResourceCatalog?> ReadCatalogAsync(DockerReadGrant grant, DockerApiHealth? health,
        CancellationToken ct)
    {
        if (catalog != null) throw new InvalidOperationException("Inventory reader already used.");
        catalog = new CatalogRows();
        var observation = await ObserveInventoryAsync(grant, health, ct);
        return catalog.Complete(observation);
    }

    // Read display fields while the very same Engine response is alive. Never merge a
    // partial set with CLI output or expose labels, bind sources or Compose source paths.
    internal sealed class CatalogRows
    {
        private readonly List<DockerContainerDto> containers = [];
        private readonly List<DockerImageDto> images = [];
        private readonly List<DockerNetworkDto> networks = [];
        private readonly List<DockerVolumeDto> volumes = [];

        internal DockerResourceCatalog? Complete(DockerInventorySnapshot observation) =>
            observation.Resources.Summary.Outcome == ObservationOutcome.Complete
                ? new(containers, images, networks, volumes) : null;

        internal void Add(EngineFact fact, JsonElement row)
        {
            switch (fact.Kind)
            {
                case EngineResourceKind.Container:
                    containers.Add(new(fact.Id, fact.Name, Text(row, "Image"), fact.State, Text(row, "Status")));
                    break;
                case EngineResourceKind.Image:
                    var bytes = Field(row, "Size");
                    var created = Field(row, "Created");
                    if (bytes.ValueKind != JsonValueKind.Number || !bytes.TryGetInt64(out var size) || size < 0 ||
                        created.ValueKind != JsonValueKind.Number || !created.TryGetInt64(out var seconds) ||
                        seconds is < 0 or > 253402300799) throw Invalid();
                    var date = DateTimeOffset.FromUnixTimeSeconds(seconds).ToString("u", CultureInfo.InvariantCulture);
                    var displaySize = size.ToString(CultureInfo.InvariantCulture) + " B";
                    var tags = Field(row, "RepoTags");
                    if (tags.ValueKind == JsonValueKind.Null || tags.GetArrayLength() == 0)
                        images.Add(new(fact.Id, "<none>", "<none>", displaySize, date));
                    else foreach (var tag in Array(tags).Select(Value).Distinct(StringComparer.Ordinal))
                    {
                        var split = tag.LastIndexOf(':');
                        if (split <= tag.LastIndexOf('/') || split <= 0 || split == tag.Length - 1) throw Invalid();
                        images.Add(new(fact.Id, tag[..split], tag[(split + 1)..], displaySize, date));
                    }
                    break;
                case EngineResourceKind.Network:
                    networks.Add(new(fact.Id, fact.Name, fact.Driver, fact.Scope));
                    break;
                case EngineResourceKind.Volume:
                    volumes.Add(new(fact.Name, fact.Driver, Text(row, "Mountpoint")));
                    break;
                default: throw Invalid();
            }
        }
    }
}
