using System.Diagnostics;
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
    internal static void Run()
    {
        if (OperatingSystem.IsWindows())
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
            var file = Path.Combine(root.FullName, "relaxkonos.db");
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
            var scope = new BookmarkRemovalScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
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
            repo.UpsertBookmark(scope.UserId, "one", "https://one.example/");
            repo.UpsertBookmark(foreign, "other", "https://other.example/");
            BookmarkRemovalRequest Review() => new(BookmarkRemoval.Review(scope,
                repo.InspectBookmarks(scope.UserId), uninstall: true), BookmarkRemovalReview.Target);

            OfflineBookmarkRemoval Handoff(bool expire, bool timeout = false)
            {
                var service = new BookmarkUninstall(factory, validity, NullLogger<BookmarkUninstall>.Instance);
                service.Initialize(db);
                var first = Review();
                var obsolete = service.Authorize(scope, user, first, default)!;
                var request = Review();
                var current = service.Authorize(scope, user, request, default)!;
                var offline = new OfflineBookmarkRemoval(root.FullName, current.AuthorizationId, false);
                TestAssert.True(service.Authorize(scope, user, first, default) == null &&
                    new OfflineBookmarkRemoval(root.FullName, obsolete.AuthorizationId, false).Inspect(false) == null &&
                    offline.Inspect(false)?.PlanId == request.Review.PlanId && offline.Inspect(true) == null &&
                    !offline.Apply(null, default), "Only the latest approval can be handed off after stop.");
                if (expire) validity.ExpireSession(user);
                service.StoppedAsync(new CancellationToken(timeout)).GetAwaiter().GetResult();
                return offline;
            }

            var interrupted = Handoff(false, timeout: true);
            TestAssert.True(interrupted.Inspect(true) == null, "Interrupted shutdown must not seal.");
            var loggedOut = Handoff(true);
            TestAssert.True(loggedOut.Inspect(true) == null && !loggedOut.Apply(null, default), "Logout must prevent sealing.");
            session.Status = SessionStatus.Active;
            var changed = Handoff(false);
            TestAssert.True(changed.Inspect(true) != null, "A clean stop must seal live approval.");
            repo.UpsertBookmark(scope.UserId, "two", "https://two.example/");
            TestAssert.True(!changed.Apply(null, default), "A changed inventory must not be deleted.");
            var selected = Handoff(false);
            var plan = selected.Inspect(true)!.PlanId;
            var id = db.Database.SqlQueryRaw<string>("SELECT id AS Value FROM bookmark_uninstall_grants WHERE state=1").Single();
            TestAssert.True(new OfflineBookmarkRemoval(root.FullName, id, true).Inspect(true) == null,
                "Another account must block platform purge.");
            db.Database.ExecuteSqlRaw("CREATE TRIGGER unexpected AFTER DELETE ON bookmarks BEGIN DELETE FROM bookmarks; END");
            TestAssert.True(!selected.Apply(null, default), "Triggers cannot widen an approved deletion.");
            db.Database.ExecuteSqlRaw("DROP TRIGGER unexpected");
            TestAssert.True(!selected.Apply(null, new CancellationToken(true)) &&
                repo.FindBookmarkRemoval(scope.UserId, scope.WorkspaceId, plan) == null, "Cancellation must not consume approval.");
            TestAssert.True(selected.Apply(null, default) && !new OfflineBookmarkRemoval(root.FullName, id, false).Apply(null, default) &&
                repo.InspectBookmarks(scope.UserId).Count == 0 && repo.InspectBookmarks(foreign).Count == 1 &&
                repo.FindBookmarkRemoval(scope.UserId, scope.WorkspaceId, plan) == new BookmarkRemovalReceipt(plan, "browser.bookmarks", 2),
                "Consume single-account approval once and preserve the other account.");
            Console.WriteLine("PASS: P5 bookmark handoff, logout, supersession, drift, account isolation and single-use commit.");
        }
        finally { root.Delete(true); }
    }
}
