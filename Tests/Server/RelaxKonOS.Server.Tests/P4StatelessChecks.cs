using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.Stateless;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Storage.Sqlite;

internal sealed class P4StatelessChecks : ITaskHandoffHost
{
    internal bool FreezeOk = true;
    internal bool LastBatchOk = true;
    internal bool TargetReadyOk = true;
    internal bool ActivateOk = true;
    internal bool TriggerOk = true;
    internal bool ResumeOk = true;
    internal int ResumeCalls;

    public Task<bool> FreezeExecutorAsync(Guid taskId, string executorId, CancellationToken ct) => Task.FromResult(FreezeOk);
    public Task<bool> VerifyLastBatchCompletedAsync(Guid taskId, string executorId, CancellationToken ct) => Task.FromResult(LastBatchOk);
    public Task<bool> VerifyTargetReadyAsync(Guid taskId, string toExecutorId, CancellationToken ct) => Task.FromResult(TargetReadyOk);
    public Task<bool> ActivateExecutorAsync(Guid taskId, string toExecutorId, CancellationToken ct) => Task.FromResult(ActivateOk);
    public Task<bool> VerifyNextTriggerAsync(Guid taskId, string toExecutorId, CancellationToken ct) => Task.FromResult(TriggerOk);
    public Task<bool> ResumeExecutorAsync(Guid taskId, string executorId, CancellationToken ct) { ResumeCalls++; return Task.FromResult(ResumeOk); }

    private sealed record SampleBusinessPayload(string Name, IReadOnlyList<Guid> ActiveCredentials);

    internal static async Task RunAsync()
    {
        var tempDb = Path.Combine(Path.GetTempPath(), $"relaxkonos-p4-{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<RelaxKonOsDbContext>().UseSqlite(
                new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = tempDb, Pooling = false }.ToString()).Options;
            await using (var init = new RelaxKonOsDbContext(options))
            {
                await init.Database.EnsureCreatedAsync();
                await new ContinuousTaskHandoffCoordinator(init, new P4StatelessChecks()).ProvisionAsync(default);
            }

            // 1. P4-01: Single-executor slot claim deduplication across concurrent executors & restart (B07 + C05)
            var taskId = Guid.NewGuid();
            var slot = new DateTimeOffset(2026, 12, 17, 3, 0, 0, TimeSpan.Zero);
            var opA = Guid.NewGuid();
            var opB = Guid.NewGuid();
            async Task<bool> Claim(string exec, Guid op)
            {
                await using var ctx = new RelaxKonOsDbContext(options);
                return await new ContinuousTaskHandoffCoordinator(ctx, new P4StatelessChecks())
                    .TryClaimSlotAsync(taskId, slot, exec, op, default);
            }
            var race = await Task.WhenAll(Task.Run(() => Claim("server-scheduler", opA)), Task.Run(() => Claim("guardian-agent", opB)));
            if (race.Count(ok => ok) != 1) throw new Exception("P4-01 dual executors claimed same slot");
            var winner = race[0] ? opA : opB;

