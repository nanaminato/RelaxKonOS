using RelaxKonOS.Protocol.ServerCenter;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.Domain;
using RelaxKonOS.Server.BackupRecovery;
using RelaxKonOS.Protocol.BackupRecovery;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Tunnels;
using RelaxKonOS.Protocol.Tunnels;
using RelaxKonOS.Protocol.Stateless;
using RelaxKonOS.Protocol.Proxy;
using System.Security.Claims;
using Microsoft.Extensions.Hosting;
using RelaxKonOS.Server.Startup;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.Storage.Sqlite;

internal static class BookmarkUninstallChecks
{
    // Only accepted through the isolated test host's pipe. Never take an absolute path or a key.
    private sealed record BackupRestart(string Folder, Guid User, Guid Workspace,
        Guid First, string FirstPlan, Guid Last, string LastPlan);

    private static void VerifyBackupRestart(bool replacement)
    {
        var input = JsonSerializer.Deserialize<BackupRestart>(Console.ReadLine()!)!;
        var root = new DirectoryInfo(Path.GetTempPath());
        if (!System.Text.RegularExpressions.Regex.IsMatch(root.Name, @"\Ark-browser-host-[a-zA-Z0-9]{8}\.[a-zA-Z0-9]{3}\z") ||
            !System.Text.RegularExpressions.Regex.IsMatch(input.Folder, @"\Ap5bookmarks-[a-zA-Z0-9]{8}\.[a-zA-Z0-9]{3}\z") ||
            !string.Equals(Environment.ProcessPath, Path.Combine(root.FullName, "program", "versions", "fixture",
                "server", "RelaxKonOS.Server.exe"), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unexpected personal recovery root.");
        var directory = Path.Combine(root.FullName, input.Folder, "server");
        var environment = new TestHostEnvironment(directory);
        var options = new BackupRecoveryOptions { RootDirectory = BackupRecoveryOptions.DefaultDirectoryName };
        var owner = new BusinessRemovalScope(input.User, input.Workspace, Guid.NewGuid(), Guid.NewGuid());
        var manifests = new BackupRecoveryManifestStore(environment, options);
        var objects = new BackupRecoveryObjectStore(environment, options, new ConfigurationBackupRecoveryKeyProvider(options));
        var first = manifests.RemovalReceipt(input.First, input.FirstPlan, owner);
        var last = manifests.RemovalReceipt(input.Last, input.LastPlan, owner);
        TestAssert.True(first is { CleanupPending: false } && last is { CleanupPending: true },
            "Expected an earlier completed backup and the original pending receipt.");
        var coordinator = new BackupRecoveryCoordinator(manifests, objects, options, NullLogger<BackupRecoveryCoordinator>.Instance);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            coordinator.StartAsync(default).GetAwaiter().GetResult();
            var reopened = new BackupRecoveryManifestStore(environment, options);
            TestAssert.True(reopened.RemovalReceipt(input.First, input.FirstPlan, owner) == first &&
                reopened.RemovalReceipt(input.Last, input.LastPlan, owner) == (last! with { CleanupPending = replacement }),
                "Unexpected backup recovery result or altered receipt.");
        }
        Console.WriteLine(replacement ? "replacement retained" : "original reconciled");
    }

    internal static void Run(string? personalCase = null)
    {
        var servePersonal = personalCase != null;
        if (servePersonal && (!OperatingSystem.IsWindows() || !Console.IsOutputRedirected ||
            !Console.IsInputRedirected || !Path.GetFileName(Environment.ProcessPath)!.Equals("RelaxKonOS.Server.exe",
                StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Expected the isolated personal test host and private pipes.");
        if (personalCase is "replacement" or "recover")
        {
            VerifyBackupRestart(personalCase == "replacement");
            return;
        }
        if (!servePersonal && OperatingSystem.IsWindows())
        {
            using var host = new HostBuilder().Build();
            var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
            using var personal = new WindowsPersonalStop(lifetime);
            using var process = Process.GetCurrentProcess();
            var name = $"RelaxKonOS.Personal.Stop.{process.Id}.{process.StartTime.ToFileTimeUtc()}";
            using var signal = EventWaitHandle.OpenExisting(name);
            TestAssert.True(!lifetime.ApplicationStopping.IsCancellationRequested && signal.Set() &&
                lifetime.ApplicationStopping.WaitHandle.WaitOne(TimeSpan.FromSeconds(5)), "Graceful personal shutdown failed.");
            Console.WriteLine("PASS: Windows personal stop signal shuts down the current user's test host.");
        }
        var root = Directory.CreateTempSubdirectory("p5bookmarks-");
        try
        {
            var directory = root.CreateSubdirectory("server").FullName;
            var file = Path.Combine(directory, "relaxkonos.db");
            using var services = new ServiceCollection()
                .AddDbContextFactory<RelaxKonOsDbContext>(o => o.UseSqlite($"Data Source={file};Pooling=False"))
                .AddScoped<IUserRepository, SqliteUserRepository>()
                .AddScoped<IWorkspaceRepository, SqliteWorkspaceRepository>()
                .AddSingleton<ISessionRepository, InMemorySessionRepository>()
                .AddSingleton<SessionValidityService>().BuildServiceProvider();
            var factory = services.GetRequiredService<IDbContextFactory<RelaxKonOsDbContext>>();
            var validity = services.GetRequiredService<SessionValidityService>();
            using var db = factory.CreateDbContext();
            db.Database.EnsureCreated();
            var scope = new BusinessRemovalScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
            var foreign = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            db.Users.Add(new() { Id = scope.UserId, Username = "test", PlatformIdentity = "test" });
            db.Workspaces.Add(new() { Id = scope.WorkspaceId, UserId = scope.UserId, ControllerDeviceId = scope.DeviceId,
                ControllerGrantedAt = now, ControllerLeaseExpiresAt = now.AddMinutes(10) });
            db.SaveChanges();
            var session = services.GetRequiredService<ISessionRepository>().Add(new()
            {
                Id = scope.SessionId, UserId = scope.UserId, DeviceId = scope.DeviceId, WorkspaceId = scope.WorkspaceId,
                Status = SessionStatus.Active, AuthenticatedAt = now
            });
            var user = new ClaimsPrincipal(new ClaimsIdentity(new Claim[]
            {
                new("sub", scope.UserId.ToString()), new("workspace_id", scope.WorkspaceId.ToString()),
                new("device_id", scope.DeviceId.ToString()), new("sid", scope.SessionId.ToString()),
                new("security_version", "0"), new("amr", "system"), new("exp", now.AddMinutes(5).ToUnixTimeSeconds().ToString())
            }, "test"));
            IBrowserRepository repo = new SqliteBrowserRepository(db);
            repo.UpsertBookmark(static () => { }, scope.UserId, "one", "https://one.example/");
            if (servePersonal && OperatingSystem.IsWindows())
            {
                HostGlobalMigrationRunner.MigrateAsync(db.Database.GetConnectionString()!, default).GetAwaiter().GetResult();
                HostStorageChecks.SeedModuleState(directory);
                repo.UpsertHistory(static () => { }, scope.UserId, "two", "https://two.example/");
                var service = new BusinessUninstall(factory, validity, NullLogger<BusinessUninstall>.Instance);
                service.Initialize(db);
                using var host = new HostBuilder().ConfigureServices(services =>
                    services.AddSingleton<IHostedService>(service)).Build();
                host.StartAsync().GetAwaiter().GetResult();
                var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
                using var stop = new WindowsPersonalStop(lifetime);
                var bookmark = service.Authorize(scope, user, Review(), default)!;
                var history = service.AuthorizeHistory(scope, user, new(HistoryRemoval.Review(scope,
                    repo.InspectHistory(scope.UserId), uninstall: true), HistoryRemovalReview.Target), default)!;
                var personalSelection = $"{bookmark.AuthorizationId},{history.AuthorizationId}";
                string? sibling = null;
                BackupRestart? restart = null;
                if (personalCase == "backups")
                {
                    var backups = PrepareBackupBatch(service, scope, user, directory).GetAwaiter().GetResult();
                    personalSelection += $",{backups.A.AuthorizationId},{backups.B.AuthorizationId}";
                    sibling = backups.Sibling.ToString("N");
                    restart = new(root.Name, scope.UserId, scope.WorkspaceId,
                        backups.First, backups.A.PlanId, backups.Last, backups.B.PlanId);
                }
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    root = root.FullName, selection = personalSelection, sibling, restart
                }));
                if (!lifetime.ApplicationStopping.WaitHandle.WaitOne(TimeSpan.FromSeconds(60)))
                    throw new TimeoutException("Personal stop did not arrive.");
                host.StopAsync().GetAwaiter().GetResult();
                return;
            }
            repo.UpsertBookmark(static () => { }, foreign, "other", "https://other.example/");
            BookmarkRemovalRequest Review() => new(BookmarkRemoval.Review(scope,
                repo.InspectBookmarks(scope.UserId), uninstall: true), BookmarkRemovalReview.Target);

            OfflineBusinessRemoval Handoff(bool expire, bool timeout = false)
            {
                var service = new BusinessUninstall(factory, validity, NullLogger<BusinessUninstall>.Instance);
                service.Initialize(db);
                var first = Review();
                var obsolete = service.Authorize(scope, user, first, default)!;
                var request = Review();
                var current = service.Authorize(scope, user, request, default)!;
                var offline = new OfflineBusinessRemoval(directory, current.AuthorizationId, false);
                TestAssert.True(service.Authorize(scope, user, first, default) == null &&
                    new OfflineBusinessRemoval(directory, obsolete.AuthorizationId, false).Inspect(false) == null &&
                    offline.Inspect(false)?.Single().PlanId == request.Review.PlanId && offline.Inspect(true) == null &&
                    !offline.Apply("browser.bookmarks", null, default), "Only the latest approval can be handed off after stop.");
                if (expire) validity.ExpireSession(user);
                service.StoppedAsync(new CancellationToken(timeout)).GetAwaiter().GetResult();
                return offline;
            }

            CheckBackups(db, factory, validity, scope, user, directory).GetAwaiter().GetResult();
            CheckBackups(db, factory, validity, scope, user, directory, custom: true).GetAwaiter().GetResult();
            CheckBackupInterruption(db, factory, validity, scope, user, directory).GetAwaiter().GetResult();
            CheckBackupBatch(db, factory, validity, scope, user, directory).GetAwaiter().GetResult();
            var interrupted = Handoff(false, timeout: true);
            TestAssert.True(interrupted.Inspect(true) == null, "Interrupted shutdown must not seal.");
            var loggedOut = Handoff(true);
            TestAssert.True(loggedOut.Inspect(true) == null && !loggedOut.Apply("browser.bookmarks", null, default), "Logout must prevent sealing.");
            session.Status = SessionStatus.Active;
            var changed = Handoff(false);
            TestAssert.True(changed.Inspect(true) != null, "A clean stop must seal live approval.");
            repo.UpsertBookmark(static () => { }, scope.UserId, "two", "https://two.example/");
            TestAssert.True(!changed.Apply("browser.bookmarks", null, default), "A changed inventory must not be deleted.");
            var selected = Handoff(false);
            var plan = selected.Inspect(true)!.Single().PlanId;
            var id = db.Database.SqlQueryRaw<string>("SELECT id AS Value FROM business_uninstall_grants WHERE state=1").Single();
            TestAssert.True(new OfflineBusinessRemoval(directory, id, true).Inspect(true) == null,
                "Another account must block platform purge.");
            db.Database.ExecuteSqlRaw("CREATE TRIGGER unexpected AFTER DELETE ON bookmarks BEGIN DELETE FROM bookmarks; END");
            TestAssert.True(!selected.Apply("browser.bookmarks", null, default), "Triggers cannot widen an approved deletion.");
            db.Database.ExecuteSqlRaw("DROP TRIGGER unexpected");
            TestAssert.True(!selected.Apply("browser.bookmarks", null, new CancellationToken(true)) &&
                repo.FindBookmarkRemoval(scope.UserId, scope.WorkspaceId, plan) == null, "Cancellation must not consume approval.");
            TestAssert.True(selected.Apply("browser.bookmarks", null, default) && !new OfflineBusinessRemoval(directory, id, false).Apply("browser.bookmarks", null, default) &&
                repo.InspectBookmarks(scope.UserId).Count == 0 && repo.InspectBookmarks(foreign).Count == 1 &&
                repo.FindBookmarkRemoval(scope.UserId, scope.WorkspaceId, plan) == new BookmarkRemovalReceipt(plan, "browser.bookmarks", 2),
                "Consume single-account approval once and preserve the other account.");
            repo.UpsertBookmark(static () => { }, scope.UserId, "keep", "https://conflict.example/");
            var before = repo.InspectBookmarks(scope.UserId);
            var other = repo.InspectBookmarks(foreign);
            var conflict = Handoff(false);
            var failedPlan = conflict.Inspect(true)!.Single().PlanId;
            // The real DELETE runs before its receipt INSERT. Force the INSERT to
            // conflict with this user's prior receipt, then verify the full rollback.
            db.Database.ExecuteSqlRaw("CREATE UNIQUE INDEX receipt_conflict ON bookmark_removal_receipts(user_id)");
            try
            {
                TestAssert.True(!conflict.Apply("browser.bookmarks", null, default) &&
                    repo.InspectBookmarks(scope.UserId) == before && repo.InspectBookmarks(foreign) == other &&
                    repo.FindBookmarkRemoval(scope.UserId, scope.WorkspaceId, failedPlan) == null &&
                    repo.FindBookmarkRemoval(scope.UserId, scope.WorkspaceId, plan)?.Removed == 2 &&
                    conflict.Inspect(true)?.Single().PlanId == failedPlan,
                    "A receipt conflict must preserve both accounts, the sealed grant and the previous receipt.");
            }
            finally { db.Database.ExecuteSqlRaw("DROP INDEX receipt_conflict"); }

            var recovery = Handoff(false);
            var freshPlan = recovery.Inspect(true)!.Single().PlanId;
            TestAssert.True(freshPlan != failedPlan && !conflict.Apply("browser.bookmarks", null, default) &&
                recovery.Apply("browser.bookmarks", null, default) &&
                repo.FindBookmarkRemoval(scope.UserId, scope.WorkspaceId, freshPlan)?.Removed == 1 &&
                repo.FindBookmarkRemoval(scope.UserId, scope.WorkspaceId, failedPlan) == null &&
                repo.InspectBookmarks(scope.UserId).Count == 0 && repo.InspectBookmarks(foreign) == other,
                "Restart must invalidate the old grant and leave only the fresh plan's receipt for this bookmark.");
            Console.WriteLine("PASS: P5 bookmark receipt conflict rolled back, isolated both accounts and required fresh authority after restart.");
            CheckHistory(db, factory, validity, scope, user, directory, foreign);
            CheckTunnels(db, factory, validity, scope, user, directory).GetAwaiter().GetResult();
            var state = Directory.CreateDirectory(ProxyUninstallEvidence.StateDirectory(directory)).FullName;
            var audit = Path.Combine(state, "proxy-audit.jsonl");
            File.WriteAllText(audit, "");
            db.Database.ExecuteSqlRaw("""
                CREATE TABLE proxy_profiles(profile_id TEXT PRIMARY KEY, name TEXT, engine_id TEXT, is_active INTEGER, revision INTEGER);
                CREATE TABLE proxy_subscriptions(profile_id TEXT);
                CREATE TABLE proxy_profile_publication(profile_id TEXT);
                """);
            var batch = new BusinessUninstall(factory, validity, NullLogger<BusinessUninstall>.Instance);
            batch.Initialize(db);
            ProxyUninstallAuthorization Add()
            {
                var key = Guid.NewGuid();
                db.Database.ExecuteSqlInterpolated($"INSERT INTO proxy_profiles VALUES({key.ToString("D")},'Review','mihomo',0,1)");
                var bytes = JsonSerializer.SerializeToUtf8Bytes(new object[] { key.ToString("D"), "Review", "mihomo", 0L, 1L });
                var row = new ProxyRemovalSelection($"uplan-{Guid.NewGuid():N}", "proxy.profiles", key,
                    Convert.ToHexString(SHA256.HashData(bytes)), now.AddMinutes(2));
                return batch.AuthorizeProxy(user, row, state, default) ?? throw new InvalidOperationException("Profile approval missing.");
            }
            var a = Add();
            var b = Add();
            var list = $"{a.AuthorizationId},{b.AuthorizationId}";
            var rows = new OfflineBusinessRemoval(directory, list, false);
            TestAssert.True(rows.Inspect(true) == null && OfflineBusinessRemoval.ValidSelection(list, ServerInstallMode.WindowsUser) &&
                !OfflineBusinessRemoval.ValidSelection(list, ServerInstallMode.LinuxUser) &&
                !OfflineBusinessRemoval.ValidSelection($"{list},{a.AuthorizationId}", ServerInstallMode.WindowsSystem), "Require sealed, distinct proxy approvals in an eligible installation.");
            batch.StoppedAsync(default).GetAwaiter().GetResult();
            var targets = rows.Inspect(true)!.Select(g => new UninstallBusinessDataDescriptor(
                g.Resource, file, "relaxkonos.proxy", g.Revision, g.Revision, false, true, [])).ToArray();
            var keys = targets.Select(t => t.DataId).ToArray();
            var selection = new DecoupledUninstallSelection(true, false, [], [], keys, keys);
            var inventory = new UninstallHostInventory("review", OperatingSystem.IsWindows(),
                Path.Combine(root.FullName, "program"), directory, [], [], targets, [], []);
            var coordinator = new UninstallPlanCoordinator();
            TestAssert.True(!coordinator.BuildPlan(selection, inventory).CanExecute &&
                coordinator.BuildPlan(selection, inventory, rows).CanExecute &&
                !rows.DisjointRows(targets[0], targets[1] with { Path = directory }) &&
                !rows.DisjointRows(targets[0], targets[1] with { CurrentRevision = "drift", ExpectedRevision = "drift" }),
                "Only verified, disjoint SQL rows can share a file.");
            TestAssert.True(!rows.Apply(keys[1], null, default), "Do not reorder the selection.");
            File.Move(audit, audit + ".old");
            File.WriteAllText(audit, "");
            TestAssert.True(rows.Inspect(true) == null, "Never append to a replaced audit.");
            File.Delete(audit);
            File.Move(audit + ".old", audit);
            TestAssert.True(rows.Apply(keys[0], null, default), "First profile removal failed.");
            db.Database.ExecuteSqlRaw("UPDATE proxy_profiles SET is_active=1");
            TestAssert.True(!rows.Apply(keys[1], null, default) &&
                db.Database.SqlQueryRaw<int>("SELECT count(*) AS Value FROM proxy_profiles WHERE is_active=1").Single() == 1 &&
                db.Database.SqlQueryRaw<int>("SELECT count(*) AS Value FROM proxy_profile_removal_receipts").Single() == 1,
                "Stop on late activation without undoing the first receipt.");
            Console.WriteLine("PASS: P5 proxy authorization, exact shared file, replaced audit, ordered commit and later drift.");
            Console.WriteLine("PASS: P5 bookmark handoff, logout, supersession, drift, account isolation and single-use commit.");
        }
        // The parent owns the isolated TEMP directory through offline verification.
        finally { if (!servePersonal) root.Delete(true); }
    }

    private static void CheckHistory(RelaxKonOsDbContext db, IDbContextFactory<RelaxKonOsDbContext> factory,
        SessionValidityService validity, BusinessRemovalScope scope, ClaimsPrincipal user, string directory, Guid foreign)
    {
        IBrowserRepository repo = new SqliteBrowserRepository(db);
        var owner = scope.UserId;
        repo.UpsertHistory(static () => { }, foreign, "other", "https://other.example/");
        repo.UpsertHistory(static () => { }, owner, "one", "https://one.example/");
        repo.UpsertBookmark(static () => { }, owner, "preserve", "https://one.example/");
        BusinessUninstall Start()
        {
            var service = new BusinessUninstall(factory, validity, NullLogger<BusinessUninstall>.Instance);
            service.Initialize(db);
            return service;
        }
        HistoryRemovalRequest Review(bool uninstall = true) => new(
            HistoryRemoval.Review(scope, repo.InspectHistory(owner), uninstall: uninstall), HistoryRemovalReview.Target);
        var first = Start();
        var request = Review();
        TestAssert.True(HistoryRemoval.Apply(scope, repo, request, () => true, default) == null &&
            first.AuthorizeHistory(scope, user, Review(false), default) == null, "Online and offline history approvals mixed.");
        var cancelled = first.AuthorizeHistory(scope, user, request, default)!;
        TestAssert.True(first.Revoke(scope, user, cancelled.AuthorizationId) &&
            first.AuthorizeHistory(scope, user, request, default) == null, "History cancellation replayed.");
        var bookmarks = first.Authorize(scope, user, new(BookmarkRemoval.Review(scope,
            repo.InspectBookmarks(owner), uninstall: true), BookmarkRemovalReview.Target), default)!;
        var history = first.AuthorizeHistory(scope, user, Review(), default)!;
        var ids = $"{bookmarks.AuthorizationId},{history.AuthorizationId}";
        var both = new OfflineBusinessRemoval(directory, ids, false);
        TestAssert.True(OfflineBusinessRemoval.ValidSelection(ids, ServerInstallMode.LinuxUser) && OfflineBusinessRemoval.ValidSelection(ids, ServerInstallMode.WindowsSystem) &&
            !OfflineBusinessRemoval.ValidSelection($"{history.AuthorizationId},{bookmarks.AuthorizationId}", ServerInstallMode.WindowsSystem) &&
            !OfflineBusinessRemoval.ValidSelection($"{history.AuthorizationId},{cancelled.AuthorizationId}", ServerInstallMode.LinuxUser) &&
            both.Inspect(false)?.Length == 2 && both.Inspect(true) == null, "Browser authorization ordering or early seal.");
        first.StoppedAsync(default).GetAwaiter().GetResult();
        TestAssert.True(new OfflineBusinessRemoval(directory, history.AuthorizationId, true).Inspect(true) == null &&
            !both.Apply(HistoryRemovalReview.Target, null, default) &&
            both.Apply(BookmarkRemovalReview.Target, null, default), "History allowed cross-account purge or early execution.");
        repo.UpsertHistory(static () => { }, owner, "one", "https://one.example/");
        TestAssert.True(!both.Apply(HistoryRemovalReview.Target, null, default) &&
            repo.FindBookmarkRemoval(owner, scope.WorkspaceId, bookmarks.PlanId)?.Removed == 1 &&
            repo.FindHistoryRemoval(owner, scope.WorkspaceId, history.PlanId) == null &&
            repo.ListHistory(owner, 0, 1).Single().VisitCount == 2, "Changed history erased or first receipt lost.");
        var second = Start();
        var fresh = second.AuthorizeHistory(scope, user, Review(), default)!;
        second.StoppedAsync(default).GetAwaiter().GetResult();
        var only = new OfflineBusinessRemoval(directory, fresh.AuthorizationId, false);
        TestAssert.True(only.Apply(HistoryRemovalReview.Target, null, default) &&
            repo.FindHistoryRemoval(owner, scope.WorkspaceId, fresh.PlanId)?.Removed == 1 &&
            repo.InspectHistory(owner).Count == 0 && repo.InspectHistory(foreign).Count == 1 &&
            repo.InspectBookmarks(foreign).Count == 1 &&
            new OfflineBusinessRemoval(directory, fresh.AuthorizationId, false).Inspect(true) == null,
            "History removal exceeded its scope or allowed replay.");
        Console.WriteLine("PASS P5 history purpose, cancellation, ordered bookmark commit, visit drift, fresh approval and account isolation.");
    }

    private static async Task CheckBackups(RelaxKonOsDbContext db, IDbContextFactory<RelaxKonOsDbContext> factory,
        SessionValidityService validity, BusinessRemovalScope owner, ClaimsPrincipal principal, string directory, bool custom = false)
    {
        var environment = new TestHostEnvironment(directory);
        var options = new BackupRecoveryOptions
        {
            RootDirectory = custom ? Path.Combine("custom", "backups") : BackupRecoveryOptions.DefaultDirectoryName,
            KeyEncryptionKeyBase64 = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))
        };
        var manifests = new BackupRecoveryManifestStore(environment, options);
        var objects = new BackupRecoveryObjectStore(environment, options, new ConfigurationBackupRecoveryKeyProvider(options));
        var entry = await BackupRecoveryKeyProviderChecks.CreateVerifiedAsync(manifests, objects, Guid.NewGuid(), options, "offline");
        var id = entry.Manifest.BackupId;
        var service = new BusinessUninstall(factory, validity, NullLogger<BusinessUninstall>.Instance);
        service.Initialize(db);
        BackupUninstallSelection Select()
        {
            var review = manifests.ReviewRemoval(id, owner, objects, uninstall: true);
            return manifests.UninstallSelection(id, owner, new(review, id), objects);
        }
        var relative = Path.Combine(Path.GetFileName(directory), options.RootDirectory);
        void Register() => db.Database.ExecuteSqlInterpolated($"INSERT INTO application_deployment_roots VALUES ({relative})");
        if (custom)
        {
            db.Database.ExecuteSqlRaw("CREATE TABLE IF NOT EXISTS application_deployment_roots(relative_path TEXT NOT NULL PRIMARY KEY) STRICT");
            TestAssert.True(service.AuthorizeBackup(principal, Select(), default) == null, "Unregistered location accepted.");
            var sibling = Path.Combine("other", options.RootDirectory);
            db.Database.ExecuteSqlInterpolated($"INSERT INTO application_deployment_roots VALUES ({sibling})");
            TestAssert.True(service.AuthorizeBackup(principal, Select(), default) == null, "Sibling registration accepted.");
            Register();
        }
        var revoked = service.AuthorizeBackup(principal, Select(), default)!;
        TestAssert.True(service.Revoke(owner, principal, revoked.AuthorizationId) &&
            new OfflineBusinessRemoval(directory, revoked.AuthorizationId, false).Inspect(false) == null, "Revocation lost.");
        var selection = Select();
        var approval = service.AuthorizeBackup(principal, selection, default)!;
        var target = BackupUninstallSelection.Kind + "." + id.ToString("N");
        var offline = new OfflineBusinessRemoval(directory, approval.AuthorizationId, false);
        TestAssert.True(OfflineBusinessRemoval.ValidSelection(approval.AuthorizationId, ServerInstallMode.WindowsUser) &&
            !OfflineBusinessRemoval.ValidSelection(approval.AuthorizationId, ServerInstallMode.LinuxUser) &&
            new OfflineBusinessRemoval(directory, approval.AuthorizationId, true).Inspect(false) == null &&
            offline.Inspect(false)?.Single().Resource == target && !offline.Apply(target, null, default),
            "Wrong backup mode, purge or unsealed approval allowed backup removal.");
        await service.StoppedAsync(default);
        var path = Path.Combine(directory, options.RootDirectory, "objects", id.ToString("N"), "definition.rkbr");
        TestAssert.True(offline.ResourcePath(offline.Inspect(true)!.Single()) == path, "Wrong inventory path.");
        if (custom)
        {
            db.Database.ExecuteSqlInterpolated($"DELETE FROM application_deployment_roots WHERE relative_path={relative}");
            TestAssert.True(!offline.Apply(target, null, default) && File.Exists(path), "Revoked root still authorized.");
            Register();
            db.Database.ExecuteSqlRaw("INSERT INTO application_deployment_roots VALUES ('..')");
            TestAssert.True(offline.Inspect(true) == null && File.Exists(path), "Unsafe inventory accepted.");
            db.Database.ExecuteSqlRaw("DELETE FROM application_deployment_roots WHERE relative_path='..'");
        }
        File.Move(path, path + ".original");
        File.Copy(path + ".original", path);
        TestAssert.True(!offline.Apply(target, null, default) && File.Exists(path), "Backup replacement accepted.");
        File.Delete(path);
        File.Move(path + ".original", path);
        TestAssert.True(offline.Apply(target, null, default) && !File.Exists(path) &&
            new OfflineBusinessRemoval(directory, approval.AuthorizationId, false).Inspect(true) == null &&
            new BackupRecoveryManifestStore(environment, options).RemovalReceipt(id, selection.PlanId, owner)
                is { CleanupPending: false }, "Offline removal failed, repeated or lost receipt.");
        if (custom) Console.WriteLine("PASS P5 custom backup scope, registration withdrawal, invalid inventory, exact target and receipt.");
        else Console.WriteLine("PASS P5 offline definition backup revocation, mode, shutdown seal, replaced object and single-use receipt.");
    }

    private static async Task<(TestHostEnvironment Environment, BackupRecoveryOptions Options,
        BackupRecoveryManifestStore Manifests, Guid First, Guid Last, Guid Sibling,
        DefinitionBackupUninstallAuthorization A, DefinitionBackupUninstallAuthorization B)>
        PrepareBackupBatch(BusinessUninstall service, BusinessRemovalScope owner, ClaimsPrincipal principal, string directory)
    {
        var environment = new TestHostEnvironment(directory);
        var options = new BackupRecoveryOptions
        {
            RootDirectory = BackupRecoveryOptions.DefaultDirectoryName,
            KeyEncryptionKeyBase64 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        };
        var manifests = new BackupRecoveryManifestStore(environment, options);
        var objects = new BackupRecoveryObjectStore(environment, options, new ConfigurationBackupRecoveryKeyProvider(options));
        async Task<Guid> Create(string key) => (await BackupRecoveryKeyProviderChecks.CreateVerifiedAsync(
            manifests, objects, Guid.NewGuid(), options, key)).Manifest.BackupId;
        var last = await Create("last");
        var sibling = await Create("sibling");
        var first = await Create("first");
        DefinitionBackupUninstallAuthorization Issue(Guid id)
        {
            var review = manifests.ReviewRemoval(id, owner, objects, uninstall: true);
            var selected = manifests.UninstallSelection(id, owner, new(review, id), objects);
            return service.AuthorizeBackup(principal, selected, default)!;
        }
        var a = Issue(first);
        var b = Issue(last);
        return (environment, options, manifests, first, last, sibling, a, b);
    }

    private static async Task CheckBackupBatch(RelaxKonOsDbContext db, IDbContextFactory<RelaxKonOsDbContext> factory,
        SessionValidityService validity, BusinessRemovalScope owner, ClaimsPrincipal principal, string directory)
    {
        var service = new BusinessUninstall(factory, validity, NullLogger<BusinessUninstall>.Instance);
        service.Initialize(db);
        var (environment, options, manifests, first, last, sibling, a, b) =
            await PrepareBackupBatch(service, owner, principal, directory);
        var root = Path.Combine(directory, options.RootDirectory);
        var list = $"{a.AuthorizationId},{b.AuthorizationId}";
        var removal = new OfflineBusinessRemoval(directory, list, false);
        string ObjectPath(Guid id) => Path.Combine(root, "objects", id.ToString("N"), "definition.rkbr");
        var siblingKey = manifests.Get(sibling)!.IdempotencyReference;
        var siblingBytes = File.ReadAllBytes(ObjectPath(sibling));
        var before = removal.Inspect(false);
        TestAssert.True(before is { Length: 2 } && before[0].RecordId == first && before[1].RecordId == last &&
            removal.ResourcePath(before[0]) == ObjectPath(first) && removal.ResourcePath(before[1]) == ObjectPath(last),
            "Distinct authorized backups must retain independent paths and caller order.");
        await service.StoppedAsync(default);
        var selected = removal.Inspect(true)!;
        TestAssert.True(!removal.Apply(selected[1].Resource, null, default), "Backup order bypassed.");
        File.Move(ObjectPath(last), ObjectPath(last) + ".held");
        TestAssert.True(!removal.Apply(selected[0].Resource, null, default) && File.Exists(ObjectPath(first)),
            "Missing final backup did not block the first commit.");
        File.Move(ObjectPath(last) + ".held", ObjectPath(last));
        TestAssert.True(removal.Apply(selected[0].Resource, null, default) && !File.Exists(ObjectPath(first)) &&
            File.Exists(ObjectPath(last)) && new OfflineBusinessRemoval(directory, b.AuthorizationId, false).Inspect(true) == null,
            "First receipt did not invalidate fresh execution with the original second grant.");
        var ledger = Path.Combine(root, "manifests.json");
        var expected = File.ReadAllBytes(ledger);
        File.Move(ledger, ledger + ".held");
        File.WriteAllBytes(ledger, expected);
        TestAssert.True(!removal.Apply(selected[1].Resource, null, default), "Replaced backup ledger accepted.");
        File.Delete(ledger);
        File.Move(ledger + ".held", ledger);
        var changed = System.Text.Encoding.UTF8.GetString(expected).Replace(siblingKey,
            (siblingKey[0] == 'A' ? "B" : "A") + siblingKey[1..], StringComparison.Ordinal);
        File.WriteAllText(ledger, changed);
        TestAssert.True(!File.ReadAllBytes(ledger).SequenceEqual(expected) && !removal.Apply(selected[1].Resource, null, default) &&
            File.Exists(ObjectPath(last)), "In-place sibling change passed the batch revision check.");
        File.WriteAllBytes(ledger, expected);
        TestAssert.True(removal.Apply(selected[1].Resource, null, default), "Unchanged second backup could not follow the first.");
        var reopened = new BackupRecoveryManifestStore(environment, options);
        TestAssert.True(reopened.RemovalReceipt(first, a.PlanId, owner) is { CleanupPending: false } &&
            reopened.RemovalReceipt(last, b.PlanId, owner) is { CleanupPending: false } &&
            !File.Exists(ObjectPath(last)) && reopened.Get(sibling) != null &&
            File.ReadAllBytes(ObjectPath(sibling)).SequenceEqual(siblingBytes) &&
            new OfflineBusinessRemoval(directory, list, false).Inspect(true) == null,
            "Batch lost a receipt, changed the sibling or allowed replay.");
        Console.WriteLine("PASS P5 ordered backup batch, missing last object, ledger substitution, in-place sibling drift and two receipts.");
    }

    private static async Task CheckBackupInterruption(RelaxKonOsDbContext db, IDbContextFactory<RelaxKonOsDbContext> factory,
        SessionValidityService validity, BusinessRemovalScope owner, ClaimsPrincipal principal, string directory)
    {
        var environment = new TestHostEnvironment(directory);
        var options = new BackupRecoveryOptions
        {
            RootDirectory = BackupRecoveryOptions.DefaultDirectoryName,
            KeyEncryptionKeyBase64 = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        };
        var store = new BackupRecoveryManifestStore(environment, options);
        var objects = new BackupRecoveryObjectStore(environment, options, new ConfigurationBackupRecoveryKeyProvider(options));
        var entry = await BackupRecoveryKeyProviderChecks.CreateVerifiedAsync(store, objects, Guid.NewGuid(), options, "interrupt");
        var id = entry.Manifest.BackupId;
        var review = store.ReviewRemoval(id, owner, objects, uninstall: true);
        var selection = store.UninstallSelection(id, owner, new(review, id), objects);
        var service = new BusinessUninstall(factory, validity, NullLogger<BusinessUninstall>.Instance);
        service.Initialize(db);
        var grant = service.AuthorizeBackup(principal, selection, default)!;
        await service.StoppedAsync(default);
        var removal = new OfflineBusinessRemoval(directory, grant.AuthorizationId, false);
        var target = removal.Inspect(true)!.Single();
        var path = removal.ResourcePath(target);
        using (var tx = db.Database.BeginTransaction())
        {
            bool Authorized() => BusinessUninstall.Read(db, grant.AuthorizationId, true) == target;
            // The independent ledger is durable, but SQLite has not consumed this grant yet.
            TestAssert.True(!BackupRecoveryManifestStore.CheckUninstall(db, directory, selection, owner, Authorized,
                () => throw new IOException("simulated interruption after ledger commit")), "Interruption ignored.");
            tx.Rollback();
        }
        var reopened = new BackupRecoveryManifestStore(environment, options);
        var pending = reopened.RemovalReceipt(id, review.PlanId, owner);
        TestAssert.True(pending is { CleanupPending: true } && File.Exists(path) &&
            db.Database.SqlQueryRaw<int>("SELECT count(*) AS Value FROM business_uninstall_grants WHERE state=1").Single() == 1 &&
            new OfflineBusinessRemoval(directory, grant.AuthorizationId, false).Inspect(true) == null &&
            !removal.Apply(target.Resource, null, default), "Committed removal could be replayed before host startup.");
        service.Initialize(db);
        options.KeyEncryptionKeyBase64 = null;
        var restart = new BackupRecoveryObjectStore(environment, options, new ConfigurationBackupRecoveryKeyProvider(options));
        var coordinator = new BackupRecoveryCoordinator(reopened, restart, options, NullLogger<BackupRecoveryCoordinator>.Instance);
        File.Move(path, path + ".original");
        File.Copy(path + ".original", path);
        await coordinator.StartAsync(default);
        TestAssert.True(File.Exists(path) && reopened.RemovalReceipt(id, review.PlanId, owner) == pending,
            "Startup removed an unreviewed replacement.");
        File.Delete(path);
        File.Move(path + ".original", path);
        await coordinator.StartAsync(default);
        var final = new BackupRecoveryManifestStore(environment, options);
        TestAssert.True(!File.Exists(path) && final.RemovalReceipt(id, review.PlanId, owner) == (pending! with { CleanupPending = false }),
            "Restart lost the committed receipt or left its verified ciphertext behind.");
        Console.WriteLine("PASS P5 interruption after ledger commit, SQLite rollback, replay denial, replacement retained and keyless recovery.");
    }

    private static async Task CheckTunnels(RelaxKonOsDbContext db, IDbContextFactory<RelaxKonOsDbContext> factory,
        SessionValidityService validity, BusinessRemovalScope owner, ClaimsPrincipal principal, string directory)
    {
        var scope = new ObservationScope("host", owner.UserId, owner.WorkspaceId, owner.DeviceId, owner.SessionId,
            "tunnels", ObservationPolicy.Tunnels, null);
        var store = new FrpcAccessStore(db, TimeProvider.System);
        await store.ProvisionAsync(default);
        var profile = new TunnelServerProfile { Id = Guid.NewGuid(), Name = "offline",
            UserId = owner.UserId.ToString("D"), Revision = 1, Host = "edge.example.test" };
        var secret = new TunnelSecret { Id = Guid.NewGuid(), ServerProfileId = profile.Id, ProtectedValue = "opaque-fixture" };
        db.AddRange(profile, secret);
        var definitions = new[] { "alpha", "beta" }.Select(name => new TunnelDefinition
        {
            Id = Guid.NewGuid(), ServerProfileId = profile.Id, Name = name, Revision = 1,
            LocalPort = 1234, UserId = profile.UserId
        }).ToArray();
        db.AddRange(definitions);
        await db.SaveChangesAsync();
        var stopped = true;
        var checks = 0;
        Task<IDisposable?> Lease(Guid id, TunnelRuntimeMode mode, CancellationToken ct)
        {
            checks++;
            return Task.FromResult<IDisposable?>(stopped && id == profile.Id && mode == profile.RuntimeMode ? new MemoryStream() : null);
        }
        BusinessUninstall Start()
        {
            var service = new BusinessUninstall(factory, validity, NullLogger<BusinessUninstall>.Instance);
            service.Initialize(db);
            return service;
        }
        async Task<FrpcAccessStore.DraftRemoval> Review(Guid record)
        {
            var kind = record == profile.Id ? TunnelRemovalReview.Profile : TunnelRemovalReview.Definition;
            var review = await store.ReviewRemovalAsync(scope, new(record, profile.Id, 1, kind),
                Lease, () => Task.FromResult(true), default, uninstall: true) ?? throw new InvalidOperationException("Review refused.");
            var request = new ApplyTunnelRemovalRequest(review, kind);
            TestAssert.True(store.ReadRemovalReview(scope, request) == null, "Uninstall review allowed immediate deletion.");
            return store.ReadRemovalReview(scope, request, uninstall: true)!;
        }
        var unavailable = Start();
        var first = await Review(definitions[0].Id);
        var code = unavailable.AuthorizeTunnel(principal, first, Lease, default)!.AuthorizationId;
        var unsealed = new OfflineBusinessRemoval(directory, code, false);
        TestAssert.True(unsealed.InspectForMode(ServerInstallMode.LinuxUser) == null,
            "A personal Linux preflight accepted a system tunnel approval.");
        var mode = OperatingSystem.IsWindows() ? "windowsSystem" : "linuxSystem";
        string[] probe = ["check-business-uninstall", directory, code, "retain"];
        using var reply = new StringWriter();
        int CheckMode(params string[] args) =>
            RelaxKonOS.Server.Installations.PlatformUninstallDriver.CheckBusiness(args, reply);
        TestAssert.True(CheckMode(probe) == 64 && CheckMode([..probe, "unknown"]) == 64 &&
            CheckMode([..probe, OperatingSystem.IsWindows() ? "linuxSystem" : "windowsSystem"]) == 64 &&
            CheckMode([..probe, mode, "extra"]) == 64 && reply.ToString().Length == 0 &&
            CheckMode([..probe, mode]) == 0 && reply.ToString().Trim() == "business-check-ok",
            "Business preflight accepted an old, malformed or foreign mode or lost a current grant.");
        Console.WriteLine("PASS mode-bound FRPC preflight, old syntax, foreign host and Linux personal refusal.");
        stopped = false;
        await unavailable.StoppedAsync(default);
        TestAssert.True(unsealed.Inspect(false) != null && unsealed.Inspect(true) == null, "Missing stop evidence must not seal.");
        stopped = true;
        var service = Start();
        var cancelled = await Review(definitions[0].Id);
        var revoked = service.AuthorizeTunnel(principal, cancelled, Lease, default)!;
        TestAssert.True(service.Revoke(owner, principal, revoked.AuthorizationId) &&
            service.AuthorizeTunnel(principal, cancelled, Lease, default) == null, "Revoked tunnel proof replayed.");
        var a = service.AuthorizeTunnel(principal, await Review(definitions[0].Id), Lease, default)!;
        var b = service.AuthorizeTunnel(principal, await Review(definitions[1].Id), Lease, default)!;
        var approvals = a.AuthorizationId + "," + b.AuthorizationId;
        TestAssert.True(OfflineBusinessRemoval.ValidSelection(approvals, ServerInstallMode.WindowsUser) &&
            !OfflineBusinessRemoval.ValidSelection(approvals, ServerInstallMode.LinuxUser) &&
            new OfflineBusinessRemoval(directory, approvals, true).Inspect(false) == null, "Profile would be silently purged.");
        var drafts = new OfflineBusinessRemoval(directory, approvals, false);
        checks = 0;
        await service.StoppedAsync(default);
        var grants = drafts.Inspect(true);
        TestAssert.True(checks == 1 && grants?.Length == 2, "Shared profile freeze missing or repeated.");
        foreach (var grant in grants!)
            TestAssert.True(drafts.Apply(grant.Resource, null, default), "Sealed tunnel draft failed.");
        TestAssert.True(!await db.TunnelDefinitions.AnyAsync() && await db.TunnelSecrets.AnyAsync() &&
            await store.RemovalReceiptAsync(scope, a.OperationId, default) != null, "Draft removal widened to token.");
        service = Start();
        var token = service.AuthorizeTunnel(principal, await Review(profile.Id), Lease, default)!;
        await service.StoppedAsync(default);
        var purge = new OfflineBusinessRemoval(directory, token.AuthorizationId, true);
        TestAssert.True(purge.Inspect(true)?.Single().Resource == $"tunnels.profiles.{profile.Id:N}",
            "Complete profile and token selection rejected.");
        var empty = new OfflineBusinessRemoval(directory, token.AuthorizationId, false);
        var target = empty.Inspect(true)!.Single().Resource;
        secret.ProtectedValue = "late-rotation";
        await db.SaveChangesAsync();
        TestAssert.True(!empty.Apply(target, null, default), "Late token change ignored.");
        service = Start();
        var fresh = service.AuthorizeTunnel(principal, await Review(profile.Id), Lease, default)!;
        await service.StoppedAsync(default);
        var offline = new OfflineBusinessRemoval(directory, fresh.AuthorizationId, false);
        TestAssert.True(offline.Apply(target, null, default) && !offline.Apply(target, null, default) &&
            !await db.TunnelSecrets.AnyAsync() && !await db.TunnelServerProfiles.AnyAsync() &&
            await store.RemovalReceiptAsync(scope, fresh.OperationId, default) != null,
            "Profile, encrypted token and receipt did not commit together.");
        Console.WriteLine("PASS tunnel uninstall purpose, cancellation, one stop check per profile, two drafts, late rotation and single-use token removal.");
    }
}
