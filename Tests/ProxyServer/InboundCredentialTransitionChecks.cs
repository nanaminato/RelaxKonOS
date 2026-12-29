using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.ProxyServer;
using RelaxKonOS.Server.ProxyServer;

internal static class InboundCredentialTransitionChecks
{
    internal static async Task RunAsync(string root)
    {
        static void Require(bool ok) { if (!ok) throw new InvalidOperationException("Inbound credential transition failed."); }
        var paths = new Paths(Path.Combine(root, "credential-handoff"));
        var keys = new EphemeralDataProtectionProvider();
        var instance = Guid.NewGuid();
        var store = new ProxyServerStore(paths, keys, instance);
        // A partial restore can leave only one sealed handoff file behind.
        // Do not treat it as a new installation or discard it on the first write.
        var orphanPaths = new Paths(Path.Combine(root, "orphaned-inbound"));
        var orphanStore = new ProxyServerStore(orphanPaths, keys, instance);
        var ledger = InboundRecordTransition.Ledger(orphanPaths);
        var authority = Path.Combine(ProxyServerStore.AuthorityDirectory(orphanPaths), "proxy-server.head");
        foreach (var orphan in new[] { ledger + ".uninstall", authority + ".uninstall", ledger + ".expiry", ledger + ".expiry.new" })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(orphan)!);
            await File.WriteAllTextAsync(orphan, "kept");
            async Task Reject(Func<Task> attempt)
            {
                try { await attempt(); throw new Exception("Accepted an orphaned inbound generation."); }
                catch (InvalidDataException error) when (ProxyServerStore.RequiresRecovery(error)) { }
                Require(await File.ReadAllTextAsync(orphan) == "kept" && !File.Exists(ledger) && !File.Exists(authority));
            }
            await Reject(() => orphanStore.ReadAsync(default));
            await Reject(() => orphanStore.ReadExpiryScheduleAsync(default));
            await Reject(() => orphanStore.WriteAsync(ProxyServerState.Empty, default));
            File.Delete(orphan);
        }
        Require(!ProxyServerStore.HasPublicationFiles(orphanPaths));
        Console.WriteLine("PASS orphaned inbound handoff and expiry files require recovery on read, scheduling and write.");
        var target = new StoredCredential(Guid.NewGuid(), Guid.NewGuid(), "disabled", [Guid.NewGuid()], "private-alpha", false, null);
        var other = target with { Id = Guid.NewGuid(), Name = "active", Value = "private-beta", Enabled = true };
        var publication = new ProxyServerMaterial(new(1, []), [new(target.Id, target.InboundIds, target.Value)], []);
        var subscription = new StoredSubscription(Guid.NewGuid(), target.Id, "opaque", ["uri"], DateTimeOffset.UtcNow, null, true);
        var state = ProxyServerState.Empty with { Credentials = [target, other], Subscriptions = [subscription] };
        async Task<InboundRecordTransition.Pending?> Prepare(ProxyServerState snapshot)
        {
            await store.Gate.WaitAsync();
            try
            {
                await store.WriteAsync(snapshot, default);
                var review = ProxyServerService.RemovalRevision(snapshot, snapshot.Credentials[0], snapshot.Subscriptions);
                return await InboundRecordTransition.PrepareAsync(store, InboundRecordKind.Credential, target.Id, review, default);
            }
            finally { store.Gate.Release(); }
        }
        foreach (var blocked in new[]
        {
            state with { Credentials = [target with { Enabled = true }, other] },
            state with { Credentials = [target, target] },
            state with { Credentials = [target, other with { Value = target.Value }] },
            state with { Published = publication }, state with { PreviousPublished = publication },
            state with { PendingPublication = publication }, state with { PendingQueuedPublication = true },
            state with { Subscriptions = [subscription with { Revoked = false }] }
        }) Require(await Prepare(blocked) == null);

        // Give the two record kinds the same ID to catch cross-kind mistakes.
        var principal = new StoredPrincipal(target.Id, "spare", "linked");
        var sibling = new StoredPrincipal(target.PrincipalId, "in use", null);
        var directory = state with { Principals = [principal, sibling] };
        var revision = ProxyServerService.PrincipalRevision(principal, []);
        async Task<InboundRecordTransition.Pending?> Select(ProxyServerState candidate, InboundRecordKind kind)
        {
            await store.Gate.WaitAsync();
            try
            {
                await store.WriteAsync(candidate, default);
                return await InboundRecordTransition.PrepareAsync(store, kind, principal.Id, revision, default);
            }
            finally { store.Gate.Release(); }
        }
        foreach (var blocked in new[]
        {
            directory with { Principals = [principal, principal] },
            directory with { Principals = [principal with { RelaxKonOSUserId = null }] },
            directory with { Principals = [principal with { DisplayName = "renamed" }] },
            directory with { Credentials = [target with { PrincipalId = principal.Id }] },
            directory with { PendingRollback = true },
            directory with { PendingPublication = publication }
        }) Require(await Select(blocked, InboundRecordKind.Principal) == null);
        Require(await Select(directory, InboundRecordKind.Credential) == null);
        Require(await Select(directory, (InboundRecordKind)0) == null);
        var unused = await Select(directory, InboundRecordKind.Principal) ?? throw new InvalidOperationException();
        Require(await unused.SealAsync(default) && unused.Selection.Commit(paths, () => true, () => { }, default));
        Require(await store.MatchesAsync(directory with { Principals = [sibling] }, default));
        Console.WriteLine("PASS unused principal handoff retains sibling, credential with matching ID and subscription.");

        var draft = new ProxyServerInbound(Guid.NewGuid(), "Retired", ProxyServerProtocol.VlessReality,
            "127.0.0.1", 25443, "retired.example.com", 443, "www.example.com",
            HandshakeHost: "www.example.com", Enabled: false);
        var keep = draft with { Id = target.InboundIds[0], ListenPort = 25444, Name = "Keep", Enabled = true };
        var key = new ProxyServerRealityKey(draft.Id, "private-draft", "public-draft", "1a");
        var keepKey = new ProxyServerRealityKey(keep.Id, "private-keep", "public-keep", "2b");
        var config = new ProxyServerConfiguration(6, [draft, keep], "https://subs.example.com");
        var drafts = state with { Configuration = config, Keys = [key, keepKey] };
        var select = InboundRecordTransition.EligibleDraft(drafts, draft.Id) ?? throw new InvalidOperationException();
        Require(select.RemovesKey && select.Inbound == draft && select.Revision.Length == 64);
        foreach (var blocked in new[]
        {
            drafts with { Credentials = [target with { InboundIds = [draft.Id] }] },
            drafts with { Configuration = config with { Inbounds = [draft with { Enabled = true }] } },
            drafts with { Configuration = config with { Inbounds = [draft, draft] } },
            drafts with { Configuration = config with { Revision = long.MaxValue } },
            drafts with { Keys = [keepKey] }, drafts with { Keys = [key, key] },
            drafts with { Keys = [key, keepKey with { PrivateKey = key.PrivateKey }] },
            drafts with { Published = publication with { Configuration = config } },
            drafts with { PreviousPublished = publication with { Keys = [key] } },
            drafts with { Published = publication with { Credentials = [new(target.Id, [draft.Id], target.Value)] } },
            drafts with { PreviousPublished = publication with { Certificates = [new(draft.Id, "pem", "key", "version")] } },
            drafts with { PendingPublication = publication }
        }) Require(InboundRecordTransition.EligibleDraft(blocked, draft.Id) == null);
        await store.WriteAsync(drafts with { Keys = [key with { PrivateKey = "replacement" }, keepKey] }, default);
        Require(await InboundRecordTransition.PrepareAsync(store, InboundRecordKind.Draft, draft.Id, select.Revision, default) == null);
        await store.WriteAsync(drafts, default);
        var removal = await InboundRecordTransition.PrepareAsync(store, InboundRecordKind.Draft, draft.Id, select.Revision, default)
            ?? throw new InvalidOperationException();
        Require(await removal.SealAsync(default) && removal.Selection.Commit(paths, () => true, () => { }, default));
        Require(await store.MatchesAsync(drafts with
        {
            Configuration = config with { Revision = 7, Inbounds = [keep] }, Keys = [keepKey]
        }, default));
        Console.WriteLine("PASS disabled inbound draft and owned key, stale key, references, revisions and sibling isolation.");

        var pending = await Prepare(state) ?? throw new InvalidOperationException();
        Require(await store.MatchesAsync(state, default));
        Require(!File.Exists(InboundRecordTransition.Ledger(paths) + ".uninstall"));
        await store.WriteAsync(state, default);
        Require(!await pending.SealAsync(default)); // Even identical content re-encrypted invalidates an approval.
        pending = await Prepare(state) ?? throw new InvalidOperationException();
        Require(await pending.SealAsync(default));
        Require(await store.MatchesAsync(state, default));
        var prepared = InboundRecordTransition.Ledger(paths) + ".uninstall";
        var original = await File.ReadAllBytesAsync(prepared);
        Require(!System.Text.Encoding.UTF8.GetString(original).Contains("private-", StringComparison.Ordinal));
        await File.WriteAllBytesAsync(prepared, [1, 2, 3]);
        var change = pending.Selection;
        var started = false;
        bool Execute(Func<bool> valid) => change.Commit(paths, valid, () => started = true, default);
        Require(!Execute(() => true) && !started && await store.MatchesAsync(state, default));
        await File.WriteAllBytesAsync(prepared, original);
        var checks = 0;
        Require(!Execute(() => ++checks == 1) && !started && await store.MatchesAsync(state, default));
        Require(Execute(() => true) && started);
        var reopened = new ProxyServerStore(paths, keys, instance);
        Require(await reopened.MatchesAsync(state with { Credentials = [other] }, default));
        Require(!File.Exists(prepared) && !Execute(() => true));
        Require(await reopened.ReadExpiryScheduleAsync(default) == default);
        // A host loss between the head commit and ledger promotion must restore
        // only the sealed candidate. The previous ledger remains on disk here.
        pending = await Prepare(state) ?? throw new InvalidOperationException();
        Require(await pending.SealAsync(default));
        var path = InboundRecordTransition.Ledger(paths);
        var head = Path.Combine(ProxyServerStore.AuthorityDirectory(paths), "proxy-server.head");
        File.Move(prepared, path + ".staged");
        File.Move(head + ".uninstall", head, true);
        Require(await reopened.MatchesAsync(state with { Credentials = [other] }, default));
        Require(!File.Exists(path + ".staged"));
        Console.WriteLine("PASS inbound credential handoff: references, stale approval, tampering, late cancellation, isolated encrypted commit and replay.");
    }
}