            await using (var ctx = new RelaxKonOsDbContext(options))
            {
                var fakeHost = new P4StatelessChecks();
                var coord = new ContinuousTaskHandoffCoordinator(ctx, fakeHost);
                if (await coord.InspectSlotAsync(taskId, slot, default) is not { State: "Pending" } ||
                    !await coord.CompleteSlotAsync(winner, true, default) ||
                    await coord.InspectSlotAsync(taskId, slot, default) is not { State: "Completed" })
                    throw new Exception("P4-01 slot completion failed");

                // Security-mandatory task (ProxyCredentialExpiry) MUST NOT be paused
                var expiryTask = new ContinuousTaskDescriptor(Guid.NewGuid(), ContinuousTaskDomain.ProxyCredentialExpiry,
                    "server-core", "relaxkonos", "every 1m", slot, "secret:proxy", null, "audit",
                    SecurityMandatory: true, TaskHandoffDisposition.Continue);
                var pauseDenied = await coord.HandoffAsync(expiryTask,
                    new(expiryTask.TaskId, "server-core", "", TaskHandoffDisposition.ConfirmedPaused), default);
                if (pauseDenied.Disposition != TaskHandoffDisposition.Blocked ||
                    pauseDenied.BlockReason != "handoff.securityMandatoryCannotPause")
                    throw new Exception("P4-01 security-mandatory task allowed ConfirmedPaused");

                // Failed activation rolls back to previous executor cleanly
                fakeHost.ActivateOk = false;
                var rolledBack = await coord.HandoffAsync(expiryTask,
                    new(expiryTask.TaskId, "server-core", "guardian-agent", TaskHandoffDisposition.HandedOff), default);
                if (rolledBack.Disposition != TaskHandoffDisposition.Blocked || rolledBack.ActiveExecutorId != "server-core" ||
                    fakeHost.ResumeCalls != 1)
                    throw new Exception("P4-01 failed activation did not roll back to old executor");

                // Successful handoff activates new executor and verifies next trigger
                fakeHost.ActivateOk = true;
                var handedOff = await coord.HandoffAsync(expiryTask,
                    new(expiryTask.TaskId, "server-core", "guardian-agent", TaskHandoffDisposition.HandedOff), default);
                if (handedOff.Stage != TaskHandoffStage.Activated || handedOff.Disposition != TaskHandoffDisposition.HandedOff ||
                    handedOff.ActiveExecutorId != "guardian-agent")
                    throw new Exception("P4-01 handoff did not activate target executor");
            }

            // 2. Encrypted business state vault: export/restore, wrong key -> KeyUnavailable, older watermark -> RevocationConflict
            var key = RandomNumberGenerator.GetBytes(32);
            var wrongKey = RandomNumberGenerator.GetBytes(32);
            var subject = Guid.NewGuid();
            var credId = Guid.NewGuid();
            var bundle = EncryptedBusinessStateVault.Export("proxy-server", "host-1", subject, revocationWatermark: 5,
                key, new SampleBusinessPayload("prod", [credId]));
            if (EncryptedBusinessStateVault.Restore<SampleBusinessPayload>(bundle, "proxy-server", "host-1", subject, 5, wrongKey).Outcome
                != StateRestoreOutcome.KeyUnavailable)
                throw new Exception("P4 vault accepted wrong key");
            if (EncryptedBusinessStateVault.Restore<SampleBusinessPayload>(bundle, "proxy-server", "host-1", subject, 6, key).Outcome
                != StateRestoreOutcome.RevocationConflict)
                throw new Exception("P4 vault allowed stale backup to bypass revocation watermark");
            var restored = EncryptedBusinessStateVault.Restore<SampleBusinessPayload>(bundle, "proxy-server", "host-1", subject, 5, key);
            if (restored.Outcome != StateRestoreOutcome.Restored || restored.Value?.ActiveCredentials.Single() != credId)
                throw new Exception("P4 vault failed valid restore");

            // 3. C05 ProcessGuardian + C06 ComponentCenter
            var workload = new GuardianWorkloadSummary("pg-backup-worker", GuardianOwnershipKind.IndependentAgent, "guardian-1", true);
            if (!GuardianHandoffBoundary.CanClaimExclusiveControl(workload, "guardian-1", false) ||
                GuardianHandoffBoundary.CanClaimExclusiveControl(workload, "guardian-2", previousStopped: false) ||
                !GuardianHandoffBoundary.CanClaimExclusiveControl(workload, "guardian-2", previousStopped: true))
                throw new Exception("C05 exclusive executor boundary violated");

            var hostKey = RandomNumberGenerator.GetBytes(32);
            var sig = ComponentReceiptVerifier.Sign(hostKey, "host-1", "frpc", "0.61.0", "0.60.0", ComponentTrustOrigin.Managed);
            var validReceipt = new ComponentInstallReceipt("host-1", "frpc", "0.61.0", "0.60.0", ComponentTrustOrigin.Managed, sig);
            var forgedReceipt = validReceipt with { Signature = new('F', 64) };
            var missingView = ComponentReceiptVerifier.Evaluate(hostKey, "host-1", "frpc", "0.61.0", null);
            var forgedView = ComponentReceiptVerifier.Evaluate(hostKey, "host-1", "frpc", "0.61.0", forgedReceipt);
            var managedView = ComponentReceiptVerifier.Evaluate(hostKey, "host-1", "frpc", "0.61.0", validReceipt);
            if (missingView.CanAutoCleanup || forgedView.CanAutoCleanup || !managedView.CanAutoCleanup || !managedView.CanRollback)
                throw new Exception("C06 component receipt trust boundary violated");

