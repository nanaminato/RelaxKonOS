using System.Security.Claims;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using RelaxKonOS.Protocol.ProxyServer;
using RelaxKonOS.Server.ProxyServer;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Server.Domain;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.Storage.Sqlite;
using static TestAssert;

internal static class InboundCredentialUninstallChecks
{
    internal static async Task RunAsync()
    {
        var root = Directory.CreateTempSubdirectory("p5inbound-");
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
            db.Users.Add(new() { Id = scope.UserId, Username = "inbound", PlatformIdentity = "inbound" });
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
            var paths = new TestProxyPaths(Path.GetDirectoryName(ProxyUninstallEvidence.StateDirectory(directory))!);
            var store = new ProxyServerStore(paths, new EphemeralDataProtectionProvider(), Guid.NewGuid());
            var target = new StoredCredential(Guid.NewGuid(), Guid.NewGuid(), "A", [Guid.NewGuid()], "alpha", false, null);
            var other = target with { Id = Guid.NewGuid(), Name = "B", Value = "beta" };
            var unused = new StoredPrincipal(target.Id, "Spare", "linked");
            var owner = new StoredPrincipal(target.PrincipalId, "Owner", null);
            var state = ProxyServerState.Empty with { Credentials = [target, other], Principals = [unused, owner] };
            await store.WriteAsync(state, default);

            var issuer = new BusinessUninstall(factory, validity, NullLogger<BusinessUninstall>.Instance);
            issuer.Initialize(db);
            async Task<InboundCredentialAuthorization> Issue(StoredCredential credential)
            {
                await store.Gate.WaitAsync();
                try
                {
                    var review = InboundRemovalEndpoints.Review(scope, state, credential.Id)!;
                    var request = new AuthorizeInboundCredential(review, true);
                    True(InboundRemovalEndpoints.Verified(scope, credential.Id, request)
                        && !InboundRemovalEndpoints.Verified(scope, Guid.NewGuid(), request)
                        && !InboundRemovalEndpoints.Verified(scope with { SessionId = Guid.NewGuid() }, credential.Id, request)
                        && !InboundRemovalEndpoints.Verified(scope, credential.Id, request with { Confirmed = false })
                        && !InboundRemovalEndpoints.Verified(scope, credential.Id, new(review with { Name = "replacement" }, true)),
                        "Review failed to bind the original login, target or confirmation.");
                    var pending = await InboundRecordTransition.PrepareAsync(store, InboundRecordKind.Credential, credential.Id, review.RemovalRevision, default);
                    return issuer.AuthorizeInbound(user, review.PlanId, DateTimeOffset.FromUnixTimeSeconds(review.ExpiresUnixSeconds), pending!, default)
                        ?? throw new InvalidOperationException("Authorization denied.");
                }
                finally { store.Gate.Release(); }
            }
            OfflineBusinessRemoval Removal(string id) => new(directory, id, false, paths);
            var revoked = (await Issue(target)).AuthorizationId;
            True(issuer.Revoke(scope, user, revoked) && !issuer.Revoke(scope, user, revoked), "Revocation did not consume approval.");
            async Task<InboundPrincipalAuthorization> IssuePrincipal()
            {
                await store.Gate.WaitAsync();
                try
                {
                    var snapshot = await store.ReadAsync(default);
                    var review = InboundRemovalEndpoints.ReviewPrincipal(scope, snapshot, unused.Id)!;
                    var request = new AuthorizeInboundPrincipal(review, true);
                    True(InboundRemovalEndpoints.ReviewPrincipal(scope, snapshot, owner.Id) == null
                        && InboundRemovalEndpoints.VerifiedPrincipal(scope, unused.Id, request)
                        && !InboundRemovalEndpoints.VerifiedPrincipal(scope, owner.Id, request)
                        && !InboundRemovalEndpoints.VerifiedPrincipal(scope with { SessionId = Guid.NewGuid() }, unused.Id, request)
                        && !InboundRemovalEndpoints.VerifiedPrincipal(scope, unused.Id, request with { Confirmed = false })
                        && !InboundRemovalEndpoints.VerifiedPrincipal(scope, unused.Id, new(review with { RelaxKonOSUserId = null }, true)),
                        "Principal review did not bind the account, login, target and consent.");
                    var pending = await InboundRecordTransition.PrepareAsync(store, InboundRecordKind.Principal, unused.Id,
                        review.RemovalRevision, default);
                    var deadline = DateTimeOffset.FromUnixTimeSeconds(review.ExpiresUnixSeconds);
                    True(issuer.AuthorizeInbound(user, review.PlanId, deadline, pending!, default) == null,
                        "A principal could be submitted as a credential.");
                    return issuer.AuthorizePrincipal(user, review.PlanId, deadline, pending!, default)
                        ?? throw new InvalidOperationException("Principal authorization denied.");
                }
                finally { store.Gate.Release(); }
            }
            var replaced = (await Issue(other)).AuthorizationId;
            var prior = await IssuePrincipal();
            True(ProxyServerRoutes.IsPrincipalAuthorization(prior.AuthorizationId) &&
                !ProxyServerRoutes.IsCredentialAuthorization(prior.AuthorizationId) &&
                !OfflineBusinessRemoval.ValidSelection(prior.AuthorizationId, false) &&
                !OfflineBusinessRemoval.ValidSelection(prior.AuthorizationId + "," + replaced, true) &&
                Removal(replaced).Inspect(false) == null && Removal(prior.AuthorizationId).Inspect(false) != null,
                "Principal and credential approvals must share one exclusive ledger slot.");
            var grant = await Issue(target);
            True(Removal(prior.AuthorizationId).Inspect(false) == null, "Credential did not replace principal approval.");
            var id = grant.AuthorizationId;
            var removal = Removal(id);
            True(ProxyServerRoutes.IsCredentialAuthorization(id) && !OfflineBusinessRemoval.ValidSelection(id, false)
                && !OfflineBusinessRemoval.ValidSelection(id + "," + replaced, true)
                && new OfflineBusinessRemoval(directory, id, true, paths).Inspect(false) == null
                && Removal(replaced).Inspect(false) == null && removal.Inspect(false)?.Single().RecordId == target.Id
                && removal.Inspect(true) == null, "An unsealed, superseded, personal or purge plan was executable.");
            await issuer.StoppedAsync(default);
            var approved = removal.Inspect(true)!.Single();
            True(removal.ResourcePath(approved) == InboundRecordTransition.Ledger(paths)
                && approved.Resource == $"proxy.inbound.{target.Id:N}", "Wrong inbound target.");
            True(!removal.Apply($"proxy.inbound.{other.Id:N}", null, default), "Wrong credential was selected.");
            var workspace = db.Workspaces.Single();
            workspace.ControllerDeviceId = Guid.NewGuid();
            db.SaveChanges();
            True(!removal.Apply(approved.Resource, null, default) && await store.MatchesAsync(state, default),
                "Control drift did not stop the handoff.");
            workspace.ControllerDeviceId = scope.DeviceId;
            db.SaveChanges();
            True(removal.Apply(approved.Resource, null, default) && !removal.InboundRemovalUncertain
                && await store.MatchesAsync(state with { Credentials = [other] }, default)
                && Removal(id).Inspect(true) == null, "Selective removal or consumption failed.");
            issuer.Initialize(db);
            True(InboundRemovalReceipts.Find(db, scope, grant.PlanId) == new InboundCredentialReceipt(grant.PlanId, target.Id)
                && InboundRemovalReceipts.Find(db, scope with { WorkspaceId = Guid.NewGuid() }, grant.PlanId) == null
                && InboundRemovalReceipts.Find(db, scope with { UserId = Guid.NewGuid() }, grant.PlanId) == null,
                "Receipt not durable or incorrectly scoped.");
            Console.WriteLine("PASS P5 stopped inbound credential handoff, ownership, supersession, isolation and replay.");
            issuer = new BusinessUninstall(factory, validity, NullLogger<BusinessUninstall>.Instance);
            var cancelled = await IssuePrincipal();
            True(issuer.Revoke(scope, user, cancelled.AuthorizationId), "Could not cancel principal handoff.");
            var selected = await IssuePrincipal();
            var principalRemoval = Removal(selected.AuthorizationId);
            True(principalRemoval.Inspect(true) == null, "Principal was ready before shutdown.");
            await issuer.StoppedAsync(default);
            var resource = $"proxy.principals.{unused.Id:N}";
            db.Database.ExecuteSqlRaw("CREATE TRIGGER extra_receipt AFTER INSERT ON inbound_removal_receipts BEGIN SELECT 1; END");
            True(Removal(selected.AuthorizationId).Inspect(true) == null, "Receipt trigger allowed offline execution.");
            db.Database.ExecuteSqlRaw("DROP TRIGGER extra_receipt");
            db.Database.ExecuteSqlRaw("CREATE TABLE extra_reference (ref TEXT REFERENCES inbound_removal_receipts(plan_id))");
            True(Removal(selected.AuthorizationId).Inspect(true) == null, "Receipt reference allowed offline execution.");
            db.Database.ExecuteSqlRaw("DROP TABLE extra_reference");
            True(principalRemoval.Inspect(true)?.Single().Resource == resource &&
                !principalRemoval.Apply(approved.Resource, null, default) &&
                !principalRemoval.Apply($"proxy.principals.{owner.Id:N}", null, default) &&
                principalRemoval.Apply(resource, null, default) && !principalRemoval.InboundRemovalUncertain &&
                await store.MatchesAsync(state with { Credentials = [other], Principals = [owner] }, default) &&
                Removal(selected.AuthorizationId).Inspect(true) == null, "Principal selection crossed kind or scope.");
            issuer.Initialize(db);
            True(InboundRemovalReceipts.FindPrincipal(db, scope, selected.PlanId) == new InboundPrincipalReceipt(selected.PlanId, unused.Id)
                && InboundRemovalReceipts.FindPrincipal(db, scope with { WorkspaceId = Guid.NewGuid() }, selected.PlanId) == null
                && InboundRemovalReceipts.Find(db, scope, selected.PlanId) == null
                && InboundRemovalReceipts.FindPrincipal(db, scope, grant.PlanId) == null
                && InboundRemovalReceipts.Find(db, scope, grant.PlanId) == new InboundCredentialReceipt(grant.PlanId, target.Id),
                "Receipt lookup crossed record kind or workspace.");
            Console.WriteLine("PASS P5 principal review, supersession across kinds, exact offline commit and scoped receipts.");
        }
        finally { SqliteConnection.ClearPool(pool); root.Delete(true); }
    }
}
