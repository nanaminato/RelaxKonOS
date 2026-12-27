using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Server.Storage.Sqlite;

namespace RelaxKonOS.Server.Stateless;

internal sealed record TaskClaimRow(Guid TaskId, long SlotUtc, string ExecutorId, Guid OperationId, string State);

// Server-side SQLite claims for scheduled slots. Handoff policy is shared with the Agent.
internal sealed class ContinuousTaskClaims(RelaxKonOsDbContext db)
{
    internal Task ProvisionAsync(CancellationToken ct) => db.Database.ExecuteSqlRawAsync("""
        CREATE TABLE IF NOT EXISTS p4_task_claims (
            TaskId TEXT NOT NULL,
            SlotUtc INTEGER NOT NULL,
            ExecutorId TEXT NOT NULL,
            OperationId TEXT NOT NULL UNIQUE,
            State TEXT NOT NULL CHECK(State IN ('Pending','Completed','Failed')),
            PRIMARY KEY(TaskId, SlotUtc));
        """, ct);

    internal async Task<bool> TryClaimSlotAsync(Guid taskId, DateTimeOffset slotUtc, string executorId,
        Guid operationId, CancellationToken ct)
    {
        if (taskId == Guid.Empty || operationId == Guid.Empty || string.IsNullOrWhiteSpace(executorId)) return false;
        var slot = slotUtc.ToUnixTimeSeconds();
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT OR IGNORE INTO p4_task_claims (TaskId, SlotUtc, ExecutorId, OperationId, State)
            VALUES ({taskId}, {slot}, {executorId}, {operationId}, 'Pending')
            """, ct);
        return changed == 1;
    }

    internal async Task<bool> CompleteSlotAsync(Guid operationId, bool succeeded, CancellationToken ct)
    {
        var state = succeeded ? "Completed" : "Failed";
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE p4_task_claims SET State={state} WHERE OperationId={operationId} AND State='Pending'
            """, ct);
        return changed == 1;
    }

    internal Task<TaskClaimRow?> InspectSlotAsync(Guid taskId, DateTimeOffset slotUtc, CancellationToken ct)
    {
        var slot = slotUtc.ToUnixTimeSeconds();
        return db.Database.SqlQuery<TaskClaimRow>($"""
            SELECT TaskId, SlotUtc, ExecutorId, OperationId, State
            FROM p4_task_claims WHERE TaskId={taskId} AND SlotUtc={slot}
            """).SingleOrDefaultAsync(ct);
    }

    internal Task<List<TaskClaimRow>> PendingAsync(Guid task, CancellationToken ct) =>
        db.Database.SqlQuery<TaskClaimRow>($"""
            SELECT TaskId, SlotUtc, ExecutorId, OperationId, State FROM p4_task_claims
            WHERE TaskId={task} AND State='Pending' LIMIT 2
            """).ToListAsync(ct);
}
