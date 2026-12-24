using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Tunnels;
using RelaxKonOS.Server.Domain;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Secrets;
using RelaxKonOS.Server.Storage.Sqlite;
using RelaxKonOS.Server.Tunnels;

internal sealed class FrpcPublicationTransactionChecks
{
    private static readonly string Original = "serverAddr = \"edge.example.test\"\nserverPort = 7000\n[auth]\nmethod = \"token\"\ntoken = \"old-private\"\n".ReplaceLineEndings();

    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeHost(string journalRoot, byte[] journalKey) : IFrpcObservationSource, IFrpcPublicationHost
    {
        public bool SupportsPublication(FrpcTarget target) => true;
        internal byte[] ActiveBytes = Encoding.UTF8.GetBytes(Original);
        internal string Identity = "file-v1";
        internal int ReplaceCalls;
        internal int ReloadCalls;
        internal Func<bool> ValidateResult = () => true;
        internal Func<bool> ReloadResult = () => true;
        internal Func<FrpcTrafficRequest, FrpcTrafficEvidence?>? ProbeHandler;
        internal Action? OnAfterReplace;
        internal Action? OnBeforeReplace;

        private string Revision => Convert.ToHexString(SHA256.HashData(ActiveBytes));

        public Task<FrpcSample?> SampleAsync(FrpcTarget target, CancellationToken ct) =>
            Task.FromResult<FrpcSample?>(new(target.Owner, target.Service, "launch", 100, 10, "executable",
                Identity, Revision, "/active", ["-c", "/active"], true, true));

        public Task<FrpcConfiguration?> ProjectAsync(FrpcSample expected, ReadOnlyMemory<byte> key, CancellationToken ct) =>
            Task.FromResult(FrpcConfigurationReader.Read(ActiveBytes, key.Span));

        private sealed class Lease : IDisposable { public void Dispose() { } }
        public Task<IDisposable> AcquireAsync(FrpcTarget target, Guid profileId, CancellationToken ct) =>
            Task.FromResult<IDisposable>(new Lease());

        public FrpcRecoveryJournal OpenJournal(FrpcTarget target) =>
            new(journalRoot, journalKey, () => { if (!Directory.Exists(journalRoot)) throw new IOException(); });

        public Task<FrpcActiveFile?> ReadActiveAsync(FrpcTarget target, CancellationToken ct) =>
            Task.FromResult<FrpcActiveFile?>(new(Identity, Revision, ActiveBytes.ToArray()));

        public Task<bool> ValidateCandidateAsync(FrpcTarget target, ReadOnlyMemory<byte> candidate, CancellationToken ct) =>
            Task.FromResult(ValidateResult());

        public async Task<FrpcActiveFile?> ReplaceAsync(FrpcTarget target, FrpcActiveFile expected, ReadOnlyMemory<byte> content,
            Func<Task<bool>> current)
        {
            ReplaceCalls++;
            OnBeforeReplace?.Invoke();
            if (!await current()) return null;
            if (expected.Identity != Identity || expected.Revision != Revision) return null;
            ActiveBytes = content.ToArray();
            Identity = "file-" + ReplaceCalls;
            var written = new FrpcActiveFile(Identity, Revision, ActiveBytes.ToArray());
            OnAfterReplace?.Invoke();
            return written;
        }

        public Task<bool> ReloadAsync(FrpcTarget target, CancellationToken ct)
        {
            ReloadCalls++;
            return Task.FromResult(ReloadResult());
        }

        public Task<FrpcTrafficEvidence?> ProbeTrafficAsync(FrpcTrafficRequest request, CancellationToken ct)
        {
            if (ProbeHandler != null) return Task.FromResult(ProbeHandler(request));
            return Task.FromResult<FrpcTrafficEvidence?>(new(request, true, true));
        }
    }

