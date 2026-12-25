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
