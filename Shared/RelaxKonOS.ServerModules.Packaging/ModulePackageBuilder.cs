using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RelaxKonOS.ServerModules.Packaging;

/// <summary>Inputs for an offline official module package build. The private key is read only for this call.</summary>
public sealed record ModulePackageBuildOptions(
    string PublishDirectory,
    string OutputDirectory,
    string ModuleId,
    string Version,
    string ReleaseId,
    string PublisherId,
    string Purpose,
    string Rid,
    string EntryAssembly,
    string EntryType,
    string BuildId,
    string SourceCommit,
    string SourceId,
    long Sequence,
    string ArtifactOrigin,
    string PrivateKeyPemPath,
    string KeyId,
    int ValiditySeconds,
    string HostApiMinimum = "1.0.0",
    string HostApiMaximumExclusive = "2.0.0",
    IReadOnlyList<string>? Capabilities = null,
    IReadOnlyList<ModulePackageDependency>? Dependencies = null,
    string Runtime = "in-process", IReadOnlyList<ModulePackageCapability>? Privileges = null, ModulePackageUi? Ui = null,
    IReadOnlyDictionary<string, string>? CapabilityContractVersions = null);

public sealed record ModulePackageBuildResult(ModulePackageManifest Manifest, string ManifestSha256,
    string ArchivePath, string ArchiveSha256, long ArchiveBytes, string CatalogPath, string PublicKeySpkiBase64,
    string DownloadUri);

/// <summary>
/// Builds a manifest, a `.rkmodule` ZIP and a signed catalog envelope from a published module
/// directory. It never installs or executes the module.
/// </summary>
public static class ModulePackageBuilder
{
    public static async Task<ModulePackageBuildResult> BuildAsync(ModulePackageBuildOptions options,
        DateTimeOffset now, CancellationToken cancellationToken = default, Action<ModulePackageManifest>? validateManifest = null)
    {
        if (!ModulePackageRules.Id(options.SourceId) || !ModulePackageRules.Id(options.KeyId)
            || options.ValiditySeconds is <= 0 or > 2678400 || options.Sequence <= 0)
            throw new ModulePackageException("module-package-build-options-invalid");
        var release = await BuildArchiveAsync(options, cancellationToken, validateManifest);
        var catalog = new ModulePackageCatalog(1, options.SourceId, options.Sequence, now, now.AddSeconds(options.ValiditySeconds),
            [release], [], []);
        var (envelope, spki) = await SignCatalogAsync(catalog, options.KeyId, options.PrivateKeyPemPath, cancellationToken);
        var output = Path.GetFullPath(options.OutputDirectory);
        var archivePath = Path.Combine(output, new Uri(release.DownloadUri).Segments[^1]);
        var catalogPath = Path.Combine(output, "catalog.json");
        await File.WriteAllBytesAsync(catalogPath, envelope, cancellationToken);
        await File.WriteAllBytesAsync(Path.Combine(output, "manifest.json"),
            JsonSerializer.SerializeToUtf8Bytes(release.Manifest, ModulePackageJson.Options), cancellationToken);
        await File.WriteAllTextAsync(Path.Combine(output, "public-key.spki"), spki, cancellationToken);
        return new ModulePackageBuildResult(release.Manifest, release.ManifestSha256, archivePath, release.ArchiveSha256, release.ArchiveBytes,
            catalogPath, spki, release.DownloadUri);
    }

