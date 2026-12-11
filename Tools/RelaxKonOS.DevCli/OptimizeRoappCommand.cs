using System.IO.Compression;
using System.Reflection;
using System.Text.Json.Nodes;
using RelaxKonOS.Protocol.Developer;

internal static class OptimizeRoappCommand
{
    internal static async Task RunAsync(string input, string output, string host, string version)
    {
        if (!Path.GetExtension(output).Equals(".roapp", StringComparison.OrdinalIgnoreCase)
            || !Directory.Exists(host))
            throw new ArgumentException("Provide a desktop publish directory and a new .roapp output path.");

        using var source = ZipFile.OpenRead(input);
        var manifestEntry = source.GetEntry("manifest.json");
        if (manifestEntry is not { Length: > 0 and <= 1024 * 1024 })
            throw new InvalidDataException("A bounded manifest.json is required.");
        JsonObject manifest;
        using (var stream = manifestEntry.Open())
            manifest = JsonNode.Parse(stream)!.AsObject();
        if (!OfficialDesktopCatalogRules.ValidVersion(version)
            || !Version.TryParse((string?)manifest["version"], out var previous) || Version.Parse(version) <= previous)
            throw new ArgumentException("The optimized archive needs a new, higher three-part application version.");
        manifest["version"] = version;
        var entryAssembly = (string?)manifest["entryAssembly"];
        var entryFolder = Path.GetDirectoryName(entryAssembly)?.Replace('\\', '/');
        if (entryFolder is null || source.GetEntry(entryAssembly!) is null)
            throw new InvalidDataException("The package entry assembly is missing.");

        output = Path.GetFullPath(output);
        var staging = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var omitted = new List<string>();
        try
        {
            using (var file = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(file, ZipArchiveMode.Create))
            {
                foreach (var entry in source.Entries)
                {
                    if (entry.FullName != entryAssembly && Path.GetDirectoryName(entry.FullName)?.Replace('\\', '/') == entryFolder
                        && await MatchesHostAsync(entry, host))
                    {
                        omitted.Add(entry.Name);
                        continue;
                    }
                    var copy = archive.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                    copy.LastWriteTime = entry.LastWriteTime;
                    copy.ExternalAttributes = entry.ExternalAttributes;
                    await using var destination = copy.Open();
                    if (entry.FullName == "manifest.json")
                        await System.Text.Json.JsonSerializer.SerializeAsync(destination, manifest);
                    else
                    {
                        await using var content = entry.Open();
                        await content.CopyToAsync(destination);
                    }
                }
            }
            if (omitted.Count == 0) throw new InvalidOperationException("No byte-identical host shared assemblies were found.");
            File.Move(staging, output);
            Console.WriteLine($"Omitted {omitted.Count} host assemblies: {string.Join(", ", omitted.Order(StringComparer.Ordinal))}");
            Console.WriteLine(output);
        }
        finally { File.Delete(staging); }
    }

    private static async Task<bool> MatchesHostAsync(ZipArchiveEntry entry, string host)
    {
        if (!entry.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            || !DesktopSharedAssemblies.IsShared(Path.GetFileNameWithoutExtension(entry.Name)))
            return false;
        var path = Path.Combine(host, entry.Name);
        if (!File.Exists(path) || new FileInfo(path).Length != entry.Length
            || AssemblyName.GetAssemblyName(path).Name != Path.GetFileNameWithoutExtension(entry.Name))
            return false;
        await using var packed = entry.Open();
        await using var shared = File.OpenRead(path);
        var left = new byte[65536];
        var right = new byte[left.Length];
        long remaining = entry.Length;
        while (remaining > 0)
        {
            var count = (int)Math.Min(remaining, left.Length);
            await packed.ReadExactlyAsync(left.AsMemory(0, count));
            await shared.ReadExactlyAsync(right.AsMemory(0, count));
            if (!left.AsSpan(0, count).SequenceEqual(right.AsSpan(0, count))) return false;
            remaining -= count;
        }
        return packed.ReadByte() == -1 && shared.ReadByte() == -1;
    }
}
