using System.Text.Json;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Protocol.Docker;

internal static class DockerPullChecks
{
    internal static async Task RunAsync()
    {
        var digest = "sha256:" + new string('a', 64);
        var busybox = DockerPullTarget.Parse("busybox")!;
        TestAssert.Assert(busybox == DockerPullTarget.Parse("index.docker.io/busybox:latest") &&
            busybox == DockerPullTarget.Parse("docker.io/library/busybox") &&
            busybox.RequestPath == "images/create?fromImage=docker.io%2Flibrary%2Fbusybox&tag=latest",
            "An unqualified pull must select one tag, never every tag.");
        var pinned = DockerPullTarget.Parse("localhost:5000/demo/test@" + digest)!;
        TestAssert.Assert(pinned.Digest && pinned.Selector == digest && pinned.Repository == "localhost:5000/demo/test" &&
            DockerPullTarget.Parse("user/demo:V1")?.Reference == "docker.io/user/demo:V1",
            "Docker source, port, namespace, tag case or digest was lost.");
        foreach (var value in new[] { "", "image:", "image:.", "-all", "repo/../other", "repo//image", "demo?x=1",
            "g.io:0/x", "g.io:65536/x", "host:123/x:t@" + digest, "x@" + digest[..^1], "name/", digest,
            "http://example.org/x", "name@" + digest.ToUpperInvariant(), "image:" + new string('a', 129) })
            TestAssert.Assert(DockerPullTarget.Parse(value) == null, "Malformed pull target accepted: " + value);

        static string Frame(string status) => JsonSerializer.Serialize(new { status }) + "\n";
        var proof = Frame("Digest: " + digest);
        var end = Frame("Status: Downloaded newer image for " + pinned.Reference);
        async Task<DockerDispatch> Read(string input)
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(input));
            return await pinned.ReadAcknowledgementAsync(stream, default);
        }
        TestAssert.Assert(await Read(Frame(new string('a', 9000)) + proof + end) == new DockerDispatch(System.Net.HttpStatusCode.OK, digest),
            "A complete multi-buffer pull was not acknowledged.");
        const string error = "{\"error\":\"denied\",\"errorDetail\":{\"message\":\"denied\"}}\n";
        var failure = await Read(Frame("Downloading") + error);
        TestAssert.Assert(failure == new DockerDispatch(System.Net.HttpStatusCode.Conflict) &&
            await Read(proof + Frame("Status: Image is up to date for " + pinned.Reference)) ==
                new DockerDispatch(System.Net.HttpStatusCode.OK, digest),
            "Complete rejection or up-to-date result was misclassified.");
        foreach (var stream in new[] { "", proof, end, error.TrimEnd(), error + error, error + proof + end,
            proof + error, proof + end + error, error.Replace("denied\"}", "different\"}"),
            error.Replace("denied", ""), proof + end.Replace("demo/test", "demo/other"), proof + end.TrimEnd(), proof + proof + end, end + proof + end,
            proof.Replace(new string('a', 64), new string('b', 64)) + end, proof + "{\"errorDetail\":{}}\n" + end, proof + end + "{\"error\":\"late\"}\n",
            Frame(new string('a', 65537)) + proof + end })
        {
            try { await Read(stream); throw new InvalidOperationException("Ambiguous Engine progress was accepted."); }
            catch (InvalidDataException) { }
        }
        VerifyReadback(busybox, digest);
        Console.WriteLine("PASS Docker pull target normalization and bounded digest acknowledgement.");
    }

    private static void VerifyReadback(DockerPullTarget target, string digest)
    {
        var request = new DockerImageOperationRequest("busybox");
        var empty = ImagePullSnapshot.Read("daemon", request.ImageReference, target, null);
        var mirror = DockerPullTarget.Parse("mirror.test/library/busybox")!;
        var moved = ImagePullSnapshot.Read("daemon", request.ImageReference, mirror, null);
        TestAssert.Assert(empty.Revision != moved.Revision && empty.Revision !=
            ImagePullSnapshot.Read("other", request.ImageReference, target, null).Revision,
            "Pull approval survived an account mirror or Engine switch.");
        ImagePullSnapshot Read(string repository, object labels) => ImagePullSnapshot.Read("daemon",
            request.ImageReference, target, JsonSerializer.SerializeToElement(new
            {
                Id = "sha256:" + new string('b', 64), RepoTags = new[] { "busybox:latest" },
                RepoDigests = new[] { repository + "@" + digest }, Config = new { Labels = labels }
            }));
        var confirmed = new DockerChangeRecord<DockerImageOperationRequest, ImagePullSnapshot>(
            Guid.NewGuid(), "owner", "target", "request", empty, request, DateTimeOffset.UtcNow,
            "acknowledged", null, digest);
        var match = Read("busybox", new { });
        TestAssert.Assert(confirmed.CanVerify(match) && !confirmed.CanVerify(Read("other", new { })) &&
            !confirmed.CanVerify(empty) && !(confirmed with { Phase = "dispatching" }).CanVerify(match) &&
            !(confirmed with { CreatedId = match.LocalId }).CanVerify(match),
            "Only the acknowledged repository digest may finish an image pull.");
        var rejection = System.Net.HttpStatusCode.Conflict;
        TestAssert.Assert(empty.DispatchPhase(request, rejection, match) == "reconcile" &&
            empty.DispatchPhase(request, rejection, null) == "reconcile" &&
            empty.DispatchPhase(request, rejection, empty) == "refused" &&
            (confirmed with { Phase = "refused" }).Receipt.ProblemCode == "docker.image_pull_refused",
            "A refused pull must have unchanged local facts.");
        try
        {
            Read("busybox", new Dictionary<string, string> { ["com.docker.compose.project"] = "owned" });
            throw new InvalidOperationException("Pull can overwrite a managed image.");
        }
        catch (DockerReadException ex) when (ex.ProblemCode == DockerApplicationResourcePolicy.ManagedResource) { }
    }
}
