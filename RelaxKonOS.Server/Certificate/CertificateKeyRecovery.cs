using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Server.Stateless;

namespace RelaxKonOS.Server.Certificate;

internal sealed partial class FileCertificateStore
{
    private const UnixFileMode KeyMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    // host.lock is held throughout. SQLite and the file index must independently identify
    // the same active version. Never use GetAsync's index fallback to authorize key repair.
    [SupportedOSPlatform("linux")]
    internal async Task<byte[]?> RecoverKeyAsync(Guid host, Guid id, string database, byte[] key,
        ReadOnlyMemory<byte> bundle, bool nginx)
    {
        var (record, revision, chain, directory) = await ReadActiveMaterialAsync(id, database);
        var root = CertificateRoot(id);
        if (nginx && !chain.AsSpan().SequenceEqual(ReadBoundedFile(Path.Combine(root, "nginx-fullchain.pem"), 1048576)))
            throw new InvalidDataException();
        var target = nginx ? Path.Combine(root, "nginx-private.key") : Path.Combine(directory, "private.key");
        var domain = $"certificates/key/{record.Version}/{Convert.ToHexString(SHA256.HashData(chain))}";
        var hostId = host.ToString("D");
        byte[] pem;
        if (bundle.IsEmpty)
        {
            if (nginx || File.GetUnixFileMode(target) != KeyMode) throw new InvalidDataException();
            pem = ReadBoundedFile(target, 16384);
        }
        else
        {
            if (Path.Exists(target) || new FileInfo(target).LinkTarget != null) throw new InvalidDataException();
            var envelope = EncryptedBusinessStateVault.Decode(bundle.Span);
            if (envelope.Manifest?.RevocationWatermark != revision) throw new InvalidDataException();
            pem = EncryptedBusinessStateVault.Restore<byte[]>(envelope, domain, hostId, id, revision, key).Value
                ?? throw new InvalidDataException();
        }

        try
        {
            VerifyPair(record, chain, pem);
            if (bundle.IsEmpty)
                return EncryptedBusinessStateVault.Encode(EncryptedBusinessStateVault.Export(domain, hostId, id, revision, key, pem));
            PublishMissingKey(target, pem);
            return null;
        }
        finally { CryptographicOperations.ZeroMemory(pem); }
    }

    private async Task<(StoredCertificate Record, long Revision, byte[] Chain, string Directory)> ReadActiveMaterialAsync(
        Guid id, string database)
    {
        RequireRealDirectory(Path.GetDirectoryName(database)!);
        if (new FileInfo(database) is not { Exists: true, LinkTarget: null }) throw new InvalidDataException();
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = database, Mode = SqliteOpenMode.ReadOnly, Pooling = false
        }.ToString());
        connection.Open();
        using var query = connection.CreateCommand();
        query.CommandText = $"""
            SELECT {CertificateMetadataRepository.Columns}, revision
            FROM certificate_records
            WHERE certificate_id=$id AND status='Active' AND revision > 0
              AND NOT EXISTS(SELECT 1 FROM certificate_operations WHERE completed_at IS NULL
                  OR (certificate_id=$id AND kind='revoke'))
            """;
        query.Parameters.AddWithValue("$id", id.ToString("D"));
        using var reader = query.ExecuteReader();
        if (!reader.Read()) throw new InvalidDataException();
        var record = CertificateMetadataRepository.Read(reader);
        var revision = reader.GetInt64(reader.GetOrdinal("revision"));
        if (record.Id != id || !Guid.TryParseExact(record.Version, "N", out var version) || version == Guid.Empty ||
            version.ToString("N") != record.Version || record.NotBefore > DateTimeOffset.UtcNow ||
            record.NotAfter <= DateTimeOffset.UtcNow) throw new InvalidDataException();

        var root = CertificateRoot(id);
        var directory = Path.Combine(root, "versions", record.Version);
        RequireRealDirectory(directory);
        if (await ReadMaterialIndexAsync(id, default) is not { } index ||
            JsonSerializer.Serialize(index, Json) != JsonSerializer.Serialize(record, Json))
            throw new InvalidDataException();
        var chain = ReadBoundedFile(Path.Combine(directory, "fullchain.pem"), 1048576);
        return (record, revision, chain, directory);
    }

    private static void RequireRealDirectory(string path)
    {
        for (DirectoryInfo? current = new(path); current != null; current = current.Parent)
            if (!current.Exists || current.LinkTarget != null) throw new InvalidDataException();
    }

    private static byte[] ReadBoundedFile(string path, int maximum)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.LinkTarget != null || file.Length <= 0 || file.Length > maximum)
            throw new InvalidDataException();
        return File.ReadAllBytes(path);
    }

    private static void VerifyPair(StoredCertificate? record, ReadOnlySpan<byte> chain, ReadOnlySpan<byte> pem)
    {
        if (pem.Length is 0 or > 16384) throw new InvalidDataException();
        var chars = new char[Encoding.UTF8.GetCharCount(pem)];
        Encoding.UTF8.GetChars(pem, chars);
        try
        {
            var text = chars.AsSpan().Trim();
            var fields = PemEncoding.Find(text);
            if (fields.Location.GetOffsetAndLength(text.Length) != (0, text.Length)) throw new InvalidDataException();
            using var leaf = X509Certificate2.CreateFromPem(Encoding.UTF8.GetString(chain), text);
            if (!leaf.HasPrivateKey || record != null && (FormatSha256Fingerprint(leaf.RawData) != record.FingerprintSha256 ||
                leaf.NotBefore.ToUniversalTime() != record.NotBefore.UtcDateTime ||
                leaf.NotAfter.ToUniversalTime() != record.NotAfter.UtcDateTime)) throw new InvalidDataException();
        }
        finally { CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(chars.AsSpan())); }
    }

    [SupportedOSPlatform("linux")]
    private static void PublishMissingKey(string target, byte[] pem)
    {
        var stage = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using (var output = new FileStream(stage, new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, UnixCreateMode = KeyMode
        }))
        {
            try
            {
                output.Write(pem);
                output.Flush(flushToDisk: true);
                if (File.GetUnixFileMode(output.SafeFileHandle) != KeyMode) throw new InvalidDataException();
                File.Move(stage, target, overwrite: false);
            }
            finally { File.Delete(stage); }
        }
    }
}
