using Microsoft.Data.Sqlite;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.Server.TaskOrchestration;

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
    private const string NoPendingThroughProxy = NoPendingResources + " AND " + NoPendingEngine;
    internal const string NoPendingDocker = NoPendingThroughProxy +
        " AND NOT EXISTS (SELECT 1 FROM docker_image_build_operations WHERE pending IS NOT 0)";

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

    internal static bool TailscaleSettled(string path, bool login)
    {
        try
        {
            if (!HasDatabase(path)) return false;
            using var db = Open(path);
            using var snapshot = db.BeginTransaction(deferred: true);
            using var check = db.CreateCommand();
            check.Transaction = snapshot;
            var table = login ? "login_operations" : "operations";
            if (ReadTables(check).GetValueOrDefault(table) != table) return false;
            check.CommandText = $"""
                SELECT EXISTS (SELECT 1 FROM pragma_table_xinfo('{table}')
                    WHERE name='pending' AND type='INTEGER' AND "notnull"=1 AND hidden=0)
                    AND NOT EXISTS (SELECT 1 FROM {table} NOT INDEXED
                        WHERE typeof(pending)<>'integer' OR pending<>0
                            OR typeof(id)<>'text' OR length(id)<>36
                            OR typeof(document)<>'blob' OR length(document)=0)
                """;
            return check.ExecuteScalar() is 1L;
        }
        catch (SqliteException) { return false; }
    }

    internal static bool TaskRunsSettled(string path)
    {
        try
        {
            if (!HasDatabase(path)) return true;
            using var db = Open(path);
            using var snapshot = db.BeginTransaction(deferred: true);
            using var check = db.CreateCommand();
            check.Transaction = snapshot;
            check.CommandText = "PRAGMA user_version";
            if (check.ExecuteScalar() is not long version || version != TaskPlanStore.SchemaVersion) return false;
            var tables = ReadTables(check);
            string[] required = ["task_plans", "task_approvals", "task_runs", "task_run_requests", "task_recovery_attempts"];
            if (required.Any(name => tables.GetValueOrDefault(name) != name)) return false;
            check.CommandText = $"""
                SELECT EXISTS (SELECT 1 FROM pragma_table_xinfo('task_runs')
                    WHERE name='pending' AND type='INTEGER' AND "notnull"=1 AND hidden=0)
                    AND NOT EXISTS (SELECT 1 FROM task_runs NOT INDEXED
                        WHERE typeof(pending)<>'integer' OR pending<>0 OR typeof(revision)<>'integer'
                            OR revision NOT BETWEEN 2 AND {TaskPlanStore.MaximumRunRevision} OR typeof(protected_record)<>'blob'
                            OR length(protected_record) NOT BETWEEN 1 AND {TaskPlanStore.MaximumExecutionBytes})
                """;
            if (check.ExecuteScalar() is not 1L) return false;
            check.CommandText = "PRAGMA foreign_key_check";
            return check.ExecuteScalar() == null;
        }
        catch (SqliteException) { return false; }
    }

    private const string NoPendingFirewall = """
        EXISTS (SELECT 1 FROM sqlite_schema WHERE name='firewall_rule_operations' AND type='table')
        AND NOT EXISTS (SELECT 1 FROM firewall_rule_operations WHERE pending IS NOT 0)
        """;

    // A loaded module can be disabled before startup migrates the host. Require
    // the exact ordinary ledgers for that revision, including their original case.
    private const string Migrations = "relaxkonos_host_schema_migrations";
    private const string Firewall = "firewall_rule_operations";
    private static readonly (string Name, int Since)[] DockerLedgers =
    [
        ("docker_container_operations", 29), ("docker_compose_operations", 29),
        ("docker_network_operations", 30), ("docker_network_creation_operations", 31),
        ("docker_volume_operations", 32), ("docker_image_operations", 33),
        ("docker_image_pull_operations", 34), ("docker_container_creation_operations", 35),
        ("docker_image_import_operations", 36), ("docker_engine_operations", 37),
        ("docker_proxy_operations", 38), ("docker_image_build_operations", 40)
    ];

    private static Dictionary<string, string?> ReadTables(SqliteCommand check)
    {
        var names = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        check.CommandText = "PRAGMA main.table_list";
        using var tables = check.ExecuteReader();
        while (tables.Read())
        {
            var name = tables.GetString(1);
            // Retain non-table objects as present but invalid even for optional ledgers.
            if (!names.TryAdd(name, tables.GetString(2) == "table" ? name : null)) names[name] = null;
        }
        return names;
    }

    private static long? SchemaVersion(SqliteCommand check, Dictionary<string, string?> tables)
    {
        if (tables.GetValueOrDefault(Migrations) != Migrations) return null;
        check.CommandText = "SELECT MAX(version) FROM relaxkonos_host_schema_migrations";
        return check.ExecuteScalar() as long?;
    }

    // These four tables are provisioned together only when the tunnels module
    // starts. A missing sibling must not hide a lost publication ledger.
    private static readonly string[] FrpcLedgers = ["frpc_grants", "frpc_issuance", "frpc_bindings", "frpc_publications"];

    private static bool FrpcSettled(SqliteCommand check, Dictionary<string, string?> tables, out bool bound)
    {
        bound = false;
        if (!FrpcLedgers.Any(tables.ContainsKey)) return true;
        if (FrpcLedgers.Any(name => tables.GetValueOrDefault(name) != name)) return false;
        // Ready is an unused review. Pending survives expiry, deletion of the
        // draft and grant revocation, and still requires the original receipt.
        check.CommandText = """
            SELECT NOT EXISTS (SELECT 1 FROM frpc_publications
                WHERE typeof(State) <> 'text' OR State COLLATE BINARY NOT IN ('Ready','Verified','Restored','Rejected')),
                EXISTS (SELECT 1 FROM frpc_bindings)
            """;
        using var result = check.ExecuteReader();
        if (!result.Read() || !result.GetBoolean(0)) return false;
        bound = result.GetBoolean(1);
        return true;
    }

    // External edits alone are not ownership. Windows ownership or
    // security receipts and unfinished share operations invalidate an empty plan.
    internal static bool SmbOwnershipEmpty(string path)
    {
        if (!HasDatabase(path)) return false;
        using var db = Open(path);
        using var snapshot = db.BeginTransaction(deferred: true);
        using var check = db.CreateCommand();
        check.Transaction = snapshot;
        var tables = ReadTables(check);
        string[] required = ["smb_share_operations", "smb_windows_ownership_ledger", "smb_windows_server_security_ledger"];
        if (SchemaVersion(check, tables) != HostGlobalMigrationRunner.LatestVersion || required.Any(n => tables.GetValueOrDefault(n) != n)) return false;
        check.CommandText = """
            SELECT NOT EXISTS (SELECT operation_id, owner_hash, target_hash, generation, protected_record
                               FROM smb_share_operations WHERE typeof(pending) <> 'integer' OR pending <> 0)
               AND NOT EXISTS (SELECT share_id, share_name, path_hash, snapshot_hash, reconciliation_required,
                                      updated_at, creation_operation, creation_snapshot, pending_operation, normalized_name
                               FROM smb_windows_ownership_ledger)
               AND NOT EXISTS (SELECT ledger_id, snapshot_hash, reconciliation_required, updated_at
                               FROM smb_windows_server_security_ledger)
            """;
        return check.ExecuteScalar() is 1L;
    }

    internal static bool FrpcSettled(string path, bool allowMissing)
    {
        if (!HasDatabase(path)) return allowMissing;
        using var db = Open(path);
        using var snapshot = db.BeginTransaction(deferred: true);
        using var check = db.CreateCommand();
        check.Transaction = snapshot;
        var tables = ReadTables(check);
        return SchemaVersion(check, tables) is > 0 && FrpcSettled(check, tables, out _);
    }

    internal static bool FirewallSettled(string path)
    {
        if (!HasDatabase(path)) return true;
        using var db = Open(path);
        using var snapshot = db.BeginTransaction(deferred: true);
        using var check = db.CreateCommand();
        check.Transaction = snapshot;
        var tables = ReadTables(check);
        if (SchemaVersion(check, tables) is not long version || version < 1) return false;
        if (version < 28) return !tables.ContainsKey(Firewall);
        if (tables.GetValueOrDefault(Firewall) != Firewall) return false;
        check.CommandText = "SELECT " + NoPendingFirewall;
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
        var tables = ReadTables(check);
        if (SchemaVersion(check, tables) is not long version) return false;
        foreach (var (name, since) in DockerLedgers)
        {
            if (version < since ? tables.ContainsKey(name) : tables.GetValueOrDefault(name) != name)
                return false;
        }
        var settled = version switch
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
            38L or 39L => NoPendingThroughProxy,
            >= 40L and <= HostGlobalMigrationRunner.LatestVersion => NoPendingDocker,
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
    // any state. The scheduler ledgers and FRPC module tables are provisioned lazily.
    private static bool LedgersPresentAndSchedulesSettled(SqliteCommand check, out bool bound)
    {
        var tables = ReadTables(check);
        if (!FrpcSettled(check, tables, out bound)) return false;
        string[] required =
        [
            Migrations, Firewall, "firewall_rule_responsibilities", "application_deployment_roots", "certificate_material_roots", "docker_compose_roots", "nginx_storage_roots", "git_build_roots",
            "tunnel_server_profiles", "tunnel_definitions", "tunnel_secrets",
            "smb_share_operations", "smb_windows_ownership_ledger", "smb_windows_server_security_ledger",
            "bookmarks", "history_entries", "proxy_subscriptions", "proxy_profiles", "proxy_profile_publication", "certificate_operations", "webserver_operations",
            "certificate_records", "certificate_deployment_records", "acme_account_records"
        ];
        if (required.Any(name => tables.GetValueOrDefault(name) != name) ||
            DockerLedgers.Any(row => tables.GetValueOrDefault(row.Name) != row.Name)) return false;
        var subscriptions = tables.TryGetValue("p4_task_claims", out var subscriptionTable);
        var backups = tables.TryGetValue("db_backup_claims", out var backupTable);
        if ((subscriptions && subscriptionTable != "p4_task_claims") ||
            (backups && backupTable != "db_backup_claims")) return false;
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

    internal static (bool Settled, bool CertificateState, bool Bookmarks, bool Subscriptions, bool ProxyProfiles, bool Tunnels,
        bool FirewallResponsibilities, bool History, string? DeploymentRoots,
        string? CertificateRoots, string? ComposeRoots, string? NginxRoots, string? GitBuildRoots) InspectDatabase(string directory)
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
            if (!LedgersPresentAndSchedulesSettled(check, out var bound)) return default;
            check.CommandText = $"""
                SELECT (SELECT MAX(version) FROM relaxkonos_host_schema_migrations) = {HostGlobalMigrationRunner.LatestVersion}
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
            // Read bounded relative names in the same snapshot. A stable string also
            // permits value comparison when the first cold SQLite read creates a WAL.
            var deployments = ReadRoots(check, "application_deployment_roots");
            var materials = ReadRoots(check, "certificate_material_roots");
            var compose = ReadRoots(check, "docker_compose_roots");
            var nginx = ReadRoots(check, "nginx_storage_roots");
            var gitBuilds = ReadRoots(check, "git_build_roots");
            // Only existence is needed for the retained records below.
            check.CommandText = """
                SELECT EXISTS(SELECT 1 FROM certificate_records)
                    OR EXISTS(SELECT 1 FROM certificate_deployment_records)
                    OR EXISTS(SELECT 1 FROM acme_account_records),
                    EXISTS(SELECT 1 FROM bookmarks),
                    EXISTS(SELECT 1 FROM proxy_subscriptions),
                    EXISTS(SELECT 1 FROM proxy_profiles) OR EXISTS(SELECT 1 FROM proxy_profile_publication),
                    EXISTS(SELECT 1 FROM tunnel_server_profiles)
                        OR EXISTS(SELECT 1 FROM tunnel_definitions)
                        OR EXISTS(SELECT 1 FROM tunnel_secrets),
                    EXISTS(SELECT 1 FROM firewall_rule_responsibilities NOT INDEXED),
                    EXISTS(SELECT 1 FROM history_entries NOT INDEXED)
                """;
            using var retained = check.ExecuteReader();
            return retained.Read() ? (settled, retained.GetBoolean(0), retained.GetBoolean(1), retained.GetBoolean(2),
                retained.GetBoolean(3), bound || retained.GetBoolean(4), retained.GetBoolean(5), retained.GetBoolean(6), deployments, materials, compose, nginx, gitBuilds) : default;
        }
        catch (Exception e) when (e is SqliteException or IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            return default;
        }
    }

    internal static string[] ReadGitBuildRoots(SqliteTransaction transaction)
    {
        using var check = transaction.Connection!.CreateCommand();
        check.Transaction = transaction;
        return ReadRoots(check, "main.git_build_roots").Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    internal static string[] ReadDeploymentRoots(SqliteTransaction transaction)
    {
        using var check = transaction.Connection!.CreateCommand();
        check.Transaction = transaction;
        return ReadRoots(check, "main.application_deployment_roots").Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }

    private static string ReadRoots(SqliteCommand check, string table)
    {
        check.CommandText = $"""
            SELECT relative_path, typeof(relative_path), length(CAST(relative_path AS BLOB))
            FROM {table} ORDER BY relative_path COLLATE BINARY
            """;
        var roots = new List<string>();
        using (var rows = check.ExecuteReader())
        {
            while (rows.Read())
            {
                if (roots.Count >= DeploymentStorageRoots.Limit || rows.GetString(1) != "text" ||
                    rows.GetInt64(2) is < 1 or > 16384) throw new InvalidDataException();
                var relative = rows.GetString(0);
                DeploymentStorageRoots.Validate(relative);
                if (roots.LastOrDefault() == relative) throw new InvalidDataException();
                roots.Add(relative);
            }
        }
        return string.Join('\n', roots);
    }
}
