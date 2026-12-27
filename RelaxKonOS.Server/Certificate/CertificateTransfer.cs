using System.Globalization;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Server.Stateless;

namespace RelaxKonOS.Server.Certificate;

// Operator pins come from the live source inventory, not from the file being imported.
internal sealed record CertificateTransfer(Guid Source, Guid Target, Guid Id, string Version,
    long Revision, string Leaf, string Chain, string KeyFingerprint)
{
    internal string Domain => $"certificates/transfer/{Target:D}/{Version}/{Leaf}/{Chain}";

    internal static CertificateTransfer? Parse(string[] args)
    {
        static bool Hash(string value) => value.Length == 64 && value.All(char.IsAsciiHexDigitUpper);
        static bool Identity(string value, out Guid id) => Guid.TryParseExact(value, "D", out id) && id != Guid.Empty;
        if (args is not ["certificate-transfer", "export" or "import" or "export-revocation" or "import-revocation", var source, var target,
                var id, var version, var revision, var leaf, var chain, var fingerprint] ||
            !Identity(source, out var from) || !Identity(target, out var to) || from == to ||
            !Identity(id, out var certificate) || !Guid.TryParseExact(version, "N", out var v) ||
            v == Guid.Empty || v.ToString("N") != version ||
            !long.TryParse(revision, NumberStyles.None, CultureInfo.InvariantCulture, out var r) || r <= 0 ||
            !Hash(leaf) || !Hash(chain) || !Hash(fingerprint)) return null;
        return new(from, to, certificate, version, r, leaf, chain, fingerprint);
    }
}

internal sealed partial class FileCertificateStore
{
    private sealed record TransferMaterial(byte[] Chain, byte[] Key, CertificateChallengeType Challenge, string[] Domains);

    // Core and both offline workers must be excluded by host.lock for this entire operation.
    internal async Task<byte[]?> TransferAsync(CertificateTransfer pins, Guid host, string database, byte[] key,
        ReadOnlyMemory<byte> bundle)
    {
        if (host != (bundle.IsEmpty ? pins.Source : pins.Target) || pins.Source == pins.Target ||
            EncryptedBusinessStateVault.KeyFingerprint(key) != pins.KeyFingerprint) throw new InvalidDataException();
        RequireRealDirectory(_root);
        RequirePrivateTransferPath(new DirectoryInfo(_root));
        if (bundle.IsEmpty)
        {
            var (record, revision, chain, directory) = await ReadActiveMaterialAsync(pins.Id, database);
            if (record.Kind is not (CertificateKind.Acme or CertificateKind.SelfSigned) ||
                record.Version != pins.Version || revision != pins.Revision) throw new InvalidDataException();
            var path = Path.Combine(directory, "private.key");
            RequirePrivateTransferPath(new FileInfo(path));
            var pem = ReadBoundedFile(path, 16384);
            try
            {
                VerifyPair(record, chain, pem);
                var payload = new TransferMaterial(chain, pem, record.ChallengeType, record.Domains.ToArray());
                var checkedLeaf = InspectTransfer(pins, payload);
                if (checkedLeaf.KeyAlgorithm != record.KeyAlgorithm || checkedLeaf.PrimaryDomain != record.PrimaryDomain)
                    throw new InvalidDataException();
                return EncryptedBusinessStateVault.Encode(EncryptedBusinessStateVault.Export(
                    pins.Domain, host.ToString("D"), pins.Id, revision, key, payload));
            }
            finally { CryptographicOperations.ZeroMemory(pem); }
        }

        var envelope = EncryptedBusinessStateVault.Decode(bundle.Span);
        if (envelope.Manifest?.RevocationWatermark != pins.Revision) throw new InvalidDataException();
        var restored = EncryptedBusinessStateVault.Restore<TransferMaterial>(envelope, pins.Domain,
            pins.Source.ToString("D"), pins.Id, pins.Revision, key).Value ?? throw new InvalidDataException();
        try
        {
            var age = DateTimeOffset.UtcNow - envelope.Manifest.CreatedAtUtc;
            if (age < TimeSpan.FromMinutes(-1) || age > TimeSpan.FromMinutes(15)) throw new InvalidDataException();
            var imported = InspectTransfer(pins, restored);
            await PublishTransferAsync(database, pins, imported, restored);
            return null;
        }
        finally { CryptographicOperations.ZeroMemory(restored.Key); }
    }

