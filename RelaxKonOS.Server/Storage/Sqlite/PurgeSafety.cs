using Microsoft.Data.Sqlite;

namespace RelaxKonOS.Server.Storage.Sqlite;

// Offline uninstall check. Do not bootstrap the host, migrate a database or inspect protected payloads.
internal static class PurgeSafety
{
    internal static bool CanPurge(string directory)
    {
        try
        {
            if (!Path.IsPathFullyQualified(directory) ||
                (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) return false;
            var path = Path.Combine(directory, "relaxkonos.db");
            foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
            {
                try
                {
                    if ((File.GetAttributes(path + suffix) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                        return false;
                }
                catch (FileNotFoundException) when (suffix.Length != 0) { }
            }

            using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false, DefaultTimeout = 3
            }.ToString());
            db.Open();
            using var check = db.CreateCommand();
            check.CommandText = "PRAGMA trusted_schema=OFF; PRAGMA query_only=ON;";
            check.ExecuteNonQuery();
            // Use one snapshot, including committed WAL frames while Core is still running.
            check.CommandText = """
                SELECT (SELECT MAX(version) FROM relaxkonos_host_schema_migrations) = 29
                  AND NOT EXISTS (SELECT 1 FROM docker_container_operations WHERE pending IS NOT 0)
                  AND NOT EXISTS (SELECT 1 FROM docker_compose_operations WHERE pending IS NOT 0)
                  AND NOT EXISTS (SELECT 1 FROM firewall_rule_operations WHERE pending IS NOT 0)
                  AND NOT EXISTS (SELECT 1 FROM smb_share_operations WHERE pending IS NOT 0)
                  AND NOT EXISTS (SELECT 1 FROM smb_windows_ownership_ledger
                                  WHERE pending_operation IS NOT NULL OR reconciliation_required IS NOT 0)
                  AND NOT EXISTS (SELECT 1 FROM smb_windows_server_security_ledger WHERE reconciliation_required IS NOT 0)
                  AND NOT EXISTS (SELECT 1 FROM proxy_subscriptions WHERE pending_draft_operation_id IS NOT NULL
                                  OR pending_draft_abandoning IS NOT 0)
                  AND NOT EXISTS (SELECT 1 FROM certificate_operations WHERE completed_at IS NULL)
                  AND NOT EXISTS (SELECT 1 FROM webserver_operations WHERE completed_at IS NULL)
                """;
            return check.ExecuteScalar() is 1L;
        }
        catch (Exception e) when (e is SqliteException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }
}
