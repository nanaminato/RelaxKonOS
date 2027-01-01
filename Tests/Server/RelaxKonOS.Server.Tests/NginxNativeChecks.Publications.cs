using Microsoft.Extensions.Configuration;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using RelaxKonOS.Server.Certificate;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.WebServer;
using RelaxKonOS.Server.WebServer.Native;

internal static partial class NginxNativeChecks
{
    internal static async Task PublicationRecordsAsync()
    {
        var sandbox = Directory.CreateTempSubdirectory("publication-config-");
        try
        {
            var entry = Path.Combine(sandbox.FullName, "nginx.conf");
            var parent = sandbox.CreateSubdirectory("conf.d");
            var directory = parent.CreateSubdirectory("relaxkonos.d").FullName;
            var anchor = Path.Combine(parent.FullName, "managed.conf");
            var file = Path.Combine(directory, "owned.conf");
            var original = "# owned\nserver { listen 8080; server_name a.example; root /srv; }";
            await File.WriteAllTextAsync(entry, "http { include conf.d/*.conf; }");
            await File.WriteAllTextAsync(anchor, "include conf.d/relaxkonos.d/*.conf;");
            await File.WriteAllTextAsync(file, original);
            var reader = new NginxConfigurationReader(new NginxDirectorySource([sandbox.FullName]), TimeProvider.System);
            var expected = new Dictionary<string, string> { [file] = original };
            async Task<bool> Matches() => NginxWebServerManager.PublicationGraphMatches(
                await reader.ReadGraphAsync("instance", entry, default), directory, anchor, expected, false, default);
            TestAssert.Assert(await Matches(), "Reachable, byte-identical sites can be reviewed.");
            await File.AppendAllTextAsync(file, "\n# operator note");
            TestAssert.Assert(!await Matches(), "Preserve external edits even with a valid ownership marker.");
            await File.WriteAllTextAsync(file, original);
            var unknown = Path.Combine(directory, "other.conf");
            await File.WriteAllTextAsync(unknown, "server { listen 8000; }");
            TestAssert.Assert(!await Matches(), "An unmanaged file in the generated directory blocks a rewrite.");
            File.Delete(unknown);
            await File.WriteAllTextAsync(entry, "http { include conf.d/relaxkonos.d/*.conf; }");
            TestAssert.Assert(!await Matches(), "A disconnected anchor cannot authorize publication.");
            File.Delete(file);
            await File.WriteAllTextAsync(entry, "http { include conf.d/*.conf; }");
            TestAssert.Assert(!await Matches(), "A missing native site cannot be recreated from the record.");
            var request = new UpsertWebServerSiteRequest("owned", "site", [new("demo.example", 80)], "/srv");
            var intent = new NginxPublicationIntent(new string('a', 64), request, null, null);
            var key = new byte[32];
            var operation = Guid.NewGuid();
            NginxPublicationReview Sign(NginxPublicationIntent i, string id = "instance", long expires = 100) =>
                NginxPublicationApi.Sign(key, operation, id, i, "owned", "site", expires);
            var signed = Sign(intent);
            TestAssert.Assert(NginxPublicationApi.Valid(intent) && !NginxPublicationApi.Valid(intent with { WithdrawId = "owned" })
                && !NginxPublicationApi.Valid(intent with { ExpectedRevision = null })
                && signed != Sign(intent with { Definition = request with { GrantNginxReadAccess = true } })
                && signed != Sign(intent with { ExpectedRevision = new string('b', 64) })
                && signed.ReviewId != NginxPublicationApi.Sign(key, Guid.NewGuid(), "instance", intent, "owned", "site", 100).ReviewId
                && signed != Sign(intent, "other") && signed != Sign(intent, expires: 101),
                "Publication review binds the complete action, target, revision and expiry.");
            await PublicationRecoveryAsync(sandbox.FullName, signed);
            await TrackedPublicationAsync(sandbox.CreateSubdirectory("tracked").FullName, signed);
            await AcknowledgeKnownReloadAsync(sandbox.CreateSubdirectory("acknowledge").FullName, signed);
            key[0] = 1;
            TestAssert.Assert(signed != Sign(intent), "Changing login invalidates review.");
        }
        finally { sandbox.Delete(recursive: true); }
    }

