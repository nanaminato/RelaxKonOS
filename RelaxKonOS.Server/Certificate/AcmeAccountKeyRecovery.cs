using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.ServerModule.Certificates.Contracts;

namespace RelaxKonOS.Server.Certificate;

internal sealed partial class FileCertificateStore
{
    // The caller owns the offline module lock. Only the configured directory and a
    // locally witnessed public key can select the account. No CA requests or registration.
    [SupportedOSPlatform("linux")]
    internal async Task<byte[]?> RecoverAccountKeyAsync(Guid host, Uri directory, string database,
        byte[] key, ReadOnlyMemory<byte> bundle)
    {
        if (directory.Scheme != Uri.UriSchemeHttps || directory.UserInfo.Length != 0 || directory.Fragment.Length != 0)
            throw new InvalidDataException();
        var id = AcmeAccountPublicKey.AccountId(directory);
        var target = AcmeAccountPublicKey.KeyPath(_root, directory);
        var parent = Path.GetDirectoryName(target)!;
        var files = new PinnedDirectoryReader([_root]);
        var stamp = files.IdentifyDirectory(parent);
        var ledger = new PinnedDirectoryReader([Path.GetDirectoryName(database)!]);
        var dbStamp = ledger.IdentifySharedFile(database);
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString());
        connection.Open();
        using var query = connection.CreateCommand();
        query.CommandText = """
            SELECT account_url, contact_email, key_reference, revision
            FROM acme_account_records
            WHERE account_id=$id AND directory_url=$directory AND revision > 0
              AND NOT EXISTS(SELECT 1 FROM certificate_operations WHERE completed_at IS NULL)
            """;
        query.Parameters.AddWithValue("$id", id);
        query.Parameters.AddWithValue("$directory", directory.AbsoluteUri);
        using var reader = query.ExecuteReader();
        if (!reader.Read()) throw new InvalidDataException();
        var account = reader.GetString(0);
        var contact = reader.GetString(1);
        var fingerprint = reader.GetString(2);
        var revision = reader.GetInt64(3);
        if (!Uri.TryCreate(account, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps ||
            url.UserInfo.Length != 0 || url.Fragment.Length != 0 || string.IsNullOrWhiteSpace(contact) ||
            fingerprint.Length != 64 || !fingerprint.All(char.IsAsciiHexDigitUpper))
            throw new InvalidDataException();

        var binding = JsonSerializer.SerializeToUtf8Bytes(new { directory = directory.AbsoluteUri, account, contact, fingerprint });
        var domain = "certificates/acme-account/" + Convert.ToHexString(SHA256.HashData(binding));
        var hostId = host.ToString("D");
        var subject = Guid.ParseExact(id, "N");
        byte[] pem;
        if (bundle.IsEmpty)
        {
            var source = await files.ReadPinnedAsync(target, 16384, default);
            if (!MemoryMarshal.TryGetArray(source.Bytes, out var segment) || segment.Array == null ||
                segment.Array.Length != source.Bytes.Length) throw new InvalidDataException();
            pem = segment.Array;
            try
            {
                if (files.Identify(target) != source.PathStamp || File.GetUnixFileMode(target) != KeyMode)
                    throw new InvalidDataException();
            }
            catch { CryptographicOperations.ZeroMemory(pem); throw; }
        }
        else
        {
            if (Path.Exists(target) || new FileInfo(target).LinkTarget != null) throw new InvalidDataException();
            var envelope = EncryptedBusinessStateVault.Decode(bundle.Span);
            if (envelope.Manifest?.RevocationWatermark != revision) throw new InvalidDataException();
            pem = EncryptedBusinessStateVault.Restore<byte[]>(envelope, domain, hostId, subject, revision, key).Value
                ?? throw new InvalidDataException();
        }

        try
        {
            if (pem.Length is 0 or > 16384) throw new InvalidDataException();
            var chars = Encoding.UTF8.GetChars(pem);
            try
            {
                if (AcmeAccountPublicKey.FromPem(chars).Sha256 != fingerprint) throw new InvalidDataException();
            }
            finally { CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(chars.AsSpan())); }
            if (files.IdentifyDirectory(parent) != stamp || ledger.IdentifySharedFile(database) != dbStamp)
                throw new InvalidDataException();
            if (bundle.IsEmpty)
                return EncryptedBusinessStateVault.Encode(EncryptedBusinessStateVault.Export(domain, hostId, subject, revision, key, pem));
            PublishMissingKey(target, pem);
            return null;
        }
        finally { CryptographicOperations.ZeroMemory(pem); }
    }
}
