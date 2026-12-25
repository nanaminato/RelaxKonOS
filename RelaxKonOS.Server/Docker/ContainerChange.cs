using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.Server.Docker;

internal sealed record ContainerSnapshot(string Id, string Name, string State, string Started, string Revision)
{
    internal static string Hash(object value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    private static readonly byte[] Key = RandomNumberGenerator.GetBytes(32);
    internal static string Owner(DockerReadGrant grant) => Hash(new { grant.Scope.HostId, grant.Scope.SubjectId,
        grant.Scope.WorkspaceId, grant.Scope.DeviceId, grant.Scope.AppId, grant.Endpoint, grant.EngineId });

    internal static bool Valid(DockerContainerChange? change) =>
        change is { ContainerId.Length: 64, Name.Length: > 0 and <= 255 } &&
        change.ContainerId.All(char.IsAsciiHexDigitLower) && !change.Name.Any(char.IsControl) &&
        (!change.Force || change.Action is "delete" or "stop") &&
        (change.Action == "rename" ? change.NewName is { Length: > 0 and <= 128 } name &&
            char.IsAsciiLetterOrDigit(name[0]) && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-') &&
            !DockerApplicationResourcePolicy.IsReservedName(name) && name != change.Name : change.NewName == null) &&
        change.Action switch
        {
            "start" => change.State is "created" or "exited",
            "stop" or "pause" or "restart" => change.State == "running",
            "unpause" => change.State == "paused",
            "delete" => change.State is "created" or "exited" || change.Force && change.State == "running",
            "rename" => change.State is "created" or "exited" or "running" or "paused",
            _ => false
        };

    internal bool Matches(DockerContainerChange change) =>
        Id == change.ContainerId && Name == change.Name && State == change.State;

    internal bool Verified(DockerContainerChange change, ContainerSnapshot? after)
    {
        if (change.Action == "delete") return after == null;
        if (after == null || after.Id != Id || after.Name != (change.NewName ?? Name)) return false;
        return change.Action switch
        {
            "start" or "restart" => after.State == "running" && Started != after.Started,
            "pause" => after.State == "paused" && Started == after.Started,
            "unpause" => after.State == "running" && Started == after.Started,
            "stop" => after.State == "exited" && Started == after.Started,
            "rename" => State == after.State && Started == after.Started,
            _ => false
        };
    }

    internal string DispatchPhase(DockerContainerChange change, HttpStatusCode status, ContainerSnapshot? after)
    {
        if (status == HttpStatusCode.NoContent && Verified(change, after)) return "verified";
        // A rename collision is conclusive only when the same connection confirms no target drift.
        if (status == HttpStatusCode.Conflict && change.Action == "rename" && this == after) return "refused";
        return "reconcile";
    }

    internal DockerContainerReview Issue(DockerReadGrant grant, DockerContainerChange change, long now)
    {
        if (!Valid(change) || !Matches(change)) throw new DockerReadException("docker.resources.facts_changed");
        var review = new DockerContainerReview(Guid.NewGuid(), change, Revision, now + 300, "");
        return review with { ReviewId = Convert.ToHexString(Sign(grant, review)) };
    }

    private static byte[] Sign(DockerReadGrant grant, DockerContainerReview review) =>
        HMACSHA256.HashData(Key, JsonSerializer.SerializeToUtf8Bytes(new { owner = Owner(grant), grant.Generation,
            review.OperationId, review.Change, review.Revision, review.ExpiresAt }));

    internal static bool Authorized(DockerReadGrant grant, DockerContainerReview review, long now) =>
        review.OperationId != Guid.Empty && review.ExpiresAt > now && review.ExpiresAt <= now + 300 &&
        review.ReviewId is { Length: 64 } id && id.All(char.IsAsciiHexDigitUpper) &&
        CryptographicOperations.FixedTimeEquals(Convert.FromHexString(id), Sign(grant, review));
}

internal sealed partial class LocalDockerInventoryReader
{
    // Pin the read, mutation and postcondition to one local Engine connection. Never retry a disconnect.
    internal async Task<ContainerSnapshot?> InspectAsync(DockerReadGrant grant, string id, CancellationToken ct)
    {
        if (id.Length != 64 || !id.All(char.IsAsciiHexDigitLower) || await EngineIdAsync(grant, ct) != grant.EngineId)
            throw new UnauthorizedAccessException();
        using var response = await http.GetAsync($"containers/{id}/json", ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        if (response.StatusCode != HttpStatusCode.OK) throw Invalid();
        using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct),
            new JsonDocumentOptions { MaxDepth = 48, AllowDuplicateProperties = false });
        var row = document.RootElement;
        if (Text(row, "Id") != id) throw Invalid();
        var name = Text(row, "Name").TrimStart('/');
        var config = Field(row, "Config");
        var labels = Field(config, "Labels");
        if (labels.ValueKind is not (JsonValueKind.Object or JsonValueKind.Null)) throw Invalid();
        if (DockerApplicationResourcePolicy.IsReservedName(name) || labels.ValueKind == JsonValueKind.Object &&
            labels.EnumerateObject().Any(l => l.Name.StartsWith("relaxkonos.", StringComparison.OrdinalIgnoreCase)
                || l.Name.StartsWith("com.docker.compose.", StringComparison.OrdinalIgnoreCase)))
            throw new DockerReadException(DockerApplicationResourcePolicy.ManagedResource);
        var state = Field(row, "State");
        var status = Text(state, "Status");
        var started = Text(state, "StartedAt");
        var revision = ContainerSnapshot.Hash(new { grant.EngineId, id, name, status, started,
            finished = Text(state, "FinishedAt"), created = Text(row, "Created"), image = Text(row, "Image"),
            restarts = Field(row, "RestartCount").GetInt64(), pid = Field(state, "Pid").GetInt64(),
            mounts = Field(row, "Mounts"), networks = Field(Field(row, "NetworkSettings"), "Networks"),
            restartPolicy = Field(Field(row, "HostConfig"), "RestartPolicy") });
        return new(id, name, status, started, revision);
    }

    internal async Task<HttpStatusCode> DispatchAsync(DockerContainerChange change, CancellationToken ct)
    {
        if (!ContainerSnapshot.Valid(change)) throw new InvalidDataException();
        var suffix = change.Action switch
        {
            "rename" => "/rename?name=" + Uri.EscapeDataString(change.NewName!),
            "delete" => change.Force ? "?force=1&v=0" : "?force=0&v=0",
            "stop" when change.Force => "/stop?t=0",
            _ => "/" + change.Action
        };
        using var request = new HttpRequestMessage(change.Action == "delete" ? HttpMethod.Delete : HttpMethod.Post,
            "containers/" + change.ContainerId + suffix);
        using var response = await http.SendAsync(request, ct);
        return response.StatusCode;
    }
}
