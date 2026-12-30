using RelaxKonOS.Protocol.Databases;
using RelaxKonOS.Server.Components;
using RelaxKonOS.Server.Databases;
using RelaxKonOS.Server.Installations;
using RelaxKonOS.ServerModule.Database.Contracts;

internal sealed class DatabaseMaintenanceEvidenceChecks : IDatabaseQueryHost
{
    private PostgreSqlState primary = null!, secondary = null!;
    private MySqlState mysql = null!;
    private bool unavailable, secondaryUnavailable;
    private readonly List<Guid?> reads = [];

    public Task<PostgreSqlState> ReadPostgreSqlAsync(Guid? instance, CancellationToken ct)
    {
        reads.Add(instance);
        if (unavailable || instance != null && secondaryUnavailable)
            throw new ComponentLifecycleException("database.state_unavailable");
        return Task.FromResult(instance == null ? primary : secondary);
    }

    public Task<MySqlState> ReadMySqlAsync(CancellationToken ct) => unavailable
        ? throw new InstallationException("database.state_unavailable", 503) : Task.FromResult(mysql);
    public Task<PostgreSqlState> ReadPostgreSqlMaintenancePlanAsync(CancellationToken ct) => throw new NotSupportedException();
    public Task<PostgreSqlState> ReadPostgreSqlMigrationPlanAsync(CancellationToken ct) => throw new NotSupportedException();

