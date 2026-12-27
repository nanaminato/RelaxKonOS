using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.Server.Docker;

internal readonly record struct DockerDispatch(HttpStatusCode Status, string? CreatedId = null);

internal interface IDockerChangeSnapshot<TChange, TSelf> where TSelf : class
{
    static abstract string Kind { get; }
    static abstract HttpStatusCode Accepted(TChange change);
    static abstract bool Valid(TChange? change);
    static abstract Task<TSelf?> InspectAsync(LocalDockerInventoryReader engine, DockerReadGrant grant, TChange change, CancellationToken ct);
    static abstract Task<DockerDispatch> DispatchAsync(LocalDockerInventoryReader engine, TChange change, CancellationToken ct);

    string Id { get; }
    string Revision { get; }
    bool Matches(TChange change);
    bool Verified(TChange change, TSelf? after);
    string DispatchPhase(TChange change, HttpStatusCode status, TSelf? after);
}

// A distinct ephemeral key per command type prevents reuse across resource domains.
internal static class DockerChangeProof<TChange>
{
    internal static string Hash(object value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));
    private static readonly byte[] Key = RandomNumberGenerator.GetBytes(32);
    internal static string Owner(DockerReadGrant grant) => Hash(new { grant.Scope.HostId, grant.Scope.SubjectId,
        grant.Scope.WorkspaceId, grant.Scope.DeviceId, grant.Scope.AppId, grant.Endpoint, grant.EngineId });

    internal static DockerChangeReview<TChange> Issue(DockerReadGrant grant, TChange change, string revision, long now) =>
        IssueForOperation(grant, Guid.NewGuid(), change, revision, now);

    internal static DockerChangeReview<TChange> IssueForOperation(DockerReadGrant grant, Guid operationId,
        TChange change, string revision, long now)
    {
        var review = new DockerChangeReview<TChange>(operationId, change, revision, now + 300, "");
        return review with { ReviewId = Convert.ToHexString(Sign(grant, review)) };
    }

    private static byte[] Sign(DockerReadGrant grant, DockerChangeReview<TChange> review) =>
        HMACSHA256.HashData(Key, JsonSerializer.SerializeToUtf8Bytes(new { owner = Owner(grant), grant.Generation,
            review.OperationId, review.Change, review.Revision, review.ExpiresAt }));

    internal static bool Authorized(DockerReadGrant grant, DockerChangeReview<TChange> review, long now) =>
        review.OperationId != Guid.Empty && review.ExpiresAt > now && review.ExpiresAt <= now + 300 &&
        review.ReviewId is { Length: 64 } id && id.All(char.IsAsciiHexDigitUpper) &&
        CryptographicOperations.FixedTimeEquals(Convert.FromHexString(id), Sign(grant, review));
}