    public static async Task<ModulePackageRelease> BuildArchiveAsync(ModulePackageBuildOptions options,
        CancellationToken cancellationToken = default, Action<ModulePackageManifest>? validateManifest = null)
    {
        var publish = Path.GetFullPath(options.PublishDirectory);
        var output = Path.GetFullPath(options.OutputDirectory);
        if (!Directory.Exists(publish)) throw new ModulePackageException("module-package-build-path-invalid");
        Directory.CreateDirectory(output);
        if (!ModulePackageRules.Id(options.ModuleId) || !ModulePackageRules.Id(options.ReleaseId)
            || !ModulePackageRules.Id(options.PublisherId) || !ModulePackageRules.Id(options.BuildId)
            || options.Purpose is not ("official" or "development" or "third-party")
            || options.Rid is not ("linux-x64" or "linux-arm64" or "win-x64" or "win-arm64" or "osx-x64" or "osx-arm64")
            || options.SourceCommit is not { Length: 40 or 64 } || !options.SourceCommit.All(char.IsAsciiHexDigitLower))
            throw new ModulePackageException("module-package-build-options-invalid");
        _ = ModulePackageRules.Version(options.Version);
        var origin = ParseOrigin(options.ArtifactOrigin);
        var entryRelative = options.EntryAssembly.Replace('\\', '/').TrimStart('/');
        if (entryRelative.Length == 0 || entryRelative.Split('/').Any(part => part is "." or ".." or ""))
            throw new ModulePackageException("module-package-build-entry-invalid");
        var entryPath = entryRelative.StartsWith("server/" + options.Rid + "/", StringComparison.Ordinal)
            ? entryRelative : "server/" + options.Rid + "/" + entryRelative;
        var files = new List<ModulePackageFile>();
        string? entryFile = null;
        long total = 0;
        foreach (var path in Directory.EnumerateFiles(publish, "*", SearchOption.AllDirectories)
                     .Order(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var info = new FileInfo(path);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || info.Length is < 0 or > 268435456)
                throw new ModulePackageException("module-package-build-file-invalid");
            var relative = Path.GetRelativePath(publish, path).Replace('\\', '/');
            var packagePath = "server/" + options.Rid + "/" + relative;
            if (!ModulePackageRules.Path(packagePath)) throw new ModulePackageException("module-package-build-file-invalid");
            if (packagePath == entryPath) entryFile = path;
            total += info.Length;
            if (total > 1073741824 || files.Count >= 4096) throw new ModulePackageException("module-package-build-limits");
            files.Add(new ModulePackageFile(packagePath, info.Length, await HashAsync(path, cancellationToken)));
        }
        if (entryFile is null)
            throw new ModulePackageException("module-package-build-entry-not-found");
        var manifest = new ModulePackageManifest(3, "server-module", options.ModuleId, options.ReleaseId,
            options.Version, options.PublisherId, options.Purpose, options.Rid,
            options.HostApiMinimum, options.HostApiMaximumExclusive, entryPath, options.EntryType,
            options.BuildId, options.SourceCommit, options.Dependencies?.ToArray() ?? [],
            options.Capabilities?.Distinct(StringComparer.Ordinal).ToArray() ?? [], files.ToArray(), options.Runtime, options.Privileges?.ToArray() ?? [],
            options.Ui ?? new ModulePackageUi(options.ModuleId, "", "", null, "UNLICENSED"),
            options.CapabilityContractVersions?.OrderBy(item => item.Key, StringComparer.Ordinal)
                .ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal));
        ModulePackageRules.Manifest(manifest);
        ModulePackageRules.Require(ModulePackageRules.MeetsModuleHostApiMinimum(manifest), "host-api-incompatible");
        validateManifest?.Invoke(manifest);
        ValidateEntryType(entryFile, options.EntryType);
        var manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifest, ModulePackageJson.Options);
        var archivePath = Path.Combine(output, GetArchiveFileName(manifest));
        if (!archivePath.StartsWith(Path.TrimEndingDirectorySeparator(output) + Path.DirectorySeparatorChar, PathComparison))
            throw new ModulePackageException("module-package-build-path-invalid");
        await BuildArchiveAsync(archivePath, manifestBytes, publish, options.Rid, manifest.Files, cancellationToken);
        var archiveBytes = new FileInfo(archivePath).Length;
        var archiveSha = await HashAsync(archivePath, cancellationToken);
        var release = new ModulePackageRelease(manifest, Sha256(manifestBytes), archiveSha, archiveBytes,
            origin + Path.GetFileName(archivePath));
        return release;
    }

    public static string GetArchiveFileName(ModulePackageManifest manifest) =>
        $"{manifest.ModuleId}-{manifest.Version}-{manifest.Rid}.rkmodule";

    private static void ValidateEntryType(string assemblyPath, string entryType)
    {
        var separator = entryType.LastIndexOf('.');
        var typeNamespace = separator < 0 ? "" : entryType[..separator];
        var typeName = entryType[(separator + 1)..];
        try
        {
            using var file = File.OpenRead(assemblyPath);
            using var image = new PEReader(file);
            if (image.HasMetadata)
            {
                var metadata = image.GetMetadataReader();
                if (metadata.IsAssembly && metadata.TypeDefinitions.Select(metadata.GetTypeDefinition).Any(type =>
                        type.GetDeclaringType().IsNil && metadata.StringComparer.Equals(type.Namespace, typeNamespace)
                        && metadata.StringComparer.Equals(type.Name, typeName)))
                    return;
            }
        }
        catch (BadImageFormatException)
        {
            throw new ModulePackageException("module-package-build-entry-invalid");
        }
        throw new ModulePackageException("module-package-build-entry-type-not-found");
    }


    public static async Task<(byte[] Envelope, string PublicKeySpki)> SignCatalogAsync(ModulePackageCatalog catalog,
        string keyId, string privateKeyPemPath, CancellationToken cancellationToken = default)
    {
        foreach (var release in catalog.Releases)
            ModulePackageRules.Require(ModulePackageRules.MeetsModuleHostApiMinimum(release.Manifest), "host-api-incompatible");

        var payload = JsonSerializer.SerializeToUtf8Bytes(catalog, ModulePackageJson.Options);
        using var key = ECDsa.Create();
        try { key.ImportFromPem(await File.ReadAllTextAsync(privateKeyPemPath, cancellationToken)); }
        catch (Exception error) when (error is ArgumentException or CryptographicException)
        { throw new ModulePackageException("module-package-build-key-invalid"); }
        if (key.ExportParameters(false).Curve.Oid.Value != "1.2.840.10045.3.1.7")
            throw new ModulePackageException("module-package-build-key-invalid");
        var domain = Encoding.UTF8.GetBytes("RelaxKonOS.ServerModuleCatalog.v1\n");
        var signed = new byte[domain.Length + payload.Length];
        domain.CopyTo(signed, 0); payload.CopyTo(signed, domain.Length);
        var signature = key.SignData(signed, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var envelope = new SignedModulePackageCatalog(1, keyId, Convert.ToBase64String(payload), Convert.ToBase64String(signature));
        return (JsonSerializer.SerializeToUtf8Bytes(envelope, ModulePackageJson.Options),
            Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
    }

    private static async Task BuildArchiveAsync(string path, byte[] manifest, string publish, string rid,
        IReadOnlyList<ModulePackageFile> files, CancellationToken cancellationToken)
    {
        await using var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None,
            65536, FileOptions.Asynchronous);
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        using (var stream = zip.CreateEntry("manifest.json").Open()) await stream.WriteAsync(manifest, cancellationToken);
        var prefix = "server/" + rid + "/";
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = file.Path[prefix.Length..];
            var source = Path.Combine(publish, relative.Replace('/', Path.DirectorySeparatorChar));
            var entry = zip.CreateEntry(file.Path, CompressionLevel.Optimal);
            entry.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
            await using var target = entry.Open();
            await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read,
                65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await input.CopyToAsync(target, cancellationToken);
        }
    }

    private static string ParseOrigin(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != "https"
            || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0
            || uri.AbsolutePath != "/" || uri.AbsoluteUri != value)
            throw new ModulePackageException("module-package-build-origin-invalid");
        return value;
    }

    private static async Task<string> HashAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken));
    }

    private static string Sha256(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static StringComparison PathComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
}