    private static void RequirePrivateTransferPath(FileSystemInfo path)
    {
        if (!path.Exists || path.LinkTarget != null) throw new InvalidDataException();
        if (!OperatingSystem.IsWindows())
        {
            var expected = path is DirectoryInfo ? KeyMode | UnixFileMode.UserExecute : KeyMode;
            if (File.GetUnixFileMode(path.FullName) != expected) throw new InvalidDataException();
            return;
        }

        var acl = path is DirectoryInfo dir ? (FileSystemSecurity)dir.GetAccessControl() : ((FileInfo)path).GetAccessControl();
        var allowed = new HashSet<string>
        {
            "S-1-5-18", "S-1-5-32-544",
            new NTAccount("NT SERVICE", "RelaxKonOSServer").Translate(typeof(SecurityIdentifier)).Value,
            new NTAccount("NT SERVICE", "RelaxKonOSCertificateRenewal").Translate(typeof(SecurityIdentifier)).Value
        };
        var rules = acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToArray();
        if (rules.Length == 0 || rules.Any(rule => rule.AccessControlType == AccessControlType.Allow &&
            !allowed.Contains(rule.IdentityReference.Value))) throw new InvalidDataException();
    }

    private static StoredCertificate InspectTransfer(CertificateTransfer pins, TransferMaterial payload)
    {
        if (payload.Chain is not { Length: > 0 and <= 1048576 } || payload.Key is not { Length: > 0 and <= 16384 } ||
            payload.Domains is not { Length: > 0 and <= 100 } || !Enum.IsDefined(payload.Challenge) ||
            Convert.ToHexString(SHA256.HashData(payload.Chain)) != pins.Chain) throw new InvalidDataException();
        // Only PEM certificate blocks may be copied to public chain files.
        var text = new UTF8Encoding(false, true).GetString(payload.Chain).AsSpan().Trim();
        var count = 0;
        while (!text.IsEmpty)
        {
            var block = PemEncoding.Find(text);
            if (++count > 16 || block.Location.Start.Value != 0 || !text[block.Label].SequenceEqual("CERTIFICATE"))
                throw new InvalidDataException();
            using var parsed = X509Certificate2.CreateFromPem(text[block.Location]);
            text = text[block.Location.End..].Trim();
        }

        using var leaf = X509Certificate2.CreateFromPem(Encoding.UTF8.GetString(payload.Chain));
        var san = leaf.Extensions.OfType<X509SubjectAlternativeNameExtension>().Single();
        var names = san.EnumerateDnsNames().Concat(san.EnumerateIPAddresses().Select(ip => ip.ToString()))
            .Select(CertificateUsagePolicy.NormalizeName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var domains = payload.Domains.Select(d => CertificateUsagePolicy.NormalizeName(d)
            ?? throw new InvalidDataException()).ToArray();
        var now = DateTimeOffset.UtcNow;
        if (!names.SetEquals(domains) || names.Count != domains.Length ||
            leaf.GetCertHashString(HashAlgorithmName.SHA256) != pins.Leaf ||
            leaf.NotBefore.ToUniversalTime() > now.UtcDateTime || leaf.NotAfter.ToUniversalTime() <= now.UtcDateTime ||
            leaf.Extensions.OfType<X509BasicConstraintsExtension>().Any(e => e.CertificateAuthority) ||
            leaf.Extensions.OfType<X509KeyUsageExtension>().Any(e => e.KeyUsages.HasFlag(X509KeyUsageFlags.KeyCertSign)) ||
            leaf.Extensions.OfType<X509EnhancedKeyUsageExtension>().Any(e =>
                !e.EnhancedKeyUsages.Cast<Oid>().Any(o => o.Value == "1.3.6.1.5.5.7.3.1")))
            throw new InvalidDataException();
        using var rsa = leaf.GetRSAPublicKey();
        using var ec = leaf.GetECDsaPublicKey();
        var algorithm = rsa?.KeySize == 2048 ? CertificateKeyAlgorithm.Rsa2048 :
            ec?.ExportParameters(false).Curve.Oid.Value == ECCurve.NamedCurves.nistP256.Oid.Value
                ? CertificateKeyAlgorithm.EcdsaP256 : throw new InvalidDataException();
        var record = new StoredCertificate(pins.Id, Guid.NewGuid().ToString("N"), domains[0], domains,
            payload.Challenge, algorithm, leaf.Issuer, leaf.SerialNumber, leaf.Thumbprint,
            leaf.NotBefore.ToUniversalTime(), leaf.NotAfter.ToUniversalTime(), CertificateStatus.Active,
            now, now, null, null, null, null, null, CertificateKind.Imported, FormatSha256Fingerprint(leaf.RawData));
        VerifyPair(record, payload.Chain, payload.Key);
        return record;
    }

    private async Task PublishTransferAsync(string database, CertificateTransfer pins, StoredCertificate record,
        TransferMaterial payload)
    {
        RequireRealDirectory(Path.GetDirectoryName(database)!);
        var target = CertificateRoot(record.Id);
        if (new FileInfo(database) is not { Exists: true, LinkTarget: null } ||
            Path.Exists(target) || new DirectoryInfo(target).LinkTarget != null) throw new InvalidDataException();
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = database, Mode = SqliteOpenMode.ReadWrite, Pooling = false
        }.ToString());
        connection.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT EXISTS(SELECT 1 FROM certificate_records WHERE certificate_id=$id OR fingerprint_sha256=$fingerprint)
                OR EXISTS(SELECT 1 FROM certificate_operations WHERE completed_at IS NULL OR certificate_id=$id)
                OR EXISTS(SELECT 1 FROM certificate_deployment_records WHERE certificate_id=$id);
            """;
        command.Parameters.AddWithValue("$id", pins.Id.ToString("D"));
        command.Parameters.AddWithValue("$fingerprint", record.FingerprintSha256!);
        if ((long)command.ExecuteScalar()! != 0) throw new InvalidDataException();
        // Keep the receipt beyond deletion of the imported leaf. Neither a second export
        // of the same ID nor a renamed copy of the same leaf may reactivate it.
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS certificate_transfer_receipts (
                certificate_id TEXT NOT NULL PRIMARY KEY, fingerprint TEXT NOT NULL UNIQUE,
                source_host TEXT NOT NULL, source_version TEXT NOT NULL, source_revision INTEGER NOT NULL,
                chain_hash TEXT NOT NULL, imported_at TEXT NOT NULL);
            INSERT INTO certificate_transfer_receipts
                (certificate_id,fingerprint,source_host,source_version,source_revision,chain_hash,imported_at)
                VALUES($id,$fingerprint,$host,$version,$revision,$chain,$now);
            """;
        command.Parameters.AddWithValue("$host", pins.Source.ToString("D"));
        command.Parameters.AddWithValue("$version", pins.Version);
        command.Parameters.AddWithValue("$revision", pins.Revision);
        command.Parameters.AddWithValue("$chain", pins.Chain);
        command.Parameters.AddWithValue("$now", record.CreatedAt.ToString("O"));
        if (command.ExecuteNonQuery() != 1) throw new InvalidDataException();
        command.Parameters.Clear();
        CertificateMetadataRepository.PrepareWrite(command, record, insertOnly: true);
        if (command.ExecuteNonQuery() != 1) throw new InvalidDataException();

