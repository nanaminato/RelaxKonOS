using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.ProxyServer;
using RelaxKonOS.Server.Storage.Sqlite;

namespace RelaxKonOS.Server.Certificate;

// Never accept a material path from an approval. Rediscover exactly one in-platform
// root and reopen the reviewed files under the installer-selected storage boundary.
internal sealed record CertificateUninstallSelection(string PlanId, Guid CertificateId, string Revision,
    string RootDigest, string SelectorDigest, string InboundGeneration, DateTimeOffset ExpiresAt)
{
    internal const string Kind = "certificates.leaves";
    private const string Schema = """
        CREATE TABLE certificate_removal_receipts (
            plan_id TEXT PRIMARY KEY, certificate_id TEXT NOT NULL, user_id TEXT NOT NULL,
            workspace_id TEXT NOT NULL, removed_versions INTEGER NOT NULL CHECK (removed_versions BETWEEN 1 AND 128)
        ) STRICT
        """;

    internal static string Digest(string root) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.TrimEndingDirectorySeparator(root))));

    private static bool Hash(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitUpper);
    internal bool Valid => CertificateId != Guid.Empty && Hash(Revision) && Hash(RootDigest) && Hash(SelectorDigest) && Hash(InboundGeneration);

    private string Resolve(RelaxKonOsDbContext db, string server)
    {
        if (Path.GetFileName(server) != "server" || Path.GetDirectoryName(server) is not { } platform)
            throw new InvalidDataException();
        var registered = db.Database.SqlQueryRaw<string>(
            "SELECT relative_path AS Value FROM main.certificate_material_roots LIMIT 129").ToArray();
        if (registered.Length > DeploymentStorageRoots.Limit) throw new InvalidDataException();
        var relative = registered.Append(Path.Combine("server", "managed-certificates")).Distinct(StringComparer.Ordinal)
            .Single(path => Digest(Path.Combine(platform, path)) == RootDigest);
        DeploymentStorageRoots.Validate(relative);
        var root = Path.Combine(platform, relative);
        new PinnedDirectoryReader([platform]).IdentifyDirectory(root);
        return root;
    }

    private static bool ReceiptsExist(RelaxKonOsDbContext db)
    {
        var definitions = db.Database.SqlQueryRaw<string>("""
            SELECT sql AS Value FROM main.sqlite_schema WHERE name COLLATE NOCASE='certificate_removal_receipts'
            """).ToArray();
        if (definitions.Length == 0) return false;
        if (definitions is not [Schema]) throw new InvalidDataException();
        return true;
    }

    internal static CertificateUninstallReceipt? FindReceipt(RelaxKonOsDbContext db, BusinessRemovalScope owner, string plan)
    {
        if (!ReceiptsExist(db)) return null;
        return db.Database.SqlQuery<CertificateUninstallReceipt>($"""
            SELECT plan_id AS PlanId, certificate_id AS CertificateId, removed_versions AS RemovedVersions
            FROM main.certificate_removal_receipts WHERE plan_id={plan} AND user_id={owner.UserId}
                AND workspace_id={owner.WorkspaceId}
            """).SingleOrDefault();
    }

    private static bool Settled(RelaxKonOsDbContext db, string server)
    {
        var renewals = CertificateOperationStore.SettledRenewalsForPurge(Path.Combine(server, "certificate-operations.json"), out _);
        if (renewals == null || !CertificateRenewalRunRepository.SettledForPurge(
            Path.Combine(server, "certificate-renewal-runs.json"), renewals, out _)) return false;
        return db.Database.SqlQueryRaw<int>("""
            SELECT 1 AS Value WHERE
              (SELECT count(*) FROM pragma_table_list WHERE schema='main' AND type='table' AND name IN
                ('certificate_records','certificate_deployment_records','certificate_operations','nginx_certificate_bindings',
                 'webserver_operations','certificate_material_roots'))=6
              AND NOT EXISTS(SELECT 1 FROM main.certificate_operations WHERE completed_at IS NULL)
              AND NOT EXISTS(SELECT 1 FROM main.webserver_operations WHERE completed_at IS NULL)
              AND NOT EXISTS(SELECT 1 FROM main.sqlite_schema WHERE type='trigger' AND tbl_name COLLATE NOCASE IN
                  ('certificate_records','certificate_deployment_records','certificate_removal_receipts'))
              AND NOT EXISTS(SELECT 1 FROM main.sqlite_schema AS t, pragma_foreign_key_list(t.name) AS f
                  WHERE t.type='table' AND f."table" COLLATE NOCASE IN
                  ('certificate_records','certificate_deployment_records','certificate_removal_receipts'))
            """).Any();
    }

    internal bool Check(RelaxKonOsDbContext db, string server, IProxyPlatformPaths paths, Action<string>? bind = null,
        BusinessRemovalScope? commit = null, Func<bool>? approved = null, Action? starting = null)
    {
        try
        {
            if (!Valid || DateTimeOffset.UtcNow >= ExpiresAt || !Settled(db, server) ||
                !string.Equals(ProxyUninstallEvidence.StateDirectory(server), paths.GetStateDirectory(),
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ||
                InboundCredentialTransition.Generation(paths) != InboundGeneration) return false;
            var receipts = ReceiptsExist(db);
            if (receipts && db.Database.SqlQuery<int>($"""
                SELECT 1 AS Value FROM main.certificate_removal_receipts WHERE plan_id={PlanId}
                """).Any()) return false;
            var root = Resolve(db, server);
            var folder = Path.Combine(root, CertificateId.ToString("D"));
            var tx = (SqliteTransaction)db.Database.CurrentTransaction!.GetDbTransaction();
            using var command = tx.Connection!.CreateCommand();
            command.Transaction = tx;
            command.CommandText = $"SELECT {CertificateMetadataRepository.Columns} FROM main.certificate_records WHERE certificate_id=$id";
            command.Parameters.AddWithValue("$id", CertificateId.ToString("D"));
            StoredCertificate record;
            using (var reader = command.ExecuteReader())
            {
                if (!reader.Read()) return false;
                record = CertificateMetadataRepository.Read(reader);
                if (record.Id != CertificateId || reader.Read()) return false;
            }
            command.Parameters.Clear();
            var metadata = CertificateMetadataRepository.ReadRemovalState(command, record);
            var files = new FileCertificateStore.MaterialRemoval(root);
            files.AddCertificate(folder, record);
            if (files.Revision(metadata, SelectorDigest) != Revision || DateTimeOffset.UtcNow >= ExpiresAt) return false;
            bind?.Invoke(folder);
            if (commit is not { } owner) return true;

            // Stage both SQL changes before touching the file tree. The caller consumes
            // the sealed grant and commits the same transaction only after all unlinks.
            if (!receipts) db.Database.ExecuteSqlRaw(Schema);
            if (!ReceiptsExist(db) || db.Database.ExecuteSqlInterpolated($"""
                INSERT INTO main.certificate_removal_receipts VALUES
                ({PlanId}, {CertificateId}, {owner.UserId}, {owner.WorkspaceId}, {files.VersionCount})
                """) != 1) return false;
            CertificateMetadataRepository.RemoveRecords(command, CertificateId);
            if (approved?.Invoke() != true || DateTimeOffset.UtcNow >= ExpiresAt ||
                InboundCredentialTransition.Generation(paths) != InboundGeneration) return false;
            starting!();
            files.Remove();
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or RelaxKonOS.ManagedRuntimes.RuntimePolicyException or CryptographicException or ArgumentException or NotSupportedException or InvalidOperationException
            or FormatException or InvalidCastException or SqliteException or System.Text.Json.JsonException)
        {
            return false;
        }
    }
}
