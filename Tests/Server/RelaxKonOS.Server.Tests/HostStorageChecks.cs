using RelaxKonOS.Server.BackupRecovery;
using RelaxKonOS.Server.Databases;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.ServerModule.Docker.Contracts;
using RelaxKonOS.ServerModule.Git.Contracts;

internal static class HostStorageChecks
{
internal static async Task VerifyPurgeCliAsync()
{
    var temporary = Directory.CreateTempSubdirectory("relaxkonos-purge-cli-");
    try
    {
        var root = temporary.CreateSubdirectory("server").FullName;
        var connection = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
            { DataSource = Path.Combine(root, "relaxkonos.db"), Pooling = false };
        await CreateUserStorageAsync(connection.ToString());
        await HostGlobalMigrationRunner.MigrateAsync(connection.ToString(), default);
        SeedModuleState(root);
        await VerifyGitBuildRetentionAsync(root, connection.ToString());
        VerifyNginxRetention(root);
        if (OperatingSystem.IsWindows()) VerifyPersonalNginxJournal(temporary);
        await FrpcRetentionChecks.RunAsync(root, connection.ToString(), allowed => CheckPurgeCli(root, allowed));
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection(connection.ToString()))
        {
            db.Open();
            VerifyMainLedgerRevision(db, root);
            CheckIncompleteLedgerEvidence(db, root, expected => CheckPurgeCli(root, expected));
        }
        // Closing the last writer removes the WAL sidecars. The first read-only
        // SQLite probe may recreate an empty pair. It must still see the same state.
        var stopped = UninstallPlanCoordinator.ReviewPlatformPurge(root);
        TestAssert.Assert(stopped.CanExecute &&
            stopped.PlanRevision == UninstallPlanCoordinator.ReviewPlatformPurge(root).PlanRevision,
            "A cold WAL database failed its first inspection or returned an unstable revision.");
        VerifyPurgeLedgers(root, expected => CheckPurgeCli(root, expected));
        ProxyPurgeChecks.Run(root, expected => CheckPurgeCli(root, expected));
        await VerifyDeploymentRootsAsync(root, connection.ToString());
        VerifyTailscalePurge(root);
        VerifyTaskRunPurge(root);
        await VerifyEncryptedBackupRetentionAsync(root);
    }
    finally { temporary.Delete(recursive: true); }
}

private static async Task CreateUserStorageAsync(string connection)
{
    await using var db = new RelaxKonOsDbContext(new DbContextOptionsBuilder<RelaxKonOsDbContext>()
        .UseSqlite(connection).Options);
    await db.Database.EnsureCreatedAsync();
}

private static void CheckIncompleteLedgerEvidence(Microsoft.Data.Sqlite.SqliteConnection db, string root,
    Action<bool>? checkCli = null)
{
    using var sql = db.CreateCommand();
    void Run(string text)
    {
        sql.CommandText = text;
        sql.ExecuteNonQuery();
    }

    void Deny(string evidence, bool retainedSubscription = false)
    {
        var plan = UninstallPlanCoordinator.ReviewPlatformPurge(root);
        TestAssert.Assert(!plan.CanExecute && plan.Blockers.Any(b => b.ResourceId == "platform.database") &&
            plan.Blockers.Count == (retainedSubscription ? 2 : 1) &&
            plan.Blockers.Any(b => b.ResourceId == "proxy.subscriptions") == retainedSubscription,
            $"Unverified {evidence} allowed data removal.");
        checkCli?.Invoke(false);
    }

    Run("ALTER TABLE bookmarks RENAME TO undisclosed");
    Deny("missing bookmarks");
    Run("ALTER TABLE undisclosed RENAME TO bookmarks");
    Run("""
        INSERT INTO bookmarks(Id,UserId,Title,Url,CreatedAt)
        VALUES('item1','user1','private-title','https://private-url.test/',CURRENT_TIMESTAMP),
              ('item2','user2','private-title','https://private-url.test/',CURRENT_TIMESTAMP);
        """);
    if (checkCli != null)
    {
        var marker = Path.Combine(root, "module-management", "package-startup.json");
        using (File.Open(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
        try { CheckPurgeCli(root, false, "retained=browser.bookmarks unresolved=platform.modules"); }
        finally { File.Delete(marker); }
        CheckPurgeCli(root, false, "retained=browser.bookmarks");
    }
    foreach (var id in new[] { "item1", "item2" })
    {
        var review = UninstallPlanCoordinator.ReviewPlatformPurge(root);
        TestAssert.Assert(!review.CanExecute && review.Blockers is [{ ResourceId: "browser.bookmarks" }] &&
            !JsonSerializer.Serialize(review).Contains("private-"), "Purge exposed or ignored retained bookmarks.");
        checkCli?.Invoke(false);
        sql.CommandText = $"DELETE FROM bookmarks WHERE Id='{id}'";
        TestAssert.Assert(sql.ExecuteNonQuery() == 1, "Review changed a retained bookmark.");
    }
    checkCli?.Invoke(true);
    Run("ALTER TABLE history_entries RENAME TO undisclosed");
    Deny("missing history");
    Run("ALTER TABLE undisclosed RENAME TO history_entries");
    Run("""
        INSERT INTO history_entries(Id,UserId,Title,Url,VisitCount,FirstVisitedAt,LastVisitedAt)
        VALUES('visit1','user1','private-title','https://private-url.test/',1,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP),
              ('visit2','user2','private-title','https://private-url.test/',1,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP);
        """);
    foreach (var visit in new[] { "visit1", "visit2" })
    {
        var review = UninstallPlanCoordinator.ReviewPlatformPurge(root);
        TestAssert.Assert(!review.CanExecute && review.Blockers is [{ ResourceId: "browser.history" }] &&
            !JsonSerializer.Serialize(review).Contains("private-"), "Purge exposed or ignored retained history.");
        if (checkCli != null) CheckPurgeCli(root, false, "retained=browser.history");
        sql.CommandText = $"DELETE FROM history_entries WHERE Id='{visit}'";
        TestAssert.Assert(sql.ExecuteNonQuery() == 1, "Review changed history.");
    }
    checkCli?.Invoke(true);
    foreach (var name in new[] { "bookmarks", "history_entries", "tunnel_server_profiles", "tunnel_definitions", "tunnel_secrets", "docker_volume_operations", "smb_share_operations", "proxy_subscriptions",
        "proxy_profiles", "proxy_profile_publication", "webserver_operations", "certificate_operations", "application_deployment_roots", "certificate_material_roots", "docker_compose_roots", "nginx_storage_roots", "git_build_roots", "relaxkonos_host_schema_migrations" })
    {
        Run($"ALTER TABLE {name} RENAME TO original; CREATE VIEW {name} AS SELECT * FROM original;");
        Deny(name);
        Run($"DROP VIEW {name}; ALTER TABLE original RENAME TO {name};");
    }
    Run("""
        INSERT INTO proxy_subscriptions(subscription_id,name,profile_id,protected_url,created_at,updated_at)
        VALUES('fixture','fixture','fixture','private-fixture',CURRENT_TIMESTAMP,CURRENT_TIMESTAMP)
        """);
    foreach (var column in new[] { "pending_draft_identity", "pending_draft_previous_identity",
        "pending_draft_retrieved_at", "pending_draft_operation_id", "pending_draft_executor", "pending_draft_slot" })
    {
        Run($"UPDATE proxy_subscriptions SET {column}='orphan'");
        Deny(column, retainedSubscription: true);
        Run($"UPDATE proxy_subscriptions SET {column}=NULL");
    }
    var subscription = UninstallPlanCoordinator.ReviewPlatformPurge(root);
    TestAssert.Assert(!subscription.CanExecute && subscription.Blockers is [{ ResourceId: "proxy.subscriptions" }] &&
        !JsonSerializer.Serialize(subscription).Contains("private-fixture") && subscription.Selection.DestroyBusinessDataIds.Count == 0,
        "Settled subscription was exposed or not protected.");
    checkCli?.Invoke(false);
    sql.CommandText = "DELETE FROM proxy_subscriptions WHERE subscription_id='fixture' AND protected_url='private-fixture'";
    TestAssert.Assert(sql.ExecuteNonQuery() == 1, "Review changed a retained subscription.");
    foreach (var (seed, remove) in new[]
    {
        ("INSERT INTO proxy_profiles VALUES ('fixture','private-profile','mihomo',0,1,CURRENT_TIMESTAMP,CURRENT_TIMESTAMP)",
            "DELETE FROM proxy_profiles WHERE profile_id='fixture' AND name='private-profile'"),
        ("INSERT INTO proxy_profile_publication VALUES (1,'operation','private-profile',1,2,'private-hash','private-selection')",
            "DELETE FROM proxy_profile_publication WHERE selection_id=1 AND configuration_identity='private-hash'")
    })
    {
        Run(seed);
        var plan = UninstallPlanCoordinator.ReviewPlatformPurge(root);
        TestAssert.Assert(!plan.CanExecute && plan.Blockers is [{ ResourceId: "proxy.profiles" }] &&
            !JsonSerializer.Serialize(plan).Contains("private-") && plan.Selection.DestroyBusinessDataIds.Count == 0,
            "An independent profile or its publication record was exposed or not protected.");
        checkCli?.Invoke(false);
        sql.CommandText = remove;
        TestAssert.Assert(sql.ExecuteNonQuery() == 1, "Purge review changed retained profile state.");
    }
    checkCli?.Invoke(true);
    var deployments = Directory.CreateDirectory(Path.Combine(root, "application-deployments")).FullName;
    var catalog = Path.Combine(deployments, "catalog.json");
    File.WriteAllText(catalog, "private-catalog");
    var deployment = UninstallPlanCoordinator.ReviewPlatformPurge(root);
    TestAssert.Assert(!deployment.CanExecute && deployment.Blockers is [{ ResourceId: "application-deployments.state" }] &&
        !JsonSerializer.Serialize(deployment).Contains("private-catalog") && deployment.Selection.DestroyBusinessDataIds.Count == 0,
        "Deployment state was exposed or not protected.");
    checkCli?.Invoke(false);
    TestAssert.Assert(File.ReadAllText(catalog) == "private-catalog", "Review changed a retained catalog.");
    File.Delete(catalog);
    Directory.Delete(deployments);
    var backups = Directory.CreateDirectory(Path.Combine(root, "backup-recovery")).FullName;
    checkCli?.Invoke(true);
    foreach (var entry in new[] { "manifests.json", "objects", "staging" })
    {
        var path = Path.Combine(backups, entry);
        if (entry == "manifests.json") File.WriteAllText(path, "private-manifest");
        else Directory.CreateDirectory(path);
        var plan = UninstallPlanCoordinator.ReviewPlatformPurge(root);
        TestAssert.Assert(!plan.CanExecute && plan.Blockers is [{ ResourceId: "application-deployments.state" }] &&
            !JsonSerializer.Serialize(plan).Contains("private-manifest") && plan.Selection.DestroyBusinessDataIds.Count == 0,
            "Definition backups must survive without a catalog or a recovery key.");
        checkCli?.Invoke(false);
        if (entry == "manifests.json") File.Delete(path);
        else Directory.Delete(path);
    }
    Directory.Delete(backups);
    TestAssert.Assert(UninstallPlanCoordinator.ReviewPlatformPurge(root).CanExecute, "Repair did not clear purge block.");
    checkCli?.Invoke(true);
}

private static void VerifyMainLedgerRevision(Microsoft.Data.Sqlite.SqliteConnection db, string root)
{
    using var command = db.CreateCommand();
    void Execute(string sql)
    {
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
    string Revision()
    {
        var plan = UninstallPlanCoordinator.ReviewPlatformPurge(root);
        TestAssert.Assert(plan.CanExecute, "Settled operation blocked an otherwise valid purge.");
        return plan.PlanRevision;
    }
    // Keep the same connection and file identities. Only a settled receipt changes.
    Execute("PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0;");
    Execute("""
        INSERT INTO firewall_rule_operations(operation_id,owner_hash,request_hash,pending,generation,protected_record)
        VALUES('drift-case','owner','request',0,1,x'11');
        PRAGMA wal_checkpoint(TRUNCATE);
        """);
    var initial = Revision();
    Execute("UPDATE firewall_rule_operations SET protected_record=x'22' WHERE operation_id='drift-case'");
    var committed = Revision();
    TestAssert.Assert(committed != initial && committed == Revision(),
        "Committed WAL update to a settled receipt did not invalidate the previous purge revision.");
    Execute("PRAGMA wal_checkpoint(TRUNCATE)");
    var checkpointed = Revision();
    TestAssert.Assert(checkpointed != initial && checkpointed == Revision(),
        "In-place main database change with empty WAL did not invalidate the purge revision.");
    Execute("DELETE FROM firewall_rule_operations WHERE operation_id='drift-case'; PRAGMA wal_autocheckpoint=1000;");
    Console.WriteLine("PASS Settled receipt changes in the host WAL and checkpointed database invalidate purge approval.");
}

private static void VerifyTailscalePurge(string root)
{
    foreach (var (folder, table, blocker) in new[]
    {
        ("tailscale-operations", "operations", "unresolved=tailscale.operations"),
        ("tailscale-login", "login_operations", "unresolved=tailscale.login")
    })
    {
        var directory = Directory.CreateDirectory(Path.Combine(root, folder));
        var path = Path.Combine(directory.FullName, "operations.db");
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection(
            new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()))
        {
            db.Open();
            using var sql = db.CreateCommand();
            void Write(string text) { sql.CommandText = text; sql.ExecuteNonQuery(); }
            Write($"""
                PRAGMA journal_mode=WAL;
                CREATE TABLE {table} (id TEXT PRIMARY KEY, document BLOB NOT NULL, pending INTEGER NOT NULL CHECK(pending IN (0,1)));
                INSERT INTO {table} VALUES ('{Guid.NewGuid():D}', randomblob(120), 1);
                """);
            CheckPurgeCli(root, false, blocker);
            Write($"UPDATE {table} SET pending=0");
            CheckPurgeCli(root, true);
            var settled = UninstallPlanCoordinator.ReviewPlatformPurge(root);
            Write($"UPDATE {table} SET document=randomblob(120)");
            var changed = UninstallPlanCoordinator.ReviewPlatformPurge(root);
            TestAssert.Assert(changed.CanExecute && settled.PlanRevision != changed.PlanRevision,
                "Changed Tailscale receipt did not invalidate purge approval.");
            Write($"DROP TABLE {table}; CREATE TABLE {table} (id TEXT PRIMARY KEY, document BLOB NOT NULL)");
            CheckPurgeCli(root, false, blocker);
            Write($"DROP TABLE {table}; CREATE VIEW {table} AS SELECT 0 AS pending");
            CheckPurgeCli(root, false, blocker);
        }
        File.Delete(path);
        CheckPurgeCli(root, false, blocker);
        directory.Delete();
        CheckPurgeCli(root, true);
        Console.WriteLine($"PASS {folder} refused pending, missing, unindexed and view journals, approved settled rows and revised changed receipts.");
    }
}

private static void VerifyTaskRunPurge(string root)
{
    const string blocked = "unresolved=tasks.runs";
    var path = Path.Combine(root, "task-plans.db");
    CheckPurgeCli(root, true);
    TestAssert.Assert(!File.Exists(path), "Purge inspection created a task database.");
    foreach (var sidecar in new[] { "-wal", "-shm", "-journal" })
    {
        File.WriteAllText(path + sidecar, "orphan");
        CheckPurgeCli(root, false, blocked);
        File.Delete(path + sidecar);
    }

    _ = new RelaxKonOS.Server.TaskOrchestration.TaskPlanStore(path,
        new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider());
    var cold = UninstallPlanCoordinator.ReviewPlatformPurge(root);
    TestAssert.Assert(cold.CanExecute && cold.PlanRevision == UninstallPlanCoordinator.ReviewPlatformPurge(root).PlanRevision,
        "Cold WAL task inspection did not stabilize.");
    CheckPurgeCli(root, true);
    using var db = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
        { DataSource = path, Pooling = false }.ToString());
    db.Open();
    using var sql = db.CreateCommand();
    void Execute(string text)
    {
        sql.CommandText = text;
        sql.ExecuteNonQuery();
    }
    var before = UninstallPlanCoordinator.ReviewPlatformPurge(root);
    Execute("PRAGMA user_version=7");
    CheckPurgeCli(root, false, blocked);
    Execute("PRAGMA user_version=8");
    CheckPurgeCli(root, true);
    TestAssert.Assert(before.PlanRevision != UninstallPlanCoordinator.ReviewPlatformPurge(root).PlanRevision,
        "An in-place change to the task WAL did not invalidate the plan.");
    Execute("ALTER TABLE task_runs RENAME TO hidden_runs; CREATE VIEW task_runs AS SELECT * FROM hidden_runs");
    CheckPurgeCli(root, false, blocked);
    Execute("DROP VIEW task_runs; ALTER TABLE hidden_runs RENAME TO task_runs");
    CheckPurgeCli(root, true);
    Execute("DROP TABLE task_run_requests");
    CheckPurgeCli(root, false, blocked);
    db.Close();
    File.WriteAllText(path, "private-invalid-ledger");
    CheckPurgeCli(root, false, blocked);
    TestAssert.Assert(File.ReadAllText(path) == "private-invalid-ledger", "Damaged task ledger was overwritten.");
    File.Delete(path);
    CheckPurgeCli(root, true);
}

private static async Task VerifyEncryptedBackupRetentionAsync(string root)
{
    var options = new BackupRecoveryOptions
    {
        RootDirectory = BackupRecoveryOptions.DefaultDirectoryName,
        KeyEncryptionKeyBase64 = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)),
    };
    var store = new BackupRecoveryObjectStore(new TestHostEnvironment(root), options,
        new ConfigurationBackupRecoveryKeyProvider(options));
    var id = Guid.NewGuid();
    var bytes = "test deployment definition"u8.ToArray();
    using var input = new MemoryStream(bytes, writable: false);
    var metadata = await store.WriteAsync(id, "definition", input, default);
    CheckPurgeCli(root, false, "retained=application-deployments.state");
    var restored = await store.ReadAndVerifyAsync(id, "definition", metadata, default);
    TestAssert.Assert(bytes.SequenceEqual(restored), "Purge inspection damaged the encrypted definition.");
}