        // A crash before commit must not make GetAsync's file fallback discover an import.
        // Publish the redundant current.json only after the committed row has complete material.
        var stage = Path.Combine(_root, "." + Guid.NewGuid().ToString("N") + ".tmp");
        CreateProtectedDirectory(stage);
        try
        {
            var versions = Path.Combine(stage, "versions");
            var version = Path.Combine(versions, record.Version);
            CreateProtectedDirectory(versions);
            CreateProtectedDirectory(version);
            await WriteNewAsync(Path.Combine(version, "certificate.pem"), payload.Chain);
            await WriteNewAsync(Path.Combine(version, "fullchain.pem"), payload.Chain);
            await WriteNewAsync(Path.Combine(version, "private.key"), payload.Key);
            await WriteNewAsync(Path.Combine(stage, "nginx-fullchain.pem"), payload.Chain);
            await WriteNewAsync(Path.Combine(stage, "nginx-private.key"), payload.Key);
            await WriteNewAsync(Path.Combine(stage, "pending.json"), JsonSerializer.SerializeToUtf8Bytes(record, Json));
            Directory.Move(stage, target);
            transaction.Commit();
            File.Move(Path.Combine(target, "pending.json"), Path.Combine(target, "current.json"));
        }
        finally { if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true); }

        static async Task WriteNewAsync(string path, byte[] data)
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = KeyMode;
            using (var stream = new FileStream(path, options))
            {
                await stream.WriteAsync(data);
                stream.Flush(flushToDisk: true);
            }
            RequirePrivateTransferPath(new FileInfo(path));
        }
    }
}
