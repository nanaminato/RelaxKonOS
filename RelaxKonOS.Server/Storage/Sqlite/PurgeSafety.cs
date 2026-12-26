using Microsoft.Data.Sqlite;

namespace RelaxKonOS.Server.Storage.Sqlite;

// Read-only deactivation and uninstall checks. Do not bootstrap the host, migrate a database or inspect protected payloads.
internal static class PurgeSafety
{
    private const string NoPendingContainerOrCompose = """
        NOT EXISTS (SELECT 1 FROM docker_container_operations WHERE pending IS NOT 0)
        AND NOT EXISTS (SELECT 1 FROM docker_compose_operations WHERE pending IS NOT 0)
        """;

    private const string NoPendingRemoval = NoPendingContainerOrCompose +
        " AND NOT EXISTS (SELECT 1 FROM docker_network_operations WHERE pending IS NOT 0)";

    private const string NoPendingNetworks = NoPendingRemoval +
        " AND NOT EXISTS (SELECT 1 FROM docker_network_creation_operations WHERE pending IS NOT 0)";

    private const string NoPendingVolumes = NoPendingNetworks +
        " AND NOT EXISTS (SELECT 1 FROM docker_volume_operations WHERE pending IS NOT 0)";

    private const string NoPendingImageRemovals = NoPendingVolumes +
        " AND NOT EXISTS (SELECT 1 FROM docker_image_operations WHERE pending IS NOT 0)";

    private const string NoPendingPulls = NoPendingImageRemovals +
        " AND NOT EXISTS (SELECT 1 FROM docker_image_pull_operations WHERE pending IS NOT 0)";

    private const string NoPendingCreations = NoPendingPulls +
        " AND NOT EXISTS (SELECT 1 FROM docker_container_creation_operations WHERE pending IS NOT 0)";

    internal const string NoPendingResources = NoPendingCreations +
        " AND NOT EXISTS (SELECT 1 FROM docker_image_import_operations WHERE pending IS NOT 0)";

    private const string NoPendingLifecycle =
        "EXISTS (SELECT 1 FROM sqlite_schema WHERE name='docker_engine_operations' AND type='table')" +
        " AND NOT EXISTS (SELECT 1 FROM docker_engine_operations WHERE pending IS NOT 0)";

    private const string NoPendingProxy =
        "EXISTS (SELECT 1 FROM sqlite_schema WHERE name='docker_proxy_operations' AND type='table')" +
        " AND NOT EXISTS (SELECT 1 FROM docker_proxy_operations WHERE pending IS NOT 0)";

    internal const string NoPendingEngine = NoPendingLifecycle + " AND " + NoPendingProxy;
    internal const string NoPendingDocker = NoPendingResources + " AND " + NoPendingEngine;

