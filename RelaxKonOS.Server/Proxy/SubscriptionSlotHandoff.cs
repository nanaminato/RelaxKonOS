using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using RelaxKonOS.Protocol.Stateless;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Storage.Sqlite;

namespace RelaxKonOS.Server.Proxy;

// The process holds the installation lock (Core or the offline worker). The
// immediate SQLite transaction serializes the actual change of slot ownership.
// No network requests or draft writes are performed inside this transaction.
internal sealed class SubscriptionSlotHandoff : ITaskHandoffHost
{
    private readonly RelaxKonOsDbContext db;
    private readonly ContinuousTaskClaims claims;
    private readonly TaskClaimRow previous;
    private readonly TaskClaimRow target;
    private readonly Func<CancellationToken, Task<bool>> ready;
    private readonly IDbContextTransaction transaction;

    private SubscriptionSlotHandoff(RelaxKonOsDbContext db, ContinuousTaskClaims claims,
        TaskClaimRow previous, TaskClaimRow target, Func<CancellationToken, Task<bool>> ready,
        IDbContextTransaction transaction)
    {
        this.db = db;
        this.claims = claims;
        this.previous = previous;
        this.target = target;
        this.ready = ready;
        this.transaction = transaction;
    }

    internal static async Task<bool> ClaimAsync(RelaxKonOsDbContext db, Guid id, DateTimeOffset slot,
        bool offline, Guid operation, Func<CancellationToken, Task<bool>> ready, CancellationToken ct)
    {
        if (id == Guid.Empty || operation == Guid.Empty || slot.Offset != TimeSpan.Zero ||
            slot.Ticks % TimeSpan.TicksPerHour != 0) return false;
        var target = new TaskClaimRow(id, slot.ToUnixTimeSeconds(), SubscriptionSchedule.FetchExecutor(offline),
            operation, "Pending");
        var claims = new ContinuousTaskClaims(db);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var prior = await db.Database.SqlQuery<TaskClaimRow>($"""
            SELECT TaskId, SlotUtc, ExecutorId, OperationId, State FROM p4_task_claims
            WHERE TaskId={id} COLLATE NOCASE ORDER BY SlotUtc DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);
        // A clock rollback, an ambiguous identity or an unresolved earlier slot
        // must not authorize a new batch, even on the same executor.
        if (await db.Database.SqlQuery<int>($"""
            SELECT 1 AS Value FROM p4_task_claims WHERE TaskId={id} COLLATE NOCASE
              AND (TaskId COLLATE BINARY <> {id} OR State IS NULL OR State COLLATE BINARY NOT IN ('Completed','Failed'))
            """).AnyAsync(ct)) return false;
        if (prior != null && (prior.SlotUtc >= target.SlotUtc || prior.SlotUtc % 3600 != 0 ||
            prior.OperationId == Guid.Empty || !ValidOwner(prior, true) && !ValidOwner(prior, false))) return false;

        var changingOwner = prior != null && !ValidOwner(prior, offline);
        if (prior == null || !changingOwner)
        {
            if (!await ready(ct) || !await claims.TryClaimSlotAsync(id, slot, target.ExecutorId, operation, ct) ||
                await claims.PendingAsync(id, ct) is not [var row] || row != target) return false;
        }
        else
        {
            var host = new SubscriptionSlotHandoff(db, claims, prior, target, ready, transaction);
            var task = new ContinuousTaskDescriptor(id, ContinuousTaskDomain.SubscriptionUpdate, prior.ExecutorId,
                Environment.UserName, "hourly UTC", slot, null, null, null, false, TaskHandoffDisposition.Continue);
            var result = await new ContinuousTaskHandoffCoordinator(db, host).HandoffAsync(task,
                new(id, prior.ExecutorId, target.ExecutorId, TaskHandoffDisposition.HandedOff), ct);
            if (result is not { Stage: TaskHandoffStage.Activated, Disposition: TaskHandoffDisposition.HandedOff }
                || result.ActiveExecutorId != target.ExecutorId) return false;
        }
        ct.ThrowIfCancellationRequested();
        await transaction.CommitAsync(CancellationToken.None);
        if (changingOwner)
            Console.WriteLine(offline ? "proxy.subscription_schedule_handoff_offline" : "proxy.subscription_schedule_handoff_core");
        return true;
    }

    private static bool ValidOwner(TaskClaimRow row, bool offline) =>
        row.ExecutorId == SubscriptionSchedule.DraftExecutor(offline) ||
        row.State == "Failed" && row.ExecutorId == SubscriptionSchedule.FetchExecutor(offline);

    private bool Current(Guid id, string executor, TaskClaimRow row) =>
        db.Database.CurrentTransaction == transaction && row.TaskId == id && row.ExecutorId == executor;

    public async Task<bool> FreezeExecutorAsync(Guid id, string executor, CancellationToken ct) =>
        Current(id, executor, previous) && await claims.InspectSlotAsync(id,
            DateTimeOffset.FromUnixTimeSeconds(previous.SlotUtc), ct) == previous;

    public async Task<bool> VerifyLastBatchCompletedAsync(Guid id, string executor, CancellationToken ct) =>
        Current(id, executor, previous) && previous.State is "Completed" or "Failed" &&
        (await claims.PendingAsync(id, ct)).Count == 0;

    public Task<bool> VerifyTargetReadyAsync(Guid id, string executor, CancellationToken ct) =>
        Current(id, executor, target) ? ready(ct) : Task.FromResult(false);

    public async Task<bool> ActivateExecutorAsync(Guid id, string executor, CancellationToken ct) =>
        Current(id, executor, target) && await claims.TryClaimSlotAsync(id,
            DateTimeOffset.FromUnixTimeSeconds(target.SlotUtc), executor, target.OperationId, ct);

    public async Task<bool> VerifyNextTriggerAsync(Guid id, string executor, CancellationToken ct) =>
        Current(id, executor, target) && await claims.PendingAsync(id, ct) is [var row] && row == target &&
        await ready(ct);

    public async Task<bool> ResumeExecutorAsync(Guid id, string executor, CancellationToken ct)
    {
        if (!Current(id, executor, previous)) return false;
        await transaction.RollbackAsync(ct);
        return true;
    }
}
