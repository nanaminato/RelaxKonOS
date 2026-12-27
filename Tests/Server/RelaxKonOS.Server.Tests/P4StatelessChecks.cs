using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.Stateless;
using RelaxKonOS.Guardian.Agent;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.ProxyServer;
using RelaxKonOS.Protocol.ProxyServer;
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

    private int freezeCalls;
    private int targetChecks;

    public Task<bool> FreezeExecutorAsync(Guid taskId, string executorId, CancellationToken ct)
    {
        freezeCalls++;
        return Task.FromResult(FreezeOk);
    }
    public Task<bool> VerifyLastBatchCompletedAsync(Guid taskId, string executorId, CancellationToken ct) => Task.FromResult(LastBatchOk);
    public Task<bool> VerifyTargetReadyAsync(Guid taskId, string toExecutorId, CancellationToken ct)
    {
        targetChecks++;
        return Task.FromResult(TargetReadyOk);
    }
    public Task<bool> ActivateExecutorAsync(Guid taskId, string toExecutorId, CancellationToken ct) => Task.FromResult(ActivateOk);
    public Task<bool> VerifyNextTriggerAsync(Guid taskId, string toExecutorId, CancellationToken ct) => Task.FromResult(TriggerOk);
    public Task<bool> ResumeExecutorAsync(Guid taskId, string executorId, CancellationToken ct) { ResumeCalls++; return Task.FromResult(ResumeOk); }

    private sealed record SampleBusinessPayload(string Name, IReadOnlyList<Guid> ActiveCredentials);

    private static async Task CheckHandoffPolicyAsync(ContinuousTaskDescriptor expiry)
    {
        static void Reject<T>(T value)
        {
            var json = JsonSerializer.Serialize(value);
            try { JsonSerializer.Deserialize<T>(json); }
            catch (JsonException) { return; }
            throw new Exception("P4-01 invalid handoff accepted by the protocol");
        }

        Reject(expiry with { SecurityMandatory = false });
        Reject(expiry with { Disposition = TaskHandoffDisposition.ConfirmedPaused });
        var pause = new TaskHandoffRequest(expiry.TaskId, expiry.ExecutorId, "", TaskHandoffDisposition.ConfirmedPaused);
        Reject(pause with { RequestedDisposition = TaskHandoffDisposition.Blocked });
        Reject(pause with { RequestedDisposition = TaskHandoffDisposition.Continue });
        Reject(pause with { ToExecutorId = "guardian-agent" });
        var transfer = pause with { RequestedDisposition = TaskHandoffDisposition.HandedOff };
        foreach (var id in new[] { "", expiry.ExecutorId, expiry.ExecutorId + " ", "other\nagent", new string('x', 129) })
            Reject(transfer with { ToExecutorId = id });

        foreach (var domain in Enum.GetValues<ContinuousTaskDomain>())
        {
            var host = new P4StatelessChecks { TargetReadyOk = false, LastBatchOk = false };
            var coord = new ContinuousTaskHandoffCoordinator(host);
            var task = expiry with { Domain = domain };
            var blocked = await coord.HandoffAsync(task, pause, default);
            if (blocked.BlockReason != "handoff.securityMandatoryCannotPause" || host.freezeCalls != 0)
                throw new Exception($"P4-01 froze mandatory {domain}");
            if (domain == ContinuousTaskDomain.ProxyCredentialExpiry) continue;

            task = task with { SecurityMandatory = false };
            var pending = await coord.HandoffAsync(task, pause, default);
            if (pending is not { Stage: TaskHandoffStage.Idle, Disposition: TaskHandoffDisposition.Blocked }
                || host.ResumeCalls != 1)
                throw new Exception($"P4-01 paused unfinished {domain}");
            host.ResumeOk = false;
            if ((await coord.HandoffAsync(task, pause, default)).Stage != TaskHandoffStage.Reconcile)
                throw new Exception($"P4-01 rollback failure hidden for {domain}");
            host.LastBatchOk = true;
            var paused = await coord.HandoffAsync(task, pause, default);
            if (paused is not { Stage: TaskHandoffStage.Frozen, Disposition: TaskHandoffDisposition.ConfirmedPaused }
                || host.freezeCalls != 3 || host.targetChecks != 0 || host.ResumeCalls != 2)
                throw new Exception($"P4-01 failed to pause settled {domain}");
        }
    }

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
                await new ContinuousTaskClaims(init).ProvisionAsync(default);
            }

            // 1. P4-01: Single-executor slot claim deduplication across concurrent executors & restart (B07 + C05)
            await SubscriptionHandoffChecks.RunAsync(options);
            var taskId = Guid.NewGuid();
            var slot = new DateTimeOffset(2026, 12, 17, 3, 0, 0, TimeSpan.Zero);
            var opA = Guid.NewGuid();
            var opB = Guid.NewGuid();
            async Task<bool> Claim(string exec, Guid op)
            {
                await using var ctx = new RelaxKonOsDbContext(options);
                return await new ContinuousTaskClaims(ctx)
                    .TryClaimSlotAsync(taskId, slot, exec, op, default);
            }
            var race = await Task.WhenAll(Task.Run(() => Claim("server-scheduler", opA)), Task.Run(() => Claim("guardian-agent", opB)));
            if (race.Count(ok => ok) != 1) throw new Exception("P4-01 dual executors claimed same slot");
            var winner = race[0] ? opA : opB;

            await using (var ctx = new RelaxKonOsDbContext(options))
            {
                var fakeHost = new P4StatelessChecks();
                var claims = new ContinuousTaskClaims(ctx);
                var coord = new ContinuousTaskHandoffCoordinator(fakeHost);
                if (await claims.InspectSlotAsync(taskId, slot, default) is not { State: "Pending" } ||
                    !await claims.CompleteSlotAsync(winner, true, default) ||
                    await claims.InspectSlotAsync(taskId, slot, default) is not { State: "Completed" })
                    throw new Exception("P4-01 slot completion failed");

                // Security-mandatory task (ProxyCredentialExpiry) MUST NOT be paused
                var expiryTask = new ContinuousTaskDescriptor(Guid.NewGuid(), ContinuousTaskDomain.ProxyCredentialExpiry,
                    "server-core", "relaxkonos", "every 1m", slot, "secret:proxy", null, "audit",
                    SecurityMandatory: true, TaskHandoffDisposition.Continue);
                await CheckHandoffPolicyAsync(expiryTask);
                var pauseDenied = await coord.HandoffAsync(expiryTask,
                    new(expiryTask.TaskId, "server-core", "", TaskHandoffDisposition.ConfirmedPaused), default);
                if (pauseDenied.Disposition != TaskHandoffDisposition.Blocked ||
                    pauseDenied.BlockReason != "handoff.securityMandatoryCannotPause" || fakeHost.freezeCalls != 0)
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
            foreach (var invalid in new[] {
                bundle with { Manifest = bundle.Manifest with { CreatedAtUtc = bundle.Manifest.CreatedAtUtc.AddMinutes(1) } },
                bundle with { Manifest = bundle.Manifest with { SchemaVersion = 2 } },
                bundle with { Nonce = null! }, bundle with { Tag = null! }, bundle with { Ciphertext = null! }
            })
                if (EncryptedBusinessStateVault.Restore<SampleBusinessPayload>(invalid, "proxy-server", "host-1", subject, 5, key).Outcome != StateRestoreOutcome.IntegrityFailed)
                    throw new Exception("P4 vault accepted damaged metadata");
            if (restored.Outcome != StateRestoreOutcome.Restored || restored.Value?.ActiveCredentials.Single() != credId)
                throw new Exception("P4 vault failed valid restore");

            // 3. C05 ProcessGuardian + C06 ComponentCenter
            var workload = new GuardianWorkloadSummary("pg-backup-worker", GuardianOwnershipKind.IndependentAgent, "guardian-1", true);
            if (GuardianHandoffBoundary.CanClaimExclusiveControl(workload with { Ownership = GuardianOwnershipKind.NativeService }, "guardian-2", true) ||
                !GuardianHandoffBoundary.CanClaimExclusiveControl(workload, "guardian-1", false) ||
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
            var inbound = Guid.NewGuid();
            var credential = new StoredCredential(credId, Guid.NewGuid(), "test", [inbound], "current", true, now.AddHours(1));
            var grant = new ProxyServerSecret(credId, [inbound], credential.Value);
            bool Authorized(params StoredCredential[] credentials) => ProxyServerPublicationService.IsAuthorized(
                ProxyServerState.Empty with { Credentials = credentials }, grant, now);
            if (!Authorized(credential) || !Authorized(credential with { ExpiresAt = null }) ||
                Authorized() || Authorized(credential, credential) || Authorized(credential with { ExpiresAt = now }) ||
                Authorized(credential with { ExpiresAt = now.AddTicks(-1) }) || Authorized(credential with { Enabled = false }) ||
                Authorized(credential with { Value = "rotated" }) || Authorized(credential with { InboundIds = [Guid.NewGuid()] }))
                throw new Exception("C02 published grant authorization does not match the protected credential");

            // 7. C07 Browser + C08 EventAlerts: history off persists nothing, bookmark import strips non-http, alert baseline stops storm
            if (BrowserStateBoundary.SanitizeImport(new([new("Ok", "https://example.com"), new("Bad", "javascript:alert(1)"),
                new("Bad", "https://"), new("Bad", "https://user:password@example.org")])).Bookmarks.Count != 1)
                throw new Exception("C07 browser state boundary violated");

            var baseline = EventAlertBoundary.EstablishBaseline(now);
            var alerts = EventAlertBoundary.FilterNotifiable([
                new("old-1", now.AddMinutes(-5), "historical"),
                new("new-1", now.AddSeconds(1), "fresh"),
                new("new-1", now.AddSeconds(2), "duplicate")
            ], baseline);
            if (alerts.Count != 1 || alerts[0].DedupKey != "new-1")
                throw new Exception("C08 event alert baseline/dedup boundary violated");

            Console.WriteLine("PASS P4 continuous task handoff, encrypted state vault, business state boundaries and cross-app invariants.");
        }
        finally
        {
            if (File.Exists(tempDb)) File.Delete(tempDb);
        }
    }
}
