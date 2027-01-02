using RelaxKonOS.Protocol.ServerCenter;
using RelaxKonOS.Protocol.Browser;
using System.Security.Claims;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Server.Domain;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.Proxy.Platform;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.ProxyServer;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.Storage.Sqlite;
using static TestAssert;

internal static class CertificateUninstallChecks
{
    internal static async Task RunAsync()
    {
        var root = Directory.CreateTempSubdirectory("p5cert-");
        var directory = root.CreateSubdirectory("server").FullName;
        var file = Path.Combine(directory, "relaxkonos.db");
        using var pool = new SqliteConnection("Data Source=" + file);
        try
        {
            using var services = new ServiceCollection()
                .AddDbContextFactory<RelaxKonOsDbContext>(o => o.UseSqlite($"Data Source={file};Pooling=False"))
                .AddScoped<IUserRepository, SqliteUserRepository>().AddScoped<IWorkspaceRepository, SqliteWorkspaceRepository>()
                .AddSingleton<ISessionRepository, InMemorySessionRepository>()
                .AddSingleton<SessionValidityService>().BuildServiceProvider();
            var factory = services.GetRequiredService<IDbContextFactory<RelaxKonOsDbContext>>();
            var validity = services.GetRequiredService<SessionValidityService>();
            using var db = factory.CreateDbContext();
            db.Database.EnsureCreated();
            await HostGlobalMigrationRunner.MigrateAsync(pool.ConnectionString, default);
            var scope = new BusinessRemovalScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
            var now = DateTimeOffset.UtcNow;
            db.Users.Add(new() { Id = scope.UserId, Username = "cert", PlatformIdentity = "cert" });
            db.Workspaces.Add(new() { Id = scope.WorkspaceId, UserId = scope.UserId, ControllerDeviceId = scope.DeviceId,
                ControllerGrantedAt = now, ControllerLeaseExpiresAt = now.AddMinutes(10) });
            db.SaveChanges();
            services.GetRequiredService<ISessionRepository>().Add(new()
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
            var env = new TestHostEnvironment(directory);
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["Storage:Provider"] = "sqlite", ["Storage:DatabasePath"] = file }).Build();
            var paths = new TestProxyPaths(Path.GetDirectoryName(ProxyUninstallEvidence.StateDirectory(directory))!);
            if (OperatingSystem.IsWindows())
            {
                var personal = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "RelaxKonOS-Personal", "data", "server");
                var offline = ProxyPlatformPaths.ForOfflineInstallation(personal);
                var online = new ProxyPlatformPaths(new ConfigurationBuilder().AddInMemoryCollection(
                    new Dictionary<string, string?> { ["Server:Mode"] = "user" }).Build());
                True(offline.IsWindowsPersonal && online.IsWindowsPersonal &&
                    offline.GetStateDirectory() == ProxyUninstallEvidence.StateDirectory(personal) &&
                    online.GetStateDirectory() == offline.GetStateDirectory() &&
                    online.GetProtectedConfigurationDirectory() == offline.GetProtectedConfigurationDirectory() &&
                    !ProxyPlatformPaths.ForOfflineInstallation(directory).IsWindowsPersonal &&
                    !ProxyPlatformPaths.ForOfflineInstallation(personal + "-copy").IsWindowsPersonal,
                    "Personal certificate preflight accepted an unrelated installation or used system inbound state.");
            }
            var wrongRoot = new ProxyServerStore(new ProxyPlatformPaths(),
                new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider(), Guid.NewGuid());
            var guard = new CertificateInboundGuard(ServerMode.User, wrongRoot);
            True(await guard.AcquireAsync(Guid.NewGuid(), false, default, uninstall: true) == null &&
                await guard.AcquireAsync(Guid.NewGuid(), false, default) is { Paths: null },
                "Personal certificate approval accepted system publication paths or changed direct removal.");
            var metadata = new CertificateMetadataRepository(env, config);
            var deployments = new CertificateDeploymentRepository(env, config);
            foreach (var custom in new[] { false, true })
            {
                var relative = Path.Combine("server", custom ? "extra-material" : "managed-certificates");
                var storage = Path.Combine(root.FullName, relative);
                var store = new FileCertificateStore(env, new() { StorageRoot = storage }, metadata);
                var id = Guid.NewGuid();
                var sibling = Guid.NewGuid();
                await store.SaveAsync(CertificateChecks.CreateMaterial(id, $"delete-{id:N}.test"), default);
                await store.SaveAsync(CertificateChecks.CreateMaterial(sibling, $"keep-{sibling:N}.test"), default);
                var leaf = (await store.GetAsync(id, default))!;
                var folder = Path.Combine(storage, id.ToString("D"));
                await deployments.RecordKestrelAsync(leaf, true, null, default, makeDefault: true);
                using var registry = new KestrelCertificateRegistry();
                var snapshot = registry.Snapshot(id);
                var review = (await store.ReviewDeletionAsync(leaf, snapshot, default))!;
                CertificateUninstallSelection Select() => new($"uplan-{Guid.NewGuid():N}", id, review.Revision,
                    CertificateUninstallSelection.Digest(storage), FileCertificateStore.SelectorRevision(snapshot), InboundRecordTransition.Generation(paths), now.AddMinutes(3));
                BusinessUninstall Service()
                {
                    var service = new BusinessUninstall(factory, validity, NullLogger<BusinessUninstall>.Instance);
                    service.Initialize(db);
                    return service;
                }
                var issuer = Service();
                var live = true;
                CertificateUninstallAuthorization? Issue(CertificateUninstallSelection selection) =>
                    issuer.AuthorizeCertificate(user, selection, paths, () => live, default);
                if (custom)
                {
                    True(Issue(Select()) == null, "Unregistered certificate directory was authorized.");
                    db.Database.ExecuteSqlInterpolated($"INSERT INTO certificate_material_roots VALUES({relative})");
                }
                True(Issue(Select() with { Revision = new string('A', 64) }) == null, "Unrelated review accepted.");
                var invalid = Issue(Select())!;
                live = false;
                await issuer.StoppedAsync(default);
                True(new OfflineBusinessRemoval(directory, invalid.AuthorizationId, false, paths).Inspect(true) == null,
                    "Expired host authority was sealed.");
                issuer = Service();
                live = true;
                var revoked = Issue(Select())!;
                True(issuer.Revoke(scope, user, revoked.AuthorizationId) && !issuer.Revoke(scope, user, revoked.AuthorizationId),
                    "Could not revoke a pending certificate approval exactly once.");
                var capability = new ClaimsPrincipal(new ClaimsIdentity(user.Claims.Append(
                    new Claim(RelaxKonOsAuthSchemes.TokenTypeClaim, RelaxKonOsAuthSchemes.FileCapabilityTokenType)), "test"));
                var anonymous = new ClaimsPrincipal(new ClaimsIdentity(user.Claims));
                True(issuer.AuthorizeCertificate(capability, Select(), paths, () => true, default) == null &&
                    issuer.AuthorizeCertificate(anonymous, Select(), paths, () => true, default) == null,
                    "Reducing claims promoted a capability or an anonymous identity to a controller.");

                // A later resource check invalidates the session of a previously
                // checked browser grant without changing the persisted lease.
                var lateScope = scope with { SessionId = Guid.NewGuid() };
                services.GetRequiredService<ISessionRepository>().Add(new()
                {
                    Id = lateScope.SessionId, UserId = scope.UserId, DeviceId = scope.DeviceId,
                    WorkspaceId = scope.WorkspaceId, Status = SessionStatus.Active, AuthenticatedAt = now
                });
                var late = new ClaimsPrincipal(new ClaimsIdentity(user.Claims.Select(c => c.Type == "sid"
                    ? new Claim("sid", lateScope.SessionId.ToString()) : c), "test"));
                IBrowserRepository browser = new SqliteBrowserRepository(db);
                browser.UpsertBookmark(static () => { }, scope.UserId, "uninstall", "https://handoff.invalid/");
                var request = new BookmarkRemovalRequest(BookmarkRemoval.Review(lateScope,
                    browser.InspectBookmarks(scope.UserId), uninstall: true), BookmarkRemovalReview.Target);
                var bookmark = issuer.Authorize(lateScope, late, request, default)!;
                var checks = 0;
                var lateLeaf = issuer.AuthorizeCertificate(late, Select(), paths, () =>
                {
                    if (++checks == 3) validity.ExpireSession(late);
                    return true;
                }, default)!;
                var pendingBookmark = new OfflineBusinessRemoval(directory, bookmark.AuthorizationId, false, paths);
                var pendingLeaf = new OfflineBusinessRemoval(directory, lateLeaf.AuthorizationId, false, paths);
                True(pendingBookmark.Inspect(false) != null && pendingLeaf.Inspect(false) != null, "Missing preflight.");
                await issuer.StoppedAsync(default);
                True(checks == 3 && !validity.HasWorkspaceAccess(late, true) && pendingBookmark.Inspect(true) == null &&
                    pendingLeaf.Inspect(true) == null && browser.InspectBookmarks(scope.UserId).Count == 1,
                    "Logout during certificate verification sealed a browser or certificate grant.");

                issuer = Service();
                var validReview = new BookmarkRemovalRequest(BookmarkRemoval.Review(scope,
                    browser.InspectBookmarks(scope.UserId), uninstall: true), BookmarkRemovalReview.Target);
                var independent = issuer.Authorize(scope, user, validReview, default)!;
                var elevationChecks = 0;
                var expired = issuer.AuthorizeCertificate(user, Select(), paths, () => ++elevationChecks < 3, default)!;
                await issuer.StoppedAsync(default);
                True(elevationChecks == 3 && new OfflineBusinessRemoval(directory, expired.AuthorizationId, false, paths)
                    .Inspect(true) == null, "Certificate elevation lost after resource validation was sealed.");
                True(new OfflineBusinessRemoval(directory, independent.AuthorizationId, false, paths).Inspect(true) != null,
                    "Independent browser grant was suppressed by expired certificate elevation.");
                Console.WriteLine($"PASS P5 capability and anonymous denial, browser plus certificate late logout, isolated elevation loss, custom root {custom}.");
                issuer = Service();
                var otherId = Guid.NewGuid();
                await store.SaveAsync(CertificateChecks.CreateMaterial(otherId, $"other-{otherId:N}.test"), default);
                var otherFolder = Path.Combine(storage, otherId.ToString("D"));
                var otherSnapshot = registry.Snapshot(otherId);
                var otherLeaf = (await store.GetAsync(otherId, default))!;
                var otherReview = (await store.ReviewDeletionAsync(otherLeaf, otherSnapshot, default))!;
                var otherGrant = Issue(Select() with { CertificateId = otherId, Revision = otherReview.Revision,
                    SelectorDigest = FileCertificateStore.SelectorRevision(otherSnapshot) })!;
                var grant = Issue(Select())!;
                var key = grant.AuthorizationId;
                var removal = new OfflineBusinessRemoval(directory, key, false, paths);
                True(CertificateApiRoutes.IsUninstallAuthorization(key) && !OfflineBusinessRemoval.ValidSelection(key, ServerInstallMode.LinuxUser) &&
                    !OfflineBusinessRemoval.ValidSelection(key + "," + revoked.AuthorizationId, ServerInstallMode.WindowsSystem) &&
                    new OfflineBusinessRemoval(directory, key, true, paths).Inspect(false) == null &&
                    removal.Inspect(false)?.Single().RecordId == id && removal.Inspect(true) == null, "Missing selection boundary.");
                var codes = key + "," + otherGrant.AuthorizationId;
                var batch = new OfflineBusinessRemoval(directory, codes, false, paths);
                True(OfflineBusinessRemoval.ValidSelection(codes, ServerInstallMode.WindowsUser) &&
                    batch.Inspect(false) is { Length: 2 } && batch.Inspect(true) == null &&
                    new OfflineBusinessRemoval(directory, codes, true, paths).Inspect(false) == null,
                    "Two independent leaves must preflight together without allowing purge.");
                await issuer.StoppedAsync(default);
                var target = removal.Inspect(true)!.Single();
                True(removal.ResourcePath(target) == folder && target.Resource == $"certificates.leaves.{id:N}", "Wrong target.");
                var orphan = InboundRecordTransition.Ledger(paths) + ".uninstall";
                Directory.CreateDirectory(Path.GetDirectoryName(orphan)!);
                File.WriteAllText(orphan, "retained");
                True(removal.Inspect(true) == null && !removal.Apply(target.Resource, null, default) &&
                    Directory.Exists(folder) && File.ReadAllText(orphan) == "retained",
                    "Late inbound evidence did not invalidate the sealed certificate approval.");
                File.Delete(orphan);
                var marker = Path.Combine(folder, "unmanaged");
                File.WriteAllText(marker, "keep");
                True(!removal.Apply(target.Resource, null, default) && File.ReadAllText(marker) == "keep", "Swept unrelated material.");
                File.Delete(marker);
                var ledger = Path.Combine(directory, "certificate-operations.json");
                File.WriteAllText(ledger, "{");
                True(removal.Inspect(true) == null, "Malformed operation history did not block removal.");
                File.Delete(ledger);
                db.Database.ExecuteSqlRaw("CREATE TRIGGER unexpected AFTER DELETE ON certificate_records BEGIN DELETE FROM certificate_records; END;");
                True(!removal.Apply(target.Resource, null, default), "Trigger was accepted.");
                db.Database.ExecuteSqlRaw("DROP TRIGGER unexpected");
                var pair = batch.Inspect(true)!;
                True(pair.Length == 2 && pair[0].RecordId == id && pair[1].RecordId == otherId &&
                    batch.ResourcePath(pair[0]) == folder && batch.ResourcePath(pair[1]) == otherFolder &&
                    !batch.Apply(pair[1].Resource, null, default), "Certificate targets were reordered or aliased.");
                var extra = Path.Combine(otherFolder, "unexpected-file");
                File.WriteAllText(extra, "keep");
                True(!batch.Apply(target.Resource, null, default) && Directory.Exists(folder) &&
                    File.ReadAllText(extra) == "keep", "Late drift on the final leaf allowed the first unlink.");
                File.Delete(extra);
                True(batch.Apply(target.Resource, null, default) && !batch.CertificateRemovalUncertain &&
                    Directory.Exists(otherFolder) &&
                    !Directory.Exists(folder) && await metadata.GetAsync(id, default) == null &&
                    !(await deployments.ListKestrelAsync(default)).Any(x => x.CertificateId == id) &&
                    File.Exists(Path.Combine(storage, sibling.ToString("D"), "nginx-private.key")) &&
                    await metadata.GetAsync(sibling, default) != null &&
                    new OfflineBusinessRemoval(directory, key, false, paths).Inspect(true) == null, "Selective removal or consumption failed.");
                True(CertificateUninstallSelection.FindReceipt(db, scope, grant.PlanId) == new CertificateUninstallReceipt(grant.PlanId, id, 1)
                    && CertificateUninstallSelection.FindReceipt(db, scope with { UserId = Guid.NewGuid() }, grant.PlanId) == null,
                    "Receipt scope mismatch.");
                True(batch.Apply(pair[1].Resource, null, default) && batch.Inspect(true) == null &&
                    !batch.CertificateRemovalUncertain && !Directory.Exists(otherFolder) &&
                    await metadata.GetAsync(otherId, default) == null && await metadata.GetAsync(sibling, default) != null &&
                    File.Exists(Path.Combine(storage, sibling.ToString("D"), "nginx-private.key")) &&
                    CertificateUninstallSelection.FindReceipt(db, scope, otherGrant.PlanId) ==
                        new CertificateUninstallReceipt(otherGrant.PlanId, otherId, 1) &&
                    new OfflineBusinessRemoval(directory, otherGrant.AuthorizationId, false, paths).Inspect(true) == null,
                    "Second leaf was not independently consumed or changed its neighbour.");
                Console.WriteLine($"PASS P5 ordered certificate batch, distinct roots, last item drift and receipts, custom root {custom}");
                Console.WriteLine($"PASS P5 certificate handoff, revalidation, single-use and scoped receipt, custom root {custom}");
            }
        }
        finally { SqliteConnection.ClearPool(pool); root.Delete(true); }
    }
}
