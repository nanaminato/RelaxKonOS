using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.ModuleHost.Protocol;
using RelaxKonOS.Protocol.Databases;
using RelaxKonOS.Protocol.Installations;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Components;
using RelaxKonOS.Server.Installations;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Storage.Sqlite;
using RelaxKonOS.ServerModule.Database.Contracts;

namespace RelaxKonOS.Server.Databases;

public sealed class PostgreSqlBackupScheduleHost(IPrivilegedOperationTransport helper, InstallationCoordinator installations,
    IServiceScopeFactory scopeFactory, TimeProvider? time = null, bool offline = false)
    : IPostgreSqlBackupScheduleHost, IPostgreSqlBackupLedger
{
    private const string Actor = "system:postgresql-backup-schedule";

    public async Task<PostgreSqlBackupSlot?> ReadDueSlotAsync(CancellationToken cancellationToken)
    {
        var due = await ReadDueScheduleAsync(cancellationToken);
        return due is { } current ? new PostgreSqlBackupSlot(current.Instance, current.Schedule.Id, current.Schedule.NextDueAt) : null;
    }

    private async Task<(Guid Instance, PostgreSqlBackupSchedule Schedule)?> ReadDueScheduleAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            var state = PostgreSqlComponentAdapter.Decode(await helper.ExecuteAsync(
                new PrivilegedOperationRequest(PrivilegedOperationKind.PostgreSqlBackupScheduleQuery), cancellationToken));
            if (!state.Supported || state.PendingOperationId is not null || state.InstanceId is not { } instance
                || state.BackupSchedule is not { } schedule)
                return null;
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetService<RelaxKonOsDbContext>();
            if (db is null) return null;
            var ledger = new PostgreSqlBackupClaimLedger(db);
            await ledger.ProvisionAsync(cancellationToken);
            // Helper advances NextDueAt before the coordinator records success. Reconcile
            // previous slots even if this schedule has since been revoked or replaced.
            foreach (var claim in await ledger.PendingAsync(instance, cancellationToken))
            {
                if (claim.ExactDue is not { } exact || claim.ScheduleId == Guid.Empty ||
                    claim.ExecutorId is not ("postgresql.core" or "postgresql.offline") || claim.ManifestDigest != null)
                    throw new PostgreSqlBackupHostUnavailableException(new InvalidDataException());
                // The current policy can already have advanced or been replaced.
                // Rebuild the original request and require its exact queue fingerprint.
                var original = schedule with { Id = claim.ScheduleId, NextDueAt = exact };
                var operation = FindScheduledOperation(PostgreSqlBackupSchedulePolicy.Request(instance, original),
                    PostgreSqlBackupSchedulePolicy.Key(original));
                if (operation == null || operation.OperationId != claim.OperationId)
                    throw new PostgreSqlBackupHostUnavailableException(new InvalidDataException());
                if (InstallationOperationStore.Active(operation)) continue;
                if (operation.State != InstallationOperationState.Succeeded ||
                    (schedule.LastOperationId == claim.OperationId && schedule.LastOutcome != "database.backup_schedule_verified"))
                {
                    if (!await ledger.CompleteAsync(claim, BackupClaimState.Failed, null, cancellationToken))
                        throw new PostgreSqlBackupHostUnavailableException(new InvalidDataException());
                    continue;
                }
                var copies = state.Backups?.Where(b => b.Id == claim.OperationId).Take(2).ToArray() ?? [];
                // A concurrent poll may have sampled Helper before the queue finished.
                // Only the unchanged due slot can still report its accepted operation.
                if (copies.Length == 0 && schedule.Enabled && schedule.Id == claim.ScheduleId &&
                    schedule.NextDueAt == exact && schedule.LastOperationId != claim.OperationId) continue;
                if (copies is not [{ Automatic: true, RestoreVerified: true } proof] ||
                    !await ledger.CompleteAsync(claim, BackupClaimState.Completed, proof.ManifestHash, cancellationToken))
                    throw new PostgreSqlBackupHostUnavailableException(new InvalidDataException());
            }
            if (!schedule.Enabled
                || schedule.NextDueAt > (time ?? TimeProvider.System).GetUtcNow())
                return null;
            return (instance, schedule);
        }
        catch (Exception error) when (error is ComponentLifecycleException or InstallationException or System.Data.Common.DbException)
        {
            throw new PostgreSqlBackupHostUnavailableException(error);
        }
    }

    public InstallationOperationDto? ReadOperation(Guid operationId) => installations.Get(operationId)?.Operation;

    public InstallationOperationDto? FindScheduledOperation(PostgreSqlInstallationRequest request, string key) =>
        installations.FindByKey(InstallationServiceId.PostgreSqlBackupAutomation, InstallationOperationKind.Configure,
            JsonSerializer.SerializeToElement(request), Actor, key)?.Operation;

    public async Task<InstallationOperationDto?> TryStartScheduledOperationAsync(Guid instance, Guid scheduleId,
        DateTimeOffset dueAt, CancellationToken cancellationToken)
    {
        var due = await ReadDueScheduleAsync(cancellationToken);
        if (due is not { } current || current.Instance != instance
            || current.Schedule.Id != scheduleId || current.Schedule.NextDueAt != dueAt)
            return null;

        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetService<RelaxKonOsDbContext>();
            if (db is null) return null;
            var ledger = new PostgreSqlBackupClaimLedger(db);
            var request = PostgreSqlBackupSchedulePolicy.Request(instance, current.Schedule);
            var key = PostgreSqlBackupSchedulePolicy.Key(current.Schedule);
            var existing = await ledger.InspectSlotAsync(scheduleId, instance, dueAt, cancellationToken);
            if (existing != null)
            {
                var accepted = FindScheduledOperation(request, key);
                return accepted?.OperationId == existing.OperationId ? accepted : null;
            }
            cancellationToken.ThrowIfCancellationRequested();
            return installations.StartScheduledBackup(JsonSerializer.SerializeToElement(request), Actor, key,
                id => PostgreSqlBackupHandoff.Reserve(db, instance, current.Schedule, id, offline,
                    time ?? TimeProvider.System, cancellationToken));
        }
        catch (Exception error) when (error is InstallationException or System.Data.Common.DbException)
        {
            throw new PostgreSqlBackupHostUnavailableException(error);
        }
    }
}
