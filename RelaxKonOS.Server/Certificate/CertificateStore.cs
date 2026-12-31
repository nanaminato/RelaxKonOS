using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.ServerModule.Certificates.Contracts;

namespace RelaxKonOS.Server.Certificate;

internal sealed record StoredCertificate(Guid Id, string Version, string PrimaryDomain, IReadOnlyList<string> Domains,
    CertificateChallengeType ChallengeType, CertificateKeyAlgorithm KeyAlgorithm, string? Issuer, string? SerialNumber, string? Thumbprint, DateTimeOffset NotBefore,
    DateTimeOffset NotAfter, CertificateStatus Status, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, string? ContactEmail, DateTimeOffset? RenewalWindowStart,
    DateTimeOffset? RenewalWindowEnd, DateTimeOffset? LastRenewalAt, string? LastRenewalProblemCode, CertificateKind Kind = CertificateKind.Acme,
    string? FingerprintSha256 = null)
{
    internal bool MatchesScan(StoredCertificate expected) =>
        MatchesRenewal(expected) && RenewalWindowStart == expected.RenewalWindowStart && RenewalWindowEnd == expected.RenewalWindowEnd;

    internal bool MatchesRenewal(StoredCertificate expected) =>
        Id == expected.Id && Version == expected.Version && NotAfter == expected.NotAfter &&
        Kind == CertificateKind.Acme && expected.Kind == Kind &&
        Status != CertificateStatus.Revoked && expected.Status != CertificateStatus.Revoked &&
        ContactEmail == expected.ContactEmail && Domains != null && expected.Domains != null &&
        Domains.SequenceEqual(expected.Domains, StringComparer.OrdinalIgnoreCase) &&
        ChallengeType == expected.ChallengeType && KeyAlgorithm == expected.KeyAlgorithm &&
        !string.IsNullOrWhiteSpace(FingerprintSha256) &&
        string.Equals(FingerprintSha256, expected.FingerprintSha256, StringComparison.OrdinalIgnoreCase);
}

internal interface ICertificateStore
{
    Task SaveAsync(CertificateMaterial material, CancellationToken cancellationToken);
    Task<StoredCertificate?> GetAsync(Guid certificateId, CancellationToken cancellationToken);
    Task<IReadOnlyList<StoredCertificate>> ListAsync(CancellationToken cancellationToken);
    Task<bool> TryUpdateRenewalWindowAsync(StoredCertificate expected, AcmeRenewalWindow? window, CancellationToken cancellationToken);
    Task UpdateRenewalOutcomeAsync(Guid certificateId, DateTimeOffset? renewedAt, string? problemCode, CancellationToken cancellationToken);
    Task UpdateStatusAsync(Guid certificateId, CertificateStatus status, CancellationToken cancellationToken);
    Task<X509Certificate2?> LoadRenewalMaterialAsync(StoredCertificate expected, CancellationToken cancellationToken);
    Task<X509Certificate2?> LoadCurrentAsync(Guid certificateId, CancellationToken cancellationToken);
    Task<X509Certificate2?> LoadVersionAsync(Guid certificateId, string version, CancellationToken cancellationToken);
    Task<SslStreamCertificateContext?> LoadKestrelVersionAsync(Guid certificateId, string version, CancellationToken cancellationToken,
        string? expectedChainSha256 = null);
    /// <summary>Returns stable local paths only after checking the current index, chain and matching private key.</summary>
    Task<(string FullChainPath, string PrivateKeyPath)?> GetNginxPathsAsync(Guid certificateId, CancellationToken cancellationToken);
    Task<CertificateDeletionReviewDto?> ReviewDeletionAsync(StoredCertificate expected,
        KestrelCertificateSelectorSnapshot selector, CancellationToken ct);
    Task DeleteAsync(StoredCertificate expected, string revision, Func<KestrelCertificateSelectorSnapshot> selector, CancellationToken ct);
}

