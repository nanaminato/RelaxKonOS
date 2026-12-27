using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text.Json;

namespace RelaxKonOS.Protocol.Docker;

// Never give the daemon the caller's tar. Only the reviewed config and its ordered,
// uncompressed layers are forwarded. In particular, no repositories, tags, alternate
// manifests, paths, links or other archive metadata survive the projection.
public sealed record DockerImportArchive(string ImageId, string Digest, int LayerCount, byte[] Payload)
{
    public const int MaxBytes = 16 * 1024 * 1024;
    public const int MaxEncodedBytes = (MaxBytes + 2) / 3 * 4;
    private static string Hash(byte[] data) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(data));

    public static DockerImportArchive? Read(string expected, string content, Action<JsonElement>? validateConfig = null)
    {
        if (!DockerImageRemoval.FullId(expected) || string.IsNullOrEmpty(content) ||
            content.Length > MaxEncodedBytes) return null;
        try { return Read(Convert.FromBase64String(content), expected, validateConfig); }
        catch (FormatException) { return null; }
    }

    public static DockerImportArchive? Read(byte[] bytes, string? expected = null, Action<JsonElement>? validateConfig = null)
    {
        try
        {
            if (expected != null && !DockerImageRemoval.FullId(expected)) return null;
            if (bytes.Length is < 1536 or > MaxBytes || bytes.Length % 512 != 0) return null;
            if (!PlainArchive(bytes)) return null;
            using var stream = new MemoryStream(bytes, writable: false);
            using var reader = new TarReader(stream);
            var parts = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            var remaining = bytes.Length;
            var count = 0;
            while (reader.GetNextEntry() is { } entry)
            {
                if (++count > 512 || entry.Name.Length > 256 || entry.Name.StartsWith('/') ||
                    entry.Name.Contains('\\') || entry.Name.Split('/').Contains("..")) return null;
                if (entry.EntryType == TarEntryType.Directory && entry.Length == 0) continue;
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) ||
                    entry.Length > remaining || entry.Length < 0) return null;
                remaining -= (int)entry.Length;
                var data = new byte[entry.Length];
                if (data.Length > 0) (entry.DataStream ?? throw new InvalidDataException()).ReadExactly(data);
                if (!parts.TryAdd(entry.Name, data)) return null;
            }

            var options = new JsonDocumentOptions { MaxDepth = 32, AllowDuplicateProperties = false };
            if (!parts.TryGetValue("manifest.json", out var manifest) || manifest.Length > 65536) return null;
            using var doc = JsonDocument.Parse(manifest, options);
            if (doc.RootElement.GetArrayLength() != 1) return null;
            var image = doc.RootElement[0];
            if (!parts.TryGetValue(image.GetProperty("Config").GetString()!, out var config) ||
                config.Length > 1024 * 1024) return null;
            var imageId = Hash(config);
            if (expected != null && imageId != expected) return null;
            using var definition = JsonDocument.Parse(config, options);
            var root = definition.RootElement;
            if (root.GetProperty("os").GetString() != "linux" ||
                root.GetProperty("architecture").GetString() is not ("amd64" or "arm64")) return null;
            var settings = root.GetProperty("config");
            // The Engine also accepts case-insensitive field names. Reject aliases
            // so its view of layer identity and ownership cannot differ from ours.
            if (!Unambiguous(root, "config", "rootfs", "os", "architecture") ||
                !Unambiguous(settings, "Labels") || !Unambiguous(root.GetProperty("rootfs"), "type", "diff_ids")) return null;
            validateConfig?.Invoke(settings);
            var rootfs = root.GetProperty("rootfs");
            var ids = rootfs.GetProperty("diff_ids");
            var layers = image.GetProperty("Layers");
            if (rootfs.GetProperty("type").GetString() != "layers" || ids.GetArrayLength() is < 1 or > 128 ||
                layers.GetArrayLength() != ids.GetArrayLength()) return null;
            using var output = new MemoryStream();
            using (var writer = new TarWriter(output, TarEntryFormat.Ustar, leaveOpen: true))
            {
                void Add(string name, byte[] data)
                {
                    using var source = new MemoryStream(data, writable: false);
                    writer.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, name)
                        { DataStream = source, ModificationTime = DateTimeOffset.UnixEpoch });
                }
                var paths = new string[ids.GetArrayLength()];
                var total = config.Length;
                for (var i = 0; i < paths.Length; i++)
                {
                    if (!parts.TryGetValue(layers[i].GetString()!, out var layer) ||
                        (total += layer.Length) > MaxBytes || layer.Length < 1024 || layer.Length % 512 != 0 ||
                        Hash(layer) != ids[i].GetString()) return null;
                    // Require a tar stream rather than an opaque compressed payload.
                    if (layer.AsSpan().ContainsAnyExcept((byte)0) &&
                        (!layer.AsSpan(257, 5).SequenceEqual("ustar"u8) || layer[0] is < 32 or > 126)) return null;
                    Add(paths[i] = $"layer-{i}.tar", layer);
                }
                Add("config.json", config);
                Add("manifest.json", JsonSerializer.SerializeToUtf8Bytes(new[]
                    { new { Config = "config.json", RepoTags = Array.Empty<string>(), Layers = paths } }));
            }
            return output.Length <= MaxBytes ? new(imageId, Hash(bytes), ids.GetArrayLength(), output.ToArray()) : null;
        }
        catch (Exception e) when (e is ArgumentException or FormatException or InvalidDataException or IOException
            or JsonException or KeyNotFoundException or InvalidOperationException or OverflowException or NotSupportedException)
        { return null; }
    }

    // Do not let extended headers allocate metadata from a size supplied inside
    // the tar. Docker save needs only regular files and directories here.
    internal static bool PlainArchive(ReadOnlySpan<byte> bytes)
    {
        while (bytes.Length >= 512)
        {
            var header = bytes[..512];
            if (!header.ContainsAnyExcept((byte)0))
                return bytes.Length >= 1024 && !bytes.ContainsAnyExcept((byte)0);
            if (header[156] is not (0 or (byte)'0' or (byte)'5')) return false;
            var length = 0;
            foreach (var digit in header.Slice(124, 12).TrimEnd((byte)0).Trim((byte)' '))
            {
                if (digit is < (byte)'0' or > (byte)'7') return false;
                length = length * 8 + digit - '0';
                if (length > MaxBytes) return false;
            }
            var next = 512 + ((length + 511) & ~511);
            if (next > bytes.Length) return false;
            bytes = bytes[next..];
        }
        return false;
    }

    private static bool Unambiguous(JsonElement item, params string[] keys) =>
        item.EnumerateObject().All(p => !keys.Contains(p.Name, StringComparer.OrdinalIgnoreCase) || keys.Contains(p.Name));
}
