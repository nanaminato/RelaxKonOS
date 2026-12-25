using System.Net;
using System.Text.Json;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.Server.Docker;

// A free name is the reservation key. A completed creation must match the Engine-assigned ID.
internal sealed record NetworkCreationSnapshot(string Id, string Name, string Driver, bool Vacant, string Revision)
    : IDockerChangeSnapshot<DockerNetworkCreateRequest, NetworkCreationSnapshot>
{
    public static string Kind => "network_creation";
    public static HttpStatusCode Accepted(DockerNetworkCreateRequest change) => HttpStatusCode.Created;
    public static bool Valid(DockerNetworkCreateRequest? change) =>
        change is { Name.Length: > 0 and <= 128, Driver: "bridge" or "ipvlan" or "macvlan" or "overlay" } &&
        char.IsAsciiLetterOrDigit(change.Name[0]) &&
        change.Name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.') &&
        change.Name is not ("default" or "none" or "host" or "bridge" or "ingress" or "docker_gwbridge") &&
        !DockerApplicationResourcePolicy.IsReservedName(change.Name);

    public bool Matches(DockerNetworkCreateRequest change) => Vacant && change.Name == Name && change.Driver == Driver;
    public bool Verified(DockerNetworkCreateRequest change, NetworkCreationSnapshot? after) =>
        Matches(change) && after is { Vacant: false } && after.Name == Name && after.Driver == Driver;
    public string DispatchPhase(DockerNetworkCreateRequest change, HttpStatusCode status, NetworkCreationSnapshot? after) =>
        status == HttpStatusCode.Conflict && Matches(change) ? "refused" : "reconcile";

    public static Task<NetworkCreationSnapshot?> InspectAsync(LocalDockerInventoryReader engine, DockerReadGrant grant,
        DockerNetworkCreateRequest change, CancellationToken ct) => engine.NetworkSlotAsync(grant, change, ct);
    public static Task<DockerDispatch> DispatchAsync(LocalDockerInventoryReader engine, DockerNetworkCreateRequest change,
        CancellationToken ct) => engine.CreateNetworkAsync(change, ct);
}

internal sealed partial class LocalDockerInventoryReader
{
    internal async Task<NetworkCreationSnapshot?> NetworkSlotAsync(DockerReadGrant grant, DockerNetworkCreateRequest change,
        CancellationToken ct)
    {
        using var info = await GetAsync(grant.Endpoint, "info", ct);
        if (Text(info.RootElement, "ID") != grant.EngineId) throw new UnauthorizedAccessException();
        if (!Array(Field(Field(info.RootElement, "Plugins"), "Network")).Any(n => Value(n) == change.Driver) ||
            change.Driver == "overlay" && Field(Field(info.RootElement, "Swarm"), "ControlAvailable").ValueKind != JsonValueKind.True)
            throw new DockerReadException("docker.resources.facts_changed");
        using var networks = await GetAsync(grant.Endpoint, "networks", ct);
        var rows = Array(networks.RootElement).Select(n => new
        {
            Id = Text(n, "Id"), Name = Text(n, "Name"), Driver = Text(n, "Driver"), Scope = Text(n, "Scope")
        }).OrderBy(n => n.Id, StringComparer.Ordinal).ToArray();
        if (rows.Any(n => n.Id.Length == 0 || n.Name.Length == 0) ||
            rows.Select(n => n.Id).Distinct(StringComparer.Ordinal).Count() != rows.Length) throw Invalid();
        var revision = DockerChangeProof<DockerNetworkCreateRequest>.Hash(new { grant.EngineId, change, rows });
        var occupied = rows.Where(n => n.Name == change.Name).ToArray();
        if (occupied.Length == 0) return new(change.Name, change.Name, change.Driver, true, revision);
        if (occupied.Length != 1 || occupied[0].Scope != (change.Driver == "overlay" ? "swarm" : "local"))
            throw new DockerReadException("docker.resources.facts_changed");
        var existing = occupied[0];
        return new(existing.Id, existing.Name, existing.Driver, false, revision);
    }

    internal async Task<DockerDispatch> CreateNetworkAsync(DockerNetworkCreateRequest change, CancellationToken ct)
    {
        if (!NetworkCreationSnapshot.Valid(change)) throw new InvalidDataException();
        using var response = await http.PostAsJsonAsync("networks/create", new { change.Name, change.Driver },
            JsonSerializerOptions.Default, ct);
        if (response.StatusCode != HttpStatusCode.Created) return new(response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct),
            new JsonDocumentOptions { MaxDepth = 8, AllowDuplicateProperties = false });
        var id = Text(doc.RootElement, "Id");
        if (id.Length is 0 or > 128 || !id.All(char.IsAsciiLetterOrDigit)) throw Invalid();
        return new(response.StatusCode, id);
    }
}
