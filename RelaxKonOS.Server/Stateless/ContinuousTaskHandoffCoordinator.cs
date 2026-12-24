using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.Stateless;
using RelaxKonOS.Server.Storage.Sqlite;

namespace RelaxKonOS.Server.Stateless;

internal interface ITaskHandoffHost
{
    Task<bool> FreezeExecutorAsync(Guid taskId, string executorId, CancellationToken ct);
    Task<bool> VerifyLastBatchCompletedAsync(Guid taskId, string executorId, CancellationToken ct);
    Task<bool> VerifyTargetReadyAsync(Guid taskId, string toExecutorId, CancellationToken ct);
    Task<bool> ActivateExecutorAsync(Guid taskId, string toExecutorId, CancellationToken ct);
    Task<bool> VerifyNextTriggerAsync(Guid taskId, string toExecutorId, CancellationToken ct);
    Task<bool> ResumeExecutorAsync(Guid taskId, string executorId, CancellationToken ct);
}

internal sealed record TaskClaimRow(Guid TaskId, long SlotUtc, string ExecutorId, Guid OperationId, string State);

// Implements Design.md Section 5.2 continuous task handoff and single-executor deduplication.
// Guarantees at most one active executor per scheduled slot and forbids pausing security-mandatory
// expiry tasks (such as ProxyCredentialExpiry) when continuous enforcement cannot be assured.
internal class ContinuousTaskClaims(RelaxKonOsDbContext db)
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

internal sealed class ContinuousTaskHandoffCoordinator(RelaxKonOsDbContext db, ITaskHandoffHost host)
    : ContinuousTaskClaims(db)
{
    internal async Task<TaskHandoffReceipt> HandoffAsync(
        ContinuousTaskDescriptor task, TaskHandoffRequest request, CancellationToken ct)
    {
        task.OnDeserialized();
        request.OnDeserialized();
        if (task.TaskId != request.TaskId || task.ExecutorId != request.FromExecutorId)
            return new(task.TaskId, TaskHandoffStage.Idle, TaskHandoffDisposition.Blocked, task.ExecutorId, "handoff.executorMismatch");

        // Security-mandatory tasks (e.g. credential expiry) must never be downgraded to ConfirmedPaused.
        if (task.SecurityMandatory && request.RequestedDisposition == TaskHandoffDisposition.ConfirmedPaused)
            return new(task.TaskId, TaskHandoffStage.Idle, TaskHandoffDisposition.Blocked, task.ExecutorId, "handoff.securityMandatoryCannotPause");

        if (request.RequestedDisposition == TaskHandoffDisposition.ConfirmedPaused)
        {
            var frozen = await host.FreezeExecutorAsync(task.TaskId, task.ExecutorId, ct);
            return frozen
                ? new(task.TaskId, TaskHandoffStage.Frozen, TaskHandoffDisposition.ConfirmedPaused, task.ExecutorId, null)
                : new(task.TaskId, TaskHandoffStage.Reconcile, TaskHandoffDisposition.Blocked, task.ExecutorId, "handoff.freezeFailed");
        }

        if (request.RequestedDisposition != TaskHandoffDisposition.HandedOff)
            return new(task.TaskId, TaskHandoffStage.Idle, request.RequestedDisposition, task.ExecutorId, null);

        // 1. Freeze old scheduler
        if (!await host.FreezeExecutorAsync(task.TaskId, task.ExecutorId, ct))
            return new(task.TaskId, TaskHandoffStage.Idle, TaskHandoffDisposition.Blocked, task.ExecutorId, "handoff.freezeFailed");

        // 2. Verify last batch completed & 3. Verify new executor permissions/dependencies
        if (!await host.VerifyLastBatchCompletedAsync(task.TaskId, task.ExecutorId, ct) ||
            !await host.VerifyTargetReadyAsync(task.TaskId, request.ToExecutorId, ct))
        {
            var resumed = await host.ResumeExecutorAsync(task.TaskId, task.ExecutorId, CancellationToken.None);
            return new(task.TaskId, resumed ? TaskHandoffStage.Idle : TaskHandoffStage.Reconcile,
                TaskHandoffDisposition.Blocked, task.ExecutorId,
                resumed ? "handoff.preflightBlocked" : "handoff.rollbackFailed");
        }

        // 4. Activate new executor
        if (!await host.ActivateExecutorAsync(task.TaskId, request.ToExecutorId, ct))
        {
            var resumed = await host.ResumeExecutorAsync(task.TaskId, task.ExecutorId, CancellationToken.None);
            return new(task.TaskId, resumed ? TaskHandoffStage.Idle : TaskHandoffStage.Reconcile,
                TaskHandoffDisposition.Blocked, task.ExecutorId,
                resumed ? "handoff.activationFailed" : "handoff.rollbackFailed");
        }

        // 5. Verify next trigger on new executor
        if (!await host.VerifyNextTriggerAsync(task.TaskId, request.ToExecutorId, CancellationToken.None))
            return new(task.TaskId, TaskHandoffStage.Reconcile, TaskHandoffDisposition.Blocked,
                request.ToExecutorId, "handoff.triggerUnverified");

        return new(task.TaskId, TaskHandoffStage.Activated, TaskHandoffDisposition.HandedOff,
            request.ToExecutorId, null);
    }
}
