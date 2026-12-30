using RelaxKonOS.Protocol.ServerCenter;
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
                !OfflineBusinessRemoval.ValidSelection(prior.AuthorizationId, ServerInstallMode.LinuxUser) &&
                !OfflineBusinessRemoval.ValidSelection(prior.AuthorizationId + "," + replaced, ServerInstallMode.WindowsSystem) &&
                Removal(replaced).Inspect(false) == null && Removal(prior.AuthorizationId).Inspect(false) != null,
                "Principal and credential approvals must share one exclusive ledger slot.");
            var grant = await Issue(target);
            True(Removal(prior.AuthorizationId).Inspect(false) == null, "Credential did not replace principal approval.");
            var id = grant.AuthorizationId;
            var removal = Removal(id);
            True(ProxyServerRoutes.IsCredentialAuthorization(id) && !OfflineBusinessRemoval.ValidSelection(id, ServerInstallMode.LinuxUser)
                && !OfflineBusinessRemoval.ValidSelection(id + "," + replaced, ServerInstallMode.WindowsSystem)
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

            issuer = new BusinessUninstall(factory, validity, NullLogger<BusinessUninstall>.Instance);
            var retired = new StoredSubscription(unused.Id, target.Id, new string('A', 64), ["uri"], now, null, true);
            var live = retired with { Id = Guid.NewGuid(), CredentialId = other.Id, TokenHash = new string('B', 64), Revoked = false };
            var beforeSubscription = (await store.ReadAsync(default)) with { Subscriptions = [live, retired] };
            await store.WriteAsync(beforeSubscription, default);
            async Task<InboundSubscriptionAuthorization> IssueSubscription()
            {
                await store.Gate.WaitAsync();
                try
                {
                    var snapshot = await store.ReadAsync(default);
                    var review = InboundRemovalEndpoints.ReviewSubscription(scope, snapshot, retired.Id)!;
                    var request = new AuthorizeInboundSubscription(review, true);
                    True(InboundRemovalEndpoints.ReviewSubscription(scope, snapshot, live.Id) == null
                        && InboundRemovalEndpoints.VerifiedSubscription(scope, retired.Id, request)
                        && !InboundRemovalEndpoints.VerifiedSubscription(scope, live.Id, request)
                        && !InboundRemovalEndpoints.VerifiedSubscription(scope with { SessionId = Guid.NewGuid() }, retired.Id, request)
                        && !InboundRemovalEndpoints.VerifiedSubscription(scope, retired.Id, request with { Confirmed = false })
                        && !InboundRemovalEndpoints.VerifiedSubscription(scope, retired.Id, new(review with { CredentialId = other.Id }, true)),
                        "Subscription review did not bind credential, login, target and consent.");
                    var pending = await InboundRecordTransition.PrepareAsync(store, InboundRecordKind.Subscription,
                        retired.Id, review.RemovalRevision, default);
                    return issuer.AuthorizeSubscription(user, review.PlanId, DateTimeOffset.FromUnixTimeSeconds(review.ExpiresUnixSeconds),
                        pending!, default) ?? throw new InvalidOperationException("Subscription authorization denied.");
                }
                finally { store.Gate.Release(); }
            }
            var dropped = await IssueSubscription();
            True(issuer.Revoke(scope, user, dropped.AuthorizationId), "Could not revoke subscription approval.");
            var pick = await IssueSubscription();
            var code = pick.AuthorizationId;
            var subscriptionRemoval = Removal(code);
            True(ProxyServerRoutes.IsSubscriptionAuthorization(code) && !ProxyServerRoutes.IsPrincipalAuthorization(code)
                && !OfflineBusinessRemoval.ValidSelection(code, ServerInstallMode.LinuxUser) && !OfflineBusinessRemoval.ValidSelection($"{id},{code}", ServerInstallMode.WindowsSystem)
                && subscriptionRemoval.Inspect(true) == null && new OfflineBusinessRemoval(directory, code, true, paths).Inspect(false) == null,
                "Subscription removal escaped system retain-only scope.");
            await issuer.StoppedAsync(default);
            var subscriptionTarget = $"proxy.inbound-subscriptions.{retired.Id:N}";
            True(subscriptionRemoval.Inspect(true)?.Single().Resource == subscriptionTarget &&
                !subscriptionRemoval.Apply(resource, null, default) &&
                !subscriptionRemoval.Apply($"proxy.inbound-subscriptions.{live.Id:N}", null, default) &&
                subscriptionRemoval.Apply(subscriptionTarget, null, default) &&
                await store.MatchesAsync(beforeSubscription with { Subscriptions = [live] }, default) &&
                Removal(code).Inspect(true) == null, "Subscription deletion crossed kind, record or generation.");
            issuer.Initialize(db);
            True(InboundRemovalReceipts.FindSubscription(db, scope, pick.PlanId) == new InboundSubscriptionReceipt(pick.PlanId, retired.Id)
                && InboundRemovalReceipts.FindSubscription(db, scope with { WorkspaceId = Guid.NewGuid() }, pick.PlanId) == null
                && InboundRemovalReceipts.FindSubscription(db, scope with { UserId = Guid.NewGuid() }, pick.PlanId) == null
                && InboundRemovalReceipts.FindPrincipal(db, scope, pick.PlanId) == null
                && InboundRemovalReceipts.FindSubscription(db, scope, selected.PlanId) == null
                && InboundRemovalReceipts.FindPrincipal(db, scope, selected.PlanId)?.PrincipalId == unused.Id,
                "Subscription receipt crossed record kind or caller.");
            Console.WriteLine("PASS P5 revoked subscription review, retain-only shutdown, scoped receipt and sibling preservation.");

            // A second authorization must recheck the receipt table created by the first commit.
            issuer = new BusinessUninstall(factory, validity, NullLogger<BusinessUninstall>.Instance);
            var previousId = retired.Id;
            retired = retired with { Id = Guid.NewGuid(), TokenHash = new string('C', 64) };
            var second = beforeSubscription with { Subscriptions = [live, retired] };
            await store.WriteAsync(second, default);
            var next = await IssueSubscription();
            var nextTarget = $"proxy.inbound-subscriptions.{retired.Id:N}";
            var repeat = Removal(next.AuthorizationId);
            True(repeat.Inspect(false)?.Single().Resource == nextTarget, "Second subscription preflight failed.");
            await issuer.StoppedAsync(default);
            db.Database.ExecuteSqlRaw("CREATE TRIGGER changed AFTER INSERT ON inbound_subscription_removal_receipts BEGIN SELECT 1; END");
            True(!repeat.Apply(nextTarget, null, default) && Removal(next.AuthorizationId).Inspect(true) == null,
                "Subscription receipt trigger accepted after preflight.");
            db.Database.ExecuteSqlRaw("DROP TRIGGER changed");
            db.Database.ExecuteSqlRaw("CREATE TABLE incoming (ref TEXT REFERENCES inbound_subscription_removal_receipts(plan_id))");
            True(!repeat.Apply(nextTarget, null, default) && Removal(next.AuthorizationId).Inspect(true) == null,
                "Subscription receipt foreign key accepted after preflight.");
            db.Database.ExecuteSqlRaw("DROP TABLE incoming");
            True(await store.MatchesAsync(second, default) &&
                InboundRemovalReceipts.FindSubscription(db, scope, next.PlanId) == null &&
                repeat.Apply(nextTarget, null, default) &&
                await store.MatchesAsync(second with { Subscriptions = [live] }, default) &&
                InboundRemovalReceipts.FindSubscription(db, scope, pick.PlanId)?.SubscriptionId == previousId &&
                InboundRemovalReceipts.FindSubscription(db, scope, next.PlanId)?.SubscriptionId == retired.Id,
                "Receipt drift consumed the selection, changed the ledger or lost a prior receipt.");
            Console.WriteLine("PASS P5 subscription receipt trigger and foreign key blocked after preflight, both receipts retained.");

            issuer = new BusinessUninstall(factory, validity, NullLogger<BusinessUninstall>.Instance);
            var draft = new ProxyServerInbound(retired.Id, "Disabled", ProxyServerProtocol.Trojan,
                "127.0.0.1", 25443, "draft.example.com", 443, "draft.example.com", Guid.NewGuid(), Enabled: false);
            var kept = draft with { Id = other.InboundIds[0], Name = "In use", ListenPort = 25444 };
            var draftState = (await store.ReadAsync(default)) with { Configuration = new(4, [draft, kept]) };
            await store.WriteAsync(draftState, default);
            async Task<InboundDraftAuthorization> IssueDraft()
            {
                await store.Gate.WaitAsync();
                try
                {
                    var review = InboundRemovalEndpoints.ReviewDraft(scope, draftState, draft.Id)!;
                    var request = new AuthorizeInboundDraft(review, true);
                    True(InboundRemovalEndpoints.ReviewDraft(scope, draftState, kept.Id) == null &&
                        InboundRemovalEndpoints.VerifiedDraft(scope, draft.Id, request) &&
                        !InboundRemovalEndpoints.VerifiedDraft(scope, kept.Id, request) &&
                        !InboundRemovalEndpoints.VerifiedDraft(scope with { SessionId = Guid.NewGuid() }, draft.Id, request) &&
                        !InboundRemovalEndpoints.VerifiedDraft(scope, draft.Id, request with { Confirmed = false }) &&
                        !InboundRemovalEndpoints.VerifiedDraft(scope, draft.Id, new(review with { CertificateId = null }, true)) &&
                        !InboundRemovalEndpoints.VerifiedDraft(scope, draft.Id, new(review with { RemovesKey = true }, true)),
                        "Draft approval missed a binding.");
                    var change = await InboundRecordTransition.PrepareAsync(store, InboundRecordKind.Draft, draft.Id, review.RemovalRevision, default);
                    return issuer.AuthorizeDraft(user, review.PlanId, DateTimeOffset.FromUnixTimeSeconds(review.ExpiresUnixSeconds),
                        change!, default) ?? throw new InvalidOperationException("Draft authorization denied.");
                }
                finally { store.Gate.Release(); }
            }
            var firstDraft = await IssueDraft();
            True(issuer.Revoke(scope, user, firstDraft.AuthorizationId), "Draft cancellation failed.");
            var last = await IssueDraft();
            var handoff = Removal(last.AuthorizationId);
            var draftTarget = $"proxy.inbound-drafts.{draft.Id:N}";
            True(ProxyServerRoutes.IsDraftAuthorization(last.AuthorizationId) &&
                !ProxyServerRoutes.IsSubscriptionAuthorization(last.AuthorizationId) &&
                !OfflineBusinessRemoval.ValidSelection(last.AuthorizationId, ServerInstallMode.LinuxUser) &&
                !OfflineBusinessRemoval.ValidSelection(last.AuthorizationId + "," + code, ServerInstallMode.WindowsSystem) &&
                new OfflineBusinessRemoval(directory, last.AuthorizationId, true, paths).Inspect(false) == null &&
                handoff.Inspect(false)?.Single().Resource == draftTarget && handoff.Inspect(true) == null,
                "Invalid draft uninstall mode accepted.");
            await issuer.StoppedAsync(default);
            True(!handoff.Apply($"proxy.inbound-subscriptions.{draft.Id:N}", null, default) &&
                handoff.Apply(draftTarget, null, default) && Removal(last.AuthorizationId).Inspect(true) == null &&
                await store.MatchesAsync(draftState with { Configuration = new(5, [kept]) }, default) &&
                InboundRemovalReceipts.FindDraft(db, scope, last.PlanId) == new InboundDraftReceipt(last.PlanId, draft.Id) &&
                InboundRemovalReceipts.FindDraft(db, scope with { WorkspaceId = Guid.NewGuid() }, last.PlanId) == null &&
                InboundRemovalReceipts.FindDraft(db, scope with { UserId = Guid.NewGuid() }, last.PlanId) == null &&
                InboundRemovalReceipts.FindDraft(db, scope, next.PlanId) == null &&
                InboundRemovalReceipts.FindSubscription(db, scope, last.PlanId) == null &&
                InboundRemovalReceipts.FindSubscription(db, scope, next.PlanId)?.SubscriptionId == retired.Id,
                "Draft handoff lost sibling, crossed account or replayed.");
            Console.WriteLine("PASS P5 disabled draft review, exact stage six revision, scoped receipt and replay.");
            var emptyReview = InboundRemovalEndpoints.ReviewRetirement(scope, new(5, 3, new string('A', 64)));
            var retireRequest = new ConfirmInboundRetirement(emptyReview, true);
            True(InboundRemovalEndpoints.VerifiedRetirement(scope, retireRequest) &&
                !InboundRemovalEndpoints.VerifiedRetirement(scope, null) &&
                !InboundRemovalEndpoints.VerifiedRetirement(scope, retireRequest with { Confirmed = false }) &&
                !InboundRemovalEndpoints.VerifiedRetirement(scope with { SessionId = Guid.NewGuid() }, retireRequest) &&
                !InboundRemovalEndpoints.VerifiedRetirement(scope with { WorkspaceId = Guid.NewGuid() }, retireRequest) &&
                !InboundRemovalEndpoints.VerifiedRetirement(scope with { UserId = Guid.NewGuid() }, retireRequest) &&
                !InboundRemovalEndpoints.VerifiedRetirement(scope with { DeviceId = Guid.NewGuid() }, retireRequest),
                "Retirement escaped its controller or confirmation.");
            foreach (var altered in new[]
            {
                emptyReview with { ConfigurationRevision = 6 }, emptyReview with { RetainedReceiptCount = 0 },
                emptyReview with { PlanId = $"uplan-{Guid.NewGuid():N}" }, emptyReview with { ExpiresUnixSeconds = 0 },
                emptyReview with { Generation = new string('B', 64) }, emptyReview with { Proof = "" }
            }) True(!InboundRemovalEndpoints.VerifiedRetirement(scope, new(altered, true)), "Retirement proof ignored reviewed state.");
            Console.WriteLine("PASS P5 empty inbound retirement binds revision, count, generation, controller, plan and expiry.");
            True(await store.ReviewEmptyAsync(default) == null, "A live inbound could be retired at uninstall.");
            var preserved = new ProxyServerReceipt("accepted", Guid.NewGuid(), DateTimeOffset.UtcNow);
            var empty = ProxyServerState.Empty with
            {
                Configuration = new(6, []),
                Receipts = new() { ["receipt"] = preserved }
            };
            await store.WriteAsync(empty, default);
            issuer = new BusinessUninstall(factory, validity, NullLogger<BusinessUninstall>.Instance);
            async Task<InboundRetirementAuthorization> IssueRetirement()
            {
                await store.Gate.WaitAsync();
                try
                {
                    var ledger = await store.ReviewEmptyAsync(default) ?? throw new InvalidOperationException("Missing empty ledger.");
                    var review = InboundRemovalEndpoints.ReviewRetirement(scope, ledger, uninstall: true);
                    var request = new ConfirmInboundRetirement(review, true);
                    True(InboundRemovalEndpoints.VerifiedRetirement(scope, request, uninstall: true)
                        && !InboundRemovalEndpoints.VerifiedRetirement(scope, request)
                        && !InboundRemovalEndpoints.VerifiedRetirement(scope, retireRequest, uninstall: true)
                        && !InboundRemovalEndpoints.VerifiedRetirement(scope with { SessionId = Guid.NewGuid() }, request, uninstall: true)
                        && !InboundRemovalEndpoints.VerifiedRetirement(scope, request with { Confirmed = false }, uninstall: true),
                        "Online and offline retirement proofs crossed scope.");
                    var pending = await store.PrepareRetirementAsync(ledger,
                        new(review.PlanId, scope.UserId, scope.WorkspaceId), default);
                    var deadline = DateTimeOffset.FromUnixTimeSeconds(review.ExpiresUnixSeconds);
                    True(pending != null && issuer.AuthorizeDraft(user, review.PlanId, deadline, pending, default) == null,
                        "Retirement accepted as a draft.");
                    return issuer.AuthorizeRetirement(user, review.PlanId, deadline, pending!, default)
                        ?? throw new InvalidOperationException("Retirement authorization denied.");
                }
                finally { store.Gate.Release(); }
            }

            var cancelledRetirement = await IssueRetirement();
            True(issuer.Revoke(scope, user, cancelledRetirement.AuthorizationId) && Removal(cancelledRetirement.AuthorizationId).Inspect(false) == null,
                "Cancelled retirement still available.");
            var changed = await IssueRetirement();
            await store.WriteAsync(empty, default);
            True(Removal(changed.AuthorizationId).Inspect(false) == null, "Retirement ignored a new file generation.");
            var selectedRetirement = await IssueRetirement();
            var codeId = selectedRetirement.AuthorizationId;
            var targetId = "proxy.inbound-retirement." + selectedRetirement.PlanId[6..];
            var retirement = Removal(codeId);
            True(ProxyServerRoutes.IsRetirementAuthorization(codeId) && !ProxyServerRoutes.IsDraftAuthorization(codeId) &&
                !OfflineBusinessRemoval.ValidSelection(codeId, ServerInstallMode.LinuxUser) && !OfflineBusinessRemoval.ValidSelection(codeId + "," + code, ServerInstallMode.WindowsSystem) &&
                new OfflineBusinessRemoval(directory, codeId, true, paths).Inspect(false) == null &&
                retirement.Inspect(false)?.Single().Resource == targetId && retirement.Inspect(true) == null,
                "Unexpected retirement selection or early handoff.");
            await issuer.StoppedAsync(default);
            var seal = ProxyServerStore.PreparedSeal(paths);
            var bytes = File.ReadAllBytes(seal);
            File.WriteAllBytes(seal, new byte[32]);
            True(!retirement.Apply(targetId, null, default) && File.Exists(InboundRecordTransition.Ledger(paths)),
                "Altered seal committed.");
            File.WriteAllBytes(seal, bytes);
            True(!retirement.Apply(draftTarget, null, default) && retirement.Apply(targetId, null, default) &&
                Removal(codeId).Inspect(true) == null && ProxyServerStore.RetiredGeneration(paths) != null &&
                !File.Exists(InboundRecordTransition.Ledger(paths)) && !File.Exists(seal),
                "Retirement handoff failed or replayed.");
            var retiredCheckpoint = await InboundCheckpointChecks.ExportAsync(store);
            await InboundCheckpointChecks.VerifyAsync(store, retiredCheckpoint, true);
            Console.WriteLine("PASS inbound external checkpoint accepts sealed retirement without reactivation.");
            var retiredOwner = new ProxyServerStore.RetirementOwner(selectedRetirement.PlanId, scope.UserId, scope.WorkspaceId);
            True(await store.RetirementReceiptAsync(retiredOwner, default) == new InboundRetirementReceipt(selectedRetirement.PlanId, 7, 1) &&
                await store.RetirementReceiptAsync(retiredOwner with { WorkspaceId = Guid.NewGuid() }, default) == null &&
                (await store.ReadAsync(default)).Receipts["receipt"] == preserved,
                "Retirement lost the original receipt or crossed workspace.");
            Console.WriteLine("PASS P5 stage six empty retirement, separate online proof, cancellation, stale generation, seal drift, retained replay metadata.");

        }
        finally { SqliteConnection.ClearPool(pool); root.Delete(true); }
    }
}