private static async Task VerifyDeploymentRootsAsync(string root, string connection)
{
    var platform = Path.GetDirectoryName(root)!;
    var content = Directory.CreateDirectory(Path.Combine(platform, "version")).FullName;
    // The Windows CLI fixture uses an absolute store path. The installed hosts
    // also exercise real data junctions and symbolic links.
    if (!OperatingSystem.IsWindows()) Directory.CreateSymbolicLink(Path.Combine(content, "data"), root);
    else content = platform;
    var first = Path.Combine(root, "private-location", "nested");
    var second = Path.Combine(platform, "private-sibling");
    string? Capture(string configured) => DeploymentStorageRoots.Capture(content, configured);
    var a = Capture(OperatingSystem.IsWindows() ? first : "data/private-location/nested");
    var b = Capture(second);
    TestAssert.Assert(a == Path.GetRelativePath(platform, first) && b == "private-sibling" &&
        Capture("data/application-deployments") == null && Capture("data/backup-recovery") == null &&
        Capture(Path.GetDirectoryName(platform)!) == null,
        "Unexpected deployment root classification.");
    var before = UninstallPlanCoordinator.ReviewPlatformPurge(root);
    await HostGlobalMigrationRunner.MigrateAsync(connection, default, [a!, b!]);
    await HostGlobalMigrationRunner.MigrateAsync(connection, default, [a!]);
    await HostGlobalMigrationRunner.MigrateAsync(connection, default);
    var missing = UninstallPlanCoordinator.ReviewPlatformPurge(root);
    TestAssert.Assert(before.CanExecute && missing.CanExecute && before.PlanRevision != missing.PlanRevision &&
        !Directory.Exists(first) && !Directory.Exists(second), "Registration lost, or review created absent directories.");
    foreach (var path in new[] { first, second })
    {
        Directory.CreateDirectory(path);
        var empty = UninstallPlanCoordinator.ReviewPlatformPurge(root);
        TestAssert.Assert(empty.CanExecute && empty.PlanRevision != missing.PlanRevision, "Unbound empty custom root.");
        var catalog = Path.Combine(path, "catalog.json");
        File.WriteAllText(catalog, "private-catalog");
        var plan = UninstallPlanCoordinator.ReviewPlatformPurge(root);
        TestAssert.Assert(!plan.CanExecute && plan.Blockers is [{ ResourceId: "application-deployments.state" }] &&
            !JsonSerializer.Serialize(plan).Contains("private-") && plan.Selection.DestroyBusinessDataIds.Count == 0,
            "Retained custom deployment state was disclosed or lost after changing configuration.");
        CheckPurgeCli(root, false);
        TestAssert.Assert(File.ReadAllText(catalog) == "private-catalog", "CLI changed retained state.");
        File.Delete(catalog);
        Directory.Move(path, path + ".previous");
        Directory.CreateDirectory(path);
        var changed = UninstallPlanCoordinator.ReviewPlatformPurge(root);
        TestAssert.Assert(changed.CanExecute && changed.PlanRevision != empty.PlanRevision, "Empty root substitution ignored.");
        Directory.Delete(path);
        Directory.Delete(path + ".previous");
    }
    if (!OperatingSystem.IsWindows())
    {
        var parent = Path.GetDirectoryName(first)!;
        Directory.Delete(parent);
        Directory.CreateSymbolicLink(parent, platform);
        CheckPurgeCli(root, false);
        Directory.Delete(parent);
        var external = Directory.CreateTempSubdirectory("rk-deployment-alias-");
        var alias = Path.Combine(external.FullName, "alias");
        try
        {
            Directory.CreateSymbolicLink(alias, root);
            TestAssert.Assert(Capture(Path.Combine(alias, "private-location", "nested")) == a,
                "External alias hid a custom deployment root inside platform data.");
        }
        finally
        {
            if (new DirectoryInfo(alias).LinkTarget != null) Directory.Delete(alias);
            external.Delete();
        }
        Directory.Delete(Path.Combine(content, "data"));
    }
    var certs = Path.Combine(platform, "private-certs", "nested");
    var registered = DeploymentStorageRoots.CaptureCertificate(content, certs);
    TestAssert.Assert(registered == Path.GetRelativePath(platform, certs) &&
        DeploymentStorageRoots.CaptureCertificate(content, "data/managed-certificates") == null,
        "Incorrect certificate material root classification.");
    await HostGlobalMigrationRunner.MigrateAsync(connection, default, certificateRoot: registered);
    await HostGlobalMigrationRunner.MigrateAsync(connection, default, certificateRoot: registered);
    await HostGlobalMigrationRunner.MigrateAsync(connection, default);
    var absent = UninstallPlanCoordinator.ReviewPlatformPurge(root);
    Directory.CreateDirectory(certs);
    var vacant = UninstallPlanCoordinator.ReviewPlatformPurge(root);
    TestAssert.Assert(absent.CanExecute && vacant.CanExecute && absent.PlanRevision != vacant.PlanRevision,
        "Empty certificate root not bound to the plan.");
    var key = Path.Combine(certs, "nginx-private.key");
    File.WriteAllText(key, "fixture");
    var kept = UninstallPlanCoordinator.ReviewPlatformPurge(root);
    TestAssert.Assert(!kept.CanExecute && kept.Blockers is [{ ResourceId: "certificates.material" }] &&
        !JsonSerializer.Serialize(kept).Contains("private-certs") && kept.Selection.DestroyBusinessDataIds.Count == 0,
        "Custom certificate files were disclosed or lost after configuration change.");
    CheckPurgeCli(root, false);
    TestAssert.Assert(File.ReadAllText(key) == "fixture", "Review changed certificate files.");
    File.Delete(key);
    Directory.Delete(certs);
    Directory.Delete(Path.GetDirectoryName(certs)!);
    CheckPurgeCli(root, true);
    Console.WriteLine("PASS retained custom certificate directory after configuration change and empty metadata.");

    var nginx = Path.Combine(platform, "private-sites", "nested");
    var nginxRoot = DeploymentStorageRoots.CaptureNginx(content, nginx);
    TestAssert.Assert(nginxRoot == Path.GetRelativePath(platform, nginx) &&
        DeploymentStorageRoots.CaptureNginx(content, Path.Combine(platform, "webserver", "nginx")) == null &&
        DeploymentStorageRoots.CaptureNginx(content, Path.GetDirectoryName(platform)!) == null,
        "Incorrect Nginx root classification.");
    await HostGlobalMigrationRunner.MigrateAsync(connection, default, nginxRoot: nginxRoot);
    await HostGlobalMigrationRunner.MigrateAsync(connection, default, nginxRoot: nginxRoot);
    await HostGlobalMigrationRunner.MigrateAsync(connection, default);
    var absentNginx = UninstallPlanCoordinator.ReviewPlatformPurge(root);
    TestAssert.Assert(absentNginx.CanExecute && !Directory.Exists(nginx), "Review created a missing Nginx directory.");
    Directory.CreateDirectory(nginx);
    var emptyNginx = UninstallPlanCoordinator.ReviewPlatformPurge(root);
    Directory.Move(nginx, nginx + ".old");
    Directory.CreateDirectory(nginx);
    var replacement = UninstallPlanCoordinator.ReviewPlatformPurge(root);
    TestAssert.Assert(emptyNginx.CanExecute && replacement.CanExecute && absentNginx.PlanRevision != emptyNginx.PlanRevision &&
        replacement.PlanRevision != emptyNginx.PlanRevision, "Custom Nginx identity not bound to purge.");
    var site = Path.Combine(nginx, "site.conf");
    File.WriteAllText(site, "private-sentinel");
    var retainedNginx = UninstallPlanCoordinator.ReviewPlatformPurge(root);
    TestAssert.Assert(!retainedNginx.CanExecute && retainedNginx.Blockers is [{ ResourceId: "webserver.nginx" }] &&
        !JsonSerializer.Serialize(retainedNginx).Contains("private-"), "Nginx site lost or disclosed after configuration switch.");
    CheckPurgeCli(root, false, "retained=webserver.nginx");
    TestAssert.Assert(File.ReadAllText(site) == "private-sentinel", "Nginx site changed during preflight.");
    File.Delete(site);
    Directory.Delete(nginx);
    Directory.Delete(nginx + ".old");
    if (!OperatingSystem.IsWindows())
    {
        Directory.CreateSymbolicLink(nginx, platform);
        CheckPurgeCli(root, false, "unresolved=webserver.nginx");
        Directory.Delete(nginx);
    }
    Directory.Delete(Path.GetDirectoryName(nginx)!);
    CheckPurgeCli(root, true);
    Console.WriteLine("PASS custom Nginx registration survived reset and guarded content and directory replacement.");

    var compose = Path.Combine(platform, "private-compose", "nested");
    var relative = DeploymentStorageRoots.CaptureCompose(content, compose);
    TestAssert.Assert(relative == Path.GetRelativePath(platform, compose) &&
        DeploymentStorageRoots.CaptureCompose(content, Path.Combine(platform, "docker-compose")) == null &&
        DeploymentStorageRoots.CaptureCompose(content, Path.Combine(platform, "compose")) == null &&
        DeploymentStorageRoots.CaptureCompose(content, Path.GetDirectoryName(platform)!) == null,
        "Incorrect Docker Compose root classification.");
    await HostGlobalMigrationRunner.MigrateAsync(connection, default, composeRoot: relative);
    await HostGlobalMigrationRunner.MigrateAsync(connection, default, composeRoot: relative);
    await HostGlobalMigrationRunner.MigrateAsync(connection, default);
    var missingCompose = UninstallPlanCoordinator.ReviewPlatformPurge(root, out var missingScope);
    Directory.CreateDirectory(compose);
    var emptyCompose = UninstallPlanCoordinator.ReviewPlatformPurge(root, out var emptyScope);
    TestAssert.Assert(missingCompose.CanExecute && emptyCompose.CanExecute && missingScope != emptyScope &&
        missingCompose.PlanRevision != emptyCompose.PlanRevision, "Unbound Compose location after a configuration change.");
    Directory.Move(compose, compose + ".old");
    Directory.CreateDirectory(compose);
    var replaced = UninstallPlanCoordinator.ReviewPlatformPurge(root, out var newScope);
    TestAssert.Assert(replaced.CanExecute && newScope != emptyScope && replaced.PlanRevision != emptyCompose.PlanRevision,
        "Custom Compose directory replacement did not invalidate a purge plan.");
    Directory.Delete(compose + ".old");
    var source = Path.Combine(Directory.CreateDirectory(Path.Combine(compose, "managed")).FullName, "private-stack.yaml");
    File.WriteAllText(source, "private-source");
    var protectedStack = UninstallPlanCoordinator.ReviewPlatformPurge(root);
    TestAssert.Assert(protectedStack.Blockers is [{ ResourceId: "docker.custom-compose.sources" }] &&
        protectedStack.Selection.DestroyBusinessDataIds.Count == 0 && !JsonSerializer.Serialize(protectedStack).Contains("private-"),
        "Custom Compose sources were disclosed or selected for deletion.");
    CheckPurgeCli(root, false, "retained=docker.custom-compose.sources");
    TestAssert.Assert(File.ReadAllText(source) == "private-source", "Preflight changed custom Compose content.");
    File.Delete(source);
    var store = DockerChecks.NewStackStore(compose, 4);
    var queued = store.Create("fixture", DockerStackOperationKind.Stop, "tester", "key",
        DockerStackValidation.Reference("request"), out _);
    var ledger = Path.Combine(compose, DockerComposePaths.LedgerName);
    var pending = File.ReadAllBytes(ledger);
    CheckPurgeCli(root, false, "unresolved=docker.custom-compose");
    TestAssert.Assert(File.ReadAllBytes(ledger).SequenceEqual(pending), "Purge reconciled a pending custom Compose operation.");
    store.Update(queued.Operation.OperationId, op => op with {
        State = DockerStackOperationState.Succeeded, Stage = DockerStackOperationStage.Completed,
        Cancellable = false, CompletedAt = DateTimeOffset.UtcNow
    }, "completed");
    CheckPurgeCli(root, true);
    CheckInPlaceChange(root, ledger);
    File.Delete(ledger);
    Directory.Delete(Path.Combine(compose, "managed"));
    Directory.Delete(compose);
    Directory.Delete(Path.GetDirectoryName(compose)!);
    if (!OperatingSystem.IsWindows())
    {
        Directory.CreateSymbolicLink(Path.GetDirectoryName(compose)!, platform);
        CheckPurgeCli(root, false, "unresolved=docker.custom-compose");
        Directory.Delete(Path.GetDirectoryName(compose)!);
    }
    Console.WriteLine("PASS custom Compose root, retained source, pending and completed ledger, replacement and plan revisions.");
    using var db = new Microsoft.Data.Sqlite.SqliteConnection(connection);
    db.Open();
    using var sql = db.CreateCommand();
    foreach (var table in new[] { "application_deployment_roots", "certificate_material_roots", "docker_compose_roots", "nginx_storage_roots", "git_build_roots" })
    foreach (var invalid in new[] { "../outside", ".", "", Path.GetFullPath(root), "a\nb", "a/../b", "a//b" })
    {
        sql.CommandText = $"INSERT INTO {table} VALUES($path)";
        sql.Parameters.Clear();
        sql.Parameters.AddWithValue("$path", invalid);
        sql.ExecuteNonQuery();
        TestAssert.Assert(!UninstallPlanCoordinator.ReviewPlatformPurge(root).CanExecute, "Unsafe registered directory allowed purge.");
        sql.CommandText = $"DELETE FROM {table} WHERE relative_path=$path";
        sql.ExecuteNonQuery();
    }
    CheckPurgeCli(root, true);
}