    private static async Task PublicationRecoveryAsync(string root, NginxPublicationReview review)
    {
        var host = new TestHostEnvironment(root);
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:Provider"] = "memory" }).Build();
        var keys = new EphemeralDataProtectionProvider();
        WebServerOperationStore Open(IDataProtectionProvider? provider = null, TestResidentBackgroundLeases? leases = null) => new(host, new HostOperationJournal(host, config),
            NullLogger<WebServerOperationStore>.Instance, leases ?? new TestResidentBackgroundLeases(), publicationKeys: provider ?? keys);
        var ledger = Path.Combine(root, "data", "webserver-operations.json");
        var actor = new string('a', 64);
        var foreign = new string('b', 64);
        var id = review.OperationId;
        using (var store = Open())
        {
            await store.StartAsync(default);
            await store.BeginPublicationAsync("instance", actor, review, default);
            TestAssert.Assert(await store.GetAsync(id, actor, default) == null &&
                await store.PublicationAsync("instance", id, foreign, default) == null &&
                await store.PublicationAsync("other", id, actor, default) == null &&
                await store.PublicationAsync("instance", id, actor, default) is { Outcome: "inProgress" } &&
                !WebServerOperationStore.SettledForPurge(ledger, out _), "Only the initiating scope can see an admitted publication.");
            try
            {
                await store.AcknowledgePublicationAsync("instance", id, actor, _ => Task.CompletedTask, default);
                throw new InvalidOperationException("Acknowledged a running publication.");
            }
            catch (NginxWebServerManager.WebServerSiteConflictException) { }
            await store.StopAsync(default);
        }
        using (var store = Open())
        {
            await store.StartAsync(default);
            TestAssert.Assert(await store.PublicationAsync("instance", id, actor, default) is { Outcome: "unconfirmed" } &&
                await store.PendingPublicationAsync("instance", actor, default) == id &&
                await store.PendingPublicationAsync("instance", foreign, default) == null &&
                await store.HasPendingConfigurationBarrierAsync("instance", default) &&
                !await store.HasPendingConfigurationBarrierAsync("instance", default, observeOnly: true) &&
                await store.AcknowledgePublicationAsync("instance", id, foreign, _ => Task.CompletedTask, default) == null &&
                !WebServerOperationStore.SettledForPurge(ledger, out _), "Restart fences writes and purge while allowing readback.");
            for (var i = 0; i < 2; ++i)
                TestAssert.Assert(await store.AcknowledgePublicationAsync("instance", id, actor, _ => Task.CompletedTask, default) is { Outcome: "acknowledged" },
                    "Acknowledgement remains distinct from a successful write.");
            TestAssert.Assert(!await store.HasPendingConfigurationBarrierAsync("instance", default) &&
                await store.PendingPublicationAsync("instance", actor, default) == null, "Acknowledged barrier released.");
            try
            {
                await store.BeginPublicationAsync("instance", actor, review, default);
                throw new InvalidOperationException("Replayed an acknowledged publication.");
            }
            catch (NginxWebServerManager.WebServerSiteConflictException) { }
            var withdrawal = review with { Withdraw = true, OperationId = Guid.NewGuid() };
            await store.BeginPublicationAsync("instance", actor, withdrawal, default);
            await store.FinishPublicationAsync(withdrawal.OperationId, new(withdrawal.OperationId, "owned", null, true));
            TestAssert.Assert(await store.PublicationAsync("instance", withdrawal.OperationId, actor, default)
                is { Outcome: "committed", Withdrawn: true, UpdatedAt: null } && WebServerOperationStore.SettledForPurge(ledger, out _),
                "Terminal publications allow purge.");
            await store.StopAsync(default);
        }
        var removed = review with { Withdraw = true, OperationId = Guid.NewGuid() };
        var expected = new PublicationCheckpoint("owned", true, new string('b', 64),
            new string('c', 64), new string('d', 64), false, null);
        using (var store = Open())
        {
            await store.StartAsync(default);
            await store.BeginPublicationAsync("instance", actor, removed, default);
            await store.PreparePublicationAsync(removed.OperationId, expected, default);
            await store.StopAsync(default);
        }
        var sealedLedger = await File.ReadAllTextAsync(ledger);
        TestAssert.Assert(!sealedLedger.Contains("owned") && !sealedLedger.Contains(expected.Revision) &&
            !WebServerOperationStore.SettledForPurge(ledger, out _), "Pending metadata is protected and blocks purge.");
        var visits = 0;
        Task<NginxPublicationResult?> Inspect(string instance, Guid operation, bool withdraw,
            PublicationCheckpoint checkpoint, CancellationToken token)
        {
            visits++;
            TestAssert.Assert(instance == "instance" && operation == removed.OperationId && withdraw &&
                checkpoint == expected, "Recovery lost its original scope.");
            return Task.FromResult<NginxPublicationResult?>(new(operation, checkpoint.SiteId, null, true));
        }
        foreach (var wrongKey in new[] { true, false })
        {
            if (!wrongKey) await File.WriteAllTextAsync(ledger, sealedLedger.Replace(actor, foreign));
            using var store = Open(wrongKey ? new EphemeralDataProtectionProvider() : keys);
            await store.StartAsync(default);
            await store.RecoverPublicationsAsync(Inspect, default);
            TestAssert.Assert(visits == 0 && await store.HasPendingConfigurationBarrierAsync("instance", default),
                "Untrusted key or substituted actor started recovery.");
            await store.StopAsync(default);
        }
        async Task AssertClosed(WebServerOperationStore store)
        {
            try
            {
                await store.PendingPublicationAsync("instance", actor, default);
                throw new InvalidOperationException("Exposed state from a failed recovery.");
            }
            catch (ModuleUnavailableException) { }
        }
        var failedSave = new TestResidentBackgroundLeases();
        await File.WriteAllTextAsync(ledger, sealedLedger);
        using (var store = Open(leases: failedSave))
        {
            await store.StartAsync(default);
            var temporary = Directory.CreateDirectory(ledger + ".tmp");
            try
            {
                await store.RecoverPublicationsAsync((_, op, _, checkpoint, _) =>
                    Task.FromResult<NginxPublicationResult?>(new(op, checkpoint.SiteId, null, true)), default);
                await AssertClosed(store);
                await store.StopAsync(default);
                TestAssert.Assert(failedSave is { Active: 1, RecoveryRequired: 1 } &&
                    !WebServerOperationStore.SettledForPurge(ledger, out _),
                    "Failed publication receipt persistence must retain recovery ownership.");
            }
            finally { temporary.Delete(); }
        }
        // Reopen the actual ledger left by the failed write.
        using (var store = Open())
        {
            await store.StartAsync(default);
            await store.RecoverPublicationsAsync((_, op, _, _, _) =>
                Task.FromResult<NginxPublicationResult?>(new(op, "other", null, true)), default);
            TestAssert.Assert(await store.PendingPublicationAsync("instance", actor, default) == removed.OperationId,
                "An unrelated result retired the operation.");
            await store.RecoverPublicationsAsync(Inspect, default);
            await store.StopAsync(default);
        }
        using (var store = Open())
        {
            await store.StartAsync(default);
            await store.RecoverPublicationsAsync(Inspect, default);
            TestAssert.Assert(visits == 1 && await store.PublicationAsync("instance", removed.OperationId, actor, default)
                is { Outcome: "committed", Withdrawn: true, UpdatedAt: null } &&
                WebServerOperationStore.SettledForPurge(ledger, out _), "Expected one original withdrawal receipt.");
            await store.StopAsync(default);
        }
        Console.WriteLine("PASS sealed publication checkpoint rejected key, actor and result drift and committed once");
        var json = await File.ReadAllTextAsync(ledger);
        TestAssert.Assert(!json.Contains(review.ReviewId) && !json.Contains("owned") && !json.Contains("/srv"),
            "Ledger contains no signed command or site content.");
        await File.WriteAllTextAsync(ledger, json.Replace("committed", "unconfirmed"));
        TestAssert.Assert(!WebServerOperationStore.SettledForPurge(ledger, out _), "Contradictory receipts block purge.");
        var failedLoad = new TestResidentBackgroundLeases();
        using (var store = Open(leases: failedLoad))
        {
            await store.StartAsync(default);
            await store.RecoverPublicationsAsync(Inspect, default);
            await AssertClosed(store);
            await store.StopAsync(default);
            TestAssert.Assert(failedLoad is { Active: 1, Acquired: 1, RecoveryRequired: 1 } && visits == 1,
                "Invalid ledger must not acquire a second lease or inspect a site.");
        }
        Console.WriteLine("PASS bad ledger and failed publication receipt write isolated through stop with recovery ownership retained");
        var failedQuarantine = new TestResidentBackgroundLeases { RecoveryError = new IOException("refused") };
        using (var store = Open(leases: failedQuarantine))
        {
            await store.StartAsync(default);
            await AssertClosed(store);
            try
            {
                await store.StopAsync(default);
                throw new InvalidOperationException("Lost the failure to quarantine a broken ledger.");
            }
            catch (AggregateException error) when (error.InnerExceptions is [InvalidDataException, var failure]
                && failure == failedQuarantine.RecoveryError) { }
        }
        Console.WriteLine("PASS failed quarantine still reports both startup and recovery errors on stop");
    }