            // 4. C03 Certificates (+ B06 WebServers): public-only cannot renew; shared cert cannot be deleted by one site
            var sharedCert = new CertificateAssetState("fp-1", ["a.example.test", "b.example.test"], HasPrivateKey: true,
                new HashSet<string> { "site-a", "site-b" }, ExternallyRenewed: false);
            var publicOnlyCert = sharedCert with { HasPrivateKey = false };
            if (!CertificateIndependenceBoundary.CanRenew(sharedCert) ||
                CertificateIndependenceBoundary.CanRenew(publicOnlyCert) ||
                CertificateIndependenceBoundary.CanDeleteForSiteRemoval(sharedCert, "site-a"))
                throw new Exception("C03 certificate independence boundary violated");

            // 5. C01 ProxyManager + C02 ProxyServer: external Mihomo has no fake subscriptions; expiry & revocation enforced across downtime
            var extMihomo = ExternalMihomoView.FromRuntimeOnly("yaml-sha", true);
            if (extMihomo.Subscriptions.Count != 0) throw new Exception("C01 fabricated subscriptions");
            var now = new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
            var activeCred = new ProxyServerCredentialState(credId, now.AddHours(1), Revoked: false);
            var expiredCred = new ProxyServerCredentialState(Guid.NewGuid(), now.AddMinutes(-1), Revoked: false);
            if (ProxyServerIndependenceBoundary.IsAccessPermitted(activeCred, now, new HashSet<Guid> { credId }) ||
                ProxyServerIndependenceBoundary.IsAccessPermitted(expiredCred, now, new HashSet<Guid>()) ||
                ProxyServerIndependenceBoundary.CanSafelyUninstallPlatform(hasExpiringCredentials: true, independentExpiryEnforcerActive: false))
                throw new Exception("C02 revocation or downtime expiry boundary violated");

            // 6. C04 ApplicationDeployments (+ B02 Docker / B06 WebServers): rebuild without index, process-only disables rollback/delete
            var managedApp = new DeploymentDescriptor("app-api", "2.0.0", "1.9.0", ["/srv/data"], VerifiedDescriptor: true);
            var externalProc = new DeploymentDescriptor("ext-proc", "unknown", null, [], VerifiedDescriptor: false);
            if (DeploymentCatalogRecovery.RebuildCatalog([managedApp, managedApp, externalProc]).Count != 2 ||
                !DeploymentCatalogRecovery.Evaluate(managedApp).CanRollback ||
                DeploymentCatalogRecovery.Evaluate(externalProc).CanRollback ||
                DeploymentCatalogRecovery.Evaluate(externalProc).CanDelete)
                throw new Exception("C04 deployment catalog recovery boundary violated");

            // 7. C07 Browser + C08 EventAlerts: history off persists nothing, bookmark import strips non-http, alert baseline stops storm
            var browser = new BrowserStateBoundary { HistoryEnabled = false };
            browser.RecordVisit("https://internal.example.test");
            if (browser.History.Count != 0 ||
                BrowserStateBoundary.SanitizeImport(new([new("Ok", "https://example.com"), new("Bad", "javascript:alert(1)")])).Bookmarks.Count != 1)
                throw new Exception("C07 browser state boundary violated");

            var baseline = EventAlertBoundary.EstablishBaseline(now);
            var alerts = EventAlertBoundary.FilterNotifiable([
                new("old-1", now.AddMinutes(-5), "historical"),
                new("new-1", now.AddSeconds(1), "fresh"),
                new("new-1", now.AddSeconds(2), "duplicate")
            ], baseline);
            if (alerts.Count != 1 || alerts[0].DedupKey != "new-1")
                throw new Exception("C08 event alert baseline/dedup boundary violated");

            Console.WriteLine("PASS P4 continuous task handoff, encrypted state vault, C01-C08 boundaries and cross-app invariants.");
        }
        finally
        {
            if (File.Exists(tempDb)) File.Delete(tempDb);
        }
    }
}