    internal static async Task RunAsync()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var host = new DatabaseMaintenanceEvidenceChecks();
        var policy = new PostgreSqlBackupSchedule(Guid.NewGuid(), true, 24, 3, true, "v1", DateTimeOffset.UtcNow);
        var original = new PostgreSqlState(true, true, true, "16.4-1", 7, a, 5432, true, true, null, null, null,
            BackupSchedule: policy, Instances: [new(a, 5432), new(b, 5544)]);
        host.primary = original;
        host.secondary = original with { InstanceId = b, Port = 5544, BackupSchedule = null };
        static DatabaseNativeCandidate Pg(string name) =>
            new(DatabaseEngineKind.PostgreSql, DatabaseInstanceSource.NativeService, $"linux/postgresql/16/{name}",
                name, "16", DatabaseServiceState.Running, DatabaseCredentialState.Missing,
                DatabaseMaintenanceEvidence.None, DatabaseBackupState.None, "fingerprint");
        var rows = new[] { Pg("main"), Pg($"rk{a:N}"), Pg($"rk{b:N}"), Pg($"rk{Guid.NewGuid():N}"),
            Pg($"rk{a:N}") with { NativeIdentity = $"linux/postgresql/17/rk{a:N}", Version = "17" } };
        async Task<List<DatabaseNativeCandidate>> Read(bool complete = true)
        {
            var list = rows.ToList();
            if (await LinuxDatabaseMaintenance.EnrichAsync(host, rows[0].Engine, list, default) != complete)
                throw new Exception("Wrong Helper coverage");
            return list;
        }
        var pg = await Read();
        if (!host.reads.SequenceEqual(new Guid?[] { null, b }) || pg[0] != rows[0] || pg[3] != rows[3] || pg[4] != rows[4] ||
            pg[1] is not { MaintenanceEvidence: DatabaseMaintenanceEvidence.Verified, BackupState: DatabaseBackupState.Scheduled } ||
            pg[2] is not { MaintenanceEvidence: DatabaseMaintenanceEvidence.Verified, BackupState: DatabaseBackupState.None })
            throw new Exception("PostgreSQL maintenance or schedule escaped its exact cluster");
        host.primary = original with { InstanceId = null, Instances = [], BackupSchedule = null };
        if (!(await Read()).SequenceEqual(rows)) throw new Exception("Uninitialized PostgreSQL package claimed a cluster");
        host.primary = original;
        host.secondaryUnavailable = true;
        if (!(await Read(false)).SequenceEqual(rows))
            throw new Exception("Partial Helper outage left PostgreSQL maintenance or backup evidence");
        host.secondaryUnavailable = false;
        var secondary = host.secondary;
        foreach (var inventory in new IReadOnlyList<PostgreSqlInstanceSummary>?[]
        {
            null, [], [new(b, 5544)], [new(a, 5433), new(b, 5544)],
            [new(b, 5544), new(b, 5544)], [new(a, 5432), new(b, 5544), new(b, 5544)],
            [null!, new(b, 5544)]
        })
        {
            host.secondary = secondary with { Instances = inventory };
            if (!(await Read(false)).SequenceEqual(rows))
                throw new Exception("Mixed PostgreSQL inventories left maintenance or backup evidence");
        }
        host.secondary = secondary with { Revision = 9, Instances = [new(b, 5544), new(a, 5432)] };
        if (!(await Read()).SequenceEqual(pg))
            throw new Exception("Instance order or independent revisions changed PostgreSQL maintenance evidence");
        Console.WriteLine("PASS PostgreSQL partial Helper outage and inventory drift discard staged maintenance and schedules.");
        foreach (var inconsistent in new[] { original, secondary with { Revision = 0 }, secondary with { Port = 5432 },
            secondary with { Version = "16.5-1" }, secondary with { Managed = false }, secondary with { DataDeleted = true } })
        {
            host.secondary = inconsistent;
            if (!(await Read(false)).SequenceEqual(rows))
                throw new Exception("Contradictory secondary identity left verified primary or backup state");
        }
        host.secondary = secondary;
        foreach (var inconsistent in new[] { original with { Revision = 0 }, original with { Port = 5555 },
            original with { InstanceId = Guid.NewGuid() }, original with { Instances = null },
            original with { Instances = [new(a, 5432), new(b, 5432)] } })
        {
            host.primary = inconsistent;
            host.reads.Clear();
            if (!(await Read(false)).SequenceEqual(rows) || !host.reads.SequenceEqual(new Guid?[] { null }))
                throw new Exception("Invalid primary ownership caused additional queries or retained evidence");
        }
        Console.WriteLine("PASS PostgreSQL contradictory instance, reserved port, version or revision discards the full maintenance batch.");
        foreach (var state in new[] { original with { PendingOperationId = Guid.NewGuid() },
            original with { ProblemCode = "database.configuration_changed" }, original with { Managed = false },
            original with { PackageRemoved = true }, original with { DataDeleted = true },
            original with { Running = false }, original with { ConnectionVerified = false } })
        {
            host.primary = state;
            var target = (await Read())[1];
            if (target.MaintenanceEvidence == DatabaseMaintenanceEvidence.Verified || target.BackupState != DatabaseBackupState.None)
                throw new Exception("Unverified PostgreSQL instance inherited backup or maintenance");
        }
        host.unavailable = true;
        if (!(await Read(false)).SequenceEqual(rows)) throw new Exception("Missing Helper hid PostgreSQL");
        DatabaseNativeCandidate My(string unit) => Pg(unit) with
            { NativeIdentity = $"linux/mysql/{unit}", Engine = DatabaseEngineKind.MySql, Version = null };
        rows = [My("mysql.service"), My($"relaxkonos-mysql-{a:N}.service"), My($"relaxkonos-mysql-{b:N}.service")];
        if (!(await Read(false)).SequenceEqual(rows)) throw new Exception("Missing Helper hid MySQL");
        host.unavailable = false;
        host.mysql = new(true, 3, true, a, true, true, null, null, null, Version: "8.4.13");
        var my = await Read();
        if (my[0] != rows[0] || my[2] != rows[2] ||
            my[1] is not { MaintenanceEvidence: DatabaseMaintenanceEvidence.Verified, Version: "8.4.13" })
            throw new Exception("MySQL maintenance escaped its exact systemd unit");
        var valid = host.mysql;
        host.mysql = valid with { InstanceId = null };
        if (!(await Read()).SequenceEqual(rows)) throw new Exception("Uninitialized MySQL package claimed a unit");
        foreach (var invalid in new[] { valid with { Version = null }, valid with { Version = "8.0.1" },
            valid with { Revision = 0 }, valid with { InstanceId = Guid.Empty } })
        {
            host.mysql = invalid;
            if (!(await Read(false)).SequenceEqual(rows)) throw new Exception("Invalid MySQL ledger granted maintenance");
        }
        Console.WriteLine("PASS MySQL invalid owner, revision or package version retains only native rows.");
        host.mysql = valid with { ProblemCode = "database.package_identity_changed" };
        if ((await Read())[1] is not { MaintenanceEvidence: DatabaseMaintenanceEvidence.Drifted, Version: null })
            throw new Exception("Drifted MySQL reported verified");
        Console.WriteLine("PASS exact PostgreSQL and MySQL maintenance identity, schedule isolation and Helper loss.");
    }
}
