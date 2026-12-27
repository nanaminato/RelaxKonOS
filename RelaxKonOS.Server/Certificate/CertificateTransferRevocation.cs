using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Server.Stateless;

namespace RelaxKonOS.Server.Certificate;

internal sealed partial class FileCertificateStore
{
    private sealed record RevocationNotice(Guid OperationId, long SourceRevision);

    // The caller holds offline ownership. Pins identify the original transfer, not a newer
    // certificate with the same DNS names. Neither operation needs the certificate private key.
    internal async Task<byte[]?> TransferRevocationAsync(CertificateTransfer pins, Guid host, string database,
        byte[] key, ReadOnlyMemory<byte> bundle)
    {
        var exporting = bundle.IsEmpty;
        if (host != (exporting ? pins.Source : pins.Target) || pins.Source == pins.Target ||
            EncryptedBusinessStateVault.KeyFingerprint(key) != pins.KeyFingerprint) throw new InvalidDataException();
        var domain = FormattableString.Invariant(
            $"certificates/revocation/{pins.Target:D}/{pins.Version}/{pins.Revision}/{pins.Leaf}/{pins.Chain}");
        var source = pins.Source.ToString("D");
        if (!exporting)
        {
            var envelope = EncryptedBusinessStateVault.Decode(bundle.Span);
            var notice = EncryptedBusinessStateVault.Restore<RevocationNotice>(envelope, domain, source, pins.Id,
                pins.Revision, key).Value;
            if (notice == null || notice.OperationId == Guid.Empty || notice.SourceRevision <= pins.Revision ||
                notice.SourceRevision != envelope.Manifest.RevocationWatermark) throw new InvalidDataException();
        }

        RequireRealDirectory(Path.GetDirectoryName(database)!);
        RequireRealDirectory(_root);
        RequirePrivateTransferPath(new DirectoryInfo(_root));
        if (new FileInfo(database) is not { Exists: true, LinkTarget: null }) throw new InvalidDataException();
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = database, Mode = exporting ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWrite, Pooling = false
        }.ToString());
        connection.Open();
        using var transaction = connection.BeginTransaction(deferred: exporting);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {CertificateMetadataRepository.Columns}, revision FROM certificate_records
            WHERE certificate_id=$id AND revision > 0
              AND NOT EXISTS(SELECT 1 FROM certificate_operations WHERE completed_at IS NULL)
            """;
        command.Parameters.AddWithValue("$id", pins.Id.ToString("D"));
        StoredCertificate record;
        long revision;
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read()) throw new InvalidDataException();
            record = CertificateMetadataRepository.Read(reader);
            revision = reader.GetInt64(reader.GetOrdinal("revision"));
        }

        if (record.Id != pins.Id || !Guid.TryParseExact(record.Version, "N", out var version) ||
            version == Guid.Empty || version.ToString("N") != record.Version) throw new InvalidDataException();
        var root = CertificateRoot(record.Id);
        var directory = Path.Combine(root, "versions", record.Version);
        RequireRealDirectory(directory);
        var chain = ReadBoundedFile(Path.Combine(directory, "fullchain.pem"), 1048576);
        using var leaf = X509Certificate2.CreateFromPem(System.Text.Encoding.UTF8.GetString(chain));
        if (Convert.ToHexString(SHA256.HashData(chain)) != pins.Chain ||
            leaf.GetCertHashString(HashAlgorithmName.SHA256) != pins.Leaf ||
            FormatSha256Fingerprint(leaf.RawData) != record.FingerprintSha256) throw new InvalidDataException();

        if (exporting)
        {
            if (record.Kind != CertificateKind.Acme || record.Version != pins.Version ||
                record.Status != CertificateStatus.Revoked || revision <= pins.Revision ||
                await ReadMaterialIndexAsync(record.Id, default) is not { } index ||
                JsonSerializer.Serialize(record, Json) != JsonSerializer.Serialize(index, Json)) throw new InvalidDataException();
            command.CommandText = """
                SELECT operation_id FROM certificate_operations
                WHERE certificate_id=$id AND kind='revoke' AND state='Succeeded'
                  AND stage='succeeded' AND problem_code='' AND completed_at IS NOT NULL
                ORDER BY completed_at DESC LIMIT 1
                """;
            if (command.ExecuteScalar() is not string operation || !Guid.TryParse(operation, out var id) || id == Guid.Empty)
                throw new InvalidDataException();
            return EncryptedBusinessStateVault.Encode(EncryptedBusinessStateVault.Export(domain, source, pins.Id,
                revision, key, new RevocationNotice(id, revision)));
        }

        if (record.Kind != CertificateKind.Imported ||
            record.Status is not (CertificateStatus.Active or CertificateStatus.Expired or CertificateStatus.Revoked))
            throw new InvalidDataException();
        command.CommandText = """
            SELECT count(*) FROM certificate_transfer_receipts
            WHERE certificate_id=$id AND fingerprint=$leaf AND source_host=$host
              AND source_version=$version AND source_revision=$revision AND chain_hash=$chain
            """;
        command.Parameters.AddWithValue("$leaf", record.FingerprintSha256);
        command.Parameters.AddWithValue("$host", source);
        command.Parameters.AddWithValue("$version", pins.Version);
        command.Parameters.AddWithValue("$revision", pins.Revision);
        command.Parameters.AddWithValue("$chain", pins.Chain);
        if ((long)command.ExecuteScalar()! != 1) throw new InvalidDataException();

        if (record.Status != CertificateStatus.Revoked)
        {
            record = record with { Status = CertificateStatus.Revoked, UpdatedAt = DateTimeOffset.UtcNow };
            command.CommandText = """
                UPDATE certificate_records SET status='Revoked', revision=revision+1, updated_at=$now
                WHERE certificate_id=$id AND revision=$current AND kind='Imported' AND fingerprint_sha256=$leaf
                """;
            command.Parameters.AddWithValue("$now", record.UpdatedAt.ToString("O"));
            command.Parameters.AddWithValue("$current", revision);
            if (command.ExecuteNonQuery() != 1) throw new InvalidDataException();
        }
        command.Parameters.Clear();
        CertificateDeploymentRepository.PrepareKestrelRemoval(command, pins.Id);
        command.ExecuteNonQuery();
        transaction.Commit();

        // SQLite is authoritative. Reapplying the same notice repairs the redundant index
        // if the process exited after commit, without incrementing the revision again.
        await WriteAtomicallyAsync(Path.Combine(root, "current.json"), JsonSerializer.Serialize(record, Json), default);
        return null;
    }
}
