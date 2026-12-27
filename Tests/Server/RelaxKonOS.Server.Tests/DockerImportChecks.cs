using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Protocol.Docker;

internal static class DockerImportChecks
{
    internal static void Run()
    {
        static string Id(byte[] value) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(value));
        static DockerBuildContext? Context(string recipe, string file = "demo")
        {
            using var raw = new MemoryStream();
            using (var tar = new TarWriter(raw, TarEntryFormat.Ustar, leaveOpen: true))
                foreach (var (name, text) in new[] { ("Dockerfile", recipe), (file, "demo") })
                    tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, name)
                        { DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)) });
            return DockerBuildContext.Read(raw.ToArray());
        }
        var recipe = "FROM scratch\nCOPY demo /demo\n";
        var context = Context(recipe)!;
        TestAssert.Assert(context is { FileCount: 2, RunsCommands: false, StageBases: ["scratch"] } &&
            Context(recipe + "RUN /demo") is { RunsCommands: true } &&
            Context(recipe, "../demo") == null && Context(recipe, "Dockerfile") == null &&
            Context(recipe, ".dockerignore") == null, "Build context must bind only reviewed local files.");
        foreach (var bad in new[] { "FROM remote", "# syntax=remote\nFROM scratch", "FROM scratch AS scratch",
            "FROM scratch AS duplicate\nFROM scratch AS duplicate", "FROM scratch AS 1",
            "FROM scratch AS foo\nCOPY --from=foo /input /out", "FROM scratch\nFROM tag:latest",
            "FROM scratch\nFROM scratch\nCOPY --from=1 /input /out",
            "FROM scratch AS first\nFROM scratch\nCOPY --from=first --from=remote /x /y",
            "FROM scratch AS first\nFROM scratch\nCOPY --from=first\t--link /x /y",
            "FROM scratch AS first\nFROM scratch\nRUN --mount=from=first echo x",
            "FROM scratch\nFROM scratch\nCOPY --from=00 /x /y",
            "FROM scratch AS src\nFROM scratch\nCOPY --from=src:tag /x /y",
            string.Concat(Enumerable.Repeat("FROM scratch\n", DockerBuildContext.MaxStages + 1)),
            recipe + "COPY --from=remote /x /y", recipe + "ONBUILD RUN test", recipe + "ADD https://example.invalid /x",
            recipe + "LABEL relaxkonos.owner=other", recipe + "CMD hello\\\nRUN test" })
            TestAssert.Assert(Context(bad) == null, "Unsafe build source accepted.");
        var full = Id(context.Payload);
        var stages = Context($"FROM {full} AS build\nRUN /demo\nFROM build AS bundle\nFROM scratch\n" +
            "COPY --from=bundle /out /final\nCOPY --from=0 /bin /bin\n");
        TestAssert.Assert(stages is { RunsCommands: true } && stages.StageBases.SequenceEqual([full, full, "scratch"]),
            "Ordered stage bases, inheritance or an intermediate RUN were lost.");

        DockerDispatch Ack(string frames, int count = 1) => ImageBuildSnapshot.AcknowledgementAsync(
            new MemoryStream(System.Text.Encoding.UTF8.GetBytes(frames)), count, CancellationToken.None).GetAwaiter().GetResult();
        var ok = JsonSerializer.Serialize(new { aux = new { ID = full } });
        TestAssert.Assert(Ack("{\"stream\":\"progress\"}\n" + ok).CreatedId == full &&
            Ack("{\"error\":\"failed\"}").Status == System.Net.HttpStatusCode.Conflict, "Bad build acknowledgement.");
        var intermediate = JsonSerializer.Serialize(new { aux = new { ID = Id([1, 2, 3]) } });
        TestAssert.Assert(Ack(intermediate + "\n" + ok, 2).CreatedId == full &&
            Ack(intermediate + "\n{\"error\":\"later stage failed\"}", 2).Status == System.Net.HttpStatusCode.Conflict,
            "Intermediate stage was mistaken for a successful final build.");
        foreach (var frames in new[] { intermediate, intermediate + "\n" + ok + "\n" + ok,
                     "{\"error\":\"failed\"}\n" + ok, intermediate + "\n" + ok.Replace(full, full[..12]) })
        {
            try { Ack(frames, 2); throw new Exception("Incomplete multi-stage confirmation accepted."); }
            catch (InvalidDataException) { }
        }
        foreach (var incomplete in new[] { "{}", ok + "\n" + ok, ok.Replace(full, full[..12]), ok + "\n{\"error\":\"failed\"}" })
        {
            try { Ack(incomplete); throw new Exception("Ambiguous build acknowledgement accepted."); }
            catch (InvalidDataException) { }
        }
        Console.WriteLine("PASS Docker build context confinement, recipe validation and full native acknowledgement.");
        byte[] layer = new byte[10240];
        var config = JsonSerializer.SerializeToUtf8Bytes(new
        {
            os = "linux", architecture = "amd64", config = new { Env = new[] { "KEY=hidden" } },
            rootfs = new { type = "layers", diff_ids = new[] { Id(layer) } }
        });
        var image = Id(config);
        string Archive(string mode, byte[] settings)
        {
            using var tar = new MemoryStream();
            using (var writer = new TarWriter(tar, TarEntryFormat.Ustar, leaveOpen: true))
            {
                void Add(string name, byte[] bytes)
                {
                    using var input = new MemoryStream(bytes);
                    writer.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, name) { DataStream = input });
                }
                var item = new { Config = "settings", RepoTags = new[] { "business:latest" }, Layers = new[] { "layer" } };
                Add("manifest.json", JsonSerializer.SerializeToUtf8Bytes(mode == "multiple" ? new[] { item, item } : [item]));
                Add("settings", settings);
                Add("layer", mode == "tampered" ? new byte[4096] : layer);
                Add("index.json", "unreviewed"u8.ToArray());
                if (mode == "duplicate") Add("settings", settings);
                if (mode == "path") Add("../escape", []);
                if (mode == "link") writer.WriteEntry(new UstarTarEntry(TarEntryType.SymbolicLink, "other") { LinkName = "layer" });
            }
            return Convert.ToBase64String(tar.ToArray());
        }
        var original = Archive("ok", config);
        var result = DockerImportArchive.Read(image, original) ?? throw new Exception("valid image refused");
        TestAssert.Assert(DockerImportArchive.Read(Convert.FromBase64String(original))?.ImageId == image,
            "Local tar inspection did not derive its full image ID");
        TestAssert.Assert(result.LayerCount == 1 && result.ImageId == image &&
            result.Digest == Id(Convert.FromBase64String(original)) &&
            DockerImportArchive.Read(image, Convert.ToBase64String(result.Payload)) != null,
            "Canonical image was not bound to its original digest, config and layers");
        using var reader = new TarReader(new MemoryStream(result.Payload));
        TestAssert.Assert(reader.GetNextEntry()?.Name == "layer-0.tar" && reader.GetNextEntry()?.Name == "config.json",
            "Unexpected canonical image paths");
        var manifest = reader.GetNextEntry()!;
        using var doc = JsonDocument.Parse(manifest.DataStream!);
        TestAssert.Assert(manifest.Name == "manifest.json" && doc.RootElement[0].GetProperty("RepoTags").GetArrayLength() == 0 &&
            reader.GetNextEntry() == null, "Archive retained a caller tag or alternate manifest");
        foreach (var mode in new[] { "path", "link", "multiple", "duplicate", "tampered" })
            TestAssert.Assert(DockerImportArchive.Read(image, Archive(mode, config)) == null, "Accepted " + mode);
        TestAssert.Assert(DockerImportArchive.Read(Id(layer), original) == null &&
            DockerImportArchive.Read(image, original[..^8]) == null &&
            DockerImportArchive.Read(image, "malformed!") == null, "Accepted incomplete or foreign image");
        var owned = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(config).Replace("\"Env\":",
            "\"Labels\":{\"com.docker.compose.project\":\"owned\"},\"Env\":"));
        try { DockerImportArchive.Read(Id(owned), Archive("ok", owned), LocalDockerInventoryReader.CheckCreationOwner); throw new Exception("Imported managed labels"); }
        catch (DockerReadException e) when (e.ProblemCode == DockerApplicationResourcePolicy.ManagedResource) { }
        var slot = new ImageImportSnapshot(image, true, "before");
        var change = new RelaxKonOS.Protocol.Docker.DockerImageImport(image, original);
        var stored = new DockerChangeRecord<RelaxKonOS.Protocol.Docker.DockerImageImport, ImageImportSnapshot>(
            Guid.NewGuid(), "owner", "target", "request", slot, change with { ContentBase64 = "" },
            DateTimeOffset.UtcNow, "acknowledged", null, image);
        var after = slot with { Vacant = false, Revision = "after" };
        TestAssert.Assert(stored.CanVerify(after) && !stored.CanVerify(slot) &&
            !(stored with { CreatedId = Id(layer) }).CanVerify(after) && !stored.CanVerify(after with { Id = Id(layer) }) &&
            !(stored with { Phase = "reconcile" }).CanVerify(after), "Ambiguous import became verified");
        var success = $"Loaded image ID: {image}\n";
        var ack = JsonSerializer.SerializeToUtf8Bytes(new { stream = success });
        TestAssert.Assert(ImageImportSnapshot.Acknowledgement(image, ack).CreatedId == image, "Valid acknowledgement rejected");
        foreach (var frame in new object[] { new { error = "failed" }, new { stream = "progress" },
            new { stream = success, error = "later" }, new { stream = $"Loaded image ID: {Id(layer)}\n" } })
        {
            try
            {
                ImageImportSnapshot.Acknowledgement(image, JsonSerializer.SerializeToUtf8Bytes(frame));
                throw new Exception("Wrong Engine acknowledgement accepted");
            }
            catch (InvalidDataException) { }
        }
        Console.WriteLine("PASS Docker import archive binds config and layers, discards all tags and alternate metadata.");
    }
}