private static async Task VerifyGitBuildRetentionAsync(string root, string connection)
{
    var platform = Path.GetDirectoryName(root)!;
    var storage = Path.Combine(root, GitBuildOptions.DefaultDirectoryName);
    var path = Path.Combine(storage, "builds.json");
    var owner = Guid.NewGuid();
    var now = DateTimeOffset.UtcNow;
    var entry = new GitBuildLedger.BuildEntry(owner, new string('a', 64), new string('b', 64),
        new(Guid.NewGuid(), "https://private.invalid/repo", "refs/heads/main", new string('c', 40), ".", "Dockerfile",
            "running", null, null, null, now, null, ["private-output"]), true);
    var done = entry with { Operation = entry.Operation with { State = "interrupted", FinishedAt = now } };
    var secret = new GitBuildLedger.Credential(Guid.NewGuid(), owner, "private-name", "private-value");
    var before = UninstallPlanCoordinator.ReviewPlatformPurge(root);
    Directory.CreateDirectory(storage);
    var empty = UninstallPlanCoordinator.ReviewPlatformPurge(root);
    TestAssert.Assert(empty.CanExecute && empty.PlanRevision != before.PlanRevision, "Git directory omitted from revision.");
    void Write(GitBuildLedger.Ledger value) => File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(value, GitBuildLedger.Json));
    Write(new([], []));
    CheckPurgeCli(root, true);
    CheckInPlaceChange(root, path);
    foreach (var pending in new[] { entry, done, done with { DispatchStarted = null },
        done with { Operation = done.Operation with { State = "failed", ProblemCode = "git-build.process-cleanup-failed" } } })
    {
        Write(new([], [pending]));
        var bytes = File.ReadAllBytes(path);
        CheckPurgeCli(root, false, "unresolved=git.builds");
        TestAssert.Assert(bytes.SequenceEqual(File.ReadAllBytes(path)), "Purge rewrote a Git receipt.");
    }
    Write(new([], [done with { DispatchStarted = false }]));
    CheckPurgeCli(root, false, "retained=git.history");
    var removed = new GitBuildLedger.HistoryRemoval(owner, Guid.NewGuid(), $"uplan-{Guid.NewGuid():N}",
        done.Operation.Id, done.KeyHash);
    var receiptOnly = new GitBuildLedger.Ledger([], []) { HistoryRemovals = [removed] };
    Write(receiptOnly);
    CheckPurgeCli(root, true);
    var reviewed = UninstallPlanCoordinator.ReviewPlatformPurge(root);
    Write(receiptOnly with { HistoryRemovals = [removed with { KeyHash = new string('c', 64) }] });
    var changed = UninstallPlanCoordinator.ReviewPlatformPurge(root);
    TestAssert.Assert(reviewed.CanExecute && changed.CanExecute && reviewed.PlanRevision != changed.PlanRevision,
        "Git replay evidence did not invalidate the purge review.");
    Write(receiptOnly with { Builds = [done with { DispatchStarted = false }] });
    CheckPurgeCli(root, false, "unresolved=git.builds");
    Write(receiptOnly with { CredentialRemovals = [new(owner, removed.Workspace, removed.PlanId, secret.Id)] });
    CheckPurgeCli(root, false, "unresolved=git.builds");
    Console.WriteLine("PASS Git history receipts alone can purge, changed markers revise approval, conflicting records block purge.");
    Write(new([secret], []));
    CheckPurgeCli(root, false, "retained=git.credentials");
    File.WriteAllText(path + ".tmp", "private-partial");
    CheckPurgeCli(root, false, "unresolved=git.builds");
    File.Delete(path + ".tmp");
    File.WriteAllText(path, "{");
    CheckPurgeCli(root, false, "unresolved=git.builds");
    File.Delete(path);
    Directory.Delete(storage);

    var custom = Path.Combine(platform, "custom-git");
    var relative = DeploymentStorageRoots.CaptureGitBuilds(platform, custom);
    TestAssert.Assert(relative == "custom-git", "Custom Git storage was not registered.");
    await HostGlobalMigrationRunner.MigrateAsync(connection, default, gitBuildRoot: relative);
    await HostGlobalMigrationRunner.MigrateAsync(connection, default);
    Directory.CreateDirectory(custom);
    path = Path.Combine(custom, "builds.json");
    GitBuildUninstallChecks.Run(connection, relative, path, secret, done with { DispatchStarted = false });
    Write(new([secret], [entry]));
    CheckPurgeCli(root, false, "retained=git.credentials unresolved=git.builds");
    File.Delete(path);
    Directory.Delete(custom);
    CheckPurgeCli(root, true);
    Console.WriteLine("PASS Git build preflight, pending dispatch, cleanup, retained credentials and history, custom root and byte revisions.");
}