    private sealed class PublicationHelper(Guid id) : IPrivilegedOperationTransport
    {
        internal string Mode = "missing";
        internal int Retirements, Seals;
        internal bool? WindowsRunning;
        internal Guid? WindowsOperation;
        internal int WindowsQueries;
        internal readonly TaskCompletionSource FirstRetirement = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request, CancellationToken cancellationToken = default)
        {
            if (request.Operation == PrivilegedOperationKind.ManagedRuntime)
            {
                TestAssert.Assert(request.ManagedRuntime is { Runtime: ManagedRuntime.Nginx, Action: ManagedRuntimeAction.Status },
                    "Unexpected Windows command during acknowledgement.");
                if (request.ManagedRuntime?.NginxReloadId is { } reload)
                {
                    WindowsQueries++;
                    if (Mode == "timeout") throw new TaskCanceledException("Helper query timed out.");
                    TestAssert.Assert(reload == WindowsOperation, "Wrong managed reload proof requested.");
                    return Task.FromResult(new PrivilegedOperationResult(Mode != "error", NginxRunning: Mode != "stopped",
                        NginxReloadReceipt: Mode == "missing" ? null : new(Mode == "foreign" ? Guid.NewGuid() : reload, Mode != "failed")));
                }
                return Task.FromResult(new PrivilegedOperationResult(WindowsRunning.HasValue, NginxRunning: WindowsRunning));
            }
            if (request.Operation == PrivilegedOperationKind.NginxServiceIdle)
                return Task.FromResult(new PrivilegedOperationResult(Mode != "busy"));
            TestAssert.Assert(request.OperationId == id, "Wrong publication receipt requested.");
            if (request.Operation == PrivilegedOperationKind.NginxSealPublicationReload)
            {
                TestAssert.Assert(request == new PrivilegedOperationRequest(PrivilegedOperationKind.NginxSealPublicationReload,
                    OperationId: id), "Only the original operation identity may be sealed.");
                Seals++;
                if (Mode == "busy") return Task.FromResult(new PrivilegedOperationResult(false));
                if (Mode == "missing") return Task.FromResult(new PrivilegedOperationResult(true));
            }
            if (request.Operation is PrivilegedOperationKind.NginxReloadReceipt or PrivilegedOperationKind.NginxSealPublicationReload)
                return Task.FromResult(Mode == "missing" ? new PrivilegedOperationResult(false)
                    : new PrivilegedOperationResult(true, NginxReloadReceipt: new(Mode == "foreign" ? Guid.NewGuid() : id,
                        Mode != "failed")));
            TestAssert.Assert(request.Operation == PrivilegedOperationKind.NginxRetireReloadReceipt,
                "Recovery dispatched a new command.");
            var retired = Interlocked.Increment(ref Retirements) > 1;
            FirstRetirement.TrySetResult();
            return Task.FromResult(new PrivilegedOperationResult(retired));
        }
    }

    private static async Task AcknowledgeKnownReloadAsync(string root, NginxPublicationReview review)
    {
        var host = new TestHostEnvironment(root);
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:Provider"] = "memory" }).Build();
        var keys = new EphemeralDataProtectionProvider();
        var actor = new string('a', 64);
        var id = review.OperationId;
        var helper = new PublicationHelper(id) { Mode = "failed" };
        var leases = new TestResidentBackgroundLeases();
        WebServerOperationStore Open() => new(host, new HostOperationJournal(host, config),
            NullLogger<WebServerOperationStore>.Instance, leases, new PrivilegedNginxOperations(helper), publicationKeys: keys);
        var ledger = Path.Combine(root, "data", "webserver-operations.json");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var checks = 0;
        Task Revalidate(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            checks++;
            return Task.CompletedTask;
        }
        using (var store = Open())
        {
            await store.StartAsync(default);
            await store.BeginPublicationAsync("instance", actor, review, default);
            await store.PreparePublicationAsync(id, new("owned", false, null, new string('c', 64),
                new string('d', 64), true, null), default);
            await store.FinishPublicationAsync(id, null);
            var acknowledged = await store.AcknowledgePublicationAsync("instance", id, actor, Revalidate, deadline.Token);
            await helper.FirstRetirement.Task.WaitAsync(deadline.Token);
            TestAssert.Assert(acknowledged is { Outcome: "acknowledged", UpdatedAt: null } &&
                checks == 1 && helper.Seals == 1 && !WebServerOperationStore.SettledForPurge(ledger, out _),
                "A known failed reload was promoted to success or allowed premature purge.");
            await store.StopAsync(deadline.Token);
        }
        using (var store = Open())
        {
            await store.StartAsync(default);
            while (Volatile.Read(ref leases.Active) != 0) await Task.Delay(10, deadline.Token);
            TestAssert.Assert(await store.AcknowledgePublicationAsync("instance", id, actor, Revalidate, deadline.Token)
                is { Outcome: "acknowledged", UpdatedAt: null } && helper.Retirements == 2 &&
                checks == 1 && helper.Seals == 1 && WebServerOperationStore.SettledForPurge(ledger, out _),
                "Repeated acknowledgement ran native sealing again or failed to retire the terminal receipt.");
            await store.StopAsync(deadline.Token);
        }
        Console.WriteLine("PASS acknowledged failed reload blocks purge until retirement and stays acknowledged after restart");
    }

    private static async Task TrackedPublicationAsync(string root, NginxPublicationReview signed)
    {
        var host = new TestHostEnvironment(root);
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Storage:Provider"] = "memory" }).Build();
        var keys = new EphemeralDataProtectionProvider();
        var actor = new string('a', 64);
        var review = signed with { Withdraw = true };
        var id = review.OperationId;
        var helper = new PublicationHelper(id);
        var leases = new TestResidentBackgroundLeases();
        WebServerOperationStore Open() => new(host, new HostOperationJournal(host, config),
            NullLogger<WebServerOperationStore>.Instance, leases, new PrivilegedNginxOperations(helper), publicationKeys: keys);
        var ledger = Path.Combine(root, "data", "webserver-operations.json");
        using (var store = Open())
        {
            await store.StartAsync(default);
            var before = new PublicationCheckpoint("owned", false, new string('a', 64), new string('b', 64),
                new string('c', 64), false, new string('d', 64), new(null));
            var after = before with { Undo = null, TrackedReload = true, Revision = new string('e', 64) };
            async Task Reject(PublicationCheckpoint next)
            {
                try
                {
                    await store.PreparePublicationAsync(id, next, default);
                    throw new InvalidOperationException("Invalid publication phase accepted.");
                }
                catch (InvalidDataException) { }
            }
            var dispatch = after with { TrackedReload = false, WindowsReloadPending = true };
            foreach (var seal in new[] { false, true })
            {
                var windows = review with { OperationId = Guid.NewGuid() };
                var op = windows.OperationId;
                await store.BeginPublicationAsync("instance", actor, windows, default);
                await store.PreparePublicationAsync(op, before, default);
                await store.PreparePublicationAsync(op, dispatch, default);
                var confirmed = dispatch with { WindowsReloadPending = false };
                foreach (var invalid in new[] { before, dispatch, after, confirmed with { Revision = before.Revision } })
                {
                    try
                    {
                        await store.PreparePublicationAsync(op, invalid, default);
                        throw new InvalidOperationException("Replaced an unresolved Windows reload.");
                    }
                    catch (InvalidDataException) { }
                }
                if (seal) await store.PreparePublicationAsync(op, confirmed, default);
                helper.WindowsOperation = op;
                await store.FinishPublicationAsync(op, new(op, "owned", null, true));
                await store.RecoverPublicationsAsync((_, _, _, _, _) =>
                    throw new InvalidOperationException("Inferred Windows reload success."), default);
                var proof = await store.PublicationAsync("instance", op, actor, default);
                TestAssert.Assert(proof?.Outcome == (seal ? "committed" : "unconfirmed"),
                    "A Windows reload must seal the identical graph before publication.");
                if (!seal)
                {
                    var checks = 0;
                    Task Check(CancellationToken _) { checks++; return Task.CompletedTask; }
                    foreach (var state in new bool?[] { true, null })
                    {
                        helper.WindowsRunning = state;
                        try
                        {
                            await store.AcknowledgePublicationAsync("instance", op, actor, Check, default);
                            throw new InvalidOperationException("Acknowledged a reload without proof of stop.");
                        }
                        catch (NginxWebServerManager.WebServerSiteConflictException) { }
                    }
                    helper.WindowsRunning = false;
                    var acknowledged = await store.AcknowledgePublicationAsync("instance", op, actor, Check, default);
                    TestAssert.Assert(checks == 1 && acknowledged?.Outcome == "acknowledged",
                        "Expected fresh authorization after the Helper confirmed stop.");
                    Console.WriteLine("PASS ambiguous Windows reload requires verified stop and renewed graph and authority checks");
                }
            }
            Console.WriteLine("PASS unresolved Windows reload blocks rollback and metadata recovery until the exact graph is sealed");
            if (OperatingSystem.IsWindows())
            {
                var tracked = review with { OperationId = Guid.NewGuid() };
                var op = tracked.OperationId;
                helper.WindowsOperation = op;
                await store.BeginPublicationAsync("instance", actor, tracked, default);
                await store.PreparePublicationAsync(op, before, default);
                await store.PreparePublicationAsync(op, dispatch, default);
                await store.FinishPublicationAsync(op, null);
                var inspected = 0;
                var queries = helper.WindowsQueries;
                foreach (var mode in new[] { "missing", "foreign", "failed", "stopped", "error", "drift", "replaced", "late-timeout", "match" })
                {
                    helper.Mode = mode;
                    await store.RecoverPublicationsAsync((_, requested, withdrawn, proof, _) =>
                    {
                        inspected++;
                        TestAssert.Assert(requested == op && withdrawn && proof == (dispatch with { WindowsReloadPending = false }),
                            "Only the exact Windows graph may be recovered.");
                        if (mode == "replaced") helper.Mode = "missing";
                        if (mode == "late-timeout") helper.Mode = "timeout";
                        return Task.FromResult<NginxPublicationResult?>(mode == "drift" ? null : new(op, "owned", null, true));
                    }, default);
                    TestAssert.Assert((await store.PublicationAsync("instance", op, actor, default))?.Outcome ==
                        (mode == "match" ? "committed" : "unconfirmed"), "Missing reload evidence must keep the barrier.");
                }
                TestAssert.Assert(helper.WindowsQueries == queries + 12 && inspected == 4 && helper.Retirements == 0,
                    "Only positive Windows evidence may trigger graph recovery without systemd retirement.");
                helper.Mode = "missing";
                Console.WriteLine("PASS Windows publication recovery rechecks reload proof after graph recovery, rejects worker replacement and timeout, retries without reload");
            }
            var abandoned = review with { OperationId = Guid.NewGuid() };
            await store.BeginPublicationAsync("instance", actor, abandoned, default);
            await store.PreparePublicationAsync(abandoned.OperationId, before, default);
            await store.FinishPublicationAsync(abandoned.OperationId, new(abandoned.OperationId, "owned", null, true));
            TestAssert.Assert(await store.PendingPublicationAsync("instance", actor, default) == abandoned.OperationId,
                "A rollback checkpoint cannot prove a successful withdrawal.");
            await store.RecoverPublicationsAsync((_, op, _, proof, _) =>
                Task.FromResult<NginxPublicationResult?>(new(op, proof.SiteId, null, true)), default);
            TestAssert.Assert(await store.AcknowledgePublicationAsync("instance", abandoned.OperationId, actor, _ => Task.CompletedTask, default)
                is { Outcome: "acknowledged" }, "A restored pre-reload file still needs explicit acknowledgement.");
            await store.BeginPublicationAsync("instance", actor, review, default);
            await Reject(dispatch);
            await Reject(before with { TrackedReload = true });
            await Reject(before with { Undo = new("unexpected") });
            await store.PreparePublicationAsync(id, before, default);
            await Reject(before);
            await Reject(after with { SiteId = "other" });
            await Reject(after with { Candidate = new string('0', 64) });
            await Reject(after with { PreviousConfig = null });
            await store.PreparePublicationAsync(id, after, default);
            await Reject(before);
            await Reject(after);
            await store.StopAsync(default);
            Console.WriteLine("PASS pre-reload proof cannot commit, change file identities or replace a dispatched checkpoint");
        }
        var visits = 0;
        Task<NginxPublicationResult?> Inspect(string instance, Guid op, bool withdraw, PublicationCheckpoint checkpoint,
            CancellationToken ct)
        {
            visits++;
            return Task.FromResult<NginxPublicationResult?>(new(op, checkpoint.SiteId, null, true));
        }
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using (var store = Open())
        {
            await store.StartAsync(default);
            foreach (var mode in new[] { "missing", "foreign", "failed", "busy" })
            {
                helper.Mode = mode;
                await store.RecoverPublicationsAsync(Inspect, deadline.Token);
                TestAssert.Assert(visits == 0 && helper.Retirements == 0 &&
                    await store.PendingPublicationAsync("instance", actor, default) == id,
                    "Insufficient native evidence admitted metadata recovery.");
            }
            Task<NginxPublicationReceipt?> Acknowledge(string subject, Func<CancellationToken, Task> validate) =>
                store.AcknowledgePublicationAsync("instance", id, subject, validate, deadline.Token);
            TestAssert.Assert(await Acknowledge(new string('b', 64), _ => Task.CompletedTask) == null &&
                helper.Seals == 0, "A foreign actor reached the native seal.");
            foreach (var mode in new[] { "busy", "foreign" })
            {
                helper.Mode = mode;
                try
                {
                    await Acknowledge(actor, _ => Task.CompletedTask);
                    throw new InvalidOperationException("Invalid native seal accepted.");
                }
                catch (NginxWebServerManager.WebServerSiteConflictException) { }
            }
            helper.Mode = "missing";
            try
            {
                await Acknowledge(actor, async ct =>
                {
                    TestAssert.Assert(await store.PendingPublicationAsync("instance", actor, ct) == id,
                        "Recovery was released before the final authorization check.");
                    throw new UnauthorizedAccessException();
                });
                throw new InvalidOperationException("Lost authorization acknowledged a publication.");
            }
            catch (UnauthorizedAccessException) { }
            TestAssert.Assert(helper.Seals == 3 && !WebServerOperationStore.SettledForPurge(ledger, out _) &&
                await store.PendingPublicationAsync("instance", actor, default) == id, "Lost authorization released purge.");
            Console.WriteLine("PASS publication seal rejects wrong actor, busy Helper, unrelated ID and post-seal authorization loss");
            helper.Mode = "success";
            await store.RecoverPublicationsAsync(Inspect, deadline.Token);
            await helper.FirstRetirement.Task.WaitAsync(deadline.Token);
            TestAssert.Assert(visits == 1 && !WebServerOperationStore.SettledForPurge(ledger, out _) &&
                await store.PublicationAsync("instance", id, actor, default) is { Outcome: "committed" },
                "The public receipt must precede retirement and purge must wait.");
            await store.StopAsync(deadline.Token);
        }
        using (var store = Open())
        {
            await store.StartAsync(default);
            await store.RecoverPublicationsAsync(Inspect, deadline.Token);
            while (Volatile.Read(ref leases.Active) != 0) await Task.Delay(10, deadline.Token);
            TestAssert.Assert(visits == 1 && helper.Retirements == 2 &&
                WebServerOperationStore.SettledForPurge(ledger, out _) &&
                await store.PublicationAsync("instance", id, actor, default) is { Outcome: "committed" },
                "Restart must retire the original receipt without repeating recovery.");
            await store.StopAsync(deadline.Token);
        }
        Console.WriteLine("PASS reload evidence required, public receipt survives retirement failure, purge waits for restart cleanup");
    }
}
