using System.Text.Json;
using RelaxKonOS.Server.Docker;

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
        async Task<string> Read(string input)
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(input));
            return await pinned.ReadAcknowledgementAsync(stream, default);
        }
        TestAssert.Assert(await Read(Frame(new string('a', 9000)) + proof + end) == digest,
            "A complete multi-buffer pull was not acknowledged.");
        foreach (var stream in new[] { "", proof, end, proof + end.TrimEnd(), proof + proof + end, end + proof + end,
            proof.Replace(new string('a', 64), new string('b', 64)) + end, proof + "{\"errorDetail\":{}}\n" + end, proof + end + "{\"error\":\"late\"}\n",
            Frame(new string('a', 65537)) + proof + end })
        {
            try { await Read(stream); throw new InvalidOperationException("Ambiguous Engine progress was accepted."); }
            catch (InvalidDataException) { }
        }
        Console.WriteLine("PASS Docker pull target normalization and bounded digest acknowledgement.");
    }
}
