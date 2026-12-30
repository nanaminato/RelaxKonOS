using System.Text.Json;
using RelaxKonOS.ManagedRuntimes.MySql;
using RelaxKonOS.ManagedRuntimes.PostgreSql;
using RelaxKonOS.Protocol.Databases;
using RelaxKonOS.Server.Components;
using RelaxKonOS.Server.Installations;
using RelaxKonOS.ServerModule.Database.Contracts;

namespace RelaxKonOS.Server.Databases;

internal static class LinuxDatabaseMaintenance
{
    // Native discovery is independent of the Helper. A version or a listening port is never an owner.
    internal static async Task<bool> EnrichAsync(IDatabaseQueryHost host, DatabaseEngineKind engine,
        List<DatabaseNativeCandidate> candidates, CancellationToken ct)
    {
        if (candidates.Count == 0) return true;
        try
        {
            if (engine == DatabaseEngineKind.MySql)
            {
                if (!candidates.Any(c => c.NativeIdentity.StartsWith("linux/mysql/relaxkonos-mysql-", StringComparison.Ordinal)))
                    return true;
                var mysql = await host.ReadMySqlAsync(ct);
                if (!mysql.Supported || !mysql.Installed || mysql.InstanceId is not Guid id) return true;
                if (id == Guid.Empty || mysql.Revision < 1 ||
                    mysql.Version is null || MySqlMaintenancePolicy.Artifacts(mysql.Version) is null) return false;
                var index = Find($"linux/mysql/{MySqlBootstrapPolicy.Plan(id).ServiceName}");
                if (index < 0) return true;
                var item = candidates[index];
                var evidence = Evaluate(item, mysql.PendingOperationId, mysql.ProblemCode, mysql.Running, mysql.Verified);
                candidates[index] = item with
                {
                    MaintenanceEvidence = evidence,
                    Version = evidence == DatabaseMaintenanceEvidence.Verified ? mysql.Version : item.Version
                };
                return true;
            }
            if (engine != DatabaseEngineKind.PostgreSql) return true;
            var primary = await host.ReadPostgreSqlAsync(null, ct);
            if (!primary.Supported || !primary.Managed || !primary.Installed ||
                primary.PackageRemoved || primary.DataDeleted) return true;
            if (primary.Instances == null || primary.Revision < 1) return false;
            var major = primary.Version?.Split('.')[0] switch { "16" => 16, "17" => 17, "18" => 18, _ => 0 };
            var summaries = primary.Instances;
            if (major == 0 || summaries.Any(x => x is null || x.Id == Guid.Empty || x.Port is < 1024 or > 65535) ||
                summaries.DistinctBy(x => x.Id).Count() != summaries.Count ||
                summaries.DistinctBy(x => x.Port).Count() != summaries.Count) return false;
            // Package installation can precede initialization of the first cluster.
            if (primary.InstanceId is not Guid owner) return summaries.Count == 0;
            if (!summaries.Contains(new PostgreSqlInstanceSummary(owner, primary.Port))) return false;
            // Each Helper query holds its own read lock. Publish evidence only after
            // every selected cluster has reported the same set of identities and ports.
            var inventory = summaries.ToHashSet();
            var staged = new List<(int Index, DatabaseNativeCandidate Candidate)>();
            foreach (var summary in summaries)
            {
                ct.ThrowIfCancellationRequested();
                var plan = PostgreSqlInitializationPlanner.Create(summary.Id, summary.Port, major);
                var index = Find($"linux/postgresql/{major}/{plan.ClusterName}");
                if (index < 0) continue;
                var item = candidates[index];
                var pg = primary.InstanceId == summary.Id ? primary : await host.ReadPostgreSqlAsync(summary.Id, ct);
                if (pg.Instances == null || pg.Instances.Count != inventory.Count ||
                    !inventory.SetEquals(pg.Instances)) return false;
                if (!pg.Supported || !pg.Installed || !pg.Managed || pg.PackageRemoved || pg.DataDeleted ||
                    pg.InstanceId != summary.Id || pg.Port != summary.Port || pg.Version != primary.Version ||
                    pg.Revision < 1) return false;
                if (item.Version != pg.Version?.Split('.')[0]) continue;
                var evidence = Evaluate(item, pg.PendingOperationId, pg.ProblemCode, pg.Running, pg.ConnectionVerified);
                staged.Add((index, item with
                {
                    MaintenanceEvidence = evidence,
                    BackupState = evidence == DatabaseMaintenanceEvidence.Verified && pg.BackupSchedule is { Enabled: true }
                        ? DatabaseBackupState.Scheduled : item.BackupState
                }));
            }
            ct.ThrowIfCancellationRequested();
            foreach (var entry in staged) candidates[entry.Index] = entry.Candidate;
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is IOException or TimeoutException or InvalidOperationException
            or ComponentLifecycleException or InstallationException or JsonException or FormatException
            or UnauthorizedAccessException or OperationCanceledException)
        {
            return false;
        }

        int Find(string identity) => candidates.FindIndex(c => c.Engine == engine &&
            c.Source == DatabaseInstanceSource.NativeService && c.NativeIdentity == identity);
    }

    private static DatabaseMaintenanceEvidence Evaluate(DatabaseNativeCandidate item, Guid? pending, string? problem,
        bool running, bool verified)
    {
        if (pending != null || item.ServiceState is not (DatabaseServiceState.Running or DatabaseServiceState.Stopped))
            return DatabaseMaintenanceEvidence.Unavailable;
        if (problem != null || running != (item.ServiceState == DatabaseServiceState.Running) || running && !verified)
            return DatabaseMaintenanceEvidence.Drifted;
        return DatabaseMaintenanceEvidence.Verified;
    }
}