/// <summary>Canonical PEM store. Metadata is separate from private material and the HTTP API only sees DTO projections.</summary>
internal sealed partial class FileCertificateStore : ICertificateStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = false };
    private readonly string _root;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly int _versionRetention;

    private readonly CertificateMetadataRepository _metadata;

    public FileCertificateStore(IHostEnvironment environment, CertificateOptions options, CertificateMetadataRepository metadata)
    {
        _root = ResolveRoot(options.StorageRoot);
        _metadata = metadata;
        _versionRetention = Math.Clamp(options.VersionRetentionCount, 2, 12);
    }

    public async Task SaveAsync(CertificateMaterial material, CancellationToken cancellationToken)
    {
        var normalizedDomains = material.Domains.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (normalizedDomains.Length == 0) throw new ArgumentException("At least one domain is required.", nameof(material));
        using var certificate = X509Certificate2.CreateFromPem(material.CertificatePem, material.PrivateKeyPem);
        var version = Guid.NewGuid().ToString("N");
        var certificateRoot = CertificateRoot(material.Id);
        var versionRoot = Path.Combine(certificateRoot, "versions", version);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            var now = DateTimeOffset.UtcNow;
            var metadata = new StoredCertificate(material.Id, version, normalizedDomains[0], normalizedDomains, material.ChallengeType, material.KeyAlgorithm,
                certificate.Issuer, certificate.SerialNumber, certificate.Thumbprint,
                new DateTimeOffset(certificate.NotBefore.ToUniversalTime()), new DateTimeOffset(certificate.NotAfter.ToUniversalTime()),
                CertificateStatus.Active, material.CreatedAt, now, material.ContactEmail, null, null, material.LastRenewalAt, material.LastRenewalProblemCode,
                material.Kind, FormatSha256Fingerprint(certificate.RawData));
            await _metadata.SaveAsync(metadata, async () =>
            {
                EnsureSafeCertificateRoot(material.Id);
                CreateProtectedDirectory(certificateRoot);
                CreateProtectedDirectory(Path.Combine(certificateRoot, "versions"));
                CreateProtectedDirectory(versionRoot);
                await WriteProtectedAsync(Path.Combine(versionRoot, "certificate.pem"), material.CertificatePem, cancellationToken);
                await WriteProtectedAsync(Path.Combine(versionRoot, "fullchain.pem"), material.CertificatePem, cancellationToken);
                await WriteProtectedAsync(Path.Combine(versionRoot, "private.key"), material.PrivateKeyPem, cancellationToken);
                // Nginx sites reference these stable files rather than a version directory. Renewal
                // can therefore prune old versions without leaving a deployed virtual host pointing
                // at a missing PEM file.
                await WriteAtomicallyAsync(Path.Combine(certificateRoot, "nginx-fullchain.pem"), material.CertificatePem, cancellationToken);
                await WriteAtomicallyAsync(Path.Combine(certificateRoot, "nginx-private.key"), material.PrivateKeyPem, cancellationToken);
                await WriteAtomicallyAsync(Path.Combine(certificateRoot, "current.json"), JsonSerializer.Serialize(metadata, Json), cancellationToken);
            }, cancellationToken);
            PruneOldVersions(certificateRoot, version);
        }
        finally { _gate.Release(); }
    }

    public async Task<StoredCertificate?> GetAsync(Guid certificateId, CancellationToken cancellationToken)
    {
        if (_metadata.UsesSqlite) return await _metadata.GetAsync(certificateId, cancellationToken);
        return await ReadMaterialIndexAsync(certificateId, cancellationToken);
    }

    internal async Task<bool> MatchesMaterialIndexAsync(StoredCertificate current, CancellationToken ct) =>
        await ReadMaterialIndexAsync(current.Id, ct) is { } index && index.Id == current.Id && index.Version == current.Version
        && string.Equals(index.FingerprintSha256, current.FingerprintSha256, StringComparison.OrdinalIgnoreCase);

    internal async Task StageKestrelRecoveryAsync(Guid certificateId, Guid operationId, string pem, string key, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            EnsureSafeCertificateRoot(certificateId);
            var versions = Path.Combine(CertificateRoot(certificateId), "versions");
            var target = Path.Combine(versions, operationId.ToString("N"));
            if (IsSymbolicLink(target)) throw new CertificateOperationException("certificate.unsafe_path");
            if (Directory.Exists(target))
            {
                if (!await KestrelRecoveryChainMatchesAsync(certificateId, operationId, PemHash(pem), ct))
                    throw new CertificateOperationException("certificate.recovery_material_changed");
                return;
            }
            var stage = Path.Combine(versions, "." + Guid.NewGuid().ToString("N") + ".tmp");
            CreateProtectedDirectory(stage);
            try
            {
                await WriteProtectedAsync(Path.Combine(stage, "fullchain.pem"), pem, ct);
                await WriteProtectedAsync(Path.Combine(stage, "private.key"), key, ct);
                Directory.Move(stage, target);
            }
            finally { if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true); }
        }
        finally { _gate.Release(); }
    }

    internal async Task<bool> KestrelRecoveryChainMatchesAsync(Guid certificateId, Guid operationId, string hash, CancellationToken ct)
    {
        if (!IsSafeCertificateRoot(certificateId)) return false;
        var directory = Path.Combine(CertificateRoot(certificateId), "versions", operationId.ToString("N"));
        var chain = Path.Combine(directory, "fullchain.pem");
        if (IsSymbolicLink(directory) || IsSymbolicLink(chain)) return false;
        try
        {
            return new FileInfo(chain) is { Exists: true, Length: > 0 and <= 1048576 }
                && Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(chain, ct))) == hash;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static string PemHash(string pem) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(pem)));

    private async Task<StoredCertificate?> ReadMaterialIndexAsync(Guid certificateId, CancellationToken cancellationToken)
    {
        if (!IsSafeCertificateRoot(certificateId)) return null;
        var path = Path.Combine(CertificateRoot(certificateId), "current.json");
        if (!File.Exists(path)) return null;
        try
        {
            if (IsSymbolicLink(path) || new FileInfo(path).Length > 1048576) return null;
            await using var stream = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<StoredCertificate>(stream, Json, cancellationToken);
        }
        catch (JsonException) { return null; }
        catch (IOException) { return null; }
    }

    public async Task<IReadOnlyList<StoredCertificate>> ListAsync(CancellationToken cancellationToken)
    {
        if (_metadata.UsesSqlite) return await _metadata.ListAsync(cancellationToken);
        if (!Directory.Exists(_root)) return [];
        var results = new List<StoredCertificate>();
        foreach (var directory in Directory.EnumerateDirectories(_root))
        {
            if (!Guid.TryParse(Path.GetFileName(directory), out var id)) continue;
            if (await GetAsync(id, cancellationToken) is { } certificate) results.Add(certificate);
        }
        return results.OrderBy(item => item.PrimaryDomain, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public async Task<X509Certificate2?> LoadRenewalMaterialAsync(StoredCertificate expected, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (expected.Kind != CertificateKind.Acme || expected.Status == CertificateStatus.Revoked ||
            string.IsNullOrWhiteSpace(expected.ContactEmail) || string.IsNullOrWhiteSpace(expected.FingerprintSha256))
            return null;
        X509Certificate2? certificate = null;
        try
        {
            var current = await ReadMaterialIndexAsync(expected.Id, cancellationToken);
            if (current == null || !current.MatchesRenewal(expected)) return null;

            certificate = await LoadVersionAsync(expected.Id, expected.Version, cancellationToken);
            if (certificate == null) return null;
            var fingerprint = FormatSha256Fingerprint(certificate.RawData);
            // Both the requested and current records must already identify the same ACME version.
            if (!certificate.HasPrivateKey ||
                !string.Equals(fingerprint, expected.FingerprintSha256, StringComparison.OrdinalIgnoreCase))
                return null;
            var result = certificate;
            certificate = null;
            return result;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException)
        {
            return null;
        }
        finally { certificate?.Dispose(); }
    }

    public async Task<X509Certificate2?> LoadCurrentAsync(Guid certificateId, CancellationToken cancellationToken)
    {
        var metadata = await GetAsync(certificateId, cancellationToken);
        if (metadata is null) return null;
        return await LoadVersionAsync(certificateId, metadata.Version, cancellationToken);
    }

    public Task<X509Certificate2?> LoadVersionAsync(Guid certificateId, string version, CancellationToken cancellationToken)
        => Task.FromResult(LoadVersion<X509Certificate2>(certificateId, version, static (leaf, _) => leaf));

    public Task<SslStreamCertificateContext?> LoadKestrelVersionAsync(Guid certificateId, string version, CancellationToken cancellationToken,
        string? expectedChainSha256 = null)
        => Task.FromResult(LoadVersion<SslStreamCertificateContext>(certificateId, version, static (leaf, pem) =>
        {
            var chain = new X509Certificate2Collection();
            try
            {
                chain.ImportFromPem(pem);
                if (!OperatingSystem.IsWindows())
                    return SslStreamCertificateContext.Create(leaf, chain, offline: true);

                // Schannel cannot complete a server handshake with the ephemeral key
                // returned by CreateFromPem. Keep a temporary per-identity container
                // for exactly the lifetime of the context's target certificate.
                using (leaf)
                {
                    var pfx = leaf.Export(X509ContentType.Pkcs12);
                    try
                    {
                        var server = X509CertificateLoader.LoadPkcs12(pfx, null, X509KeyStorageFlags.UserKeySet);
                        try { return SslStreamCertificateContext.Create(server, chain, offline: true); }
                        catch { server.Dispose(); throw; }
                    }
                    finally { CryptographicOperations.ZeroMemory(pfx); }
                }
            }
            finally
            {
                foreach (var certificate in chain) certificate.Dispose();
            }
        }, expectedChainSha256));

    private T? LoadVersion<T>(Guid certificateId, string version, Func<X509Certificate2, string, T> load, string? expectedChainSha256 = null) where T : class
    {
        if (string.IsNullOrWhiteSpace(version) || version.Length != 32 || !version.All(Uri.IsHexDigit))
            return null;
        if (!IsSafeCertificateRoot(certificateId)) return null;
        var versionRoot = Path.Combine(CertificateRoot(certificateId), "versions", version);
        var certificate = Path.Combine(versionRoot, "fullchain.pem");
        var privateKey = Path.Combine(versionRoot, "private.key");
        if (!File.Exists(certificate) || !File.Exists(privateKey) || IsSymbolicLink(versionRoot)
            || IsSymbolicLink(certificate) || IsSymbolicLink(privateKey)) return null;
        X509Certificate2? leaf = null;
        try
        {
            if (new FileInfo(privateKey).Length is not (> 0 and <= 1048576) ||
                new FileInfo(certificate).Length is not (> 0 and <= 1048576)) return null;
            string pem;
            if (expectedChainSha256 is null) pem = File.ReadAllText(certificate);
            else
            {
                var chain = File.ReadAllBytes(certificate);
                if (Convert.ToHexString(SHA256.HashData(chain)) != expectedChainSha256) return null;
                pem = System.Text.Encoding.UTF8.GetString(chain);
            }
            leaf = X509Certificate2.CreateFromPem(pem, File.ReadAllText(privateKey));
            return load(leaf, pem);
        }
        catch (CryptographicException) { leaf?.Dispose(); return null; }
        catch (Exception error) when (expectedChainSha256 is not null && error is (IOException or UnauthorizedAccessException))
        { leaf?.Dispose(); return null; }
    }

    public async Task<(string FullChainPath, string PrivateKeyPath)?> GetNginxPathsAsync(Guid certificateId, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var record = await GetAsync(certificateId, cancellationToken);
            if (record is null || record.Id != certificateId || CertificateUsagePolicy.Problem(record, DateTimeOffset.UtcNow) is not null
                || !Guid.TryParseExact(record.Version, "N", out var version) || version == Guid.Empty
                || await ReadMaterialIndexAsync(certificateId, cancellationToken) is not { } index
                || index.Id != certificateId || index.Version != record.Version || index.Kind != record.Kind
                || index.Status != record.Status || index.FingerprintSha256 != record.FingerprintSha256
                || index.Domains is null || record.Domains is null || !index.Domains.SequenceEqual(record.Domains, StringComparer.OrdinalIgnoreCase))
                return null;

            // A second valid pair at the same paths can pass nginx -t. Match the deployed
            // chain to the version directory and verify its leaf and key against the index.
            var root = CertificateRoot(certificateId);
            var directory = Path.Combine(root, "versions", record.Version);
            RequireRealDirectory(directory);
            var fullChain = Path.Combine(root, "nginx-fullchain.pem");
            var privateKey = Path.Combine(root, "nginx-private.key");
            var chain = ReadBoundedFile(fullChain, 1048576);
            if (!chain.AsSpan().SequenceEqual(ReadBoundedFile(Path.Combine(directory, "fullchain.pem"), 1048576)))
                return null;
            var pem = ReadBoundedFile(privateKey, 16384);
            try { VerifyPair(record, chain, pem); }
            finally { CryptographicOperations.ZeroMemory(pem); }
            return (fullChain, privateKey);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException
            or ArgumentException or CryptographicException or FormatException)
        {
            return null;
        }
        finally { _gate.Release(); }
    }

    public async Task<bool> TryUpdateRenewalWindowAsync(StoredCertificate expected, AcmeRenewalWindow? window, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            // A manual replacement may have finished while the CA was answering the ARI query.
            var current = await GetAsync(expected.Id, cancellationToken);
            if (current == null || !current.MatchesScan(expected))
                return false;
            if (current.RenewalWindowStart == window?.Start && current.RenewalWindowEnd == window?.End) return true;
            EnsureSafeCertificateRoot(expected.Id);
            var updated = current with { RenewalWindowStart = window?.Start, RenewalWindowEnd = window?.End, UpdatedAt = DateTimeOffset.UtcNow };
            await _metadata.SaveAsync(updated, () => WriteAtomicallyAsync(Path.Combine(CertificateRoot(expected.Id), "current.json"),
                JsonSerializer.Serialize(updated, Json), cancellationToken), cancellationToken);
            return true;
        }
        finally { _gate.Release(); }
    }

    public async Task UpdateRenewalOutcomeAsync(Guid certificateId, DateTimeOffset? renewedAt, string? problemCode, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            EnsureSafeCertificateRoot(certificateId);
            var current = await GetAsync(certificateId, cancellationToken);
            if (current is null) return;
            var updated = current with
            {
                LastRenewalAt = renewedAt ?? current.LastRenewalAt,
                LastRenewalProblemCode = problemCode,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            await _metadata.SaveAsync(updated, () => WriteAtomicallyAsync(Path.Combine(CertificateRoot(certificateId), "current.json"),
                JsonSerializer.Serialize(updated, Json), cancellationToken), cancellationToken);
        }
        finally { _gate.Release(); }
    }

    public async Task UpdateStatusAsync(Guid certificateId, CertificateStatus status, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            EnsureSafeCertificateRoot(certificateId);
            var current = await GetAsync(certificateId, cancellationToken);
            if (current is null) return;
            var updated = current with { Status = status, UpdatedAt = DateTimeOffset.UtcNow };
            await _metadata.SaveAsync(updated, () => WriteAtomicallyAsync(Path.Combine(CertificateRoot(certificateId), "current.json"),
                JsonSerializer.Serialize(updated, Json), cancellationToken), cancellationToken);
        }
        finally { _gate.Release(); }
    }

    private string CertificateRoot(Guid id) => Path.Combine(_root, id.ToString("D"));

    private static string FormatSha256Fingerprint(byte[] rawCertificate)
        => string.Join(':', Convert.ToHexString(SHA256.HashData(rawCertificate)).Chunk(2).Select(part => new string(part)));

    private void EnsureSafeCertificateRoot(Guid id)
    {
        if (!IsSafeCertificateRoot(id)) throw new CertificateOperationException("certificate.unsafe_path");
    }

    private bool IsSafeCertificateRoot(Guid id)
    {
        try
        {
            var certificateRoot = CertificateRoot(id);
            var versionsRoot = Path.Combine(certificateRoot, "versions");
            return !IsSymbolicLink(certificateRoot) && !IsSymbolicLink(versionsRoot);
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static bool IsSymbolicLink(string path)
        => (Directory.Exists(path) || File.Exists(path)) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);

    private void PruneOldVersions(string certificateRoot, string currentVersion)
    {
        try
        {
            var versionsRoot = Path.Combine(certificateRoot, "versions");
            var history = Directory.EnumerateDirectories(versionsRoot)
                .Where(path => !Path.GetFileName(path).Equals(currentVersion, StringComparison.Ordinal))
                .Take(129).ToArray();
            if (history.Length < _versionRetention || history.Length > 128) return;
            var keep = _versionRetention - 1;
            foreach (var path in history.OrderByDescending(Directory.GetCreationTimeUtc))
            {
                var plan = new MaterialRemoval(_root);
                try { plan.AddVersion(path); }
                catch (Exception ex) when (UnverifiedMaterial(ex))
                {
                    // Foreign directories and incomplete versions never consume a rollback slot.
                    continue;
                }
                if (keep > 0) keep--;
                else plan.Remove();
            }
        }
        catch (Exception ex) when (UnverifiedMaterial(ex))
        {
            // Leave uncertain versions in place without invalidating the newly selected version.
        }
    }

    internal static string ResolveRoot(string? configured) =>
        Path.GetFullPath(configured ?? (OperatingSystem.IsWindows()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "RelaxKonOS", "certificates")
        : "/var/lib/relaxkonos/certificates"));

    private static void CreateProtectedDirectory(string path)
    {
        Directory.CreateDirectory(path);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static async Task WriteProtectedAsync(string path, string content, CancellationToken cancellationToken)
    {
        await File.WriteAllTextAsync(path, content, cancellationToken);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    private static async Task WriteAtomicallyAsync(string path, string content, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(path)!;
        CreateProtectedDirectory(directory);
        var temporary = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await WriteProtectedAsync(temporary, content, cancellationToken);
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
