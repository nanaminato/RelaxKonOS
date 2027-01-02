using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using RelaxKonOS.Protocol.Databases;
using RelaxKonOS.Protocol.Stateless;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Storage.Sqlite;

namespace RelaxKonOS.Server.Databases;

// Core and the offline worker already exclude each other via the installation lock.
// The instance (not the replaceable policy) owns the last admitted operation.
internal sealed class PostgreSqlBackupHandoff : ITaskHandoffHost
{
    private const string Core = "postgresql.core";
    private const string Offline = "postgresql.offline";
    private sealed record Owner(Guid OperationId, string ExecutorId, long? DueAtUtcTicks);

    private readonly RelaxKonOsDbContext db;
    private readonly IDbContextTransaction transaction;
    private readonly Guid instance;
    private readonly PostgreSqlBackupSchedule schedule;
    private readonly Owner? previous;
    private readonly Owner target;
    private readonly TimeProvider clock;
    private readonly CancellationToken admission;

    private PostgreSqlBackupHandoff(RelaxKonOsDbContext db, IDbContextTransaction transaction, Guid instance,
        PostgreSqlBackupSchedule schedule, Owner target, TimeProvider clock, CancellationToken admission)
    {
        this.db = db;
        this.transaction = transaction;
        this.instance = instance;
        this.schedule = schedule;
        this.target = target;
        this.clock = clock;
        this.admission = admission;
        previous = ReadOwner();
    }

    internal static bool Reserve(RelaxKonOsDbContext db, Guid instance, PostgreSqlBackupSchedule schedule,
        Guid operation, bool offline, TimeProvider clock, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (instance == Guid.Empty || operation == Guid.Empty || schedule.Id == Guid.Empty ||
            !schedule.Enabled || schedule.NextDueAt == default || schedule.NextDueAt.Offset != TimeSpan.Zero) return false;
        using var transaction = db.Database.BeginTransaction();
        // A missing owner is a first admission only if there are no prior claims.
        // Validate under the same write transaction as reservation and handoff.
        if (transaction.GetDbTransaction() is not Microsoft.Data.Sqlite.SqliteTransaction sqlite ||
            !PostgreSqlBackupClaimEvidence.Settled(sqlite, instance)) return false;
        var target = new Owner(operation, offline ? Offline : Core, schedule.NextDueAt.UtcTicks);
        var host = new PostgreSqlBackupHandoff(db, transaction, instance, schedule, target, clock, ct);
        var prior = host.previous;
        if (prior is { ExecutorId: not (Core or Offline) } || prior?.OperationId == Guid.Empty) return false;

        var transfer = prior != null && prior.ExecutorId != target.ExecutorId;
        if (prior == null || !transfer)
        {
            if (!host.Settled() || !host.Ready() || !host.Activate() || !host.Verify()) return false;
        }
        else
        {
            var task = new ContinuousTaskDescriptor(instance, ContinuousTaskDomain.DatabaseBackup, prior.ExecutorId,
                UserExecution.ServerProcessIdentity.RequireTaskIdentity(), $"every {schedule.IntervalHours} hours", schedule.NextDueAt,
                null, null, null, false, TaskHandoffDisposition.Continue);
            // OperationStore invokes this reservation synchronously under its admission lock.
            // All six callbacks only use this SQLite transaction and complete inline.
            var result = new ContinuousTaskHandoffCoordinator(host).HandoffAsync(task,
                new(instance, prior.ExecutorId, target.ExecutorId, TaskHandoffDisposition.HandedOff), ct)
                .GetAwaiter().GetResult();
            if (result is not { Stage: TaskHandoffStage.Activated, Disposition: TaskHandoffDisposition.HandedOff } ||
                result.ActiveExecutorId != target.ExecutorId) return false;
        }
        ct.ThrowIfCancellationRequested();
        transaction.Commit();
        if (transfer) Console.WriteLine(offline ? "database.backup_handoff_offline" : "database.backup_handoff_core");
        return true;
    }

    private Owner? ReadOwner() => db.Database.SqlQuery<Owner>($"""
        SELECT OperationId, ExecutorId, DueAtUtcTicks FROM db_backup_executors WHERE InstanceId={instance}
        """).SingleOrDefault();

    private bool Settled() => previous == null || db.Database.SqlQuery<int>($"""
        SELECT 1 AS Value FROM db_backup_claims
        WHERE InstanceId={instance} AND OperationId={previous.OperationId}
            AND State IN ('Completed','Failed')
        """).Any();

    private bool Ready() => !admission.IsCancellationRequested && schedule.NextDueAt <= clock.GetUtcNow() &&
        db.Database.CurrentTransaction == transaction && ReadOwner() == previous;

    private bool Activate()
    {
        // TryClaim checks every earlier claim, including pending operations without a queue
        // receipt, invalid manifest digests and older policies, in the same write.
        if (!new PostgreSqlBackupClaimLedger(db).TryClaim(schedule.Id, instance, schedule.NextDueAt, target.OperationId))
            return false;
        var changed = previous == null
            ? db.Database.ExecuteSqlInterpolated($"""
                INSERT OR IGNORE INTO db_backup_executors (InstanceId,OperationId,ExecutorId,DueAtUtcTicks)
                VALUES ({instance},{target.OperationId},{target.ExecutorId},{target.DueAtUtcTicks})
                """)
            : db.Database.ExecuteSqlInterpolated($"""
                UPDATE db_backup_executors SET OperationId={target.OperationId},ExecutorId={target.ExecutorId},DueAtUtcTicks={target.DueAtUtcTicks}
                WHERE InstanceId={instance} AND OperationId={previous.OperationId} AND ExecutorId={previous.ExecutorId}
                """);
        return changed == 1;
    }

    private bool Verify() => !admission.IsCancellationRequested && schedule.NextDueAt <= clock.GetUtcNow() &&
        ReadOwner() == target && db.Database.SqlQuery<int>($"""
            SELECT 1 AS Value FROM db_backup_claims WHERE InstanceId={instance} AND ScheduleId={schedule.Id}
              AND DueAtUtc={schedule.NextDueAt.ToUnixTimeSeconds()} AND OperationId={target.OperationId}
              AND State='Pending' AND ManifestDigest IS NULL
            """).Any();

    private bool Current(Guid id, string executor, Owner? owner) =>
        id == instance && owner?.ExecutorId == executor && db.Database.CurrentTransaction == transaction;

    public Task<bool> FreezeExecutorAsync(Guid id, string executor, CancellationToken ct) =>
        Task.FromResult(Current(id, executor, previous) && ReadOwner() == previous);

    public Task<bool> VerifyLastBatchCompletedAsync(Guid id, string executor, CancellationToken ct) =>
        Task.FromResult(Current(id, executor, previous) && Settled());

    public Task<bool> VerifyTargetReadyAsync(Guid id, string executor, CancellationToken ct) =>
        Task.FromResult(Current(id, executor, target) && Ready());

    public Task<bool> ActivateExecutorAsync(Guid id, string executor, CancellationToken ct) =>
        Task.FromResult(Current(id, executor, target) && Activate());

    public Task<bool> VerifyNextTriggerAsync(Guid id, string executor, CancellationToken ct) =>
        Task.FromResult(Current(id, executor, target) && Verify());

    public Task<bool> ResumeExecutorAsync(Guid id, string executor, CancellationToken ct)
    {
        if (!Current(id, executor, previous)) return Task.FromResult(false);
        transaction.Rollback();
        return Task.FromResult(true);
    }
}
