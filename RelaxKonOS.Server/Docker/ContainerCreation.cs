using System.Net;
using System.Text.Json;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.Server.Docker;

internal sealed record ContainerCreationSnapshot(string Id, string Name, string ImageId, string NetworkId,
    string VolumeRevision, bool Vacant, string Revision) : IDockerChangeSnapshot<DockerContainerCreateRequest, ContainerCreationSnapshot>
{
    public static string Kind => "container_creation";
    public static HttpStatusCode Accepted(DockerContainerCreateRequest change) => HttpStatusCode.Created;
    public static bool Valid(DockerContainerCreateRequest? change) => ContainerSpecification.Parse(change) != null;
    public bool Matches(DockerContainerCreateRequest change) => Vacant && Name == change.Name;
    public bool Verified(DockerContainerCreateRequest change, ContainerCreationSnapshot? after) =>
        Matches(change) && after is { Vacant: false } && after.Name == Name && after.ImageId == ImageId &&
        after.NetworkId == NetworkId && after.VolumeRevision == VolumeRevision;
    public string DispatchPhase(DockerContainerCreateRequest change, HttpStatusCode status, ContainerCreationSnapshot? after) =>
        status == HttpStatusCode.Conflict && Matches(change) ? "refused" : "reconcile";

    public static Task<ContainerCreationSnapshot?> InspectAsync(LocalDockerInventoryReader engine, DockerReadGrant grant,
        DockerContainerCreateRequest change, CancellationToken ct) => engine.ContainerSlotAsync(grant, change, ct);
    public static Task<DockerDispatch> DispatchAsync(LocalDockerInventoryReader engine, DockerContainerCreateRequest change,
        CancellationToken ct) => engine.CreateStandaloneAsync(change, ct);

    // A receipt only needs the identity and dependencies to verify an acknowledgement.
    internal static DockerContainerCreateRequest Evidence(DockerContainerCreateRequest change) =>
        new(change.Name, change.Image, [], Mounts: change.Mounts, Network: change.Network);
}

internal sealed partial class LocalDockerInventoryReader
{
    private ContainerCreationSnapshot? creationSlot;

    private static DockerReadException Changed() => new("docker.resources.facts_changed");

