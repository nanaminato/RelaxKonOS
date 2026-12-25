using System.Net;
using System.Text.Json;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.Server.Docker;

// A volume has no Engine-assigned immutable ID. Serialize both operations by name, but
// verify an acknowledged creation against its unique label and exact native metadata.
internal sealed record VolumeSnapshot(string Id, string Name, bool Vacant, string Revision)
    : IDockerChangeSnapshot<DockerVolumeChange, VolumeSnapshot>
{
    public static string Kind => "volume";
    public static HttpStatusCode Accepted(DockerVolumeChange change) =>
        change.Action == "create" ? HttpStatusCode.Created : HttpStatusCode.NoContent;

    public static bool Valid(DockerVolumeChange? change) =>
        change is { Action: "create" or "remove", Driver: "local", Name.Length: >= 2 and <= 128 } &&
        char.IsAsciiLetterOrDigit(change.Name[0]) &&
        change.Name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.') &&
        !DockerApplicationResourcePolicy.IsReservedName(change.Name) && ValidLabels(change);

    internal const string InstanceLabel = "io.relaxkonos.volume-instance";

    private static bool ValidLabels(DockerVolumeChange change)
    {
        if (change.Labels is not { Count: > 0 } labels) return true;
        if (change.Action != "create" || labels.Count > 32) return false;
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { InstanceLabel };
        foreach (var label in labels)
        {
            if (label is not { Length: >= 3 and <= 256 } || label.IndexOf('=') < 1 ||
                label.Any(c => char.IsControl(c) || (char.IsAscii(c) && !char.IsAsciiLetterOrDigit(c) && !"_.-=/ :".Contains(c))))
                return false;
            var key = label[..label.IndexOf('=')];
            if (key != key.Trim() || !keys.Add(key) || DockerApplicationResourcePolicy.IsOwnedLabel(key)) return false;
        }
        return true;
    }

    public bool Matches(DockerVolumeChange change) =>
        Valid(change) && Name == change.Name && Vacant == (change.Action == "create");

    public bool Verified(DockerVolumeChange change, VolumeSnapshot? after) =>
        Matches(change) && after != null && after.Name == Name && after.Vacant != Vacant;

    public string DispatchPhase(DockerVolumeChange change, HttpStatusCode status, VolumeSnapshot? after) =>
        status == HttpStatusCode.Conflict ? "refused" : "reconcile";

    public static Task<VolumeSnapshot?> InspectAsync(LocalDockerInventoryReader engine, DockerReadGrant grant,
        DockerVolumeChange change, CancellationToken ct) => engine.VolumeSlotAsync(grant, change, ct);

    public static Task<DockerDispatch> DispatchAsync(LocalDockerInventoryReader engine, DockerVolumeChange change,
        CancellationToken ct) => engine.ChangeVolumeAsync(change, ct);
}

internal sealed partial class LocalDockerInventoryReader
{
    internal async Task<VolumeSnapshot?> VolumeSlotAsync(DockerReadGrant grant, DockerVolumeChange change, CancellationToken ct)
    {
        if (!VolumeSnapshot.Valid(change) || await EngineIdAsync(grant, ct) != grant.EngineId)
            throw new UnauthorizedAccessException();
        using var response = await http.GetAsync("volumes/" + change.Name, ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return new(change.Name, change.Name, true, DockerChangeProof<DockerVolumeChange>.Hash(new { grant.EngineId, change, vacant = true }));
        if (response.StatusCode != HttpStatusCode.OK) throw Invalid();
        using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct),
            new JsonDocumentOptions { MaxDepth = 32, AllowDuplicateProperties = false });
        using var all = await GetAsync(grant.Endpoint, "containers/json?all=1", ct);
        return ReadVolume(grant.EngineId, change, document.RootElement, all.RootElement);
    }

    internal static VolumeSnapshot ReadVolume(string engineId, DockerVolumeChange change, JsonElement row, JsonElement containers)
    {
        var id = VolumeIdentity(change, row);
        foreach (var container in Array(containers))
        foreach (var mount in Array(Field(container, "Mounts")))
        {
            if (Text(mount, "Type") == "volume" && Text(mount, "Name") == change.Name)
                throw new DockerReadException("docker.resources.facts_changed");
        }
        return new(id, change.Name, false, DockerChangeProof<DockerVolumeChange>.Hash(new { engineId, change, id }));
    }

    private static string VolumeIdentity(DockerVolumeChange change, JsonElement row)
    {
        if (!VolumeSnapshot.Valid(change) || Text(row, "Name") != change.Name || Text(row, "Driver") != "local" ||
            Text(row, "Scope") != "local" || Text(row, "Mountpoint").Length == 0 ||
            !DateTimeOffset.TryParse(Text(row, "CreatedAt"), System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out _))
            throw new DockerReadException("docker.resources.facts_changed");
        var labels = Field(row, "Labels");
        var options = Field(row, "Options");
        if (labels.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null)) throw Invalid();
        if (options.ValueKind != JsonValueKind.Null && (options.ValueKind != JsonValueKind.Object || options.EnumerateObject().Any()) ||
            labels.ValueKind == JsonValueKind.Object && labels.EnumerateObject().Any(l => DockerApplicationResourcePolicy.IsOwnedLabel(l.Name)))
            throw new DockerReadException(DockerApplicationResourcePolicy.ManagedResource);
        return DockerChangeProof<DockerVolumeChange>.Hash(row);
    }

    internal async Task<DockerDispatch> ChangeVolumeAsync(DockerVolumeChange change, CancellationToken ct)
    {
        if (!VolumeSnapshot.Valid(change)) throw new InvalidDataException();
        if (change.Action == "remove")
        {
            using var removal = await http.DeleteAsync("volumes/" + change.Name, ct);
            return new(removal.StatusCode);
        }
        // Docker can return 201 for an already existing volume. A name alone is not a receipt.
        var nonce = Guid.NewGuid().ToString("N");
        var expected = new Dictionary<string, string> { [VolumeSnapshot.InstanceLabel] = nonce };
        foreach (var label in change.Labels ?? [])
        {
            var separator = label.IndexOf('=');
            expected.Add(label[..separator], label[(separator + 1)..]);
        }
        var body = new { change.Name, change.Driver, Labels = expected };
        using var response = await http.PostAsJsonAsync("volumes/create", body, JsonSerializerOptions.Default, ct);
        if (response.StatusCode != HttpStatusCode.Created) return new(response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct),
            new JsonDocumentOptions { MaxDepth = 32, AllowDuplicateProperties = false });
        var row = document.RootElement;
        var labels = Field(row, "Labels");
        if (labels.ValueKind != JsonValueKind.Object || labels.EnumerateObject().Count() != expected.Count ||
            expected.Any(pair => !labels.TryGetProperty(pair.Key, out var actual) ||
                actual.ValueKind != JsonValueKind.String || actual.GetString() != pair.Value)) return new(HttpStatusCode.Conflict);
        return new(response.StatusCode, VolumeIdentity(change, row));
    }
}
