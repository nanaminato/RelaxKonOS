using System.Net;
using System.Text.Json;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.Server.Docker;

internal sealed record NetworkSnapshot(string Id, string Name, string Driver, string Scope, string Revision)
    : IDockerChangeSnapshot<DockerNetworkRemoval, NetworkSnapshot>
{
    public static string Kind => "network";
    public static HttpStatusCode Accepted(DockerNetworkRemoval change) => HttpStatusCode.NoContent;
    public static bool Valid(DockerNetworkRemoval? change) =>
        change is { NetworkId.Length: 64, Name.Length: > 0 and <= 255, Driver.Length: > 0 and <= 128, Scope: "local" } &&
        change.NetworkId.All(char.IsAsciiHexDigitLower) && !change.Name.Any(char.IsControl) &&
        !change.Driver.Any(char.IsControl) && change.Name is not ("bridge" or "host" or "none" or "docker_gwbridge" or "ingress");

    public bool Matches(DockerNetworkRemoval change) =>
        Id == change.NetworkId && Name == change.Name && Driver == change.Driver && Scope == change.Scope;
    public bool Verified(DockerNetworkRemoval change, NetworkSnapshot? after) => Matches(change) && after == null;
    public string DispatchPhase(DockerNetworkRemoval change, HttpStatusCode status, NetworkSnapshot? after) =>
        status == Accepted(change) && Verified(change, after) ? "verified" : "reconcile";

    public static Task<NetworkSnapshot?> InspectAsync(LocalDockerInventoryReader engine, DockerReadGrant grant,
        DockerNetworkRemoval change, CancellationToken ct) => engine.InspectNetworkAsync(grant, change, ct);
    public static async Task<DockerDispatch> DispatchAsync(LocalDockerInventoryReader engine, DockerNetworkRemoval change,
        CancellationToken ct) => new(await engine.RemoveNetworkAsync(change, ct));
}

internal sealed partial class LocalDockerInventoryReader
{
    internal async Task<NetworkSnapshot?> InspectNetworkAsync(DockerReadGrant grant, DockerNetworkRemoval change, CancellationToken ct)
    {
        if (!NetworkSnapshot.Valid(change) || await EngineIdAsync(grant, ct) != grant.EngineId)
            throw new UnauthorizedAccessException();
        using var response = await http.GetAsync("networks/" + change.NetworkId, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        if (response.StatusCode != HttpStatusCode.OK) throw Invalid();
        using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct),
            new JsonDocumentOptions { MaxDepth = 48, AllowDuplicateProperties = false });
        using var all = await GetAsync(grant.Endpoint, "containers/json?all=1", ct);
        return ReadNetwork(grant.EngineId, change.NetworkId, document.RootElement, all.RootElement);
    }

    internal static NetworkSnapshot ReadNetwork(string engineId, string id, JsonElement row, JsonElement containers)
    {
        if (Text(row, "Id") != id) throw Invalid();
        var name = Text(row, "Name");
        var driver = Text(row, "Driver");
        var scope = Text(row, "Scope");
        var labels = Field(row, "Labels");
        if (labels.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null)) throw Invalid();
        if (DockerApplicationResourcePolicy.IsReservedName(name) || labels.ValueKind == JsonValueKind.Object &&
            labels.EnumerateObject().Any(l => DockerApplicationResourcePolicy.IsOwnedLabel(l.Name)))
            throw new DockerReadException(DockerApplicationResourcePolicy.ManagedResource);
        var attached = Field(row, "Containers");
        if (attached.ValueKind != JsonValueKind.Object) throw Invalid();
        if (!NetworkSnapshot.Valid(new(id, name, driver, scope)) || attached.EnumerateObject().Any() ||
            Field(row, "Ingress").ValueKind != JsonValueKind.False || Field(row, "ConfigOnly").ValueKind != JsonValueKind.False)
            throw new DockerReadException("docker.resources.facts_changed");

        // A stopped container can retain the network even when Inspect reports no live endpoints.
        foreach (var container in Array(containers))
        {
            var mode = Text(Field(container, "HostConfig"), "NetworkMode");
            var networks = Field(Field(container, "NetworkSettings"), "Networks");
            if (networks.ValueKind != JsonValueKind.Object) throw Invalid();
            if (mode == name || mode.Length > 0 && id.StartsWith(mode, StringComparison.Ordinal) ||
                networks.EnumerateObject().Any(n => n.Name == name || n.Name == id || Text(n.Value, "NetworkID") == id))
                throw new DockerReadException("docker.resources.facts_changed");
        }
        return new(id, name, driver, scope, DockerChangeProof<DockerNetworkRemoval>.Hash(new { engineId, row }));
    }

    internal async Task<HttpStatusCode> RemoveNetworkAsync(DockerNetworkRemoval change, CancellationToken ct)
    {
        if (!NetworkSnapshot.Valid(change)) throw new InvalidDataException();
        using var response = await http.DeleteAsync("networks/" + change.NetworkId, ct);
        return response.StatusCode;
    }
}
