using Microsoft.Data.Sqlite;

namespace RelaxKonOS.Server.Databases;

internal static class PostgreSqlBackupClaimEvidence
{
    // Use the caller's transaction. Each instance has one current executor,
    // even when it has multiple completed schedules or the policy is disabled.
    internal static bool Settled(SqliteTransaction transaction, Guid? target = null)
    {
        using var query = transaction.Connection!.CreateCommand();
        query.Transaction = transaction;
        query.Parameters.AddWithValue("$target", (object?)target ?? DBNull.Value);
        const string scope = """
            WITH claims AS (
                SELECT * FROM db_backup_claims NOT INDEXED
                WHERE $target IS NULL OR InstanceId COLLATE NOCASE=$target
            ), executors AS (
                SELECT * FROM db_backup_executors NOT INDEXED
                WHERE $target IS NULL OR InstanceId COLLATE NOCASE=$target
            )

            """;
        query.CommandText = scope + $"""
            SELECT NOT EXISTS (SELECT 1 FROM claims
                               WHERE {PostgreSqlBackupClaimLedger.Unsettled})
               AND NOT EXISTS (SELECT 1 FROM claims
                               GROUP BY OperationId COLLATE BINARY HAVING count(*) > 1)
               AND NOT EXISTS (SELECT 1 FROM executors
                               GROUP BY InstanceId COLLATE BINARY HAVING count(*) > 1)
               AND NOT EXISTS (SELECT 1 FROM executors e
                               LEFT JOIN claims c ON c.OperationId COLLATE BINARY=e.OperationId
                                 AND c.InstanceId COLLATE BINARY=e.InstanceId
                               WHERE c.OperationId IS NULL)
            """;
        if (query.ExecuteScalar() is not 1L) return false;

        query.CommandText = scope + """
            SELECT c.InstanceId, c.ScheduleId, c.OperationId, c.DueAtUtc,
                   e.OperationId, e.ExecutorId, e.DueAtUtcTicks
            FROM claims c
            LEFT JOIN executors e ON c.InstanceId COLLATE BINARY=e.InstanceId
            ORDER BY c.InstanceId COLLATE BINARY, c.ScheduleId COLLATE BINARY, c.DueAtUtc DESC
            """;
        using var rows = query.ExecuteReader();
        string? instance = null, schedule = null;
        long previous = 0;
        while (rows.Read())
        {
            if (rows[0] is not string owner || !Id(owner) || rows[1] is not string policy || !Id(policy) ||
                rows[2] is not string operation || !Id(operation) || rows[3] is not long due ||
                due is < -62135596800 or > 253402300799 || rows[4] is not string current ||
                rows[5] is not ("postgresql.core" or "postgresql.offline") ||
                rows[6] is not long ticks || ticks <= 0 || ticks > DateTime.MaxValue.Ticks) return false;

            // A later policy may have an earlier wall-clock time. Compare slots
            // only within a policy, where admission prohibits backwards claims.
            var samePolicy = owner == instance && policy == schedule;
            if (samePolicy && previous <= due) return false;
            if (operation == current && (samePolicy ||
                new DateTimeOffset(ticks, TimeSpan.Zero).ToUnixTimeSeconds() != due)) return false;
            (instance, schedule, previous) = (owner, policy, due);
        }
        return true;
    }

    private static bool Id(string value) => Guid.TryParseExact(value, "D", out var id) &&
        id != Guid.Empty && id.ToString("D").ToUpperInvariant() == value;
}
