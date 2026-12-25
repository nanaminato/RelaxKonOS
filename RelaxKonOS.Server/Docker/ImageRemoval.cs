using System.Net;
using System.Text.Json;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.Server.Docker;

internal sealed record ImageSnapshot(string Id, string Reference, string Revision)
    : IDockerChangeSnapshot<DockerImageRemoval, ImageSnapshot>
{
    public static string Kind => "image";
    public static HttpStatusCode Accepted(DockerImageRemoval change) => HttpStatusCode.OK;

    public static bool Valid(DockerImageRemoval? change) => change is { Reference.Length: > 0 and <= 512 } &&
        DockerImageRemoval.FullId(change.ImageId) && change.Reference.All(c => !char.IsWhiteSpace(c) && !char.IsControl(c));

    public bool Matches(DockerImageRemoval change) => Valid(change) && Id == change.ImageId && Reference == change.Reference;
    public bool Verified(DockerImageRemoval change, ImageSnapshot? after) => Matches(change) && after == null;
    public string DispatchPhase(DockerImageRemoval change, HttpStatusCode status, ImageSnapshot? after) =>
        status == HttpStatusCode.Conflict && after == this ? "refused" : "reconcile";

    public static Task<ImageSnapshot?> InspectAsync(LocalDockerInventoryReader engine, DockerReadGrant grant,
        DockerImageRemoval change, CancellationToken ct) => engine.ImageSnapshotAsync(grant, change, ct);

    public static Task<DockerDispatch> DispatchAsync(LocalDockerInventoryReader engine, DockerImageRemoval change,
        CancellationToken ct) => engine.RemoveImageAsync(change, ct);
}

internal sealed partial class LocalDockerInventoryReader
{
    internal async Task<ImageSnapshot?> ImageSnapshotAsync(DockerReadGrant grant, DockerImageRemoval change, CancellationToken ct)
    {
        if (!ImageSnapshot.Valid(change) || await EngineIdAsync(grant, ct) != grant.EngineId)
            throw new UnauthorizedAccessException();
        using var response = await http.GetAsync("images/" + change.ImageId + "/json", ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        if (response.StatusCode != HttpStatusCode.OK) throw Invalid();
        using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct),
            new JsonDocumentOptions { MaxDepth = 64, AllowDuplicateProperties = false });
        using var all = await GetAsync(grant.Endpoint, "containers/json?all=1", ct);
        return InspectImageRemoval(grant.EngineId, change, document.RootElement, all.RootElement);
    }

    internal static ImageSnapshot InspectImageRemoval(string engineId, DockerImageRemoval change, JsonElement row, JsonElement containers)
    {
        static DockerReadException Changed() => new("docker.resources.facts_changed");
        static string[] Names(JsonElement field) => field.ValueKind == JsonValueKind.Null ? [] :
            Array(field).Select(Value).Order(StringComparer.Ordinal).ToArray();

        if (!ImageSnapshot.Valid(change) || Text(row, "Id") != change.ImageId) throw Changed();
        // Deleting an ID removes every tag. Only one explicitly reviewed reference is allowed.
        var tags = Names(Field(row, "RepoTags"));
        var digests = Names(Field(row, "RepoDigests"));
        if (tags.Length > 1 || digests.Length > 1) throw Changed();
        var repository = digests.Length == 0 ? null : digests[0].Split('@')[0];
        var reference = tags.Length == 1 ? tags[0] : (repository ?? "<none>") + ":<none>";
        if (reference != change.Reference || repository != null && !reference.StartsWith(repository + ":", StringComparison.Ordinal))
            throw Changed();
        var config = Field(row, "Config");
        if (config.ValueKind != JsonValueKind.Object) throw Invalid();
        if (config.TryGetProperty("Labels", out var labels) && labels.ValueKind != JsonValueKind.Null)
        {
            if (labels.ValueKind != JsonValueKind.Object) throw Invalid();
            if (labels.EnumerateObject().Any(label => DockerApplicationResourcePolicy.IsOwnedLabel(label.Name)))
                throw new DockerReadException(DockerApplicationResourcePolicy.ManagedResource);
        }
        foreach (var container in Array(containers))
        {
            var id = Text(container, "ImageID");
            if (id.Length == 64) id = "sha256:" + id;
            if (!DockerImageRemoval.FullId(id) || id == change.ImageId) throw Changed();
        }
        return new(change.ImageId, reference, DockerChangeProof<DockerImageRemoval>.Hash(new { engineId, change, tags, digests }));
    }

    internal async Task<DockerDispatch> RemoveImageAsync(DockerImageRemoval change, CancellationToken ct)
    {
        if (!ImageSnapshot.Valid(change)) throw new InvalidDataException();
        using var response = await http.DeleteAsync("images/" + change.ImageId + "?force=false&noprune=true", ct);
        if (response.StatusCode != HttpStatusCode.OK) return new(response.StatusCode);
        using var result = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct),
            new JsonDocumentOptions { MaxDepth = 8, AllowDuplicateProperties = false });
        // Untagging alone is not an acknowledgement that this image was deleted.
        if (!Array(result.RootElement).Any(entry => entry.TryGetProperty("Deleted", out var id) &&
            id.ValueKind == JsonValueKind.String && id.GetString() == change.ImageId)) throw Invalid();
        return new(response.StatusCode);
    }
}
