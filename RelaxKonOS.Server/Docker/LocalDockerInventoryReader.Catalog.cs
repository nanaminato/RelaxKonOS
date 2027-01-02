using System.Globalization;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.EventAlerts;

namespace RelaxKonOS.Server.Docker;

internal sealed record DockerContainerCandidate(string Id, string Name, string Image, string ImageId, string State);

internal sealed partial class LocalDockerInventoryReader
{
    private CatalogRows? catalog;
    private bool catalogStarted;

    private void BeginCatalog()
    {
        if (catalogStarted) throw new InvalidOperationException("Inventory reader already used.");
        catalogStarted = true;
    }

    // A database hint must never require unrelated Engine inventories, nor report
    // recovery of a full inventory health incident after reading only containers.
    internal static async Task<IReadOnlyList<DockerContainerCandidate>?> ContainerCandidatesAsync(DockerReadGrant grant,
        Func<CancellationToken, Task<bool>> current, CancellationToken ct)
    {
        using var reader = Open(grant.Endpoint, trackProcess: true);
        return await reader.ReadContainerCandidatesAsync(grant, current, ct);
    }

    internal async Task<IReadOnlyList<DockerContainerCandidate>?> ReadContainerCandidatesAsync(DockerReadGrant grant,
        Func<CancellationToken, Task<bool>> current, CancellationToken ct)
    {
        BeginCatalog();
        if (grant.Scope.Policy != Observations.ObservationPolicy.Docker ||
            grant.Generation == Guid.Empty || grant.Generation != grant.Scope.SessionId ||
            grant.Scope.SubjectId == Guid.Empty || grant.Scope.WorkspaceId == Guid.Empty ||
            grant.Scope.DeviceId == Guid.Empty || string.IsNullOrWhiteSpace(grant.EngineId) ||
            string.IsNullOrWhiteSpace(grant.Endpoint)) throw new UnauthorizedAccessException();
        async Task RequireCurrent()
        {
            ct.ThrowIfCancellationRequested();
            if (!await current(ct)) throw new UnauthorizedAccessException();
        }
        await RequireCurrent();
        if (await EngineIdAsync(grant, ct) != grant.EngineId) return null;
        await RequireCurrent();
        // SQL hints carry no port, mount, label or mutation evidence. Never fetch
        // container details or infer empty bindings when the summary omits them.
        var rows = new List<DockerContainerCandidate>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        using (var document = await GetAsync(grant.Endpoint, "containers/json?all=1", ct))
        {
            foreach (var row in Array(document.RootElement))
            {
                ct.ThrowIfCancellationRequested();
                var id = Text(row, "Id");
                var state = Text(row, "State");
                var image = Text(row, "Image");
                if (!DockerResourceCatalog.IsFullId(id) || !ids.Add(id) ||
                    string.IsNullOrWhiteSpace(state) || string.IsNullOrWhiteSpace(image)) throw Invalid();
                rows.Add(new(id, ContainerName(row), image, ContainerImageId(row), state));
            }
        }
        await RequireCurrent();
        if (await EngineIdAsync(grant, ct) != grant.EngineId) return null;
        await RequireCurrent();
        return rows;
    }

    internal static async Task<DockerResourceCatalog?> CatalogAsync(DockerReadGrant grant, DockerApiHealth? health,
        Func<CancellationToken, Task<bool>> current, CancellationToken ct)
    {
        using var reader = Open(grant.Endpoint, trackProcess: health != null);
        return await reader.ReadCatalogAsync(grant, health, current, ct);
    }

    internal async Task<DockerResourceCatalog?> ReadCatalogAsync(DockerReadGrant grant, DockerApiHealth? health,
        Func<CancellationToken, Task<bool>> current, CancellationToken ct)
    {
        BeginCatalog();
        catalog = new CatalogRows();
        var observation = await ObserveInventoryAsync(grant, health, current, ct);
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
