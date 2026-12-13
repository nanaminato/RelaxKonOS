using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RelaxKonOS.Core.VirtualSystemDrive;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.VirtualSystemDrive;

namespace RelaxKonOS.Client.Services.Developer;

public sealed partial class DeveloperPackageManager
{
    private const string EvidenceUnavailable = "vsd.package.evidence.unavailable";
    private const string PayloadMismatch = "vsd.package.payload.invalid";

    // Each leaf is two fixed-size SHA-256 values, ordered by the exact relative path.
    // Neither the editable origin receipt nor the derived catalog contributes authority.
    private static string PayloadDigest(SortedDictionary<string, byte[]> files)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (path, digest) in files)
        {
            hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
            hash.AppendData(digest);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static byte[] HashPayloadFile(Stream stream, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        int count;
        while ((count = stream.Read(buffer)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            hash.AppendData(buffer.AsSpan(0, count));
        }
        return hash.GetHashAndReset();
    }

    private static string ArchiveDigest(Stream verifiedArchive, CancellationToken ct)
    {
        verifiedArchive.Position = 0;
        using var zip = new ZipArchive(verifiedArchive, ZipArchiveMode.Read, leaveOpen: true);
        ValidateOfficialArchive(zip);
        var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var item in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (item.Name.Length == 0) continue;
            using var file = item.Open();
            if (!files.TryAdd(item.FullName, HashPayloadFile(file, ct)))
                throw new InvalidDataException("Duplicate package file.");
        }
        return PayloadDigest(files);
    }

    private string InstalledDigest(DeveloperAppRecord record, CancellationToken ct)
    {
        var root = VersionPath(record.Id, VersionId(record));
        if (root != record.Path) throw new VirtualSystemDriveException(PayloadMismatch);
        var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        var directories = new Stack<string>();
        directories.Push(root);
        long bytes = 0;
        while (directories.TryPop(out var directory))
        {
            foreach (var item in Directory.EnumerateFileSystemEntries(directory))
            {
                ct.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(root, item).Replace(Path.DirectorySeparatorChar, '/');
                var path = _drive.ResolveUnder(root, relative);
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new VirtualSystemDriveException(PayloadMismatch);
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    directories.Push(path);
                    continue;
                }
                if (relative is "app.relaxkonos.json" or OfficialDesktopPackages.OriginFileName
                    or "deployment-receipt.json" or DesktopDependencyFileName) continue;
                using var input = File.OpenRead(path);
                if (files.Count >= 4096 || input.Length > 512L * 1024 * 1024 - bytes)
                    throw new VirtualSystemDriveException(PayloadMismatch);
                bytes += input.Length;
                files.Add(relative, HashPayloadFile(input, ct));
            }
        }
        return PayloadDigest(files);
    }

    private static string EvidenceIdentity(string id, string path) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"RelaxKonOS.OfficialPayload.v1\n{id}\n{path}")));

    private static IPlatformSecretStore PlatformEvidence(string identity) =>
        OperatingSystem.IsMacOS()
            ? new MacKeychainStore(PlatformSecretSlot.MacKeychain("RelaxKonOS.Client.PackageEvidence", identity))
            : OperatingSystem.IsLinux()
                ? new LinuxSecretServiceStore(PlatformSecretSlot.LinuxSecret("com.relaxkonos.client.package-evidence",
                    "installation", identity, "RelaxKonOS official package digest"))
                : throw new PlatformNotSupportedException();

    private string EvidencePath(string identity) => _drive.ResolveRootChild($"System/package-evidence/{identity}.json");

    private void ForgetEvidence(string id, string versionPath)
    {
        var key = EvidenceIdentity(id, versionPath);
        try
        {
            if (OperatingSystem.IsWindows()) File.Delete(EvidencePath(key));
            else PlatformEvidence(key).TryClear();
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException
            or NotSupportedException) { /* A stale slot cannot authorize another installation path. */ }
    }

    private void ForgetInstalledEvidence(string id)
    {
        if (!OfficialDesktopPackages.IsReserved(id)) return;
        try
        {
            var versions = _drive.ResolveUnder(AppDirectory(id), "versions");
            foreach (var directory in Directory.EnumerateDirectories(versions))
                if (Guid.TryParseExact(Path.GetFileName(directory), "N", out _))
                    ForgetEvidence(id, directory);
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            // Never follow a reparse point to locate receipts.
        }
    }

    private async Task RecordEvidenceAsync(DeveloperAppRecord record, string digest, CancellationToken ct)
    {
        if (await Task.Run(() => InstalledDigest(record, ct), ct) != digest)
            throw new VirtualSystemDriveException(PayloadMismatch);
        var identity = EvidenceIdentity(record.Id, record.Path);
        if (OperatingSystem.IsWindows())
        {
            var data = ProtectedData.Protect(Convert.FromHexString(digest), Convert.FromHexString(identity),
                DataProtectionScope.CurrentUser);
            await _drive.WriteJsonAtomicallyAsync(EvidencePath(identity), data, ct);
        }
        else if (!PlatformEvidence(identity).TryWrite(digest))
        {
            // Without a keyring only an independently verifiable bundled installation can survive restart.
            var verified = await VerifyInstalledAsync(record, ct);
            if (verified.VerifiedDigest != digest) throw new VirtualSystemDriveException(EvidenceUnavailable);
        }
    }

    private async Task<string?> ReadEvidenceAsync(DeveloperAppRecord record, CancellationToken ct)
    {
        var identity = EvidenceIdentity(record.Id, record.Path);
        if (!OperatingSystem.IsWindows())
            return PlatformEvidence(identity).TryRead(out var digest) ? digest : null;
        var path = EvidencePath(identity);
        if (!File.Exists(path)) return null;
        var data = await _drive.ReadJsonAsync<byte[]>(path, ct);
        return Convert.ToHexString(ProtectedData.Unprotect(data, Convert.FromHexString(identity), DataProtectionScope.CurrentUser));
    }

    private void CheckActivationEvidence(DeveloperAppRecord record, bool committed)
    {
        if (record.Origin != PackageOrigin.OfficialDistribution)
        {
            if (record.LocalDigest != InstalledDigest(record, CancellationToken.None))
                throw new VirtualSystemDriveException(PayloadMismatch);
            return;
        }
        if (committed)
        {
            var pointer = _drive.ReadJson<ExternalCurrentVersion>(CurrentPath(record.Id));
            if (pointer.SchemaVersion != 1 || pointer.AppId != record.Id || pointer.VersionId != VersionId(record))
                throw new VirtualSystemDriveException(PayloadMismatch);
        }
        var manifest = _drive.ReadJson<DeveloperPackageManifest>(_drive.ResolveUnder(record.Path, "manifest.json"));
        ValidateManifest(manifest, record.Origin);
        var descriptor = _drive.ReadJson<ApplicationDescriptor>(_drive.ResolveUnder(record.Path, "app.relaxkonos.json"));
        if (record.VerifiedDigest is null ||
            !CandidateComparer.SameMetadata(record, CreateRecord(record.Path, manifest, record.Origin)) ||
            JsonSerializer.Serialize(descriptor) != JsonSerializer.Serialize(ToDescriptor(manifest)) ||
            _drive.ReadJson<PackageOrigin>(_drive.ResolveUnder(record.Path, OfficialDesktopPackages.OriginFileName)) != record.Origin ||
            InstalledDigest(record, CancellationToken.None) != record.VerifiedDigest)
            throw new VirtualSystemDriveException(PayloadMismatch);
    }

    private async Task<DeveloperAppRecord> VerifyInstalledAsync(DeveloperAppRecord record, CancellationToken ct)
    {
        if (record.Origin != PackageOrigin.OfficialDistribution)
            return record with { LocalDigest = await Task.Run(() => InstalledDigest(record, ct), ct) };
        try
        {
            var digest = await ReadEvidenceAsync(record, ct);
            if (digest is null)
            {
                // Older installs can only be verified against the exact trusted bundled release.
                var path = _official.BundledPath(record.Id);
                await using var archive = File.OpenRead(path);
                await _official.VerifyAsync(path, record.Id, archive, ct);
                using var zip = new ZipArchive(archive, ZipArchiveMode.Read, leaveOpen: true);
                var manifest = await ReadArchiveManifestAsync(zip, ct);
                if (manifest.Id != record.Id || manifest.Version?.Trim() != record.Version)
                    throw new VirtualSystemDriveException(EvidenceUnavailable);
                digest = await Task.Run(() => ArchiveDigest(archive, ct), ct);
            }
            if (await Task.Run(() => InstalledDigest(record, ct), ct) != digest)
                throw new VirtualSystemDriveException(PayloadMismatch);
            return record with { VerifiedDigest = digest };
        }
        catch (VirtualSystemDriveException) { throw; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException
            or InvalidOperationException or InvalidDataException or NotSupportedException)
        {
            throw new VirtualSystemDriveException(EvidenceUnavailable);
        }
    }
}