    private static bool Exists(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new InvalidDataException("Invalid ledger path.");
            return true;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return false; }
    }

    private static bool HasDatabase(string path)
    {
        var present = Exists(path);
        foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
            if (Exists(path + suffix) && !present) throw new InvalidDataException("Missing ledger database.");
        return present;
    }

    private const string NoPendingFirewall = """
        EXISTS (SELECT 1 FROM sqlite_schema WHERE name='firewall_rule_operations' AND type='table')
        AND NOT EXISTS (SELECT 1 FROM firewall_rule_operations WHERE pending IS NOT 0)
        """;

    internal static bool FirewallSettled(string path)
    {
        if (!HasDatabase(path)) return true;
        using var db = Open(path);
        using var snapshot = db.BeginTransaction(deferred: true);
        using var check = db.CreateCommand();
        check.Transaction = snapshot;
        // The disabled-startup guard runs before migrations. Only a database that
        // predates the journal and has no such object can legitimately lack it.
        check.CommandText = """
            SELECT MAX(version) FROM relaxkonos_host_schema_migrations
            """;
        if (check.ExecuteScalar() is not long version || version < 1) return false;
        check.CommandText = version < 28
            ? "SELECT NOT EXISTS (SELECT 1 FROM sqlite_schema WHERE name='firewall_rule_operations' COLLATE NOCASE)"
            : "SELECT " + NoPendingFirewall;
        return check.ExecuteScalar() is 1L;
    }

    internal static bool DockerSettled(string path)
    {
        // First boot can precede storage initialization. Never create a database during inspection.
        if (!HasDatabase(path)) return true;
        using var db = Open(path);
        using var check = db.CreateCommand();
        // Disabled modules are checked before startup applies the next host migration.
        using var transaction = db.BeginTransaction(deferred: true);
        check.Transaction = transaction;
        check.CommandText = """
            SELECT CASE
              WHEN MAX(version) < 38 AND EXISTS
                (SELECT 1 FROM sqlite_schema WHERE name='docker_proxy_operations' COLLATE NOCASE) THEN NULL
              WHEN MAX(version) < 37 AND EXISTS
                (SELECT 1 FROM sqlite_schema WHERE name='docker_engine_operations' COLLATE NOCASE) THEN NULL
              WHEN MAX(version) < 36 AND EXISTS
                (SELECT 1 FROM sqlite_schema WHERE name='docker_image_import_operations') THEN NULL
              WHEN MAX(version) < 35 AND EXISTS
                (SELECT 1 FROM sqlite_schema WHERE name='docker_container_creation_operations') THEN NULL
              WHEN MAX(version) < 34 AND EXISTS
                (SELECT 1 FROM sqlite_schema WHERE name='docker_image_pull_operations') THEN NULL
              WHEN MAX(version) = 29 AND NOT EXISTS
                (SELECT 1 FROM sqlite_schema WHERE name IN ('docker_network_operations','docker_network_creation_operations','docker_volume_operations','docker_image_operations')) THEN 29
              WHEN MAX(version) = 30 AND NOT EXISTS
                (SELECT 1 FROM sqlite_schema WHERE name IN ('docker_network_creation_operations','docker_volume_operations','docker_image_operations')) THEN 30
              WHEN MAX(version) = 31 AND NOT EXISTS
                (SELECT 1 FROM sqlite_schema WHERE name IN ('docker_volume_operations','docker_image_operations')) THEN 31
              WHEN MAX(version) = 32 AND NOT EXISTS
                (SELECT 1 FROM sqlite_schema WHERE name='docker_image_operations') THEN 32
              WHEN MAX(version) IN (33,34,35,36,37,38) THEN MAX(version) END
            FROM relaxkonos_host_schema_migrations
            """;
        var settled = check.ExecuteScalar() switch
        {
            29L => NoPendingContainerOrCompose,
            30L => NoPendingRemoval,
            31L => NoPendingNetworks,
            32L => NoPendingVolumes,
            33L => NoPendingImageRemovals,
            34L => NoPendingPulls,
            35L => NoPendingCreations,
            36L => NoPendingResources,
            37L => NoPendingResources + " AND " + NoPendingLifecycle,
            38L => NoPendingDocker,
            _ => null
        };
        if (settled == null) return false;
        check.CommandText = "SELECT " + settled;
        return check.ExecuteScalar() is 1L;
    }

    private static SqliteConnection Open(string path)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 3
        }.ToString());
        try
        {
            db.Open();
            using var settings = db.CreateCommand();
            settings.CommandText = "PRAGMA trusted_schema=OFF; PRAGMA query_only=ON;";
            settings.ExecuteNonQuery();
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    // Reject views, virtual tables, missing ledgers and noncanonical names before reading
    // any state. Only the two scheduler tables are provisioned lazily.
    private static bool LedgersPresentAndSchedulesSettled(SqliteCommand check)
    {
        var required = new HashSet<string>(StringComparer.Ordinal)
        {
            "relaxkonos_host_schema_migrations",
            "docker_container_operations", "docker_compose_operations", "docker_network_operations",
            "docker_network_creation_operations", "docker_volume_operations", "docker_image_operations",
            "docker_image_pull_operations", "docker_container_creation_operations", "docker_image_import_operations",
            "docker_engine_operations", "docker_proxy_operations", "firewall_rule_operations",
            "smb_share_operations", "smb_windows_ownership_ledger", "smb_windows_server_security_ledger",
            "proxy_subscriptions", "certificate_operations", "webserver_operations",
            "certificate_records", "certificate_deployment_records", "acme_account_records"
        };
        check.CommandText = "PRAGMA main.table_list";
        var subscriptions = false;
        var backups = false;
        using (var tables = check.ExecuteReader())
        {
            while (tables.Read())
            {
                var name = tables.GetString(1);
                var ordinary = tables.GetString(2) == "table";
                if (required.Remove(name))
                {
                    if (!ordinary) return false;
                }
                else if (name.Equals("p4_task_claims", StringComparison.OrdinalIgnoreCase))
                {
                    if (!ordinary || name != "p4_task_claims") return false;
                    subscriptions = true;
                }
                else if (name.Equals("db_backup_claims", StringComparison.OrdinalIgnoreCase))
                {
                    if (!ordinary || name != "db_backup_claims") return false;
                    backups = true;
                }
            }
        }
        if (required.Count != 0) return false;
        if (subscriptions)
        {
            check.CommandText = """
                SELECT NOT EXISTS (SELECT 1 FROM p4_task_claims
                    WHERE State IS NULL OR State COLLATE BINARY NOT IN ('Completed', 'Failed'))
                """;
            if (check.ExecuteScalar() is not 1L) return false;
        }
        if (!backups) return true;
        check.CommandText = """
            SELECT NOT EXISTS (SELECT 1 FROM db_backup_claims
                WHERE State IS NULL OR State COLLATE BINARY NOT IN ('Completed', 'Failed')
                   OR (State='Completed' AND (typeof(ManifestDigest) != 'text' OR length(ManifestDigest) != 64
                                            OR ManifestDigest GLOB '*[^0-9A-F]*')))
            """;
        return check.ExecuteScalar() is 1L;
    }

    internal static (bool Settled, bool CertificateState) InspectDatabase(string directory)
    {
        try
        {
            if (!Path.IsPathFullyQualified(directory) ||
                (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) return default;
            var path = Path.Combine(directory, "relaxkonos.db");
            if (!HasDatabase(path)) return default;
            using var db = Open(path);
            using var check = db.CreateCommand();
            // Use one snapshot, including committed WAL frames while Core is still running.
            using var snapshot = db.BeginTransaction(deferred: true);
            check.Transaction = snapshot;
            if (!LedgersPresentAndSchedulesSettled(check)) return default;
            check.CommandText = $"""
                SELECT (SELECT MAX(version) FROM relaxkonos_host_schema_migrations) = 38
                  AND {NoPendingDocker}
                  AND {NoPendingFirewall}
                  AND NOT EXISTS (SELECT 1 FROM smb_share_operations WHERE pending IS NOT 0)
                  AND NOT EXISTS (SELECT 1 FROM smb_windows_ownership_ledger
                                  WHERE pending_operation IS NOT NULL OR reconciliation_required IS NOT 0)
                  AND NOT EXISTS (SELECT 1 FROM smb_windows_server_security_ledger WHERE reconciliation_required IS NOT 0)
                  AND NOT EXISTS (SELECT 1 FROM proxy_subscriptions WHERE pending_draft_operation_id IS NOT NULL
                                  OR pending_draft_identity IS NOT NULL OR pending_draft_retrieved_at IS NOT NULL
                                  OR pending_draft_previous_identity IS NOT NULL OR pending_draft_abandoning IS NOT 0)
                  AND NOT EXISTS (SELECT 1 FROM certificate_operations WHERE completed_at IS NULL)
                  AND NOT EXISTS (SELECT 1 FROM webserver_operations WHERE completed_at IS NULL)
                """;
            var settled = check.ExecuteScalar() is 1L;
            // Only existence is needed. Never project subjects, paths, key references or payloads.
            check.CommandText = """
                SELECT EXISTS(SELECT 1 FROM certificate_records)
                    OR EXISTS(SELECT 1 FROM certificate_deployment_records)
                    OR EXISTS(SELECT 1 FROM acme_account_records)
                """;
            return check.ExecuteScalar() is long state ? (settled, state != 0) : default;
        }
        catch (Exception e) when (e is SqliteException or IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            return default;
        }
    }
}
