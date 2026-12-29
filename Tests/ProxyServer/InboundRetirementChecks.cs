using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.ProxyServer;
using RelaxKonOS.Server.ProxyServer;

internal static class InboundRetirementChecks
{
    internal static async Task RunAsync(string root)
    {
        static void Check(bool ok) { if (!ok) throw new Exception("Unexpected inbound retirement result."); }
        static async Task Refuse(Func<Task> action)
        {
            try { await action(); throw new Exception("Unsafe retirement accepted."); }
            catch (Exception e) when (e is InvalidDataException or IOException or CryptographicException) { }
        }
        var paths = new Paths(Path.Combine(root, "retirement", "state"));
        var keys = new EphemeralDataProtectionProvider();
        var instance = Guid.NewGuid();
        ProxyServerStore Open() => new(paths, keys, instance);
        var store = Open();
        var archive = ProxyServerStore.Archive(paths);
        var seal = ProxyServerStore.Seal(paths);
        var ledger = InboundRecordTransition.Ledger(paths);
        var head = Path.Combine(ProxyServerStore.AuthorityDirectory(paths), "proxy-server.head");
        var index = ledger + ".expiry";
        var journal = ledger + ".retiring";
        var id = Guid.NewGuid();
        var plan = new ProxyServerStore.RetirementOwner($"uplan-{id:N}", Guid.NewGuid(), Guid.NewGuid());
        var empty = ProxyServerState.Empty with { Configuration = new(17, []) };
        empty.Receipts.Add("original-operation", new("sensitive-replay-fingerprint", id, DateTimeOffset.UtcNow));
        empty.Receipts.Add("issued-subscription", new("issuance", Guid.Empty, DateTimeOffset.UtcNow, id));
        Check(await store.ReviewEmptyAsync(default) == null);
        var material = new ProxyServerMaterial(new(1, []), [], []);
        foreach (var state in new[]
        {
            empty with { Principals = [new(id, "one", null)] },
            empty with { Credentials = [new(id, id, "disabled", [id], "test", false, null)] },
            empty with { Keys = [new(id, "private", "public", "01")] },
            empty with { Subscriptions = [new(id, id, "hash", ["uri"], DateTimeOffset.UtcNow, null, true)] },
            empty with { Configuration = new(1, [], "https://subs.example.com") },
            empty with { Configuration = new(long.MaxValue, []) },
            empty with { Configuration = new(1, [new(id, "off", ProxyServerProtocol.Trojan, "127.0.0.1", 443,
                "test.example.com", 443, "test.example.com", Enabled: false)]) },
            empty with { Published = material }, empty with { PreviousPublished = material },
            empty with { PendingPublication = material }, empty with { PendingPublicationOperationId = id },
            empty with { PendingQueuedPublication = true }, empty with { PendingRollback = true },
            empty with { PendingPreviousHash = "pending" },
            empty with { QueuedPublicationCompletions = new() { [id] = ProxyServerPublicationOutcome.InFlight } },
            empty with { QueuedPublicationCompletions = new() { [id] = (ProxyServerPublicationOutcome)999 } },
            empty with { QueuedPublicationCompletions = new() { [Guid.NewGuid()] = ProxyServerPublicationOutcome.Rejected } },
            empty with { QueuedPublicationCompletions = new() { [Guid.Empty] = ProxyServerPublicationOutcome.Committed } },
            empty with { QueuedPublicationCompletions = null! },
            empty with { Receipts = new() { ["unsettled"] = new("receipt", Guid.Empty, DateTimeOffset.UtcNow) } }
        })
        {
            await store.WriteAsync(state, default);
            Check(await store.ReviewEmptyAsync(default) == null && !File.Exists(archive));
        }
        await store.WriteAsync(empty, default);
        var old = await store.ReviewEmptyAsync(default) ?? throw new Exception();
        await store.WriteAsync(empty, default);
        Check(!await store.RetireAsync(old, plan, default));
        foreach (var orphan in new[] { index + ".new", head + ".uninstall", ledger + ".uninstall", ledger + ".staged",
            ledger + ".staged.new", head + ".new", Path.Combine(paths.GetStateDirectory(), "proxy-operations.json.new") })
        {
            File.WriteAllText(orphan, "pending");
            await Refuse(() => store.ReviewEmptyAsync(default));
            Check(File.ReadAllText(orphan) == "pending");
            File.Delete(orphan);
        }
        var originalIndex = File.ReadAllBytes(index);
        File.WriteAllText(index, "unknown");
        Check(await store.ReviewEmptyAsync(default) == null && File.ReadAllText(index) == "unknown");
        File.WriteAllBytes(index, originalIndex);
        var offer = await store.ReviewEmptyAsync(default) ?? throw new Exception();
        Check(offer.Revision == 17 && offer.Count == 2);
        var oldLedger = File.ReadAllBytes(ledger);
        var oldHead = File.ReadAllBytes(head);
        Check(await store.RetireAsync(offer, plan, default));
        Check(!File.Exists(ledger) && !File.Exists(index) && !File.Exists(head) && !File.Exists(journal));
        var bytes = File.ReadAllBytes(archive);
        var digest = File.ReadAllBytes(seal);
        Check(!System.Text.Encoding.UTF8.GetString(bytes).Contains("sensitive-replay-fingerprint") &&
            digest.SequenceEqual(SHA256.HashData(bytes)));
        Check(InboundRecordTransition.Generation(paths).Length == 64);
        var reopened = Open();
        var restored = empty with { Configuration = new(18, []) };
        Check(await reopened.RetirementReceiptAsync(plan, default) == new InboundRetirementReceipt(plan.PlanId, 18, 2));
        Check(await reopened.RetirementReceiptAsync(plan with { UserId = Guid.NewGuid() }, default) == null &&
            await reopened.RetirementReceiptAsync(plan with { WorkspaceId = Guid.NewGuid() }, default) == null &&
            await reopened.RetirementReceiptAsync(plan with { PlanId = "another" }, default) == null);
        Check(await reopened.MatchesAsync(restored, default) && await reopened.ReadExpiryScheduleAsync(default) == default);
        Check(await reopened.ReviewEmptyAsync(default) == null && !await reopened.RetireAsync(offer, plan, default));
        await Refuse(() => new ProxyServerStore(paths, keys, Guid.NewGuid()).ReadAsync(default));
        await Refuse(() => new ProxyServerStore(paths, new EphemeralDataProtectionProvider(), instance).ReadAsync(default));
        await Refuse(() => reopened.WriteAsync(empty, default));
        await Refuse(() => reopened.WriteAsync(restored with { Receipts = [] }, default));
        File.WriteAllBytes(ledger, oldLedger);
        await Refuse(() => reopened.ReadAsync(default));
        File.WriteAllBytes(head, oldHead);
        await Refuse(() => reopened.ReadAsync(default));
        File.Delete(head);
        File.Delete(ledger);
        File.Delete(seal);
        await Refuse(() => reopened.ReadAsync(default));
        File.WriteAllBytes(seal, digest);
        File.Delete(archive);
        await Refuse(() => reopened.WriteAsync(empty, default));
        File.WriteAllBytes(archive, [1, 2, 3]);
        await Refuse(() => reopened.ReadExpiryScheduleAsync(default));
        File.WriteAllBytes(archive, bytes);
        Check(await reopened.MatchesAsync(restored, default));
        var next = restored with { Principals = [new(id, "new user", null)] };
        await reopened.WriteAsync(next, default);
        Check(await Open().MatchesAsync(next, default) && !File.Exists(archive) && !File.Exists(seal));
        // Simulate a crash after reactivation, before and between the two metadata deletes.
        foreach (var both in new[] { true, false })
        {
            File.WriteAllBytes(archive, bytes);
            if (both) File.WriteAllBytes(seal, digest);
            Check(await Open().MatchesAsync(next, default) && !File.Exists(archive) && !File.Exists(seal));
        }
        Console.WriteLine("PASS empty inbound retirement preserves operation and issuance receipts, rejects stale, missing and foreign state and reactivates safely.");

        foreach (var stage in Enumerable.Range(0, 5))
        {
            await store.WriteAsync(empty, default);
            var current = await store.ReviewEmptyAsync(default) ?? throw new Exception();
            Check(await store.BeginRetirementAsync(current, plan, default));
            if (stage >= 1) File.WriteAllBytes(seal, SHA256.HashData(File.ReadAllBytes(journal)));
            if (stage >= 2) File.Delete(index);
            if (stage >= 3) File.Delete(ledger);
            if (stage >= 4) File.Delete(head);
            Check(await Open().MatchesAsync(restored, default) && File.Exists(archive) &&
                !File.Exists(head) && !File.Exists(ledger) && !File.Exists(index) && !File.Exists(journal));
            await store.WriteAsync(restored, default);
        }
        foreach (var outcome in new[] { ProxyServerPublicationOutcome.Committed,
            ProxyServerPublicationOutcome.Compensated, ProxyServerPublicationOutcome.Rejected })
        {
            var settled = empty with { QueuedPublicationCompletions = new() { [id] = outcome } };
            await store.WriteAsync(settled, default);
            var review = await store.ReviewEmptyAsync(default) ?? throw new Exception();
            Check(review.Count == 2 && await store.BeginRetirementAsync(review, plan, default));
            var expected = settled with { Configuration = new(18, []) };
            Check(await Open().MatchesAsync(expected, default) && !File.Exists(ledger));
            await Refuse(() => Open().WriteAsync(restored, default));
            var changed = outcome == ProxyServerPublicationOutcome.Committed
                ? ProxyServerPublicationOutcome.Rejected : ProxyServerPublicationOutcome.Committed;
            await Refuse(() => Open().WriteAsync(restored with
                { QueuedPublicationCompletions = new() { [id] = changed } }, default));
            Check(await Open().MatchesAsync(expected, default) && !File.Exists(ledger));
            await store.WriteAsync(expected, default);
            Check(await Open().MatchesAsync(expected, default) && !File.Exists(archive) && !File.Exists(seal));
        }
        Console.WriteLine("PASS terminal publication outcomes survive retirement and reactivation without new receipts, loss or substitution.");
        var claim = new ProxyExpiryClaim(Guid.NewGuid(), ProxyExpiryClaim.Worker, Guid.NewGuid(),
            ProxyExpiryClaim.Core, Guid.NewGuid()) { Outcome = ProxyServerPublicationOutcome.Committed };
        foreach (var invalid in new[] {
            claim with { Outcome = ProxyServerPublicationOutcome.InFlight },
            claim with { Outcome = (ProxyServerPublicationOutcome)99 },
            claim with { TaskId = Guid.Empty }, claim with { OperationId = Guid.Empty },
            claim with { ExecutorId = "unknown" }, claim with { PreviousExecutorId = "unknown" },
            claim with { PreviousOperationId = null }, claim with { PreviousExecutorId = null },
            claim with { PreviousOperationId = Guid.Empty }, claim with { PreviousOperationId = claim.OperationId }
        })
        {
            await store.WriteAsync(empty with { LastExpiryClaim = invalid }, default);
            Check(await store.ReviewEmptyAsync(default) == null && !File.Exists(archive));
        }
        foreach (var terminal in new[] { claim,
            claim with { PreviousExecutorId = null, PreviousOperationId = null, Outcome = ProxyServerPublicationOutcome.Compensated },
            claim with { ExecutorId = ProxyExpiryClaim.Core, Outcome = ProxyServerPublicationOutcome.Rejected } })
        {
            await store.WriteAsync(empty with { LastExpiryClaim = terminal }, default);
            var review = await store.ReviewEmptyAsync(default) ?? throw new Exception();
            Check(review.Count == 2 && await store.BeginRetirementAsync(review, plan, default));
            var expected = restored with { LastExpiryClaim = terminal };
            Check(await Open().MatchesAsync(expected, default) && await Open().ReadExpiryScheduleAsync(default) == default);
            await Refuse(() => Open().WriteAsync(restored, default));
            await Refuse(() => Open().WriteAsync(expected with
                { LastExpiryClaim = terminal with { TaskId = Guid.NewGuid() } }, default));
            Check(!File.Exists(ledger) && File.Exists(archive));
            await store.WriteAsync(expected, default);
            Check(await Open().MatchesAsync(expected, default) && !File.Exists(archive));
        }
        Console.WriteLine("PASS expiry admission alone blocks retirement, terminal executor history survives recovery and reactivation.");
        var handoff = await store.ReviewEmptyAsync(default) ?? throw new Exception();
        var pending = await store.PrepareRetirementAsync(handoff, plan, default) ?? throw new Exception();
        Check(await pending.SealAsync(default) && pending.Selection.Matches(paths, true));
        var prepared = ledger + InboundRecordTransition.Prepared;
        var preparedSeal = ProxyServerStore.PreparedSeal(paths);
        var fingerprint = File.ReadAllBytes(preparedSeal);
        await Refuse(() => store.ReviewEmptyAsync(default));
        Check(!File.Exists(journal));
        Check(!pending.Selection.Commit(paths, () => false, () => throw new Exception(), default) &&
            File.Exists(prepared) && File.Exists(ledger));
        // A stopped coordinator died after the durable intent rename but before
        // promoting the pre-sealed digest. Resume only this exact pair.
        File.Move(prepared, journal);
        File.WriteAllBytes(preparedSeal, new byte[32]);
        await Refuse(() => Open().ReadAsync(default));
        Check(File.Exists(ledger) && File.Exists(index) && File.Exists(head) && File.Exists(journal) && !File.Exists(seal));
        File.WriteAllBytes(preparedSeal, fingerprint);
        var recovered = await Open().ReadAsync(default);
        Check(recovered.Configuration.Revision == handoff.Revision + 1 && recovered.Receipts.Count == handoff.Count &&
            !File.Exists(preparedSeal) && !File.Exists(journal) && ProxyServerStore.RetiredGeneration(paths) != null);
        await store.WriteAsync(recovered, default);
        Console.WriteLine("PASS offline retirement intent recovered after restart, refused mismatched prepared seal before deletion.");
        var last = await store.ReviewEmptyAsync(default) ?? throw new Exception();
        Check(await store.BeginRetirementAsync(last, plan, default));
        File.WriteAllText(head, "replacement");
        await Refuse(() => Open().ReadAsync(default));
        Check(File.Exists(ledger) && File.Exists(index) && File.ReadAllText(head) == "replacement" && File.Exists(journal));
        Console.WriteLine("PASS retired inbound recovery from all five interruption points and replacement refusal before any deletion.");
    }
}
