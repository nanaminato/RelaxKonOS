using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Databases;
using RelaxKonOS.Server.Databases;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Storage.Sqlite;

internal sealed class DatabaseObservationChecks : IDatabaseObservationSource
{
    internal readonly List<DatabaseNativeCandidate> candidates = [];
    internal int DiscoveryCalls;
    internal bool NativeUnavailable;
    internal string ActiveServerIdentity = "pg-cluster-16-main-uuid";
    internal bool DenyObjectQuery;

    public Task<DatabaseDiscoveryResult> DiscoverAsync(ObservationScope scope, DatabaseEngineKind engine, CancellationToken ct)
    {
        DiscoveryCalls++;
        if (NativeUnavailable)
        {
            var id = engine == DatabaseEngineKind.PostgreSql ? "database.postgresql" : "database.mysql";
            return Task.FromResult(new DatabaseDiscoveryResult(ObservationSourceStatus.Failed, [],
                [new(id, "database.unitDiscoveryUnavailable", true)]));
        }
        var matched = candidates.Where(c => c.Engine == engine).ToArray();
        return Task.FromResult(new DatabaseDiscoveryResult(ObservationSourceStatus.Succeeded, matched, []));
    }

    public Task<DatabaseConnectionProbe> VerifyConnectionAsync(DatabaseNativeCandidate target, Guid credentialRef, CancellationToken ct) =>
        Task.FromResult(new DatabaseConnectionProbe(DatabaseConnectionState.Verified, ActiveServerIdentity, target.Version));

    public Task<DatabaseObjectQueryResult> QueryObjectsAsync(DatabaseNativeCandidate target, string expectedServerIdentity,
        Guid credentialRef, string? parentRef, CancellationToken ct)
    {
        if (DenyObjectQuery)
            return Task.FromResult(new DatabaseObjectQueryResult(ObservationSourceStatus.Failed, [], "database.queryDenied"));
        return Task.FromResult(new DatabaseObjectQueryResult(ObservationSourceStatus.Succeeded,
            [("database", "app_prod", "app_owner")], null));
    }

