using System.Net;
using System.Text.Json;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.Server.Docker;

internal sealed record ImageBuildSnapshot(string Id, string? ImageId, bool ContextMatches, string Revision)
    : IDockerChangeSnapshot<DockerImageBuild, ImageBuildSnapshot>
{
    public static string Kind => "image_build";
    public static HttpStatusCode Accepted(DockerImageBuild change) => HttpStatusCode.OK;
    public static bool Valid(DockerImageBuild? change) =>
        change is { ContextDigest.Length: 64, ContentBase64.Length: > 0 and <= DockerImportArchive.MaxEncodedBytes }
            && DockerImageRemoval.FullId("sha256:" + change.ContextDigest);

    public bool Matches(DockerImageBuild change) => ImageId == null && Id == change.Reference;
    public bool Verified(DockerImageBuild change, ImageBuildSnapshot? after) =>
        Matches(change) && after is { ContextMatches: true } && after.Id == Id && DockerImageRemoval.FullId(after.ImageId);
    public string DispatchPhase(DockerImageBuild change, HttpStatusCode status, ImageBuildSnapshot? after) =>
        status == HttpStatusCode.Conflict && after == this ? "refused" : "reconcile";

    public static Task<ImageBuildSnapshot?> InspectAsync(LocalDockerInventoryReader engine, DockerReadGrant grant,
        DockerImageBuild change, CancellationToken ct) => engine.BuildSlotAsync(grant, change, ct);
    public static Task<DockerDispatch> DispatchAsync(LocalDockerInventoryReader engine, DockerImageBuild change,
        CancellationToken ct) => engine.BuildImageAsync(change, ct);

    internal static async Task<DockerDispatch> AcknowledgementAsync(Stream body, int stageCount, CancellationToken ct)
    {
        if (stageCount is < 1 or > DockerBuildContext.MaxStages) throw new InvalidDataException();
        // The classic Engine emits an aux.ID for each completed stage. Only the
        // last acknowledgement can identify the tagged result. Validate it again
        // against the independent tag lookup and context label before completing.
        var acknowledged = 0;
        string? id = null;
        var failed = false;
        var options = new JsonSerializerOptions { MaxDepth = 12, AllowDuplicateProperties = false };
        await foreach (var frame in JsonSerializer.DeserializeAsyncEnumerable<JsonElement>(body,
                           topLevelValues: true, options, ct))
        {
            if (frame.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
            if (frame.TryGetProperty("error", out _) || frame.TryGetProperty("errorDetail", out _)) failed = true;
            if (!frame.TryGetProperty("aux", out var aux)) continue;
            if (failed || ++acknowledged > stageCount || aux.ValueKind != JsonValueKind.Object ||
                !aux.TryGetProperty("ID", out var value) || value.ValueKind != JsonValueKind.String ||
                !DockerImageRemoval.FullId(id = value.GetString())) throw new InvalidDataException();
        }
        if (failed && acknowledged < stageCount) return new(HttpStatusCode.Conflict);
        if (failed || id == null || acknowledged != stageCount) throw new InvalidDataException();
        return new(HttpStatusCode.OK, id);
    }
}

internal sealed partial class LocalDockerInventoryReader
{
    internal DockerBuildContext? BuildContext { get; set; }

    internal async Task<ImageBuildSnapshot?> BuildSlotAsync(DockerReadGrant grant, DockerImageBuild change, CancellationToken ct)
    {
        if (!DockerImageRemoval.FullId("sha256:" + change.ContextDigest) || await EngineIdAsync(grant, ct) != grant.EngineId)
            throw new UnauthorizedAccessException();
        using var output = await OptionalInspectAsync("images/" + change.Reference + "/json", ct);
        string? id = null;
        var matches = false;
        if (output != null)
        {
            var row = output.RootElement;
            id = Text(row, "Id");
            var config = Field(row, "Config");
            CheckCreationOwner(config);
            var tags = Array(Field(row, "RepoTags")).Select(Value).ToArray();
            if (!DockerImageRemoval.FullId(id) || tags.Count(t => t == change.Reference) != 1) throw Changed();
            matches = config.TryGetProperty("Labels", out var labels) && labels.ValueKind == JsonValueKind.Object &&
                labels.TryGetProperty(DockerBuildContext.Label, out var digest) &&
                digest.ValueKind == JsonValueKind.String && digest.GetString() == change.ContextDigest;
        }
        else if (BuildContext is { } context)
        {
            // A recovery query needs only the result. A new dispatch must also prove that the
            // exact base is local and cannot inject instructions via ONBUILD.
            foreach (var idToCheck in context.StageBases.Where(b => b != "scratch").Distinct(StringComparer.Ordinal))
            {
                using var basis = await OptionalInspectAsync("images/" + idToCheck + "/json", ct);
                if (basis == null || Text(basis.RootElement, "Id") != idToCheck) throw Changed();
                var config = Field(basis.RootElement, "Config");
                CheckCreationOwner(config);
                if (config.TryGetProperty("OnBuild", out var triggers) && triggers.ValueKind != JsonValueKind.Null &&
                    (triggers.ValueKind != JsonValueKind.Array || triggers.GetArrayLength() > 0)) throw Changed();
            }
        }
        return new(change.Reference, id, matches, DockerChangeProof<DockerImageBuild>.Hash(
            new { grant.EngineId, change.Reference, id, matches }));
    }

    internal async Task<DockerDispatch> BuildImageAsync(DockerImageBuild change, CancellationToken ct)
    {
        if (BuildContext == null || change.ContextDigest != BuildContext.Digest) throw new InvalidDataException();
        using var request = new HttpRequestMessage(HttpMethod.Post,
            "build?networkmode=none&pull=0&forcerm=1&t=" + Uri.EscapeDataString(change.Reference))
            { Content = new ByteArrayContent(BuildContext.Payload) };
        request.Content.Headers.ContentType = new("application/x-tar");
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.Conflict)
            return new(HttpStatusCode.Conflict);
        if (response.StatusCode != HttpStatusCode.OK) throw Invalid();
        await response.Content.LoadIntoBufferAsync(4 * 1024 * 1024, ct);
        await using var body = await response.Content.ReadAsStreamAsync(ct);
        return await ImageBuildSnapshot.AcknowledgementAsync(body, BuildContext.StageBases.Count, ct);
    }
}