private static void VerifyPersonalNginxJournal(DirectoryInfo fixture)
{
    var programs = fixture.CreateSubdirectory("programs");
    var relative = Path.Combine("RelaxKonOS-Personal", "test-owner", "webserver");
    string? Inspect() => UninstallPlanCoordinator.InspectNginxJournal(programs.FullName, relative);
    TestAssert.Assert(Inspect() == null, "Missing Helper should not prevent a clean personal uninstall.");
    var storage = programs.CreateSubdirectory(relative);
    var stamp = Inspect();
    TestAssert.Assert(stamp != null, "Missing personal web storage identity.");
    var independent = storage.CreateSubdirectory("nginx-retained-" + Guid.NewGuid().ToString("N"));
    TestAssert.Assert(Inspect() == stamp, "Independent files outside platform data should survive without becoming purge targets.");
    foreach (var name in new[] { "nginx-removing-" + Guid.NewGuid().ToString("N") + ".json",
                                 "NGINX-REMOVING-malformed", ".removing-incomplete" })
    {
        var file = Path.Combine(storage.FullName, name);
        using (File.Open(file, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
        {
            try { Inspect(); throw new InvalidOperationException("Pending Nginx removal was ignored."); }
            catch (InvalidDataException) { }
        }
        File.Delete(file);
    }
    independent.Delete();
    storage.MoveTo(Path.Combine(storage.Parent!.FullName, "previous"));
    var replacement = programs.CreateSubdirectory(relative);
    TestAssert.Assert(Inspect() is { } changed && stamp != changed, "A replacement directory reused the original review.");
    replacement.Delete();
    storage.Delete();
    TestAssert.Assert(Inspect() == null, "Removed directory should no longer have a stamp.");
    Console.WriteLine("PASS personal Nginx external journal, pending publication and directory replacement.");
}

private static void VerifyNginxRetention(string root)
{
    var parent = Path.Combine(Path.GetDirectoryName(root)!, "webserver");
    var nginx = Path.Combine(parent, "nginx");
    var before = UninstallPlanCoordinator.ReviewPlatformPurge(root);
    var path = OperatingSystem.IsWindows() ? parent : nginx;
    Directory.CreateDirectory(path);
    var empty = UninstallPlanCoordinator.ReviewPlatformPurge(root);
    TestAssert.Assert(before.CanExecute && empty.CanExecute && before.PlanRevision != empty.PlanRevision,
        "Empty Nginx storage must bind to the purge revision.");
    Directory.CreateDirectory(nginx);
    foreach (var name in new[] { "nginx.exe", ".relaxkonos-managed", "private-site.conf" })
    {
        var file = Path.Combine(nginx, name);
        File.WriteAllText(file, "private-sentinel");
        var plan = UninstallPlanCoordinator.ReviewPlatformPurge(root);
        TestAssert.Assert(!plan.CanExecute && plan.Blockers is [{ ResourceId: "webserver.nginx" }] &&
            !System.Text.Json.JsonSerializer.Serialize(plan).Contains("private-sentinel"), "Nginx storage was not protected.");
        CheckPurgeCli(root, false, "retained=webserver.nginx");
        TestAssert.Assert(File.ReadAllText(file) == "private-sentinel", "Nginx content changed during preflight.");
        File.Delete(file);
    }
    Directory.Delete(nginx);
    if (OperatingSystem.IsWindows())
    {
        var staging = Directory.CreateDirectory(Path.Combine(parent, ".nginx-" + Guid.NewGuid().ToString("N")));
        CheckPurgeCli(root, false, "retained=webserver.nginx");
        staging.Delete();
    }
    File.WriteAllText(nginx, "unknown");
    CheckPurgeCli(root, false, OperatingSystem.IsWindows() ? "retained=webserver.nginx" : "unresolved=webserver.nginx");
    File.Delete(nginx);
    Directory.Delete(parent);
    CheckPurgeCli(root, true);
    Console.WriteLine("PASS Nginx retention, missing ownership, invalid path and purge revision.");
}

private static void CheckPurgeCli(string root, bool allowed, string? expectedBlockers = null)
{
    var app = Path.Combine(AppContext.BaseDirectory, "RelaxKonOS.Server.Tests");
    var command = new System.Diagnostics.ProcessStartInfo("dotnet")
    {
        WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true,
        RedirectStandardOutput = true, RedirectStandardError = true,
        ArgumentList = { "exec", "--runtimeconfig", app + ".runtimeconfig.json", "--depsfile", app + ".deps.json",
            Path.Combine(AppContext.BaseDirectory, "RelaxKonOS.Server.dll"), "check-data-purge", root }
    };
    using var process = System.Diagnostics.Process.Start(command) ?? throw new InvalidOperationException();
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(20000))
    {
        process.Kill(entireProcessTree: true);
        process.WaitForExit();
        throw new TimeoutException("Offline purge command timed out.");
    }
    var line = stdout.GetAwaiter().GetResult();
    var expected = allowed ? "purge-check-ok" : "purge-blocked " + (expectedBlockers ?? string.Join(' ',
        UninstallPlanCoordinator.ReviewPlatformPurge(root).Blockers.Select(b =>
            (b.Code == "uninstall.blocked.nested_retained_directory" ? "retained=" : "unresolved=") + b.ResourceId)
            .Distinct().Order(StringComparer.Ordinal)));
    TestAssert.Assert(process.ExitCode == (allowed ? 0 : 66) && stderr.GetAwaiter().GetResult() == ""
        && line == expected + Environment.NewLine,
        $"Unexpected purge command response (exit {process.ExitCode}, expected approval {allowed}).");
}

internal static void SeedModuleState(string root)
{
    var modules = Directory.CreateDirectory(Path.Combine(root, "module-management")).FullName;
    var state = new ModuleManagementStore.Document(Guid.NewGuid().ToString("N"), "test", [], new(), [], []);
    File.WriteAllText(Path.Combine(modules, "state.json"), JsonSerializer.Serialize(state, RelaxKonOS.Protocol.Common.RelaxKonOsJsonOptions.Default));
    File.WriteAllText(Path.Combine(modules, "host.lock"), "");
}

private static void CheckInPlaceChange(string root, string path)
{
    var bytes = File.ReadAllBytes(path);
    var before = UninstallPlanCoordinator.ReviewPlatformPurge(root);
    var reader = new RelaxKonOS.Server.Files.PinnedDirectoryReader([Path.GetDirectoryName(path)!]);
    var stamp = reader.Identify(path);
    try
    {
        // Equal lengths and identical JSON values. Only the bytes change.
        File.WriteAllBytes(path, [.. bytes, 0x20]);
        var first = UninstallPlanCoordinator.ReviewPlatformPurge(root);
        File.WriteAllBytes(path, [.. bytes, 0x09]);
        var second = UninstallPlanCoordinator.ReviewPlatformPurge(root);
        TestAssert.Assert(before.CanExecute && first.CanExecute && second.CanExecute && reader.Identify(path) == stamp
            && first.PlanRevision != second.PlanRevision && second.PlanRevision != before.PlanRevision,
            "Same-file ledger update did not change purge review: " + Path.GetFileName(path));
    }
    finally { File.WriteAllBytes(path, bytes); }
    TestAssert.Assert(before.PlanRevision == UninstallPlanCoordinator.ReviewPlatformPurge(root).PlanRevision,
        "Restored ledger bytes did not reproduce the reviewed revision.");
}

private static void VerifyPurgeLedgers(string root, Action<bool>? checkCli = null)
{
    var certificate = Path.Combine(root, "certificate-operations.json");
    var scans = Path.Combine(root, "certificate-renewal-runs.json");
    var web = Path.Combine(root, "webserver-operations.json");
    var renewal = Guid.NewGuid();
    var stamp = DateTimeOffset.UtcNow;
    var cert = new { operationId = renewal, certificateId = Guid.NewGuid(), kind = "renew", state = "succeeded",
        idempotencyKey = "private-request", completedAt = stamp, stage = "succeeded", problemCode = "" };
    var scan = new { Id = Guid.NewGuid(), Scheduled = true, StartedAt = stamp, CompletedAt = (DateTimeOffset?)stamp,
        Operations = new[] { renewal }, Rejected = 0 };
    var reload = new { operationId = Guid.NewGuid(), instanceId = "nginx", kind = "reload", state = "succeeded",
        idempotencyKey = "private-reload", completedAt = (DateTimeOffset?)stamp, stage = "succeeded", problemCode = "",
        nativeReceiptRetirementPending = false };
    var history = JsonSerializer.Serialize(new[] { cert });
    var completed = JsonSerializer.Serialize(new[] { scan });
    var receipt = JsonSerializer.Serialize(new[] { reload });
    void Reject(string file, string content, string resource)
    {
        File.WriteAllText(file, content);
        checkCli?.Invoke(false);
        var review = UninstallPlanCoordinator.ReviewPlatformPurge(root);
        TestAssert.Assert(!review.CanExecute && review.Blockers.Any(b => b.ResourceId == resource)
            && File.ReadAllText(file) == content && !JsonSerializer.Serialize(review).Contains("private-"),
            "Offline review lost, disclosed or modified pending " + resource);
    }

    checkCli?.Invoke(true);
    var before = UninstallPlanCoordinator.ReviewPlatformPurge(root);
    Reject(certificate, history.Replace("}]", ""","pendingAttempt":{"maximumAttempts":1,"baseDelayMinutes":5}}]"""), "certificates.operations");
    Reject(certificate, history.Replace("}]", ""","pendingAttempt":{"maximumAttempts":0}}]"""), "certificates.operations");
    Reject(certificate, history.Replace("}]", ""","nginxRenewal":{"version":"pending"}}]"""), "certificates.operations");
    Reject(certificate, history.Replace("}]", ""","revocation":{"version":"pending","sha256":"pending"}}]"""), "certificates.operations");
    Reject(certificate, JsonSerializer.Serialize(new[] { cert, cert }), "certificates.operations");
    Reject(certificate, history.Replace("}]", ""","state":"succeeded"}]"""), "certificates.operations");
    Reject(certificate, "[null]", "certificates.operations");
    File.WriteAllText(certificate, history);
    Reject(scans, JsonSerializer.Serialize(new[] { scan with { CompletedAt = null } }), "certificates.scans");
    Reject(scans, JsonSerializer.Serialize(new[] { scan with { Operations = new[] { Guid.NewGuid() } } }), "certificates.scans");
    Reject(scans, "{", "certificates.scans");
    File.WriteAllText(scans, completed);
    Reject(web, JsonSerializer.Serialize(new[] { reload with { nativeReceiptRetirementPending = true } }), "webserver.operations");
    Reject(web, JsonSerializer.Serialize(new[] { reload with { state = "running", completedAt = null } }), "webserver.operations");
    Reject(web, JsonSerializer.Serialize(new[] { reload, reload }), "webserver.operations");
    Reject(web, "null", "webserver.operations");
    Reject(web, receipt.Replace("}]", ""","siteChange":{"stage":"restoringService","requestHash":"private-ref"}}]"""),
        "webserver.operations");
    File.WriteAllText(web, receipt);
    checkCli?.Invoke(true);
    var ready = UninstallPlanCoordinator.ReviewPlatformPurge(root);
    TestAssert.Assert(ready.CanExecute && ready.PlanRevision != before.PlanRevision,
        "Terminal certificate and web receipts must allow review and participate in the plan revision.");
    foreach (var path in new[] { certificate, scans, web, Path.Combine(root, "module-management", "state.json") })
        CheckInPlaceChange(root, path);
    File.WriteAllText(web + ".swap", receipt);
    File.Move(web + ".swap", web, true);
    TestAssert.Assert(ready.PlanRevision != UninstallPlanCoordinator.ReviewPlatformPurge(root).PlanRevision,
        "Replacement of a web ledger did not invalidate the review.");
    File.Delete(web);
    Directory.CreateDirectory(web);
    checkCli?.Invoke(false);
    TestAssert.Assert(!UninstallPlanCoordinator.ReviewPlatformPurge(root).CanExecute, "A directory masquerading as a web ledger allowed purge.");
    Directory.Delete(web);
    File.Delete(scans);
    File.Delete(certificate);
}

internal static async Task VerifyRenewalRetryAsync(string root)
{
    var environment = new TestHostEnvironment(root);
    var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:Provider"] = "memory" }).Build();
    var repository = new CertificateRenewalAttemptRepository(environment, configuration,
        new CertificateOptions { RenewalRetryMaxAttempts = 2, RenewalRetryBaseDelayMinutes = 1 });
    var certificateId = Guid.NewGuid();
    var failed = new CertificateOperationDto(Guid.NewGuid(), certificateId, "renew", CertificateOperationState.Failed, "failed", "certificate.acme_request_failed", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
    await repository.RecordAsync(failed, CancellationToken.None);
    var schedule = await repository.GetScheduleAsync(certificateId, CancellationToken.None);
    TestAssert.Assert(schedule.ConsecutiveFailures == 1 && schedule.RetryAfter > DateTimeOffset.UtcNow && !schedule.Exhausted, "Renewal retry backoff was not persisted.");
    var succeeded = new CertificateOperationDto(Guid.NewGuid(), certificateId, "renew", CertificateOperationState.Succeeded, "succeeded", "", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
    await repository.RecordAsync(succeeded, CancellationToken.None);
    TestAssert.Assert((await repository.GetScheduleAsync(certificateId, CancellationToken.None)).ConsecutiveFailures == 0, "A successful renewal did not reset retry state.");
}

private static async Task VerifyPurgeSafetyAsync(string root)
{
    Directory.CreateDirectory(root);
    var file = Path.Combine(root, "relaxkonos.db");
    TestAssert.Assert(!PurgeSafety.InspectDatabase(root).Settled && !File.Exists(file), "Missing host database must not be created.");
    TestAssert.Assert(PurgeSafety.FirewallSettled(file) && !File.Exists(file), "First firewall check created storage.");
    var connectionString = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
        { DataSource = file, Pooling = false }.ToString();
    await CreateUserStorageAsync(connectionString);
    await HostGlobalMigrationRunner.MigrateAsync(connectionString, default);
    using var db = new Microsoft.Data.Sqlite.SqliteConnection(connectionString);
    db.Open();
    using var command = db.CreateCommand();
    void Run(string sql) { command.CommandText = sql; command.ExecuteNonQuery(); }
    Run("PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0;");
    TestAssert.Assert(PurgeSafety.InspectDatabase(root).Settled, "Clean migrated database should allow purge.");
    IReadOnlyList<RelaxKonOS.Protocol.Stateless.UninstallBlocker> Inspect() =>
        UninstallPlanCoordinator.ReviewPlatformPurge(root).Blockers;
    var modules = Path.Combine(root, "module-management");
    TestAssert.Assert(Inspect() is [{ ResourceId: "platform.modules" }] && !Directory.Exists(modules),
        "A missing module ledger must block a clean database without creating files.");
    SeedModuleState(root);
    var json = RelaxKonOS.Protocol.Common.RelaxKonOsJsonOptions.Default;
    TestAssert.Assert(Inspect().Count == 0, "Clean module and database state blocked purge.");
    Run("INSERT INTO firewall_rule_responsibilities VALUES ('private-binding','private-receipt',2,zeroblob(32))");
    TestAssert.Assert(PurgeSafety.FirewallSettled(file) &&
        UninstallPlanCoordinator.CheckPlatformPurge(root) == (66, "purge-blocked retained=firewall.responsibilities"),
        "A completed operation allowed loss of a protected firewall responsibility or leaked its identity.");
    Run("ALTER TABLE firewall_rule_responsibilities RENAME TO held_reference");
    TestAssert.Assert(!PurgeSafety.InspectDatabase(root).Settled, "Missing firewall responsibilities allowed purge.");
    Run("CREATE VIEW firewall_rule_responsibilities AS SELECT * FROM held_reference WHERE 0");
    TestAssert.Assert(!PurgeSafety.InspectDatabase(root).Settled, "A filtered view hid a firewall responsibility.");
    Run("DROP VIEW firewall_rule_responsibilities; ALTER TABLE held_reference RENAME TO FIREWALL_RULE_RESPONSIBILITIES");
    TestAssert.Assert(!PurgeSafety.InspectDatabase(root).Settled, "A noncanonical firewall ledger was accepted.");
    Run("ALTER TABLE FIREWALL_RULE_RESPONSIBILITIES RENAME TO held_reference; " +
        "ALTER TABLE held_reference RENAME TO firewall_rule_responsibilities; " +
        "DELETE FROM firewall_rule_responsibilities WHERE receipt_id='private-receipt'");
    TestAssert.Assert(Inspect().Count == 0, "Empty responsibility ledger blocked purge.");
    Console.WriteLine("PASS firewall responsibilities retained independently of operation settlement, missing, view and case checks.");
    VerifyPurgeLedgers(root);
    CheckIncompleteLedgerEvidence(db, root);
    void CheckEmptyDirectoryReplacement(string path)
    {
        var before = UninstallPlanCoordinator.ReviewPlatformPurge(root);
        var prior = Path.Combine(root, "prior-directory");
        Directory.Move(path, prior);
        Directory.CreateDirectory(path);
        var after = UninstallPlanCoordinator.ReviewPlatformPurge(root);
        TestAssert.Assert(before.CanExecute && after.CanExecute && before.PlanRevision != after.PlanRevision &&
            after.PlanRevision == UninstallPlanCoordinator.ReviewPlatformPurge(root).PlanRevision,
            "Empty directory replacement did not invalidate the reviewed scope: " + Path.GetFileName(path));
        Directory.Delete(prior);
    }
    foreach (var name in new[] { "compose", "docker-compose" })
    {
        var stacks = Path.Combine(Path.GetDirectoryName(root)!, name);
        var store = DockerChecks.NewStackStore(stacks, 4);
        var preview = Directory.CreateDirectory(Path.Combine(stacks, "preview"));
        Directory.CreateDirectory(Path.Combine(stacks, "managed"));
        TestAssert.Assert(Inspect().Count == 0, "Empty Compose scratch directories blocked removal.");
        CheckEmptyDirectoryReplacement(preview.FullName);
        CheckEmptyDirectoryReplacement(Path.Combine(stacks, "managed"));
        var draft = Path.Combine(preview.FullName, "private-project.yml");
        File.WriteAllText(draft, "fixture");
        var kept = UninstallPlanCoordinator.ReviewPlatformPurge(root);
        TestAssert.Assert(kept.Blockers is [var source] && source.ResourceId == "docker." + name + ".sources"
            && kept.Resources.Any(r => r.Owner == "relaxkonos.docker" &&
                r.Action == RelaxKonOS.Protocol.Stateless.UninstallResourceAction.Keep)
            && !JsonSerializer.Serialize(kept).Contains("private-project") && File.ReadAllText(draft) == "fixture",
            "Nested Compose sources were disclosed or selected for deletion.");
        File.Delete(draft);
        var queued = store.Create("fixture", DockerStackOperationKind.Stop, "tester", "key",
            DockerStackValidation.Reference("request"), out _);
        var path = Path.Combine(stacks, DockerComposePaths.LedgerName);
        var queuedBytes = File.ReadAllBytes(path);
        TestAssert.Assert(Inspect() is [var pendingStack] && pendingStack.ResourceId == "docker." + name
            && queuedBytes.SequenceEqual(File.ReadAllBytes(path)), "Queued stack was purged or reconciled.");
        store.Update(queued.Operation.OperationId, op => op with
        {
            State = DockerStackOperationState.Running, Stage = DockerStackOperationStage.Applying, Cancellable = false
        }, "running", cleanupPending: true, executionPending: true);
        TestAssert.Assert(Inspect().Count == 1, "Pending execution and cleanup were ignored.");
        store.Update(queued.Operation.OperationId, op => op with
        {
            State = DockerStackOperationState.Succeeded, Stage = DockerStackOperationStage.Completed,
            CompletedAt = DateTimeOffset.UtcNow
        }, "completed");
        var settled = UninstallPlanCoordinator.ReviewPlatformPurge(root);
        TestAssert.Assert(settled.CanExecute, "Settled stack history alone blocked platform purge.");
        CheckInPlaceChange(root, path);
        var original = File.ReadAllText(path);
        File.Move(path, path + ".previous");
        File.WriteAllText(path, original);
        TestAssert.Assert(!UninstallPlanCoordinator.ReviewPlatformPurge(root).CanExecute,
            "Unexpected Compose side file was not retained.");
        File.Delete(path + ".previous");
        TestAssert.Assert(settled.PlanRevision != UninstallPlanCoordinator.ReviewPlatformPurge(root).PlanRevision,
            "Replacement of the settled stack ledger was invisible.");
        foreach (var invalid in new[] { "null", "{}", """{"entries":[],"entries":[],"audit":[]}""",
                     """{"entries":[null],"audit":[]}""", original.Replace("completed", "queued") })
        {
            File.WriteAllText(path, invalid);
            TestAssert.Assert(Inspect().Count == 1 && File.ReadAllText(path) == invalid, "Invalid stack evidence passed.");
        }
        File.Delete(path);
        Directory.Delete(preview.FullName);
        Directory.Delete(Path.Combine(stacks, "managed"));
        Directory.Delete(stacks);
    }
    var beforeSwap = UninstallPlanCoordinator.ReviewPlatformPurge(root);
    var stateFile = Path.Combine(modules, "state.json");
    File.Move(stateFile, stateFile + ".previous");
    File.Copy(stateFile + ".previous", stateFile);
    var afterSwap = UninstallPlanCoordinator.ReviewPlatformPurge(root);
    TestAssert.Assert(afterSwap.CanExecute && afterSwap.PlanRevision != beforeSwap.PlanRevision &&
        afterSwap.PlanRevision == UninstallPlanCoordinator.ReviewPlatformPurge(root).PlanRevision,
        "Purge review did not bind the current module ledger identity.");
    var alias = Path.Combine(root, "..", Path.GetFileName(root));
    TestAssert.Assert(UninstallPlanCoordinator.ReviewPlatformPurge(alias).Blockers is [{ ResourceId: "platform.path" }],
        "A noncanonical root reached purge inspection.");
    var deploymentRoot = Directory.CreateDirectory(Path.Combine(root, "application-deployments")).FullName;
    CheckEmptyDirectoryReplacement(deploymentRoot);
    Directory.Delete(deploymentRoot);
    File.WriteAllText(deploymentRoot, "fixture");
    TestAssert.Assert(Inspect() is [{ ResourceId: "application-deployments.state" }] &&
        File.ReadAllText(deploymentRoot) == "fixture", "Invalid deployment root was ignored or modified.");
    File.Delete(deploymentRoot);
    var materials = Path.Combine(root, "managed-certificates");
    Directory.CreateDirectory(materials);
    TestAssert.Assert(Inspect().Count == 0, "Empty provisioned certificate storage blocked purge.");
    CheckEmptyDirectoryReplacement(materials);
    var sign = Path.Combine(materials, "acme");
    Directory.CreateDirectory(sign);
    var plan = UninstallPlanCoordinator.ReviewPlatformPurge(root);
    TestAssert.Assert(!plan.CanExecute && plan.Blockers is [{ ResourceId: "certificates.material" }] &&
        plan.Resources.Any(r => r.ResourceId == "business-data.certificates.material" &&
            r.Action == RelaxKonOS.Protocol.Stateless.UninstallResourceAction.Keep) &&
        plan.Selection.DestroyBusinessDataIds.Count == 0, "Platform purge must preserve independent certificate material.");
    Directory.Delete(sign);
    Directory.Delete(materials);
    File.WriteAllText(materials, "fixture");
    TestAssert.Assert(Inspect() is [{ ResourceId: "certificates.material" }] &&
        File.ReadAllText(materials) == "fixture", "Invalid certificate root was ignored or modified.");
    File.Delete(materials);
    Run("""
        INSERT INTO acme_account_records(account_id,directory_url,contact_email,key_reference,revision,created_at,updated_at)
        VALUES('fixture','test','test','private-fixture',1,'test','test')
        """);
    TestAssert.Assert(Inspect() is [{ ResourceId: "certificates.metadata" }] &&
        !JsonSerializer.Serialize(UninstallPlanCoordinator.ReviewPlatformPurge(root)).Contains("private-fixture"),
        "ACME material in committed WAL must block purge without projecting its key reference.");
    Run("DELETE FROM acme_account_records");
    Run("ALTER TABLE certificate_records RENAME TO hidden; CREATE VIEW certificate_records AS SELECT * FROM hidden WHERE 0");
    TestAssert.Assert(Inspect() is [{ ResourceId: "platform.database" }], "A view cannot supply missing certificate evidence.");
    Run("DROP VIEW certificate_records; ALTER TABLE hidden RENAME TO certificate_records");
    TestAssert.Assert(Inspect().Count == 0, "Removal of the fixture did not restore a clean purge plan.");
    var marker = Path.Combine(modules, ModulePackageStartupGuard.MarkerName);
    File.WriteAllText(marker, "fixture");
    TestAssert.Assert(Inspect() is [{ ResourceId: "platform.modules" }] && File.ReadAllText(marker) == "fixture",
        "Unverified startup must remain intact and block platform-only purge.");
    File.Delete(marker);
    var package = Path.Combine(modules, ModulePackageOperationStore.LedgerName);
    var stamp = DateTimeOffset.UtcNow;
    foreach (var status in new[] { "Applying", "AwaitingRestart", "Succeeded", "Failed" })
    {
        var op = new ModulePackageOperation(Guid.NewGuid(), "install", "example", "1.0.0",
            "test", new string('a', 64), null, status, null, stamp, stamp, null);
        var payload = JsonSerializer.Serialize(new ModulePackageOperationDocument(1, [op]), json);
        File.WriteAllText(package, payload);
        TestAssert.Assert((Inspect().Count == 0) == (status is "Succeeded" or "Failed") &&
            File.ReadAllText(package) == payload, "Package operation settlement or immutability failed: " + status);
        if (status is "Succeeded" or "Failed") CheckInPlaceChange(root, package);
    }
    File.WriteAllText(package, "invalid");
    TestAssert.Assert(Inspect() is [{ ResourceId: "platform.modules" }], "Corrupt package ledger allowed purge.");
    File.Delete(package);
    var smbHash = new string('A', 64);
    foreach (var change in new[] { "creation_operation=NULL", "creation_snapshot=creation_snapshot || char(0) || 'suffix'",
        "snapshot_hash=CAST(snapshot_hash AS BLOB)", "normalized_name='other'", "share_name='other'",
        "share_id='fixture.', share_name='fixture.', normalized_name='FIXTURE.'",
        "pending_operation=creation_operation", "path_hash='broken'", "reconciliation_required=1" })
    {
        Run($"""
            INSERT INTO smb_windows_ownership_ledger
            (share_id,share_name,path_hash,snapshot_hash,reconciliation_required,updated_at,normalized_name,creation_operation,creation_snapshot)
            VALUES ('fixture','fixture','{smbHash}','{smbHash}',0,CURRENT_TIMESTAMP,'FIXTURE','{Guid.NewGuid():N}','{smbHash}')
            """);
        TestAssert.Assert(PurgeSafety.InspectDatabase(root).Settled && !PurgeSafety.SmbOwnershipEmpty(file),
            "A complete SMB receipt must be settled but still owned.");
        Run("UPDATE smb_windows_ownership_ledger SET " + change);
        TestAssert.Assert(!PurgeSafety.InspectDatabase(root).Settled, "Inconsistent SMB receipt allowed purge: " + change);
        Run("DELETE FROM smb_windows_ownership_ledger");
    }
    Console.WriteLine("PASS SMB purge rejected nine inconsistent receipts and kept settlement distinct from ownership release.");
    await using (var context = new RelaxKonOsDbContext(new DbContextOptionsBuilder<RelaxKonOsDbContext>()
                     .UseSqlite(connectionString).Options))
    {
        var tasks = new ContinuousTaskClaims(context);
        var backups = new PostgreSqlBackupClaimLedger(context);
        var refresh = Guid.NewGuid();
        var backup = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        await tasks.ProvisionAsync(default);
        TestAssert.Assert(await tasks.TryClaimSlotAsync(Guid.NewGuid(), DateTimeOffset.FromUnixTimeSeconds(3600), "mihomo.draft.offline", refresh, default)
            && Inspect() is [{ ResourceId: "platform.database" }], "A task without a draft intent must still block purge.");
        await backups.ProvisionAsync(default);
        var instance = Guid.NewGuid();
        var schedule = new RelaxKonOS.Protocol.Databases.PostgreSqlBackupSchedule(Guid.NewGuid(), true, 1, 1, false, "18", now);
        TestAssert.Assert(PostgreSqlBackupHandoff.Reserve(context, instance, schedule, backup, true, TimeProvider.System, default) &&
            await tasks.CompleteSlotAsync(refresh, false, default) && !PurgeSafety.InspectDatabase(root).Settled,
            "Finishing a task released an unrelated backup claim.");
        var pendingBackup = await backups.InspectSlotAsync(schedule.Id, instance, now, default);
        TestAssert.Assert(pendingBackup != null && await backups.CompleteAsync(pendingBackup, BackupClaimState.Completed, new string('A', 64), default)
            && PurgeSafety.InspectDatabase(root).Settled, "Completed scheduler claims blocked purge.");
        foreach (var change in new[] { "SlotUtc=3601", "ExecutorId='unknown'", "OperationId='bad'",
            "TaskId=TaskId || char(0)", "ExecutorId='mihomo.fetch.core',State='Completed'" })
        {
            Run("CREATE TEMP TABLE saved_claim AS SELECT * FROM p4_task_claims; UPDATE p4_task_claims SET " + change);
            TestAssert.Assert(!PurgeSafety.InspectDatabase(root).Settled, "Invalid scheduler evidence allowed purge: " + change);
            Run("DELETE FROM p4_task_claims; INSERT INTO p4_task_claims SELECT * FROM saved_claim; DROP TABLE saved_claim");
        }
        Console.WriteLine("PASS subscription purge refused invalid slot, executor, operation, task and completed fetch.");
        Run("CREATE TEMP TABLE original_owner AS SELECT * FROM db_backup_executors");
        foreach (var change in new[] { "DueAtUtcTicks=NULL", "DueAtUtcTicks=DueAtUtcTicks+10000000",
            "DueAtUtcTicks=9223372036854775807", "OperationId='invalid'", "ExecutorId='invalid'" })
        {
            Run("PRAGMA foreign_keys=OFF; PRAGMA ignore_check_constraints=ON; UPDATE db_backup_executors SET " + change);
            TestAssert.Assert(!PurgeSafety.InspectDatabase(root).Settled, "Invalid backup owner permitted purge: " + change);
            Run("DELETE FROM db_backup_executors; INSERT INTO db_backup_executors SELECT * FROM original_owner");
        }
        Run("DELETE FROM db_backup_executors");
        TestAssert.Assert(!PurgeSafety.InspectDatabase(root).Settled, "Missing backup executor permitted purge.");
        Run("INSERT INTO db_backup_executors SELECT * FROM original_owner; DROP TABLE original_owner; PRAGMA ignore_check_constraints=OFF; PRAGMA foreign_keys=ON");
        var earlier = Guid.NewGuid().ToString("D").ToUpperInvariant();
        Run($"INSERT INTO db_backup_claims SELECT ScheduleId,InstanceId,DueAtUtc-1,'{earlier}','Failed',NULL FROM db_backup_claims");
        TestAssert.Assert(PurgeSafety.InspectDatabase(root).Settled, "Earlier failed backup blocked a settled owner.");
        Run($"UPDATE db_backup_claims SET DueAtUtc=DueAtUtc+2 WHERE OperationId='{earlier}'");
        TestAssert.Assert(!PurgeSafety.InspectDatabase(root).Settled, "Superseded backup executor allowed purge.");
        Run($"DELETE FROM db_backup_claims WHERE OperationId='{earlier}'");
        Console.WriteLine("PASS PostgreSQL purge verifies exact owner, due second, history and latest same-policy claim.");
        Run("UPDATE db_backup_claims SET ManifestDigest=ManifestDigest || char(0) || 'hidden'");
        TestAssert.Assert(!PurgeSafety.InspectDatabase(root).Settled, "Trailing NUL hidden in a backup digest allowed purge.");
        Run("UPDATE db_backup_claims SET State='Failed'");
        TestAssert.Assert(!PurgeSafety.InspectDatabase(root).Settled, "A failed claim carrying a digest allowed purge.");
        Console.WriteLine("PASS purge blocked embedded NUL and contradictory failed backup evidence.");
        Run("UPDATE db_backup_claims SET State='Completed', ManifestDigest=NULL");
        TestAssert.Assert(!PurgeSafety.InspectDatabase(root).Settled, "Missing completed backup evidence allowed purge.");
        Run("UPDATE db_backup_claims SET ManifestDigest='invalid'");
        TestAssert.Assert(!PurgeSafety.InspectDatabase(root).Settled, "Invalid backup digest allowed purge.");
        Run("UPDATE db_backup_claims SET State='Failed', ManifestDigest=NULL");
        Run("DROP TABLE p4_task_claims");
        TestAssert.Assert(PurgeSafety.InspectDatabase(root).Settled, "A failed backup with no task scheduler blocked purge.");
        Run("CREATE VIEW p4_task_claims AS SELECT 'Completed' AS State");
        TestAssert.Assert(!PurgeSafety.InspectDatabase(root).Settled, "A view was accepted as a real scheduling ledger.");
        Run("DROP VIEW p4_task_claims");
    }
    foreach (var (table, row) in new[]
    {
        ("docker_container_operations", "'id','owner','target',1,zeroblob(32)"),
        ("docker_network_operations", "'id','owner','target',1,zeroblob(32)"),
        ("docker_network_creation_operations", "'id','owner','target',1,zeroblob(32)"),
        ("docker_volume_operations", "'id','owner','target',1,zeroblob(32)"),
        ("docker_image_operations", "'id','owner','target',1,zeroblob(32)"),
        ("docker_image_pull_operations", "'id','owner','target',1,zeroblob(32)"),
        ("docker_container_creation_operations", "'id','owner','target',1,zeroblob(32)"),
        ("docker_image_import_operations", "'id','owner','target',1,zeroblob(32)"),
        ("docker_image_build_operations", "'id','owner','target',1,zeroblob(32)"),
        ("docker_proxy_operations", "'id','owner','target',1,zeroblob(32)"),
        ("docker_engine_operations", "'id','owner','target',1,zeroblob(32)"),
        ("docker_compose_operations", "'id','owner','engine','hash',1,0,zeroblob(32)"),
        ("firewall_rule_operations", "'id','owner','hash',1,0,zeroblob(32)"),
        ("smb_share_operations", "'id','owner','target',1,0,zeroblob(32)")
    })
    {
        bool Settled() => table switch
        {
            "firewall_rule_operations" => PurgeSafety.FirewallSettled(file),
            "smb_share_operations" => PurgeSafety.SmbOwnershipEmpty(file),
            _ => PurgeSafety.DockerSettled(file)
        };
        Run($"INSERT INTO {table} VALUES ({row})");
        TestAssert.Assert(!Settled() && !PurgeSafety.InspectDatabase(root).Settled, $"Committed pending work in {table} was ignored.");
        Run($"UPDATE {table} SET pending=0");
        if (table == "smb_share_operations")
        {
            TestAssert.Assert(!Settled() && !PurgeSafety.InspectDatabase(root).Settled, "Unsealed SMB receipt allowed purge.");
            Run($"DELETE FROM {table}");
            await ShareJournalChecks.WriteSettledAsync(file);
            foreach (var edit in new[] { "generation=1", "owner_hash=target_hash", "target_hash=owner_hash",
                "operation_id=lower(hex(randomblob(16)))", "protected_record=zeroblob(length(protected_record))" })
            {
                Run($"UPDATE {table} SET {edit}");
                TestAssert.Assert(!Settled() && !PurgeSafety.InspectDatabase(root).Settled,
                    "Changed SMB receipt allowed cleanup: " + edit);
                Run($"DELETE FROM {table}");
                await ShareJournalChecks.WriteSettledAsync(file);
            }
            Console.WriteLine("PASS SMB terminal evidence bound operation, owner, target, generation and ciphertext for both purge checks.");
        }
        TestAssert.Assert(PurgeSafety.InspectDatabase(root).Settled, $"Completed receipt in {table} blocked purge.");
        TestAssert.Assert(Settled(), $"Completed {table} prevented deactivation.");
        Run($"BEGIN; ALTER TABLE {table} RENAME TO held; CREATE VIEW {table} AS SELECT * FROM held WHERE 0; COMMIT");
        TestAssert.Assert(!Settled() && !PurgeSafety.InspectDatabase(root).Settled,
            $"A view substituted for the {table} journal.");
        Run($"BEGIN; DROP VIEW {table}; ALTER TABLE held RENAME TO {table.ToUpperInvariant()}; COMMIT");
        TestAssert.Assert(!Settled() && !PurgeSafety.InspectDatabase(root).Settled,
            $"A noncanonical {table} name was accepted.");
        Run($"BEGIN; ALTER TABLE {table} RENAME TO held; ALTER TABLE held RENAME TO {table}; COMMIT");
    }
    Run("BEGIN; ALTER TABLE relaxkonos_host_schema_migrations RENAME TO held; " +
        "CREATE VIEW relaxkonos_host_schema_migrations AS SELECT * FROM held; COMMIT");
    TestAssert.Assert(!PurgeSafety.FirewallSettled(file) && !PurgeSafety.DockerSettled(file)
        && !PurgeSafety.InspectDatabase(root).Settled, "Migration evidence must come from the host table.");
    Run("BEGIN; DROP VIEW relaxkonos_host_schema_migrations; " +
        "ALTER TABLE held RENAME TO relaxkonos_host_schema_migrations; COMMIT");
    const int futureVersion = HostGlobalMigrationRunner.LatestVersion + 1;
    Run($"INSERT INTO relaxkonos_host_schema_migrations(version,applied_at) VALUES ({futureVersion},CURRENT_TIMESTAMP)");
    TestAssert.Assert(!PurgeSafety.SmbOwnershipEmpty(file) && !PurgeSafety.DockerSettled(file)
        && !PurgeSafety.InspectDatabase(root).Settled, "Unknown host schema allowed cleanup or deactivation.");
    Run($"DELETE FROM relaxkonos_host_schema_migrations WHERE version={futureVersion}");
    Run("""
        DELETE FROM relaxkonos_host_schema_migrations WHERE version=47;
        ALTER TABLE smb_windows_ownership_ledger DROP COLUMN protected_state;
        """);
    TestAssert.Assert(PurgeSafety.DockerSettled(file) && !PurgeSafety.SmbOwnershipEmpty(file) &&
        !PurgeSafety.InspectDatabase(root).Settled, "Schema 46 must migrate before SMB cleanup.");
    Run("""
        DELETE FROM relaxkonos_host_schema_migrations WHERE version=46;
        ALTER TABLE proxy_subscriptions DROP COLUMN pending_draft_executor;
        ALTER TABLE proxy_subscriptions DROP COLUMN pending_draft_slot;
        ALTER TABLE proxy_subscriptions DROP COLUMN last_draft_executor;
        ALTER TABLE proxy_subscriptions DROP COLUMN last_draft_slot;
        """);
    TestAssert.Assert(PurgeSafety.DockerSettled(file) && !PurgeSafety.InspectDatabase(root).Settled,
        "Hosts without draft schedule checkpoints can migrate but cannot purge.");
    Run("DELETE FROM relaxkonos_host_schema_migrations WHERE version=45; DROP TABLE git_build_roots");
    TestAssert.Assert(PurgeSafety.DockerSettled(file) && !PurgeSafety.SmbOwnershipEmpty(file) && !PurgeSafety.InspectDatabase(root).Settled,
        "Pre-Git build inventory schema can migrate but cannot purge.");
    Console.WriteLine($"PASS host schema {HostGlobalMigrationRunner.LatestVersion} Docker, firewall and SMB journal checks, future schema refusal and pre-Git migration");
    Run("DELETE FROM relaxkonos_host_schema_migrations WHERE version=44; DROP TABLE nginx_storage_roots");
    TestAssert.Assert(PurgeSafety.DockerSettled(file) && !PurgeSafety.InspectDatabase(root).Settled,
        "Pre-Nginx inventory schema can migrate but cannot purge.");
    Run("DELETE FROM relaxkonos_host_schema_migrations WHERE version=43; DROP TABLE docker_compose_roots");
    TestAssert.Assert(PurgeSafety.DockerSettled(file) && !PurgeSafety.InspectDatabase(root).Settled,
        "Pre-Compose inventory schema can migrate but cannot purge.");
    Run("DELETE FROM relaxkonos_host_schema_migrations WHERE version=42; DROP TABLE certificate_material_roots");
    TestAssert.Assert(PurgeSafety.DockerSettled(file) && !PurgeSafety.InspectDatabase(root).Settled,
        "Pre-material inventory schema can migrate but cannot purge.");
    Run("DELETE FROM relaxkonos_host_schema_migrations WHERE version=41; " +
        "ALTER TABLE certificate_renewal_attempts DROP COLUMN reached_retry_limit");
    TestAssert.Assert(PurgeSafety.DockerSettled(file) && !PurgeSafety.InspectDatabase(root).Settled,
        "Pre-renewal policy schema can migrate but cannot purge.");
    Run("DELETE FROM relaxkonos_host_schema_migrations WHERE version=40");
    TestAssert.Assert(!PurgeSafety.DockerSettled(file), "Unexpected build ledger must prevent deactivation.");
    Run("DROP TABLE docker_image_build_operations");
    TestAssert.Assert(PurgeSafety.DockerSettled(file) && !PurgeSafety.InspectDatabase(root).Settled,
        "Pre-build schema can migrate but cannot purge.");
    Run("DELETE FROM relaxkonos_host_schema_migrations WHERE version=39; DROP TABLE application_deployment_roots");
    TestAssert.Assert(PurgeSafety.DockerSettled(file) && !PurgeSafety.InspectDatabase(root).Settled,
        "Pre-inventory schema can start migration but cannot purge.");
    Run("DELETE FROM relaxkonos_host_schema_migrations WHERE version=38");
    TestAssert.Assert(!PurgeSafety.DockerSettled(file), "Unexpected proxy ledger must block deactivation.");
    Run("DROP TABLE docker_proxy_operations");
    TestAssert.Assert(PurgeSafety.DockerSettled(file) && !PurgeSafety.InspectDatabase(root).Settled, "Pre-proxy schema can migrate but cannot purge.");
    Run("BEGIN; ALTER TABLE docker_engine_operations RENAME TO held; CREATE VIEW docker_engine_operations AS SELECT * FROM held WHERE 0; COMMIT");
    TestAssert.Assert(!PurgeSafety.DockerSettled(file) && !PurgeSafety.InspectDatabase(root).Settled,
        "A view cannot substitute for the engine operation journal.");
    Run("BEGIN; DROP VIEW docker_engine_operations; ALTER TABLE held RENAME TO docker_engine_operations; COMMIT");
    Run("DELETE FROM relaxkonos_host_schema_migrations WHERE version=37");
    TestAssert.Assert(!PurgeSafety.DockerSettled(file), "Unexpected engine ledger must block deactivation.");
    Run("DROP TABLE docker_engine_operations");
    TestAssert.Assert(PurgeSafety.DockerSettled(file) && !PurgeSafety.InspectDatabase(root).Settled, "Pre-engine schema can migrate but cannot purge.");
    Run("DELETE FROM relaxkonos_host_schema_migrations WHERE version=36");
    TestAssert.Assert(!PurgeSafety.DockerSettled(file), "Unexpected import ledger must block deactivation.");
    Run("DROP TABLE docker_image_import_operations");
    TestAssert.Assert(PurgeSafety.DockerSettled(file) && !PurgeSafety.InspectDatabase(root).Settled, "Pre-import schema can migrate but cannot purge.");
    Run("DELETE FROM relaxkonos_host_schema_migrations WHERE version=35");
    TestAssert.Assert(!PurgeSafety.DockerSettled(file), "Unexpected creation ledger must block deactivation.");
    Run("DROP TABLE docker_container_creation_operations");
    TestAssert.Assert(PurgeSafety.DockerSettled(file) && !PurgeSafety.InspectDatabase(root).Settled, "Pre-creation schema can migrate but cannot purge.");
    Run("DELETE FROM relaxkonos_host_schema_migrations WHERE version=34");
    TestAssert.Assert(!PurgeSafety.DockerSettled(file), "Unexpected pull ledger must block deactivation.");
    Run("DROP TABLE docker_image_pull_operations");
    TestAssert.Assert(PurgeSafety.DockerSettled(file) && !PurgeSafety.InspectDatabase(root).Settled, "Pre-pull schema can migrate but cannot purge.");
    Run("DELETE FROM relaxkonos_host_schema_migrations WHERE version=33");
    TestAssert.Assert(!PurgeSafety.DockerSettled(file), "Mismatched image ledger must block deactivation.");
    Run("DROP TABLE docker_image_operations");
    TestAssert.Assert(PurgeSafety.DockerSettled(file) && !PurgeSafety.InspectDatabase(root).Settled, "Pre-image schema can migrate but cannot purge.");
    Run("DELETE FROM relaxkonos_host_schema_migrations WHERE version=32");
    TestAssert.Assert(!PurgeSafety.DockerSettled(file), "Mismatched volume ledger must block deactivation.");
    Run("DROP TABLE docker_volume_operations");
    TestAssert.Assert(PurgeSafety.DockerSettled(file) && !PurgeSafety.InspectDatabase(root).Settled, "Pre-volume schema can migrate but cannot purge.");
    Run("DELETE FROM relaxkonos_host_schema_migrations WHERE version=31");
    TestAssert.Assert(!PurgeSafety.DockerSettled(file), "Unexpected creation ledger must prevent deactivation.");
    Run("DROP TABLE docker_network_creation_operations");
    TestAssert.Assert(PurgeSafety.DockerSettled(file) && !PurgeSafety.InspectDatabase(root).Settled, "Network removal ledger must remain readable before migration.");
    Run("DELETE FROM relaxkonos_host_schema_migrations WHERE version=30");
    TestAssert.Assert(!PurgeSafety.DockerSettled(file), "A mismatched network ledger cannot pass the startup check.");
    Run("DROP TABLE docker_network_operations");
    TestAssert.Assert(PurgeSafety.DockerSettled(file) && !PurgeSafety.InspectDatabase(root).Settled,
        "Disabled startup must allow migration of a settled host without allowing purge.");
    await HostGlobalMigrationRunner.MigrateAsync(connectionString, default);
    TestAssert.Assert(PurgeSafety.DockerSettled(file) && PurgeSafety.InspectDatabase(root).Settled, "Network migration must restore the guard.");
    Run("DROP TABLE docker_container_operations");
    TestAssert.Assert(!PurgeSafety.InspectDatabase(root).Settled, "An unreadable pending ledger must block purge.");
}

internal static async Task VerifyHostGlobalMigrationAsync(string root)
{
    // Purge also inspects sibling Compose and deployment roots. Give it a separate installation.
    await VerifyPurgeSafetyAsync(Path.Combine(root, "purge-installation", "server"));
    var databasePath = Path.Combine(root, "host-global.db");
    await HostGlobalMigrationRunner.MigrateAsync($"Data Source={databasePath}", CancellationToken.None);
    var smbConfiguration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Storage:Provider"] = "sqlite",
        ["Storage:DatabasePath"] = databasePath
    }).Build();
    var creationKeys = new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider();
    var smb = new RelaxKonOS.Server.FileServices.WindowsSmbOwnershipLedger(smbConfiguration, new TestHostEnvironment(root), creationKeys);
    var create = Guid.NewGuid();
    var update = Guid.NewGuid();
    var pathHash = new string('A', 64);
    var snapshot = new string('B', 64);
    var reserved = new RelaxKonOS.Server.FileServices.WindowsSmbOwnershipRecord(
        "fixture", "fixture", pathHash, "", true, create, null, create);
    async Task ReplaceReservationField(string column, object? value)
    {
        await using var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={databasePath};Pooling=False");
        await db.OpenAsync();
        await using var replace = db.CreateCommand();
        replace.CommandText = $"UPDATE smb_windows_ownership_ledger SET {column}=$value WHERE share_id='fixture'";
        replace.Parameters.AddWithValue("$value", value ?? DBNull.Value);
        TestAssert.Assert(await replace.ExecuteNonQueryAsync() == 1, "Missing SMB reservation fixture.");
    }
    var unsent = reserved with { Name = "unused", Id = "unused" };
    TestAssert.Assert(await smb.TryReserveCreationAsync(unsent.Name, pathHash, create, default) &&
        !await smb.TryReleaseUnsentAsync(unsent with { PathHash = new string('0', 64) }, default) &&
        await smb.GetAsync(unsent.Name, default) == unsent &&
        await smb.TryReleaseUnsentAsync(unsent, default) && !await smb.TryReleaseUnsentAsync(unsent, default) &&
        await smb.GetAsync(unsent.Name, default) == null, "SMB unsent name cancellation did not compare the whole reservation.");
    TestAssert.Assert(await smb.TryReserveCreationAsync("fixture", pathHash, create, default) &&
        !await smb.TryReserveCreationAsync("FIXTURE", pathHash, Guid.NewGuid(), default) &&
        !await smb.TryReserveCreationAsync("another", pathHash, create, default) &&
        !await smb.TryCompleteAsync(reserved with { PendingOperation = update }, snapshot, default), "SMB name reservation conflict.");
    await ReplaceReservationField("path_hash", new string('D', 64));
    TestAssert.Assert(!await smb.TryCompleteAsync(reserved, snapshot, default),
        "SMB creation completed after the reserved path changed.");
    await ReplaceReservationField("path_hash", pathHash);
    await ReplaceReservationField("creation_snapshot", snapshot);
    TestAssert.Assert(!await smb.TryCompleteAsync(reserved, snapshot, default), "Unexpected initial receipt accepted.");
    await ReplaceReservationField("creation_snapshot", null);
    TestAssert.Assert(await smb.GetAsync("fixture", default) == reserved &&
        await smb.TryCompleteAsync(reserved, snapshot, default), "SMB creation was not exclusive or bound to its operation.");
    await ShareJournalChecks.RecordCreationAsync(new(smbConfiguration, new TestHostEnvironment(root), creationKeys),
        create, "fixture", pathHash, snapshot);
    var share = (await smb.GetAsync("fixture", default))!;
    TestAssert.Assert(share.HasCreationReceipt && share.CreationOperation == create &&
        !await smb.TryReleaseUnsentAsync(reserved, default) &&
        await smb.TryBeginChangeAsync(share, update, default) &&
        await smb.TryReleaseUnsentAsync(share with { PendingOperation = update, ReconciliationRequired = true }, default) &&
        await smb.GetAsync(share.Id, default) == share &&
        !await smb.TryBeginChangeAsync(share with { SnapshotHash = "stale" }, update, default) &&
        await smb.TryBeginChangeAsync(share, update, default), "SMB change did not compare the current snapshot.");
    Console.WriteLine("PASS SMB SQLite unsent name and edit release, changed path and completed creation protected.");
    var reopenedSmb = new RelaxKonOS.Server.FileServices.WindowsSmbOwnershipLedger(smbConfiguration, new TestHostEnvironment(root), creationKeys);
    var pendingChange = share with { ReconciliationRequired = true, PendingOperation = update };
    foreach (var (field, original, replacement) in new[]
    {
        ("creation_operation", create.ToString("N"), Guid.NewGuid().ToString("N")),
        ("creation_snapshot", snapshot, new string('D', 64)),
        ("path_hash", pathHash, new string('E', 64)),
        ("snapshot_hash", snapshot, new string('F', 64)),
        ("normalized_name", "FIXTURE", "OTHER")
    })
    {
        await ReplaceReservationField(field, replacement);
        TestAssert.Assert(!await reopenedSmb.TryCompleteAsync(pendingChange, snapshot, default),
            $"SMB change completed despite drift in {field}.");
        if (field is "normalized_name" or "snapshot_hash")
        {
            try { await smb.ListAsync(default); throw new InvalidOperationException("Inconsistent SMB state accepted."); }
            catch (InvalidDataException) { }
        }
        await ReplaceReservationField(field, original);
    }
    TestAssert.Assert(!await reopenedSmb.TryBeginChangeAsync(share, Guid.NewGuid(), default) &&
        await reopenedSmb.GetAsync(share.Id, default) == pendingChange &&
        !await reopenedSmb.TryCompleteAsync(pendingChange with { PendingOperation = create }, snapshot, default) &&
        await reopenedSmb.TryCompleteAsync(pendingChange, new string('C', 64), default) &&
        await smb.GetAsync(share.Id, default) == (share with { SnapshotHash = new string('C', 64) }),
        "SMB change lost its pending state or replaced the original receipt.");
    var forged = share with { SnapshotHash = new string('F', 64) };
    await ReplaceReservationField("snapshot_hash", forged.SnapshotHash);
    TestAssert.Assert(!await smb.TryBeginChangeAsync(forged, Guid.NewGuid(), default),
        "Replacing a settled snapshot authorized a change.");
    await ReplaceReservationField("snapshot_hash", new string('C', 64));
    var changed = (await reopenedSmb.GetAsync(share.Id, default))!;
    var nextEdit = Guid.NewGuid();
    TestAssert.Assert(await smb.TryBeginChangeAsync(changed, nextEdit, default), "Missing second edit.");
    var replacementId = Guid.NewGuid();
    await ReplaceReservationField("pending_operation", replacementId.ToString("N"));
    var swapped = changed with { PendingOperation = replacementId, ReconciliationRequired = true };
    TestAssert.Assert(!await smb.TryReleaseUnsentAsync(swapped, default) &&
        !await smb.TryCompleteAsync(swapped, snapshot, default), "Replaced operation settled an edit.");
    await ReplaceReservationField("pending_operation", nextEdit.ToString("N"));
    TestAssert.Assert(await reopenedSmb.TryReleaseUnsentAsync(swapped with { PendingOperation = nextEdit }, default)
        && await smb.GetAsync(share.Id, default) == changed, "Exact edit release did not restore authenticated state.");
    Console.WriteLine("PASS SMB protected current snapshot and pending operation rejected matching forged inputs after reopen.");
    Console.WriteLine("PASS SMB SQLite settlement refused changed name, path, prior revision and creation evidence.");
    await ShareJournalChecks.RunAsync(root, smbConfiguration);
    await HostGlobalMigrationRunner.MigrateAsync($"Data Source={databasePath}", CancellationToken.None);
    await FirewallReferenceChecks.RunAsync(root, smbConfiguration);
    await using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={databasePath}");
    await connection.OpenAsync();
    await using var command = connection.CreateCommand();
    command.CommandText = "SELECT MAX(version) FROM relaxkonos_host_schema_migrations;";
    TestAssert.Assert(Convert.ToInt32(await command.ExecuteScalarAsync()) == HostGlobalMigrationRunner.LatestVersion, "HostGlobal migrations did not reach the expected version.");
    command.CommandText = "SELECT EXISTS(SELECT 1 FROM pragma_table_info('certificate_deployment_records') WHERE name='kestrel_chain_sha256');";
    TestAssert.Assert(Convert.ToInt64(await command.ExecuteScalarAsync()) == 1, "Kestrel deployment chain digest was not migrated.");
    command.CommandText = "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name='docker_proxy_settings');";
    TestAssert.Assert(Convert.ToInt64(await command.ExecuteScalarAsync()) == 1, "Host-global Docker proxy settings table was not migrated.");
    command.CommandText = "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name='proxy_profile_publication');";
    TestAssert.Assert(Convert.ToInt64(await command.ExecuteScalarAsync()) == 1, "Host-global Proxy publication marker table was not migrated.");
    command.CommandText = "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name='proxy_profiles');";
    TestAssert.Assert(Convert.ToInt64(await command.ExecuteScalarAsync()) == 1, "Host-global Proxy profile metadata table was not migrated.");
    command.CommandText = "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name='smb_windows_server_security_ledger');";
    TestAssert.Assert(Convert.ToInt64(await command.ExecuteScalarAsync()) == 1, "Host-global Windows SMB server-security ledger table was not migrated.");
    command.CommandText = "SELECT EXISTS(SELECT 1 FROM sqlite_master WHERE type='table' AND name='proxy_subscriptions');";
    TestAssert.Assert(Convert.ToInt64(await command.ExecuteScalarAsync()) == 1, "Host-global Proxy subscription metadata table was not migrated.");
    command.CommandText = "SELECT EXISTS(SELECT 1 FROM pragma_table_info('proxy_subscriptions') WHERE name='download_route');";
    TestAssert.Assert(Convert.ToInt64(await command.ExecuteScalarAsync()) == 1, "Host-global Proxy subscription download route was not migrated.");
    command.CommandText = "SELECT EXISTS(SELECT 1 FROM pragma_table_info('proxy_subscriptions') WHERE name='last_draft_refresh_operation_id');";
    TestAssert.Assert(Convert.ToInt64(await command.ExecuteScalarAsync()) == 1, "Host-global Proxy draft refresh receipt was not migrated.");
    command.CommandText = "SELECT COUNT(*) FROM pragma_table_info('proxy_subscriptions') WHERE name IN ('pending_draft_operation_id','pending_draft_identity','pending_draft_retrieved_at');";
    TestAssert.Assert(Convert.ToInt64(await command.ExecuteScalarAsync()) == 3, "Host-global Proxy draft refresh intent was not migrated.");
    command.CommandText = "SELECT EXISTS(SELECT 1 FROM pragma_table_info('docker_proxy_settings') WHERE name='apply_to_image_tags');";
    TestAssert.Assert(Convert.ToInt64(await command.ExecuteScalarAsync()) == 1, "Host-global Docker image-tag proxy preference was not migrated.");
}

private static ProxyRecordRemoval ProfileRemoval(string root, string databasePath)
{
    var paths = new TestProxyPaths(Path.Combine(root, "removal-" + Path.GetFileName(databasePath)));
    var publication = new MihomoPublicationStore(paths, new EphemeralDataProtectionProvider());
    var queue = new ProxyOperationStore(paths, NullLogger<ProxyOperationStore>.Instance, new TestProxyWorkLeases(), publication);
    return new(new TestHostEnvironment(root), Options.Create(new StorageOptions { DatabasePath = databasePath }), queue);
}

private static async Task<bool> RemoveProfileAsync(ProxyRecordRemoval removal, Guid id)
{
    var plan = await removal.ReviewProfileAsync(id, "scope", default);
    return plan != null && await removal.ApplyProfileAsync(id, "scope", Guid.NewGuid(), new(plan, id), () => true, default) != null;
}

internal static async Task VerifyProxyHostProfileRepositoryAsync(string root)
{
    var databasePath = Path.Combine(root, "proxy-profiles.db");
    await HostGlobalMigrationRunner.MigrateAsync($"Data Source={databasePath}", CancellationToken.None);
    var repository = new SqliteProxyProfileRepository(new TestHostEnvironment(root), Options.Create(new StorageOptions { DatabasePath = databasePath }));
    var removal = ProfileRemoval(root, databasePath);
    var first = await repository.UpsertAsync(null, "Primary", MihomoEngine.Id, null, static () => Task.FromResult(true), CancellationToken.None);
    var second = await repository.UpsertAsync(null, "Fallback", MihomoEngine.Id, null, static () => Task.FromResult(true), CancellationToken.None);
    TestAssert.Assert(await repository.GetActiveAsync(default) is null, "Draft profiles must not appear as active.");
    var active = await repository.SetActiveAsync(first.Id, CancellationToken.None);
    TestAssert.Assert(active?.IsActive == true && (await repository.ListAsync(CancellationToken.None)).Count == 2, "Host-global Proxy profiles were not persisted.");
    TestAssert.Assert(!await RemoveProfileAsync(removal, first.Id), "The active Proxy profile was deleted without an explicit switch.");
    TestAssert.Assert(await repository.SetActiveAsync(second.Id, CancellationToken.None) is { IsActive: true } && await RemoveProfileAsync(removal, first.Id),
        "Switching the active Proxy profile did not allow the previous profile to be deleted.");
    try
    {
        await repository.UpsertAsync(first.Id, "Stale edit", MihomoEngine.Id, active!.Revision, static () => Task.FromResult(true), default);
        throw new InvalidOperationException("An update recreated a removed profile.");
    }
    catch (ProxyProfileValidationException ex) when (ex.ProblemCode == ProxyProblemCodes.ProfileRevisionConflict) { }
    TestAssert.Assert(await repository.GetAsync(first.Id, default) is null, "Removed profile reappeared.");
    TestAssert.Assert(await repository.GetActiveAsync(default) is { } selected && selected.Id == second.Id,
        "Overview must read the newly selected profile directly from the same repository.");
}

internal static async Task VerifyProxySubscriptionRepositoryAsync(string root)
{
    var databasePath = Path.Combine(root, "proxy-subscriptions.db");
    await HostGlobalMigrationRunner.MigrateAsync($"Data Source={databasePath}", CancellationToken.None);
    var environment = new TestHostEnvironment(root);
    var options = Options.Create(new StorageOptions { DatabasePath = databasePath });
    var profiles = new SqliteProxyProfileRepository(environment, options);
    var profile = await profiles.UpsertAsync(null, "Subscription profile", MihomoEngine.Id, null, static () => Task.FromResult(true), CancellationToken.None);
    var keys = Path.Combine(root, "proxy-subscription-keys");
    var repository = new SqliteProxySubscriptionRepository(environment, options, DataProtectionProvider.Create(keys));
    var url = "https://example.com/secret-token";
    var removal = ProfileRemoval(root, databasePath);
    var failed = await profiles.UpsertAsync(null, "Failed import", MihomoEngine.Id, null, static () => Task.FromResult(true), default);
    await removal.RollbackImportAsync(failed);
    TestAssert.Assert(await profiles.GetAsync(failed.Id, default) == null, "Failed import left a draft.");
    var adopted = await profiles.UpsertAsync(null, "Adopted", MihomoEngine.Id, null, static () => Task.FromResult(true), default);
    var edited = await profiles.UpsertAsync(adopted.Id, "Edited", MihomoEngine.Id, adopted.Revision, static () => Task.FromResult(true), default);
    await removal.RollbackImportAsync(adopted);
    TestAssert.Assert(await profiles.GetAsync(adopted.Id, default) == edited, "Import compensation lost an edit.");
    var removed = await profiles.UpsertAsync(null, "Removed draft", MihomoEngine.Id, null, static () => Task.FromResult(true), default);
    TestAssert.Assert(await RemoveProfileAsync(removal, removed.Id), "Unreferenced draft was not removable.");
    try
    {
        await repository.CreateAsync("Example", removed.Id, url, ProxySubscriptionDownloadRoute.SystemProxy, static () => Task.FromResult(true), default);
        throw new InvalidOperationException("Import published a subscription after its profile disappeared.");
    }
    catch (ProxySubscriptionException ex) when (ex.ProblemCode == ProxyProblemCodes.SubscriptionInvalid) { }
    var created = await repository.CreateAsync("Example", profile.Id, url, ProxySubscriptionDownloadRoute.SystemProxy, static () => Task.FromResult(true), CancellationToken.None);
    TestAssert.Assert(!await RemoveProfileAsync(removal, profile.Id), "Removal detached an existing subscription.");
    var stored = await repository.GetAsync(created.Id, CancellationToken.None);
    TestAssert.Assert(stored?.Url == url && stored.DownloadRoute == ProxySubscriptionDownloadRoute.SystemProxy && (await repository.ListAsync(CancellationToken.None)).Single().Name == "Example",
        "Proxy subscription metadata was not persisted or protected URL could not be recovered.");
    await using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={databasePath}");
    await connection.OpenAsync(); await using var command = connection.CreateCommand();
    command.CommandText = "SELECT protected_url FROM proxy_subscriptions WHERE subscription_id=$id;";
    command.Parameters.AddWithValue("$id", created.Id.ToString("D"));
    TestAssert.Assert(!string.Equals((string?)await command.ExecuteScalarAsync(), url, StringComparison.Ordinal),
        "Proxy subscription URL was stored in plaintext.");

    var racing = await profiles.UpsertAsync(null, "Concurrent draft", MihomoEngine.Id, null, static () => Task.FromResult(true), default);
    var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    async Task<bool> AttachAsync()
    {
        await start.Task;
        try
        {
            await repository.CreateAsync("Concurrent feed", racing.Id, url, ProxySubscriptionDownloadRoute.Direct, static () => Task.FromResult(true), default);
            return true;
        }
        catch (ProxySubscriptionException ex) when (ex.ProblemCode == ProxyProblemCodes.SubscriptionInvalid)
        {
            return false;
        }
    }
    async Task<bool> RemoveAsync()
    {
        await start.Task;
        return await RemoveProfileAsync(removal, racing.Id);
    }
    var outcomes = Task.WhenAll(AttachAsync(), RemoveAsync());
    start.SetResult();
    var results = await outcomes;
    command.CommandText = """
        SELECT COUNT(*) FROM proxy_subscriptions s
        LEFT JOIN proxy_profiles p ON p.profile_id=s.profile_id WHERE p.profile_id IS NULL;
        """;
    TestAssert.Assert(results[0] != results[1] && await command.ExecuteScalarAsync() is 0L &&
        (await profiles.GetAsync(racing.Id, default) != null) == results[0],
        "Competing import and removal left an inaccessible subscription or failed to serialize.");

    var batchId = Guid.NewGuid();
    var childId = Guid.NewGuid();
    var skippedId = Guid.NewGuid();
    var batch = new ProxyOperationDto(batchId, ProxyOperationStore.RefreshBatchKind, ProxyOperationState.Running,
        "batch_planned", "", DateTimeOffset.UtcNow, null);
    var paths = new TestProxyPaths(Path.Combine(root, "draft-batch"));
    Directory.CreateDirectory(paths.GetStateDirectory());
    var ledgerPath = Path.Combine(paths.GetStateDirectory(), "proxy-operations.json");
    await File.WriteAllTextAsync(ledgerPath, JsonSerializer.Serialize(new[] { new
    {
        IdempotencyKey = "draft-batch",
        Operation = batch,
        Batch = new ProxyOperationStore.RefreshStep[] {
            new(created.Id, childId, ProxyOperationStore.RefreshStepState.Running),
            new(skippedId, Guid.NewGuid(), ProxyOperationStore.RefreshStepState.Planned)
        }
    } }));
    var publication = new MihomoPublicationStore(paths, new EphemeralDataProtectionProvider());
    var queue = new ProxyOperationStore(paths, NullLogger<ProxyOperationStore>.Instance, new TestProxyWorkLeases(), publication, repository);
    var pending = await queue.GetAsync(batchId, default);
    TestAssert.Assert(pending is { State: ProxyOperationState.Interrupted, Stage: "batch_pending", CompletedAt: null }
        && (await queue.InspectResponsibilitiesAsync(default)).Count == 1, "Missing draft proof must retain the original batch responsibility.");
    var timestamp = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 3600 * 3600);
    const string yaml = "proxies: []\n";
    var candidate = ProxyDraftRefreshRecovery.Mark(yaml, childId);
    var intent = new ProxyDraftRefreshIntent(created.Id, profile.Id, childId,
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(candidate))), timestamp);
    TestAssert.Assert(await repository.PrepareDraftRefreshAsync(intent, default)
        && !await repository.PrepareDraftRefreshAsync(intent with { OperationId = batchId }, default),
        "The original draft intent must exclude another writer.");
    var path = ProxyDraftRefreshRecovery.ProfilePath(paths, profile.Id);
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    await File.WriteAllTextAsync(path, yaml);
    TestAssert.Assert(await queue.GetAsync(batchId, default) == pending, "Identical unmarked YAML cannot prove the original replacement.");
    await File.WriteAllTextAsync(path, candidate + "# drift\n");
    TestAssert.Assert(await queue.GetAsync(batchId, default) == pending, "The original marker alone cannot prove a changed candidate.");
    await File.WriteAllTextAsync(path, candidate);
    await publication.Gate.WaitAsync();
    try
    {
        TestAssert.Assert(await queue.GetAsync(batchId, default).WaitAsync(TimeSpan.FromSeconds(2)) == pending,
            "Draft recovery must not wait under the queue gate for an active publication.");
    }
    finally { publication.Gate.Release(); }
    var reopened = new ProxyOperationStore(paths, NullLogger<ProxyOperationStore>.Instance, new TestProxyWorkLeases(), publication, repository);
    var settled = await reopened.EnqueueIdentifiedAsync("draft-batch", batch.Kind, (_, _, _, _) => throw new Exception("Replayed draft batch"), default);
    using var reconciled = JsonDocument.Parse(await File.ReadAllTextAsync(ledgerPath));
    var steps = reconciled.RootElement[0].GetProperty("Batch").Deserialize<ProxyOperationStore.RefreshStep[]>()!;
    TestAssert.Assert(settled is { State: ProxyOperationState.Interrupted, Stage: "batch_interrupted", CompletedAt: not null }
        && settled.OperationId == batchId && await reopened.GetAsync(batchId, default) == settled
        && steps[0].OperationId == childId && steps[0].State == ProxyOperationStore.RefreshStepState.Succeeded
        && steps[1].SubscriptionId == skippedId && steps[1].State == ProxyOperationStore.RefreshStepState.Skipped
        && (await reopened.InspectResponsibilitiesAsync(default)).Count == 0, "Draft proof must settle the original step without running the unstarted suffix.");
    TestAssert.Assert(await repository.ReadDraftRefreshReceiptAsync(childId, created.Id, default) == new ProxyDraftRefreshReceipt(true, timestamp)
        && await repository.ReadDraftRefreshReceiptAsync(batchId, created.Id, default) is null
        && await repository.ReadDraftRefreshIntentAsync(childId, default) is null
        && (await repository.GetAsync(created.Id, default))?.Subscription.LastUpdatedAt == timestamp
        && await File.ReadAllTextAsync(path) == candidate && ProxyDraftRefreshRecovery.RemoveMarker(candidate) == yaml,
        "Recovery must only commit the original receipt and timestamp, retaining the exact draft bytes.");
    var unplanned = batch with { OperationId = Guid.NewGuid(), State = ProxyOperationState.Queued, Stage = "queued", StartedAt = null };
    await File.WriteAllTextAsync(ledgerPath, JsonSerializer.Serialize(new[]
    {
        new { IdempotencyKey = "unplanned", Operation = unplanned, Batch = Array.Empty<ProxyOperationStore.RefreshStep>() }
    }));
    var unstarted = await reopened.GetAsync(unplanned.OperationId, default);
    TestAssert.Assert(unstarted is { State: ProxyOperationState.Interrupted, Stage: "batch_interrupted", CompletedAt: not null }
        && (await reopened.InspectResponsibilitiesAsync(default)).Count == 0, "A new batch that never persisted a plan has no dispatched work.");
    var singleId = Guid.NewGuid();
    var single = batch with { OperationId = singleId, Kind = "subscription.refresh", Stage = "running" };
    await File.WriteAllTextAsync(ledgerPath, JsonSerializer.Serialize(new[] { new { IdempotencyKey = "single", Operation = single } }));
    var singleCandidate = ProxyDraftRefreshRecovery.Mark(yaml, singleId);
    var singleIntent = intent with { OperationId = singleId, Identity = Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(singleCandidate))) };
    TestAssert.Assert(await repository.PrepareDraftRefreshAsync(singleIntent, default), "Single draft refresh must use the same checkpoint.");
    await File.WriteAllTextAsync(path, singleCandidate);
    var singleReceipt = await reopened.GetAsync(singleId, default);
    TestAssert.Assert(singleReceipt is { State: ProxyOperationState.Succeeded, Stage: "completed", CompletedAt: not null }
        && await reopened.GetAsync(singleId, default) == singleReceipt && await File.ReadAllTextAsync(path) == singleCandidate,
        "Single draft recovery must close the original queue entry without rewriting the candidate.");

    var unappliedId = Guid.NewGuid();
    var unapplied = single with { OperationId = unappliedId };
    await File.WriteAllTextAsync(ledgerPath, JsonSerializer.Serialize(new[] { new { IdempotencyKey = "unapplied", Operation = unapplied } }));
    var stagedYaml = ProxyDraftRefreshRecovery.Mark(yaml, unappliedId);
    var stagedPath = ProxyDraftRefreshRecovery.StagedPath(paths, unappliedId);
    var unappliedIntent = intent with { OperationId = unappliedId, Identity = Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(stagedYaml))),
        PreviousIdentity = await ProxyDraftRefreshRecovery.ReadIdentityAsync(path, default) };
    TestAssert.Assert(await repository.PrepareDraftRefreshAsync(unappliedIntent, default), "The unapplied draft must reserve its original ID.");
    var missingStage = await reopened.GetAsync(unappliedId, default);
    TestAssert.Assert(missingStage is { Stage: "publication_pending", CompletedAt: null },
        "An unchanged target with no stage is insufficient before a cleanup decision.");
    await File.WriteAllTextAsync(stagedPath, stagedYaml + "# drift\n");
    TestAssert.Assert(await reopened.GetAsync(unappliedId, default) == missingStage && File.Exists(stagedPath),
        "Recovery must retain a changed staged file and its pending responsibility.");
    await File.WriteAllTextAsync(stagedPath, stagedYaml);
    command.CommandText = "UPDATE proxy_subscriptions SET pending_draft_identity='' WHERE subscription_id=$id;";
    await command.ExecuteNonQueryAsync();
    TestAssert.Assert(await reopened.GetAsync(unappliedId, default) == missingStage && File.Exists(stagedPath),
        "A malformed saved digest must never match an unmarked target or authorize cleanup.");
    command.CommandText = "UPDATE proxy_subscriptions SET pending_draft_identity=$identity WHERE subscription_id=$id;";
    command.Parameters.AddWithValue("$identity", unappliedIntent.Identity);
    await command.ExecuteNonQueryAsync();
    command.CommandText = """
        CREATE TRIGGER reject_draft_abandonment BEFORE UPDATE OF last_draft_not_applied_at ON proxy_subscriptions
        WHEN NEW.last_draft_not_applied_at IS NOT NULL BEGIN SELECT RAISE(ABORT, 'test receipt failure'); END;
        """;
    await command.ExecuteNonQueryAsync();
    TestAssert.Assert(await reopened.GetAsync(unappliedId, default) == missingStage && !File.Exists(stagedPath)
        && await repository.ReadDraftRefreshIntentAsync(unappliedId, default) is { Abandoning: true },
        "Cleanup must have a durable decision before removing the stage and preserve responsibility if its receipt fails.");
    command.CommandText = "DROP TRIGGER reject_draft_abandonment;";
    await command.ExecuteNonQueryAsync();
    var unappliedQueue = new ProxyOperationStore(paths, NullLogger<ProxyOperationStore>.Instance, new TestProxyWorkLeases(), publication, repository);
    var notApplied = await unappliedQueue.EnqueueIdentifiedAsync("unapplied", single.Kind, (_, _, _, _) => throw new Exception("Replayed draft"), default);
    TestAssert.Assert(notApplied is { State: ProxyOperationState.Failed, ProblemCode: ProxyProblemCodes.ConfigApplyFailed, CompletedAt: not null }
        && await repository.ReadDraftRefreshReceiptAsync(unappliedId, created.Id, default) == new ProxyDraftRefreshReceipt(false, notApplied.CompletedAt.Value)
        && await File.ReadAllTextAsync(path) == singleCandidate
        && (await repository.GetAsync(created.Id, default))?.Subscription.LastUpdatedAt == timestamp
        && (await unappliedQueue.InspectResponsibilitiesAsync(default)).Count == 0,
        "The original not-applied receipt must close the operation without touching the previous draft or timestamp.");

    await using (var context = new RelaxKonOsDbContext(new DbContextOptionsBuilder<RelaxKonOsDbContext>()
                     .UseSqlite(connection.ConnectionString).Options))
    {
        var claims = new ContinuousTaskClaims(context);
        await claims.ProvisionAsync(default);
        var fetch = SubscriptionSchedule.FetchExecutor(true);
        var interrupted = intent with { OperationId = Guid.NewGuid(), Schedule = new(timestamp.ToUnixTimeSeconds(), true) };
        TestAssert.Assert(await claims.TryClaimSlotAsync(created.Id, timestamp, fetch, interrupted.OperationId, default)
            && !await repository.PrepareDraftRefreshAsync(interrupted with { Schedule = new(timestamp.ToUnixTimeSeconds(), false) }, default)
            && !await repository.PrepareDraftRefreshAsync(interrupted with { ProfileId = Guid.NewGuid() }, default)
            && !await SubscriptionSchedule.FailFetchAsync(context, created.Id, interrupted.OperationId,
                SubscriptionSchedule.FetchExecutor(false), timestamp.ToUnixTimeSeconds(), default)
            && !await SubscriptionSchedule.FailFetchAsync(context, created.Id, interrupted.OperationId,
                fetch, timestamp.AddHours(1).ToUnixTimeSeconds(), default)
            && !await SubscriptionSchedule.ReconcileFetchAsync(context, created.Id, Guid.NewGuid(), default)
            && !await SubscriptionSchedule.ReconcileFetchAsync(context, Guid.NewGuid(), interrupted.OperationId, default)
            && await SubscriptionSchedule.ReconcileFetchAsync(context, created.Id, interrupted.OperationId, default)
            && !await SubscriptionSchedule.ReconcileFetchAsync(context, created.Id, interrupted.OperationId, default)
            && !await repository.PrepareDraftRefreshAsync(interrupted, default)
            && !await claims.TryClaimSlotAsync(created.Id, timestamp, fetch, Guid.NewGuid(), default)
            && await repository.ReadDraftRefreshIntentAsync(interrupted.OperationId, default) == null,
            "A rejected draft must roll back promotion. Only the matching fetch may close, without replay.");
        var next = timestamp.AddHours(1);
        var scheduled = intent with { OperationId = Guid.NewGuid(), Schedule = new(next.ToUnixTimeSeconds(), true) };
        TestAssert.Assert(await claims.TryClaimSlotAsync(created.Id, next, fetch, scheduled.OperationId, default)
            && !await repository.PrepareDraftRefreshAsync(scheduled with { Schedule = new(timestamp.ToUnixTimeSeconds(), true) }, default)
            && await repository.PrepareDraftRefreshAsync(scheduled, default)
            && await repository.ReadDraftRefreshIntentAsync(scheduled.OperationId, default) == scheduled
            && (await claims.InspectSlotAsync(created.Id, next, default))?.ExecutorId == SubscriptionSchedule.DraftExecutor(true)
            && !await SubscriptionSchedule.ReconcileFetchAsync(context, created.Id, scheduled.OperationId, default)
            && !await SubscriptionSchedule.FailFetchAsync(context, created.Id, scheduled.OperationId,
                SubscriptionSchedule.DraftExecutor(true), next.ToUnixTimeSeconds(), default),
            "A committed draft must no longer be closable as a download failure.");
        foreach (var (replace, restore) in new[]
        {
            ("UPDATE p4_task_claims SET ExecutorId='mihomo.draft.core' WHERE State='Pending'",
             "UPDATE p4_task_claims SET ExecutorId='mihomo.draft.offline' WHERE State='Pending'"),
            ("UPDATE p4_task_claims SET SlotUtc=SlotUtc+3600 WHERE State='Pending'",
             "UPDATE p4_task_claims SET SlotUtc=SlotUtc-3600 WHERE State='Pending'"),
            ("ALTER TABLE p4_task_claims RENAME TO hidden_claims", "ALTER TABLE hidden_claims RENAME TO p4_task_claims"),
            ("CREATE TABLE held AS SELECT * FROM p4_task_claims WHERE State='Pending'; DELETE FROM p4_task_claims WHERE State='Pending'",
             "INSERT INTO p4_task_claims SELECT * FROM held; DROP TABLE held")
        })
        {
            command.CommandText = replace;
            await command.ExecuteNonQueryAsync();
            TestAssert.Assert(!await repository.CommitPreparedDraftRefreshAsync(scheduled, default)
                && !await repository.CommitPreparedDraftRefreshAsync(scheduled with { Schedule = null }, default)
                && await repository.ReadDraftRefreshIntentAsync(scheduled.OperationId, default) == scheduled
                && await repository.ReadDraftRefreshReceiptAsync(scheduled.OperationId, created.Id, default) == null,
                "Scheduled checkpoint changed ownership or became a manual draft.");
            command.CommandText = restore;
            await command.ExecuteNonQueryAsync();
        }
        Console.WriteLine("PASS subscription draft preserved across writer change, slot drift, missing table and missing claim.");
        command.CommandText = "UPDATE p4_task_claims SET ExecutorId='mihomo.fetch.offline' WHERE State='Pending'";
        await command.ExecuteNonQueryAsync();
        TestAssert.Assert(!await SubscriptionSchedule.FailFetchAsync(context, created.Id, scheduled.OperationId, fetch, next.ToUnixTimeSeconds(), default),
            "Conflicting intent evidence must block interrupted fetch recovery.");
        TestAssert.Assert(!await repository.CommitPreparedDraftRefreshAsync(scheduled, default)
            && await repository.ReadDraftRefreshIntentAsync(scheduled.OperationId, default) == scheduled,
            "A conflicting fetch claim must roll back the receipt.");
        command.CommandText = """
            UPDATE p4_task_claims SET ExecutorId='mihomo.draft.offline' WHERE State='Pending';
            CREATE TRIGGER reject_slot_commit BEFORE UPDATE OF State ON p4_task_claims
            BEGIN SELECT RAISE(ABORT, 'injected slot failure'); END;
            """;
        await command.ExecuteNonQueryAsync();
        try
        {
            await repository.CommitPreparedDraftRefreshAsync(scheduled, default);
            throw new Exception("Expected the scheduled receipt transaction to fail.");
        }
        catch (Microsoft.Data.Sqlite.SqliteException e) when (e.SqliteErrorCode == 19) { }
        TestAssert.Assert(await repository.ReadDraftRefreshIntentAsync(scheduled.OperationId, default) == scheduled
            && await repository.ReadDraftRefreshReceiptAsync(scheduled.OperationId, created.Id, default) == null
            && (await claims.InspectSlotAsync(created.Id, next, default))?.State == "Pending",
            "A failed slot update must preserve the draft intent and leave no receipt.");
        command.CommandText = "DROP TRIGGER reject_slot_commit";
        await command.ExecuteNonQueryAsync();
        TestAssert.Assert(await repository.CommitPreparedDraftRefreshAsync(scheduled, default)
            && (await claims.InspectSlotAsync(created.Id, next, default))?.State == "Completed"
            && await repository.ReadDraftRefreshReceiptAsync(scheduled.OperationId, created.Id, default)
                == new ProxyDraftRefreshReceipt(true, scheduled.RetrievedAt)
            && !await repository.CommitPreparedDraftRefreshAsync(scheduled, default),
            "The original applied receipt and offline slot must commit exactly once.");

        command.CommandText = "UPDATE p4_task_claims SET State='Pending' WHERE State='Completed'";
        await command.ExecuteNonQueryAsync();
        var writer = SubscriptionSchedule.DraftExecutor(true);
        command.CommandText = "UPDATE p4_task_claims SET SlotUtc=SlotUtc+3600,ExecutorId='mihomo.draft.core' WHERE State='Pending'";
        await command.ExecuteNonQueryAsync();
        TestAssert.Assert(!await SubscriptionSchedule.VerifyDraftSlotAsync(context, created.Id, scheduled.OperationId,
                next.AddHours(1), SubscriptionSchedule.DraftExecutor(false), true, default),
            "A moved claim inherited a prior writer's receipt.");
        command.CommandText = "UPDATE p4_task_claims SET SlotUtc=SlotUtc-3600,ExecutorId='mihomo.draft.offline' WHERE State='Pending'";
        await command.ExecuteNonQueryAsync();
        TestAssert.Assert(!await SubscriptionSchedule.VerifyDraftSlotAsync(context, created.Id, scheduled.OperationId,
                next, writer, false, default)
            && !await SubscriptionSchedule.VerifyDraftSlotAsync(context, created.Id, scheduled.OperationId,
                next, fetch, true, default)
            && await SubscriptionSchedule.VerifyDraftSlotAsync(context, created.Id, scheduled.OperationId,
                next, writer, true, default)
            && (await claims.InspectSlotAsync(created.Id, next, default))?.State == "Completed",
            "Only the matching receipt and writer may settle a pending claim after restart.");

        next = next.AddHours(1);
        var abandoned = unappliedIntent with { OperationId = Guid.NewGuid(), Schedule = new(next.ToUnixTimeSeconds(), false) };
        TestAssert.Assert(await claims.TryClaimSlotAsync(created.Id, next, SubscriptionSchedule.FetchExecutor(false),
                abandoned.OperationId, default)
            && !await repository.PrepareDraftRefreshAsync(abandoned with { Schedule = null }, default)
            && await repository.PrepareDraftRefreshAsync(abandoned, default)
            && await repository.BeginDraftAbandonmentAsync(abandoned, default), "Missing draft abandonment decision.");
        command.CommandText = "UPDATE p4_task_claims SET ExecutorId='mihomo.draft.offline' WHERE State='Pending'";
        await command.ExecuteNonQueryAsync();
        try
        {
            await repository.ReadDraftRefreshIntentAsync(abandoned.OperationId, default);
            throw new InvalidOperationException("Changed writer resumed stage cleanup.");
        }
        catch (InvalidDataException) { }
        TestAssert.Assert(!await repository.CompleteDraftAbandonmentAsync(abandoned, next, default),
            "A changed writer closed the abandonment.");
        command.CommandText = "UPDATE p4_task_claims SET ExecutorId='mihomo.draft.core' WHERE State='Pending'";
        await command.ExecuteNonQueryAsync();
        TestAssert.Assert(await repository.ReadDraftRefreshIntentAsync(abandoned.OperationId, default) == (abandoned with { Abandoning = true })
            && await repository.CompleteDraftAbandonmentAsync(abandoned, next, default)
            && (await claims.InspectSlotAsync(created.Id, next, default))?.State == "Failed"
            && await repository.ReadDraftRefreshReceiptAsync(abandoned.OperationId, created.Id, default)
                == new ProxyDraftRefreshReceipt(false, next),
            "A manual draft must not appropriate a scheduler ID. Abandonment must fail the original online slot.");
        Console.WriteLine("PASS subscription restart rejects a moved receipt and refuses stage cleanup by a changed writer.");
        var manual = intent with { OperationId = Guid.NewGuid() };
        TestAssert.Assert(await repository.PrepareDraftRefreshAsync(manual, default)
            && await repository.CommitPreparedDraftRefreshAsync(manual, default)
            && (await claims.InspectSlotAsync(created.Id, next, default))?.State == "Failed",
            "A later manual receipt must not reopen or change the scheduled slot.");

        var revokedId = Guid.NewGuid();
        var published = ProxyDraftRefreshRecovery.Mark(yaml, revokedId);
        var revoked = unappliedIntent with { OperationId = revokedId, Schedule = new(next.AddHours(1).ToUnixTimeSeconds(), false), Identity = Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(published))) };
        next = next.AddHours(1);
        Task<bool> CloseDraft(Guid subscription, Guid operation, bool withdrawn = true) =>
            SqliteProxySubscriptionRepository.ReconcileRevokedDraftAsync(
                connection, paths, subscription, operation, () => withdrawn, default);
        TestAssert.Assert(await claims.TryClaimSlotAsync(created.Id, next, SubscriptionSchedule.FetchExecutor(false),
                revokedId, default)
            && !await CloseDraft(created.Id, revokedId)
            && await repository.PrepareDraftRefreshAsync(revoked, default)
            && !await CloseDraft(created.Id, revokedId), "An unapplied draft cannot be closed as published.");
        await File.WriteAllTextAsync(path, published);
        var residue = ProxyDraftRefreshRecovery.StagedPath(paths, revokedId);
        await File.WriteAllTextAsync(residue, published);
        TestAssert.Assert(!await CloseDraft(created.Id, revokedId) && await File.ReadAllTextAsync(residue) == published,
            "An ambiguous stage must remain untouched.");
        File.Delete(residue);
        TestAssert.Assert(!await CloseDraft(Guid.NewGuid(), revokedId)
            && !await CloseDraft(created.Id, Guid.NewGuid())
            && !await CloseDraft(created.Id, revokedId, withdrawn: false)
            && (await claims.InspectSlotAsync(created.Id, next, default))?.State == "Pending"
            && await repository.ReadDraftRefreshIntentAsync(revokedId, default) == revoked
            && await CloseDraft(created.Id, revokedId) && !await CloseDraft(created.Id, revokedId)
            && (await claims.InspectSlotAsync(created.Id, next, default))?.State == "Completed"
            && await repository.ReadDraftRefreshReceiptAsync(revokedId, created.Id, default)
                == new ProxyDraftRefreshReceipt(true, revoked.RetrievedAt)
            && await File.ReadAllTextAsync(path) == published,
            "Only the original published writer may settle once, with its original time and bytes.");

        var engine = new TransactionTestEngine();
        var drafts = new ProxyConfigurationTransactionService(paths, new ProxyEngineRegistry([engine]), profiles,
            new StaticProxySecretStore(), new MihomoControllerOptions(), publication, subscriptions: repository);
        foreach (var granted in new[] { false, true })
        {
            var op = Guid.NewGuid();
            var checkedAfterValidation = false;
            var draft = new ProxyQueuedDraftRefresh(created.Id, op, timestamp)
            {
                Schedule = new(revoked.Identity, new(next.AddHours(1).ToUnixTimeSeconds(), true), token =>
                {
                    checkedAfterValidation = engine.LastValidatedConfiguration?.Contains(op.ToString("N")) == true &&
                        publication.Gate.CurrentCount == 0;
                    return Task.FromResult(granted);
                })
            };
            next = next.AddHours(1);
            TestAssert.Assert(await claims.TryClaimSlotAsync(created.Id, next, fetch, op, default), "Missing scheduled slot.");
            var problem = await drafts.StoreAsync(profile.Id, "mode: rule\n", default, draft);
            TestAssert.Assert(checkedAfterValidation && !File.Exists(ProxyDraftRefreshRecovery.StagedPath(paths, op))
                && await repository.ReadDraftRefreshIntentAsync(op, default) == null, "Final grant check or stage cleanup missing.");
            if (granted)
                TestAssert.Assert(problem == null && (await claims.InspectSlotAsync(created.Id, next, default))?.State == "Completed"
                    && (await repository.ReadDraftRefreshReceiptAsync(op, created.Id, default))?.Applied == true,
                    "An unchanged grant should allow the scheduled draft.");
            else
                TestAssert.Assert(problem == ProxyProblemCodes.RecoveryRequired && await File.ReadAllTextAsync(path) == published
                    && await repository.ReadDraftRefreshReceiptAsync(op, created.Id, default) == null
                    && await SubscriptionSchedule.FailFetchAsync(context, created.Id, op, fetch, next.ToUnixTimeSeconds(), default),
                    "Withdrawal during validation must leave the previous draft and no writer claim.");
        }
    }

    var downloadFactory = new FixtureHttpClientFactory(Encoding.UTF8.GetBytes("proxies: []\n"));
    var downloader = new ProxySubscriptionDownloader(downloadFactory, new StaticProxySettingsService());
    await downloader.DownloadAsync("https://1.1.1.1/subscription", ProxySubscriptionDownloadRoute.Direct, CancellationToken.None);
    TestAssert.Assert(downloadFactory.LastClientName == "ProxySubscriptionDirect" && downloadFactory.LastUserAgent == "clash.meta",
        "Subscription downloads did not request the Mihomo-compatible response format.");

    var universalSubscription = "ss://YWVzLTI1Ni1nY206cGFzc3dvcmQ@1.1.1.1:443#edge";
    var conversionFactory = new FixtureHttpClientFactory(Encoding.UTF8.GetBytes(Convert.ToBase64String(Encoding.UTF8.GetBytes(universalSubscription))));
    var converted = await new ProxySubscriptionDownloader(conversionFactory, new StaticProxySettingsService())
        .DownloadAsync("https://1.1.1.1/subscription", ProxySubscriptionDownloadRoute.Direct, CancellationToken.None);
    TestAssert.Assert(converted.Content.Contains("proxies:", StringComparison.Ordinal) && converted.Content.Contains("type: ss", StringComparison.Ordinal)
        && converted.Content.Contains("cipher: \"aes-256-gcm\"", StringComparison.Ordinal) && converted.Content.Contains("password: \"password\"", StringComparison.Ordinal),
        "Base64 Shadowsocks subscription was not converted to Mihomo YAML.");

}

/// <summary>
/// Docker daemon/build proxy: value rules, credential masking, the two independent layers,
/// storage protection, and the failure-closed paths. Nothing here needs a real Docker daemon, so
/// the engine and the daemon-side writer are both stubs.
/// </summary>
}