    internal static async Task RunAsync(string root)
    {
        var isolated = Path.Combine(root, "unconfigured-host");
        var unavailable = new HostFrpcPublicationHost(isolated);
        var unverified = new FrpcTarget(FrpcOwner.ServerChild, Guid.NewGuid().ToString("N"));
        if (unavailable.SupportsPublication(unverified) || Directory.Exists(isolated))
            throw new Exception("Observation initialized a publication key or enabled unwitnessed publication.");
        try
        {
            using var missing = unavailable.OpenJournal(unverified);
            throw new Exception("Missing recovery key was recreated.");
        }
        catch (IOException) { }
        if (Directory.Exists(isolated)) throw new Exception("Lookup wrote to a missing recovery root.");
        var dir = Path.Combine(root, "publish-tx");
        Directory.CreateDirectory(dir);
        var journalDir = Path.Combine(dir, "journal");
        Directory.CreateDirectory(journalDir);
        var journalKey = RandomNumberGenerator.GetBytes(32);

        var options = new DbContextOptionsBuilder<RelaxKonOsDbContext>().UseSqlite(
            new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
            {
                DataSource = Path.Combine(dir, "tx.db"),
                Pooling = false
            }.ToString()).Options;
        await using var db = new RelaxKonOsDbContext(options);
        await db.Database.OpenConnectionAsync();
        await db.Database.EnsureCreatedAsync();

        var clock = new Clock();
        var store = new FrpcAccessStore(db, clock);
        await store.ProvisionAsync(default);
        var secrets = new DataProtectionSecretStore(db, new EphemeralDataProtectionProvider());
        using var module = new CollectibleTunnelExecution();
        var host = new FakeHost(journalDir, journalKey);
        var observer = new FrpcObserver(host, publication: host);
        var tx = new FrpcPublicationTransaction(store, observer, secrets, module.Module, host, clock);

        var actor = new ObservationScope("host", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            "tunnels", ObservationPolicy.Tunnels, null);
        var target = new FrpcTarget(FrpcOwner.ServerChild, Guid.NewGuid().ToString("N"));
        await store.AssignAsync(actor, new(actor, target, FrpcAccess.Read | FrpcAccess.Bind | FrpcAccess.Publish,
            clock.Now.AddHours(1)), (_, _, _) => Task.FromResult(true), default);

        var profile = new TunnelServerProfile
        {
            Id = Guid.NewGuid(),
            UserId = actor.SubjectId.ToString("D"),
            Revision = 1,
            Name = "edge",
            Host = "edge.example.test",
            AuthKind = TunnelAuthKind.Token,
            RuntimeMode = TunnelRuntimeMode.External,
            ExternalExecutablePath = Path.GetFullPath(Path.Combine(dir, "frpc"))
        };
        var proxy = new TunnelDefinition
        {
            Id = Guid.NewGuid(),
            UserId = profile.UserId,
            ServerProfileId = profile.Id,
            Name = "api",
            Protocol = TunnelProtocol.Tcp,
            LocalPort = 80,
            RemotePort = 8080,
            Revision = 1,
            Enabled = true
        };
        db.TunnelServerProfiles.Add(profile);
        db.TunnelDefinitions.Add(proxy);
        await db.SaveChangesAsync();
        await secrets.SetProfileTokenAsync(profile.Id, "tx-secret-value", default);

        Task<bool> Allow(CancellationToken _) => Task.FromResult(true);
        var item = (await observer.InventoryAsync(store, actor, true, () => Task.FromResult(true), default)).Items.Single();
        var binding = await store.BindAsync(actor, target, new(profile.Id, 1, item.InstanceRef[64..], item.Revision),
            observer, Allow, default) ?? throw new Exception("No binding");

        async Task<FrpcPublishReview> MakeReview()
        {
            var latest = (await observer.InventoryAsync(store, actor, true, () => Task.FromResult(true), default)).Items.Single();
            var intent = new FrpcPublishIntent(latest.InstanceRef, latest.Revision, binding, 1);
            return await store.PreviewPublishAsync(actor, intent, observer, secrets, module.Module, Allow, default)
                ?? throw new Exception("No review");
        }

        // 1. Native validation failure leaves active file untouched and completes ledger as Rejected
        host.ValidateResult = () => false;
        var invalidReview = await MakeReview();
        var invalidResult = await tx.ApplyAsync(actor, invalidReview, Allow, default);
        if (invalidResult != new FrpcPublishResult(FrpcCommitState.NotSubmitted, FrpcPublishOutcome.Invalid) || host.ReplaceCalls != 0)
            throw new Exception("Invalid candidate was not rejected before switch");
        host.ValidateResult = () => true;

        // 2. Late revocation right before switch aborts cleanly
        var allowSwitch = true;
        host.OnBeforeReplace = () => allowSwitch = false;
        var revokedReview = await MakeReview();
        var revokedResult = await tx.ApplyAsync(actor, revokedReview, _ => Task.FromResult(allowSwitch), default);
        if (revokedResult != new FrpcPublishResult(FrpcCommitState.NotSubmitted, FrpcPublishOutcome.Denied) ||
            Encoding.UTF8.GetString(host.ActiveBytes) != Original)
            throw new Exception("Late revocation did not abort before switch");
        host.OnBeforeReplace = null;

        // 3. Post-switch traffic probe failure (missing origin witness) triggers guarded compensation
        var candidateProbeFailed = false;
        host.ProbeHandler = req =>
        {
            if (!candidateProbeFailed) { candidateProbeFailed = true; return new(req, true, false); }
            return new(req, true, true);
        };
        var compReview = await MakeReview();
        var compResult = await tx.ApplyAsync(actor, compReview, Allow, default);
        if (compResult != new FrpcPublishResult(FrpcCommitState.Restored, FrpcPublishOutcome.Compensated) ||
            Encoding.UTF8.GetString(host.ActiveBytes) != Original)
            throw new Exception("Guarded compensation failed");
        host.ProbeHandler = null;

        // 4. Verified publish with caller disconnect after switch still completes verification; replay returns Verified
        using var cts = new CancellationTokenSource();
        host.OnAfterReplace = () => cts.Cancel();
        var okReview = await MakeReview();
        var replaceBefore = host.ReplaceCalls;
        var okResult = await tx.ApplyAsync(actor, okReview, Allow, cts.Token);
        host.OnAfterReplace = null;
        if (okResult != new FrpcPublishResult(FrpcCommitState.Published, FrpcPublishOutcome.Verified) ||
            host.ReplaceCalls != replaceBefore + 1 ||
            !Encoding.UTF8.GetString(host.ActiveBytes).Contains("tx-secret-value"))
            throw new Exception("Verified publish failed under caller disconnect");
        if (await tx.ApplyAsync(actor, okReview, Allow, default) != okResult || host.ReplaceCalls != replaceBefore + 1)
            throw new Exception("Verified publish re-executed on replay");
        if (await tx.QueryAsync(actor, okReview.OperationId, Allow, default) != okResult)
            throw new Exception("Operation query did not return Verified");
        if (await tx.QueryAsync(actor with { SubjectId = Guid.NewGuid() }, okReview.OperationId, Allow, default) != null)
            throw new Exception("Cross-principal operation query succeeded");

        // 5. Ledger/audit failure after native switch returns Published/Reconcile while host journal preserves Verified
        host.ActiveBytes = Encoding.UTF8.GetBytes(Original);
        host.Identity = "file-reset";
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER reject_tx_result BEFORE INSERT ON tunnel_audit_entries
            WHEN NEW.Action = 'frpc.result.verified' BEGIN SELECT RAISE(ABORT, 'audit down'); END;
            """);
        var auditFailReview = await MakeReview();
        var auditFailResult = await tx.ApplyAsync(actor, auditFailReview, Allow, default);
        await db.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_tx_result");
        if (auditFailResult != new FrpcPublishResult(FrpcCommitState.Published, FrpcPublishOutcome.Reconcile))
            throw new Exception("Ledger failure after native switch did not report Published/Reconcile");
        // Query falls back to host journal receipt and sees Verified without re-executing
        if (await tx.QueryAsync(actor, auditFailReview.OperationId, Allow, default) !=
            new FrpcPublishResult(FrpcCommitState.Published, FrpcPublishOutcome.Verified))
            throw new Exception("Host recovery journal did not preserve Verified receipt");
        await store.CompleteAsync(actor, auditFailReview, FrpcPublicationState.Verified);

        // 6. External modification after switch + reload failure blocks compensation (never overwrites external edit)
        host.ActiveBytes = Encoding.UTF8.GetBytes(Original);
        host.Identity = "file-ext-base";
        host.ReloadResult = () => false;
        host.OnAfterReplace = () =>
        {
            host.ActiveBytes = Encoding.UTF8.GetBytes("# external edit\n" + Original);
            host.Identity = "file-external";
        };
        var extReview = await MakeReview();
        var extResult = await tx.ApplyAsync(actor, extReview, Allow, default);
        host.OnAfterReplace = null;
        host.ReloadResult = () => true;
        if (extResult != new FrpcPublishResult(FrpcCommitState.Published, FrpcPublishOutcome.Reconcile) ||
            !Encoding.UTF8.GetString(host.ActiveBytes).StartsWith("# external edit"))
            throw new Exception("Compensation overwrote external modification");

        Console.WriteLine("PASS frpc publication transaction, guarded compensation, external edit protection and host recovery journal.");
    }
}