    private static void CheckMySqlTrust(DatabaseLogin login)
    {
        var file = Path.Combine(Path.GetTempPath(), $"rk-ca-{Guid.NewGuid():N}.pem");
        try
        {
            using var db = DatabaseSqlReader.Connect(login, false, file);
            var options = new MySqlConnector.MySqlConnectionStringBuilder(db.ConnectionString);
            if (options.SslCa != file || options.SslMode != MySqlConnector.MySqlSslMode.VerifyFull ||
                options.AllowPublicKeyRetrieval || DatabaseProfiles.CaRevision(file) != null ||
                DatabaseProfiles.CaRevision("relative.pem") != null || DatabaseProfiles.CaRevision(@"\\host\file") != null)
                throw new Exception("Unexpected MySQL certificate policy");
            using var key = System.Security.Cryptography.RSA.Create(2048);
            var request = new System.Security.Cryptography.X509Certificates.CertificateRequest(
                "CN=fixture", key, System.Security.Cryptography.HashAlgorithmName.SHA256,
                System.Security.Cryptography.RSASignaturePadding.Pkcs1);
            using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(5));
            File.WriteAllText(file, cert.ExportCertificatePem());
            var first = DatabaseProfiles.CaRevision(file);
            File.AppendAllText(file, "\n" + cert.ExportCertificatePem());
            var next = DatabaseProfiles.CaRevision(file);
            if (first == null || next == null || first == next) throw new Exception("CA replacement was missed");
            File.AppendAllText(file, "\ninvalid");
            if (DatabaseProfiles.CaRevision(file) != null) throw new Exception("Invalid PEM accepted");
            File.WriteAllBytes(file, new byte[65537]);
            if (DatabaseProfiles.CaRevision(file) != null) throw new Exception("Oversized CA file accepted");
            Console.WriteLine("PASS MySQL profile trust file validation, revision and VerifyFull.");
        }
        finally { File.Delete(file); }
    }

    private static void CheckProfiles(ObservationScope scope)
    {
        var login = new DatabaseLogin("127.0.0.1", 5432, "demo", "reader", "test-secret", "123");
        if (!login.Valid("postgresql", true) || login.Valid("mysql", false) ||
            (login with { Host = "192.0.2.4" }).Valid("postgresql", true) ||
            (login with { Host = "127.0.0.1,192.0.2.4" }).Valid("postgresql", false) ||
            login.ToString().Contains(login.Password))
            throw new Exception("SQL profile validation failed");
        using var pg = DatabaseSqlReader.Connect(login, true, null);
        using var my = DatabaseSqlReader.Connect(login, false, null);
        if (pg.Database != login.Database || my.Database != login.Database)
            throw new Exception("SQL driver configuration failed");
        CheckMySqlTrust(login);
        var config = new ConfigurationManager();
        for (int n = 0; n < 2; n++)
        {
            var section = config.GetSection($"DatabaseObservation:Profiles:{n}");
            section["SubjectId"] = scope.SubjectId.ToString();
            section["WorkspaceId"] = scope.WorkspaceId.ToString();
            section["Name"] = "Demo";
            section["Engine"] = "postgresql";
        }
        using var profiles = new DatabaseProfiles(config);
        List<DatabaseNativeCandidate> rows = [];
        List<ObservationIssue> issues = [];
        profiles.Apply(scope with { WorkspaceId = Guid.NewGuid() }, DatabaseEngineKind.PostgreSql, rows, issues, "database");
        profiles.Apply(scope with { SubjectId = Guid.NewGuid() }, DatabaseEngineKind.PostgreSql, rows, issues, "database");
        profiles.Apply(scope, DatabaseEngineKind.MySql, rows, issues, "database");
        if (rows.Count != 0 || issues.Count != 0) throw new Exception("Foreign SQL profile disclosed");
        profiles.Apply(scope, DatabaseEngineKind.PostgreSql, rows, issues, "database");
        if (rows.Single() is not { Login: null, CredentialState: DatabaseCredentialState.KeyUnavailable } ||
            issues.Single().Code != "database.ambiguousBinding")
            throw new Exception("Ambiguous SQL profile not rejected");
        Console.WriteLine("PASS SQL profile scope, duplicates, literal address and native loopback checks.");
    }

    // Read-only host check. No connection profiles, database logins or maintenance requests.
    internal static async Task CheckExternalMySqlAsync()
    {
        using var profiles = new DatabaseProfiles(new ConfigurationBuilder().Build());
        var host = new HostDatabaseObservationSource(profiles);
        var observer = new DatabaseObserver(host);
        var scope = new ObservationScope("external-mysql", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            "databases", ObservationPolicy.Databases, null);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var native = await host.DiscoverAsync(scope, DatabaseEngineKind.MySql, timeout.Token);
        var service = native.Candidates.Single(c => c.NativeIdentity == "linux/mysql/mysql.service");
        if (service.ServiceState != DatabaseServiceState.Running || service.Source != DatabaseInstanceSource.NativeService)
            throw new Exception("Expected a running external mysql.service");
        var view = await observer.ObserveInstancesAsync(scope, DatabaseEngineKind.MySql, true,
            _ => Task.FromResult(true), timeout.Token);
        var item = view.Items.Single(x => x.DisplayName == service.DisplayName);
        if (item.ServiceState != DatabaseServiceState.Running || item.MaintenanceEvidence != DatabaseMaintenanceEvidence.None ||
            item.BackupState != DatabaseBackupState.None || item.Maintenance.Availability != ActionAvailability.Denied ||
            item.TestConnection.Availability != ActionAvailability.Denied || item.ObserveObjects.Availability != ActionAvailability.Denied ||
            item.CredentialRef != null || item.CredentialState != DatabaseCredentialState.Missing)
            throw new Exception("External MySQL acquired ownership or access without evidence");
        Console.WriteLine("PASS Linux running external mysql.service discovered without ledger, maintenance, backup, credentials or connection rights.");
    }

    internal static async Task RunAsync()
    {
        await DatabaseMaintenanceEvidenceChecks.RunAsync();
        var source = new DatabaseObservationChecks();
        var observer = new DatabaseObserver(source);
        var scope = new ObservationScope("host-1", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            "databases", ObservationPolicy.Databases, null);

        CheckProfiles(scope);

        // Unauthorized call must never reach provider
        try
        {
            await observer.ObserveInstancesAsync(scope, DatabaseEngineKind.PostgreSql, false, _ => Task.FromResult(false), default);
            throw new Exception("Unauthorized database observation succeeded");
        }
        catch (UnauthorizedAccessException) { }
        if (source.DiscoveryCalls != 0) throw new Exception("Unauthorized call reached database provider");

        // B01 + B02: Two engines, multiple clusters, container on same port, explicit remote, drifted maintenance & unavailable key
        source.candidates.AddRange([
            new(DatabaseEngineKind.PostgreSql, DatabaseInstanceSource.NativeService, "pg/16/main", "PostgreSQL 16 main",
                "16.4", DatabaseServiceState.Running, DatabaseCredentialState.Available, DatabaseMaintenanceEvidence.Verified,
                DatabaseBackupState.Scheduled, "fp-pg-16-main"),
            new(DatabaseEngineKind.PostgreSql, DatabaseInstanceSource.ExplicitRemote, "remote/db.internal:5432", "Remote PG",
                "16.2", DatabaseServiceState.Running, DatabaseCredentialState.KeyUnavailable, DatabaseMaintenanceEvidence.None,
                DatabaseBackupState.None, "fp-pg-remote"),
            new(DatabaseEngineKind.MySql, DatabaseInstanceSource.NativeService, "mysql/default", "MySQL 8.0",
                "8.0.39", DatabaseServiceState.Running, DatabaseCredentialState.Available, DatabaseMaintenanceEvidence.Drifted,
                DatabaseBackupState.None, "fp-mysql-default")
        ]);

        Task<bool> Allow(CancellationToken _) => Task.FromResult(true);
        var pg = await observer.ObserveInstancesAsync(scope, DatabaseEngineKind.PostgreSql, true, Allow, default,
            containers: _ => Task.FromResult<IReadOnlyList<DatabaseNativeCandidate>?>([
                new(DatabaseEngineKind.PostgreSql, DatabaseInstanceSource.Container, "docker/pg-5432", "Container pg-5432",
                    null, DatabaseServiceState.Running, DatabaseCredentialState.Missing, DatabaseMaintenanceEvidence.None,
                    DatabaseBackupState.None, "fp-pg-container") ]));
        var mysql = await observer.ObserveInstancesAsync(scope, DatabaseEngineKind.MySql, true, Allow, default);
        if (pg.Items.Count != 3 || mysql.Items.Count != 1) throw new Exception("Engine isolation mismatch");
        var nativePg = pg.Items.Single(i => i.Source == DatabaseInstanceSource.NativeService);
        var containerPg = pg.Items.Single(i => i.Source == DatabaseInstanceSource.Container);
        var remotePg = pg.Items.Single(i => i.Source == DatabaseInstanceSource.ExplicitRemote);
        var nativeMySql = mysql.Items.Single();

        // Maintenance strictly requires NativeService + Verified evidence
        if (nativePg.Maintenance.Availability != ActionAvailability.RequiresConfirmation ||
            containerPg.Maintenance.Availability != ActionAvailability.Denied ||
            remotePg.Maintenance.Availability != ActionAvailability.Denied ||
            nativeMySql.Maintenance.Availability != ActionAvailability.Denied)
            throw new Exception("Maintenance boundary violated");

        // KeyUnavailable disables connection without resetting accounts
        if (remotePg.TestConnection.Availability != ActionAvailability.Denied ||
            remotePg.TestConnection.ReasonCode != "database.keyUnavailable")
            throw new Exception("Missing key did not block connection safely");

        // Scoped connection test & object observation
        var cred = nativePg.CredentialRef!.Value;
        var generation = Guid.NewGuid();
        var scoped = await observer.ObserveInstancesAsync(scope, DatabaseEngineKind.PostgreSql, true, Allow, default, generation);
        var scopedPg = scoped.Items.Single(item => item.Source == DatabaseInstanceSource.NativeService);
        var scopedCred = scopedPg.CredentialRef!.Value;
        if (scopedCred == cred || await observer.TestConnectionAsync(scope, DatabaseEngineKind.PostgreSql,
                scopedPg.InstanceRef, cred, Allow, default, generation) != null)
            throw new Exception("Forged credential binding accepted");
        var nextGeneration = Guid.NewGuid();
        var scopedConnection = await observer.TestConnectionAsync(scope, DatabaseEngineKind.PostgreSql,
            scopedPg.InstanceRef, scopedCred, Allow, default, generation);
        if (scopedPg.InstanceRef == nativePg.InstanceRef || scopedConnection?.ConnectionRef is not { } connectionRef ||
            await observer.TestConnectionAsync(scope, DatabaseEngineKind.PostgreSql, scopedPg.InstanceRef, cred,
                Allow, default, nextGeneration) != null ||
            await observer.ObserveObjectsAsync(scope, DatabaseEngineKind.PostgreSql, scopedPg.InstanceRef,
                connectionRef, scopedCred, null, Allow, default, nextGeneration) != null)
            throw new Exception("Old database generation retained its native references");
        Console.WriteLine("PASS database observation generation isolation.");
        var conn = await observer.TestConnectionAsync(scope, DatabaseEngineKind.PostgreSql, nativePg.InstanceRef, cred, Allow, default)
            ?? throw new Exception("Connection test failed");
        if (conn.State != DatabaseConnectionState.Verified || conn.ConnectionRef == null)
            throw new Exception("Missing verified connection reference");

        var objects = await observer.ObserveObjectsAsync(scope, DatabaseEngineKind.PostgreSql, nativePg.InstanceRef,
            conn.ConnectionRef, cred, null, Allow, default) ?? throw new Exception("Object observation failed");
        if (objects.Objects.Summary.Outcome != ObservationOutcome.Complete || objects.Objects.Items.Single().Name != "app_prod")
            throw new Exception("Missing database object");

        // Query permission denied must NEVER appear as confirmed empty
        source.DenyObjectQuery = true;
        var denied = await observer.ObserveObjectsAsync(scope, DatabaseEngineKind.PostgreSql, nativePg.InstanceRef,
            conn.ConnectionRef, cred, null, Allow, default) ?? throw new Exception("Missing denied response");
        if (denied.Objects.Summary.Outcome == ObservationOutcome.Complete || denied.Objects.Items.Count != 0 ||
            !denied.Objects.Summary.Sources.Single().Issues.Any(i => i.Code == "database.queryDenied"))
            throw new Exception("Query denial masked as confirmed empty");
        source.DenyObjectQuery = false;

        var original = source.candidates[0];
        source.candidates[0] = original with { ConfigFingerprint = "re-sealed" };
        if (await observer.TestConnectionAsync(scope, DatabaseEngineKind.PostgreSql, nativePg.InstanceRef,
                cred, Allow, default) != null ||
            await observer.ObserveObjectsAsync(scope, DatabaseEngineKind.PostgreSql, nativePg.InstanceRef,
                conn.ConnectionRef, cred, null, Allow, default) != null)
            throw new Exception("Rotated SQL profile accepted stale references");
        source.candidates[0] = original;

        // Same-port target replacement invalidates existing ConnectionRef
        source.ActiveServerIdentity = "different-instance-on-same-port";
        if (await observer.ObserveObjectsAsync(scope, DatabaseEngineKind.PostgreSql, nativePg.InstanceRef,
            conn.ConnectionRef, cred, null, Allow, default) != null)
            throw new Exception("Stale connection reused after target replacement");

        // B03: Concurrent dual schedulers + restart on the same due slot yield exactly one backup claim
        var tempDb = Path.Combine(Path.GetTempPath(), $"relaxkonos-db-claims-{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<RelaxKonOsDbContext>().UseSqlite(
                new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = tempDb, Pooling = false }.ToString()).Options;
            await using (var init = new RelaxKonOsDbContext(options))
            {
                await init.Database.EnsureCreatedAsync();
                await new PostgreSqlBackupClaimLedger(init).ProvisionAsync(default);
            }
            var scheduleId = Guid.NewGuid();
            var instanceId = Guid.NewGuid();
            var dueAt = DateTimeOffset.UtcNow.AddHours(-4);
            var policy = new PostgreSqlBackupSchedule(scheduleId, true, 1, 3, true, "18", dueAt);
            var op1 = Guid.NewGuid();
            var op2 = Guid.NewGuid();

            async Task<bool> RaceClaim(Guid opId)
            {
                await using var ctx = new RelaxKonOsDbContext(options);
                return PostgreSqlBackupHandoff.Reserve(ctx, instanceId, policy, opId, opId == op2,
                    TimeProvider.System, default);
            }

            var race = await Task.WhenAll(Task.Run(() => RaceClaim(op1)), Task.Run(() => RaceClaim(op2)));
            if (race.Count(ok => ok) != 1) throw new Exception("Dual schedulers both claimed the same due slot");
            var winner = race[0] ? op1 : op2;

            // Restart inspection sees unresolved Pending claim and blocks re-run
            await using (var reopened = new RelaxKonOsDbContext(options))
            {
                var ledger = new PostgreSqlBackupClaimLedger(reopened);
                var executor = winner == op2 ? "postgresql.offline" : "postgresql.core";
                if (!await reopened.Database.SqlQuery<int>($"""
                    SELECT 1 AS Value FROM db_backup_executors
                    WHERE InstanceId={instanceId} AND OperationId={winner} AND ExecutorId={executor}
                    """).AnyAsync()) throw new Exception("Executor and claimed operation diverged");
                var pending = await ledger.InspectSlotAsync(scheduleId, instanceId, dueAt, default);
                if (pending is not { State: "Pending" } || pending.OperationId != winner ||
                    ledger.TryClaim(scheduleId, instanceId, dueAt, Guid.NewGuid()) ||
                    ledger.TryClaim(scheduleId, instanceId, dueAt.AddHours(1), Guid.NewGuid()) ||
                    ledger.TryClaim(Guid.NewGuid(), instanceId, dueAt.AddHours(1), Guid.NewGuid()))
                    throw new Exception("Pending backup claim was bypassed after restart");

                var digest = new string('A', 64);
                foreach (var stale in new[] {
                    pending with { InstanceId = Guid.NewGuid() }, pending with { ScheduleId = Guid.NewGuid() },
                    pending with { DueAtUtcTicks = pending.DueAtUtcTicks + 1 },
                    pending with { DueAtUtc = pending.DueAtUtc + 1 }, pending with { OperationId = Guid.NewGuid() },
                    pending with { ExecutorId = executor == "postgresql.core" ? "postgresql.offline" : "postgresql.core" }
                })
                    if (await ledger.CompleteAsync(stale, BackupClaimState.Completed, digest, default))
                        throw new Exception("Stale reservation certified a backup");
                if (await ledger.CompleteAsync(pending, BackupClaimState.Failed, digest, default))
                    throw new Exception("A failed claim accepted a verified manifest");
                await reopened.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE db_backup_claims SET ManifestDigest={digest} WHERE OperationId={winner}");
                if (await ledger.CompleteAsync(pending, BackupClaimState.Completed, digest, default))
                    throw new Exception("Changed reservation was overwritten");
                await reopened.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE db_backup_claims SET ManifestDigest=NULL WHERE OperationId={winner}");
                Console.WriteLine("PASS backup settlement rechecks claimed slot, owner and absence of a prior digest.");
                if (!await ledger.CompleteAsync(pending, BackupClaimState.Completed, digest, default) ||
                    await ledger.InspectSlotAsync(scheduleId, instanceId, dueAt, default) is not { State: "Completed", ManifestDigest: var d } ||
                    d != digest)
                    throw new Exception("Completed backup claim not persisted");
                if (ledger.TryClaim(scheduleId, instanceId, dueAt.AddHours(-1), Guid.NewGuid()))
                    throw new Exception("Backup schedule accepted clock rollback");

                foreach (var invalid in new[] { new string('a', 64), new string('Z', 64), digest + "\0" })
                {
                    await reopened.Database.ExecuteSqlInterpolatedAsync(
                        $"UPDATE db_backup_claims SET ManifestDigest={invalid} WHERE OperationId={winner}");
                    if (await ledger.IsCompletedAsync(winner, default) ||
                        ledger.TryClaim(scheduleId, instanceId, dueAt.AddHours(1), Guid.NewGuid()))
                        throw new Exception("Malformed digest authorized another backup");
                }
                await reopened.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE db_backup_claims SET State='Failed', ManifestDigest={digest} WHERE OperationId={winner}");
                if (ledger.TryClaim(scheduleId, instanceId, dueAt.AddHours(1), Guid.NewGuid()))
                    throw new Exception("Contradictory failed claim authorized another backup");
                await reopened.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE db_backup_claims SET State='Completed' WHERE OperationId={winner}");
                if (!ledger.TryClaim(scheduleId, Guid.NewGuid(), dueAt, Guid.NewGuid()))
                    throw new Exception("Invalid backup blocked an independent instance");
                await reopened.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE db_backup_claims SET ManifestDigest={digest} WHERE OperationId={winner}");
                if (!await ledger.IsCompletedAsync(winner, default))
                    throw new Exception("Valid manifest rejected");

                async Task<bool> NextSlot(int hours)
                {
                    await using var db = new RelaxKonOsDbContext(options);
                    return PostgreSqlBackupHandoff.Reserve(db, instanceId, policy with { NextDueAt = dueAt.AddHours(hours) },
                        Guid.NewGuid(), hours == 2, TimeProvider.System, default);
                }
                var attempts = await Task.WhenAll(Task.Run(() => NextSlot(1)), Task.Run(() => NextSlot(2)));
                if (attempts.Count(ok => ok) != 1)
                    throw new Exception("Different due times bypassed backup exclusion");
                var owner = attempts[1] ? "postgresql.offline" : "postgresql.core";
                if (!await reopened.Database.SqlQuery<int>($"""
                    SELECT 1 AS Value FROM db_backup_executors e JOIN db_backup_claims c
                      ON e.InstanceId=c.InstanceId AND e.OperationId=c.OperationId
                    WHERE c.InstanceId={instanceId} AND c.State='Pending' AND e.ExecutorId={owner}
                    """).AnyAsync()) throw new Exception("Concurrent handoff lost slot ownership");
            }
        }
        finally
        {
            if (File.Exists(tempDb)) File.Delete(tempDb);
        }

        Console.WriteLine("PASS database scoped observation, maintenance separation, target replacement rejection and backup claim deduplication.");
    }
}
