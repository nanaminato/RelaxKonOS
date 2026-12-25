using System.Net;
using System.Text.Json;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.Server.Docker;

internal sealed record ImageImportSnapshot(string Id, bool Vacant, string Revision)
    : IDockerChangeSnapshot<DockerImageImport, ImageImportSnapshot>
{
    public static string Kind => "image_import";
    public static HttpStatusCode Accepted(DockerImageImport change) => HttpStatusCode.OK;
    public static bool Valid(DockerImageImport? change) =>
        change is { ContentBase64.Length: > 0 and <= DockerImportArchive.MaxEncodedBytes } && DockerImageRemoval.FullId(change.ImageId);
    public bool Matches(DockerImageImport change) => Vacant && Id == change.ImageId;
    public bool Verified(DockerImageImport change, ImageImportSnapshot? after) =>
        Matches(change) && after is { Vacant: false } && after.Id == Id;
    public string DispatchPhase(DockerImageImport change, HttpStatusCode status, ImageImportSnapshot? after) =>
        status == HttpStatusCode.Conflict && after == this ? "refused" : "reconcile";

    public static Task<ImageImportSnapshot?> InspectAsync(LocalDockerInventoryReader engine, DockerReadGrant grant,
        DockerImageImport change, CancellationToken ct) => engine.ImportSlotAsync(grant, change.ImageId, ct);
    public static Task<DockerDispatch> DispatchAsync(LocalDockerInventoryReader engine, DockerImageImport change,
        CancellationToken ct) => engine.ImportAsync(change.ImageId, ct);

    internal static DockerDispatch Acknowledgement(string imageId, ReadOnlyMemory<byte> body)
    {
        // HTTP 200 can contain an error or only progress. Require exactly the
        // untagged load acknowledgement, including the complete image identity.
        using var doc = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 4, AllowDuplicateProperties = false });
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.GetPropertyCount() != 1 ||
            !root.TryGetProperty("stream", out var stream) || stream.ValueKind != JsonValueKind.String ||
            stream.GetString() != $"Loaded image ID: {imageId}\n") throw new InvalidDataException();
        return new(HttpStatusCode.OK, imageId);
    }
}

internal sealed partial class LocalDockerInventoryReader
{
    internal DockerImportArchive? ImportArchive { get; set; }

    internal async Task<ImageImportSnapshot?> ImportSlotAsync(DockerReadGrant grant, string id, CancellationToken ct)
    {
        if (!DockerImageRemoval.FullId(id) || await EngineIdAsync(grant, ct) != grant.EngineId)
            throw new UnauthorizedAccessException();
        using var doc = await OptionalInspectAsync($"images/{id}/json", ct);
        if (doc != null)
        {
            var image = doc.RootElement;
            if (Text(image, "Id") != id || !Empty(Field(image, "RepoTags")) || !Empty(Field(image, "RepoDigests")))
                throw Changed();
            CheckCreationOwner(Field(image, "Config"));
        }
        return new(id, doc == null, DockerChangeProof<DockerImageImport>.Hash(new { grant.EngineId, id, vacant = doc == null }));

        static bool Empty(JsonElement names) => names.ValueKind == JsonValueKind.Null ||
            names.ValueKind == JsonValueKind.Array && names.GetArrayLength() == 0;
    }

    internal async Task<DockerDispatch> ImportAsync(string id, CancellationToken ct)
    {
        if (ImportArchive == null || ImportArchive.ImageId != id) throw Invalid();
        using var request = new HttpRequestMessage(HttpMethod.Post, "images/load?quiet=1")
        {
            Content = new ByteArrayContent(ImportArchive.Payload)
        };
        request.Content.Headers.ContentType = new("application/x-tar");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.Conflict)
            return new(HttpStatusCode.Conflict);
        if (response.StatusCode != HttpStatusCode.OK) throw Invalid();
        await response.Content.LoadIntoBufferAsync(65536, ct);
        return ImageImportSnapshot.Acknowledgement(id, await response.Content.ReadAsByteArrayAsync(ct));
    }
}