    private async Task<JsonDocument?> OptionalInspectAsync(string path, CancellationToken ct)
    {
        using var response = await http.GetAsync(path, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        if (response.StatusCode != HttpStatusCode.OK) throw Invalid();
        return JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct),
            new JsonDocumentOptions { MaxDepth = 64, AllowDuplicateProperties = false });
    }

    internal static void CheckCreationOwner(JsonElement row)
    {
        if (!row.TryGetProperty("Labels", out var labels) || labels.ValueKind == JsonValueKind.Null) return;
        if (labels.ValueKind != JsonValueKind.Object) throw Invalid();
        if (labels.EnumerateObject().Any(l => DockerApplicationResourcePolicy.IsOwnedLabel(l.Name)))
            throw new DockerReadException(DockerApplicationResourcePolicy.ManagedResource);
    }

    internal async Task<ContainerCreationSnapshot?> ContainerSlotAsync(DockerReadGrant grant,
        DockerContainerCreateRequest change, CancellationToken ct)
    {
        creationSlot = null;
        var spec = ContainerSpecification.Parse(change) ?? throw new InvalidDataException();
        if (await EngineIdAsync(grant, ct) != grant.EngineId) throw new UnauthorizedAccessException();
        using var existing = await OptionalInspectAsync($"containers/{change.Name}/json", ct);
        var vacant = existing == null;
        var id = change.Name;
        string imageId;
        if (existing != null)
        {
            // Read back the exact native object even if the original tag was moved or removed.
            var row = existing.RootElement;
            id = Text(row, "Id");
            imageId = Text(row, "Image");
            if (id.Length != 64 || !id.All(char.IsAsciiHexDigitLower) || Text(row, "Name") != "/" + change.Name ||
                Text(Field(row, "State"), "Status") != "created" || !DockerImageRemoval.FullId(imageId)) throw Changed();
            CheckCreationOwner(Field(row, "Config"));
        }
        else
        {
            var target = DockerPullTarget.Parse(change.Image);
            using var doc = await OptionalInspectAsync($"images/{target?.Reference ?? change.Image}/json", ct);
            if (doc == null) return null;
            var image = doc.RootElement;
            imageId = Text(image, "Id");
            if (!DockerImageRemoval.FullId(imageId) || target == null && imageId != change.Image) throw Changed();
            if (target != null) _ = ImagePullSnapshot.Read(grant.EngineId, change.Image, target, image);
            var config = Field(image, "Config");
            if (config.ValueKind != JsonValueKind.Object) throw Invalid();
            CheckCreationOwner(config);
            if (change.Arguments.Count == 0 && !HasCommand(config, "Entrypoint") && !HasCommand(config, "Cmd"))
                throw Changed();
        }

        using var net = await OptionalInspectAsync("networks/" + spec.Network, ct);
        if (net == null) throw Changed();
        var network = net.RootElement;
        var networkId = Text(network, "Id");
        var name = Text(network, "Name");
        if (networkId.Length != 64 || !networkId.All(char.IsAsciiHexDigitLower) ||
            spec.Network != name && spec.Network != networkId || DockerApplicationResourcePolicy.IsReservedName(name) ||
            Text(network, "Scope") != "local" || Text(network, "Driver") != (spec.Network == "none" ? "null" : "bridge") ||
            Field(network, "ConfigOnly").ValueKind != JsonValueKind.False ||
            Field(network, "Ingress").ValueKind != JsonValueKind.False || !network.TryGetProperty("Labels", out _)) throw Changed();
        CheckCreationOwner(network);
        if (existing != null)
        {
            var mode = Text(Field(existing.RootElement, "HostConfig"), "NetworkMode");
            if (mode != networkId && mode != name) throw Changed();
        }

        var volumes = new List<string>();
        foreach (var source in spec.Volumes.Order(StringComparer.Ordinal))
        {
            using var doc = await OptionalInspectAsync("volumes/" + source, ct);
            if (doc == null) throw Changed();
            volumes.Add(VolumeIdentity(new(source, "local", "remove"), doc.RootElement));
        }
        var volumeRevision = DockerChangeProof<DockerContainerCreateRequest>.Hash(volumes);
        var revision = DockerChangeProof<DockerContainerCreateRequest>.Hash(new
        {
            grant.EngineId, change.Name, imageId, networkId, network, volumeRevision, vacant, id
        });
        creationSlot = new(id, change.Name, imageId, networkId, volumeRevision, vacant, revision);
        return creationSlot;

        static bool HasCommand(JsonElement config, string key) => config.TryGetProperty(key, out var command) &&
            command.ValueKind == JsonValueKind.Array && command.GetArrayLength() != 0;
    }

    internal async Task<DockerDispatch> CreateStandaloneAsync(DockerContainerCreateRequest change, CancellationToken ct)
    {
        var slot = creationSlot;
        creationSlot = null;
        if (slot == null || !slot.Matches(change)) throw new InvalidDataException();
        var spec = ContainerSpecification.Parse(change) ?? throw new InvalidDataException();
        using var response = await http.PostAsJsonAsync("containers/create?name=" + change.Name,
            spec.Body(change, slot.ImageId, slot.NetworkId), JsonSerializerOptions.Default, ct);
        if (response.StatusCode != HttpStatusCode.Created) return new(response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct),
            new JsonDocumentOptions { MaxDepth = 8, AllowDuplicateProperties = false });
        var id = Text(doc.RootElement, "Id");
        if (id.Length != 64 || !id.All(char.IsAsciiHexDigitLower)) throw Invalid();
        return new(response.StatusCode, id);
    }
}
