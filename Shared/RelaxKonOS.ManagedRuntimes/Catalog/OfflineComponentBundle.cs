using System.IO.Compression;
using System.Text.Json;
using RelaxKonOS.ServerModules.Packaging;

namespace RelaxKonOS.ManagedRuntimes.Catalog;

/// <summary>Reads a catalog from a selected file. Every resource is opened by its canonical archive name.</summary>
public sealed class OfflineComponentBundle : IComponentCatalogTransport, IDisposable
{
    public const string Extension = ".rkoffline";
    public const string OfficialSourceId = "relaxkonos-official-components";
    internal const string EnvelopePath = "catalog.signed.json";
    private const string IndexPath = "offline.json";
    private const long MaximumBundleBytes = 4L * 1024 * 1024 * 1024;
    private readonly ZipArchive _archive;
    private readonly Dictionary<string, ZipArchiveEntry> _entries = new(StringComparer.OrdinalIgnoreCase);

    public OfflineComponentBundle(string path)
    {
        var file = File.OpenRead(path);
        try
        {
            if (file.Length > MaximumBundleBytes) throw RemoteCatalogRules.Error("offline_size");
            _archive = new ZipArchive(file, ZipArchiveMode.Read);
            if (_archive.Entries.Count > 4098
                || _archive.Entries.Any(entry => entry.Length is <= 0 or > RemoteCatalogRules.ArtifactLimit)
                || _archive.Entries.Sum(entry => entry.Length) > MaximumBundleBytes)
                throw RemoteCatalogRules.Error("offline_size");
            foreach (var entry in _archive.Entries)
                if (!RemoteCatalogRules.Path(entry.FullName) || !_entries.TryAdd(entry.FullName, entry))
                    throw RemoteCatalogRules.Error("offline_entry");
            var indexEntry = RequireEntry(IndexPath);
            if (indexEntry.Length > 1024) throw RemoteCatalogRules.Error("offline_size");
            using var raw = indexEntry.Open();
            var indexBytes = new byte[(int)indexEntry.Length];
            raw.ReadExactly(indexBytes);
            if (raw.ReadByte() != -1) throw RemoteCatalogRules.Error("offline_size");
            var index = ComponentCatalogFormat.Read<BundleIndex>(indexBytes);
            if (index is not { SchemaVersion: 1 } || !RemoteCatalogRules.Id(index.SourceId))
                throw RemoteCatalogRules.Error("offline_index");
            SourceId = index.SourceId;
        }
        catch
        {
            _archive?.Dispose();
            file.Dispose();
            throw;
        }
    }

    public string SourceId { get; }

    internal void ValidateResources(ComponentCatalogPublication publication)
    {
        if (_entries.Count != publication.Resources.Length + 2 || publication.Resources.Any(resource =>
            resource.Path is IndexPath or EnvelopePath || RequireEntry(resource.Path).Length != resource.Bytes))
            throw RemoteCatalogRules.Error("offline_entry");
    }

    public async Task CopyAsync(ComponentCatalogSourcePolicy policy, string path, long maximumBytes, Stream destination, CancellationToken ct)
    {
        if (policy.SourceId != SourceId) throw RemoteCatalogRules.Error("offline_index");
        var entry = RequireEntry(path);
        await using var input = entry.Open();
        await CopyBoundedAsync(input, destination, entry.Length, maximumBytes, ct);
    }

    private ZipArchiveEntry RequireEntry(string path) =>
        _entries.TryGetValue(path, out var entry) && entry.FullName == path ? entry : throw RemoteCatalogRules.Error("resource_missing");

    private static async Task CopyBoundedAsync(Stream input, Stream output, long length, long maximumBytes, CancellationToken ct)
    {
        if (length > maximumBytes) throw RemoteCatalogRules.Error("offline_size");
        var buffer = new byte[64 * 1024];
        long total = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) != 0)
        {
            if ((total += read) > length) throw RemoteCatalogRules.Error("offline_size");
            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
        }
        if (total != length) throw RemoteCatalogRules.Error("offline_size");
    }

    public static async Task WriteAsync(string root, string output, byte[] signedCatalog, CancellationToken ct = default)
    {
        var signed = JsonSerializer.Deserialize<SignedComponentCatalog>(signedCatalog, ModulePackageJson.Options)!;
        var publication = JsonSerializer.Deserialize<ComponentCatalogPublication>(
            Convert.FromBase64String(signed.Payload), ModulePackageJson.Options)!;
        var source = new LocalCatalogSource(root, publication.SourceId);
        if (publication.Resources.Any(resource => resource.Path is IndexPath or EnvelopePath
            || !resource.Path.EndsWith(".roapp", StringComparison.Ordinal) && !resource.Path.EndsWith(".json", StringComparison.Ordinal))
            || !publication.Resources.Any(resource => resource.Path.EndsWith(".roapp", StringComparison.Ordinal))
            || publication.Resources.Sum(resource => resource.Bytes) + signedCatalog.Length + 1024 > MaximumBundleBytes)
            throw RemoteCatalogRules.Error("offline_entry");

        var temporary = output + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(file, ZipArchiveMode.Create))
            {
                await using (var index = archive.CreateEntry(IndexPath).Open())
                    await JsonSerializer.SerializeAsync(index, new BundleIndex(1, publication.SourceId), ModulePackageJson.Options, ct);
                await using (var envelope = archive.CreateEntry(EnvelopePath).Open())
                    await envelope.WriteAsync(signedCatalog, ct);
                foreach (var resource in publication.Resources)
                {
                    await using var input = await source.OpenAsync(resource.Path, "catalog.json", ct);
                    await using var entry = archive.CreateEntry(resource.Path, CompressionLevel.NoCompression).Open();
                    using var hash = System.Security.Cryptography.SHA256.Create();
                    await using var hashing = new System.Security.Cryptography.CryptoStream(entry, hash,
                        System.Security.Cryptography.CryptoStreamMode.Write, leaveOpen: true);
                    await CopyBoundedAsync(input, hashing, resource.Bytes, resource.Bytes, ct);
                    await hashing.FlushFinalBlockAsync(ct);
                    if (Convert.ToHexStringLower(hash.Hash!) != resource.Sha256)
                        throw RemoteCatalogRules.Error("digest_mismatch");
                }
            }
            using (var check = new OfflineComponentBundle(temporary)) { }
            File.Move(temporary, output, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    public void Dispose() => _archive.Dispose();

    private sealed record BundleIndex(int SchemaVersion, string SourceId);
}
