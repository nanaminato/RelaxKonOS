using System.Net;
using System.Text;
using System.Text.Json;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.ImageMirrors;

namespace RelaxKonOS.Server.Docker;

// The account mirror is selected by Core. A receipt always reopens the recorded target, even if
// a different mirror is selected later. The client only sees the requested name and a revision.
internal sealed record ImagePullSnapshot(string Source, DockerPullTarget Target, string? LocalId,
    string[] Digests, string Revision) : IDockerChangeSnapshot<DockerImageOperationRequest, ImagePullSnapshot>
{
    public static string Kind => "image_pull";
    public string Id => Target.Reference;
    public static HttpStatusCode Accepted(DockerImageOperationRequest change) => HttpStatusCode.OK;
    public static bool Valid(DockerImageOperationRequest? change) => DockerPullTarget.Parse(change?.ImageReference) != null;
    public bool Matches(DockerImageOperationRequest change) => Source == change.ImageReference;
    public bool Verified(DockerImageOperationRequest change, ImagePullSnapshot? after) =>
        Matches(change) && after != null && after.Target == Target && after.Matches(change) &&
        DockerImageRemoval.FullId(after.LocalId);
    public string DispatchPhase(DockerImageOperationRequest change, HttpStatusCode status, ImagePullSnapshot? after) =>
        status == HttpStatusCode.Conflict && after?.Revision == Revision ? "refused" : "reconcile";

    public static DockerPullTarget Resolve(IServiceProvider services, DockerReadGrant grant, DockerImageOperationRequest change)
    {
        var mirror = services.GetRequiredService<IDockerImageMirrorResolver>();
        return DockerPullTarget.Parse(mirror.Resolve(grant.Scope.SubjectId, change.ImageReference))
            ?? throw new DockerReadException("docker.resources.facts_changed");
    }

    public static Task<ImagePullSnapshot?> InspectAsync(LocalDockerInventoryReader engine, DockerReadGrant grant,
        DockerImageOperationRequest change, CancellationToken ct) => engine.PullSnapshotAsync(grant, change, ct);

    public static Task<DockerDispatch> DispatchAsync(LocalDockerInventoryReader engine, DockerImageOperationRequest change,
        CancellationToken ct) => engine.PullImageAsync(ct);

    internal static ImagePullSnapshot Read(string engineId, string source, DockerPullTarget target, JsonElement? row)
    {
        static string[] Names(JsonElement row, string field)
        {
            if (!row.TryGetProperty(field, out var array)) throw new InvalidDataException();
            if (array.ValueKind == JsonValueKind.Null) return [];
            if (array.ValueKind != JsonValueKind.Array) throw new InvalidDataException();
            return array.EnumerateArray().Select(value =>
                value.ValueKind == JsonValueKind.String ? value.GetString()! : throw new InvalidDataException())
                .Order(StringComparer.Ordinal).ToArray();
        }

        string? localId = null;
        string[] tags = [], digests = [];
        if (row is { } image)
        {
            if (image.ValueKind != JsonValueKind.Object || !image.TryGetProperty("Id", out var id) ||
                id.ValueKind != JsonValueKind.String || !DockerImageRemoval.FullId(localId = id.GetString()) ||
                !image.TryGetProperty("Config", out var config) || config.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException();
            if (config.TryGetProperty("Labels", out var labels) && labels.ValueKind != JsonValueKind.Null)
            {
                if (labels.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
                if (labels.EnumerateObject().Any(pair => DockerApplicationResourcePolicy.IsOwnedLabel(pair.Name)))
                    throw new DockerReadException(DockerApplicationResourcePolicy.ManagedResource);
            }
            tags = Names(image, "RepoTags");
            digests = Names(image, "RepoDigests");
            if (!(target.Digest ? digests : tags).Any(name => DockerPullTarget.Parse(name) == target))
                throw new DockerReadException("docker.resources.facts_changed");
        }
        var revision = DockerChangeProof<DockerImageOperationRequest>.Hash(new { engineId, source, target, localId, tags, digests });
        return new(source, target, localId, digests, revision);
    }

    internal bool HasDigest(string? digest) => DockerImageRemoval.FullId(digest) &&
        (!Target.Digest || digest == Target.Selector) &&
        Digests.Any(name => DockerPullTarget.Parse(name) == new DockerPullTarget(Target.Repository, digest!));
}

internal sealed partial class LocalDockerInventoryReader
{
    internal DockerPullTarget? PullTarget { get; set; }

    internal async Task<ImagePullSnapshot?> PullSnapshotAsync(DockerReadGrant grant, DockerImageOperationRequest change, CancellationToken ct)
    {
        var target = PullTarget ?? throw new InvalidDataException();
        if (await EngineIdAsync(grant, ct) != grant.EngineId) throw new UnauthorizedAccessException();
        using var response = await http.GetAsync("images/" + target.Reference + "/json", ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return ImagePullSnapshot.Read(grant.EngineId, change.ImageReference, target, null);
        if (response.StatusCode != HttpStatusCode.OK) throw Invalid();
        using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct),
            new JsonDocumentOptions { MaxDepth = 64, AllowDuplicateProperties = false });
        return ImagePullSnapshot.Read(grant.EngineId, change.ImageReference, target, document.RootElement);
    }

    internal async Task<DockerDispatch> PullImageAsync(CancellationToken ct)
    {
        var target = PullTarget ?? throw new InvalidDataException();
        using var request = new HttpRequestMessage(HttpMethod.Post, target.RequestPath);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.NotFound
            or HttpStatusCode.Unauthorized or HttpStatusCode.Conflict) return new(HttpStatusCode.Conflict);
        if (response.StatusCode == HttpStatusCode.InternalServerError)
        {
            // A registry rejection can arrive before the first progress frame.
            await response.Content.LoadIntoBufferAsync(65536, ct);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct),
                new JsonDocumentOptions { MaxDepth = 2, AllowDuplicateProperties = false });
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.GetPropertyCount() == 1 &&
                root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(message.GetString())) return new(HttpStatusCode.Conflict);
            throw Invalid();
        }
        if (response.StatusCode != HttpStatusCode.OK) throw Invalid();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        try { return await target.ReadAcknowledgementAsync(stream, ct); }
        catch (DecoderFallbackException) { throw new InvalidDataException(); }
    }
}
