using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Firewall;
using RelaxKonOS.Protocol.Firewall;
using static RelaxKonOS.Protocol.Firewall.FirewallOperationPhase;

internal static class FirewallDeploymentChecks
{
    private sealed class CheckTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    internal static async Task RunAsync(FirewallReadGrant grant, FirewallRuleReview review,
        FirewallRuleChange change, FirewallReferenceLedger ledger, DirectoryInfo keys, TimeProvider clock)
    {
        var host = new Host<VerifiedFirewallChange>();
        var elevated = false;
        var manage = true;
        FirewallOperationJournal<VerifiedFirewallChange> Journal() => new(ledger, DataProtectionProvider.Create(keys), clock);
        ReviewedFirewallDeployment Open() => new(review, Journal(), host, clock,
            (_, _) => Task.FromResult(manage), (_, _, _) => Task.FromResult(elevated));
        async Task<FirewallOperationRequest> Request()
        {
            var preview = await review.PreviewRuleChangeAsync(grant, change, default);
            return new(Guid.NewGuid(), change, preview.ReviewId ?? throw new Exception("Missing approval"));
        }
        Task<FirewallReceipt> Apply(FirewallOperationRequest request) => Open().ApplyRuleChangeAsync(grant, request, default);
        Task<FirewallReceipt?> Query(Guid id) => Open().GetOperationAsync(grant, id, default);

        async Task Reject(Func<Task> action, int status)
        {
            try { await action(); }
            catch (FirewallReviewException error) when (error.Status == status) { return; }
            catch (UnauthorizedAccessException) when (status == 403) { return; }
            throw new Exception("Expected rejection " + status);
        }

        ReviewedFirewallDeployment WithoutHost() => new(review, Journal(), null, clock,
            (_, _) => Task.FromResult(manage), (_, _, _) => Task.FromResult(elevated));
        var first = await Request();
        TestAssert.Assert(await WithoutHost().GetOperationAsync(grant, first.OperationId, default) == null,
            "Missing executor invented a firewall receipt");
        await Reject(() => WithoutHost().ApplyRuleChangeAsync(grant, first, default), 503);
        TestAssert.Assert(await Query(first.OperationId) == null, "Invented receipt for missing operation");
        await Reject(() => Apply(first), 403);
        elevated = true;
        host.AfterPrepare = () => elevated = false;
        await Reject(() => Apply(first), 403);
        TestAssert.Assert((await Query(first.OperationId))?.Phase == NotDispatched && host.Writes == 0,
            "Late elevation loss dispatched");
        host.AfterPrepare = null;
        elevated = true;
        var live = await Request();
        var next = await Request();
        host.Pause = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var running = Apply(live);
        await host.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            TestAssert.Assert((await Apply(live)).Phase == Dispatching && (await Query(live.OperationId))?.Phase == Dispatching &&
                host.Reads == 0 && host.Writes == 1, "Concurrent dispatch repeated a mutation or reconciled an active worker");
            await Reject(() => Apply(next), 409);
            var state = new FirewallNativeState(new(grant.Scope.HostId, grant.Platform, "fixture", "during"),
                new string('F', 64), new("allow", "in", "tcp", "any", "any", "443"), null);
            TestAssert.Assert(!await ledger.RecordAsync(Guid.NewGuid(), new(Guid.NewGuid(), "consumer"), state, state, default),
                "New deployment reference raced the active reservation");
        }
        finally { host.Pause.SetResult(); }
        var done = await running;
        TestAssert.Assert(done.Phase == Verified && done.Checks?.Passed == true, "Verified dispatch missing checks");
        elevated = false;
        TestAssert.Assert(await WithoutHost().GetOperationAsync(grant, live.OperationId, default) == done &&
            await WithoutHost().ApplyRuleChangeAsync(grant, live, default) == done,
            "A durable terminal receipt became inaccessible without its original executor");
        TestAssert.Assert(await Apply(live) == done && host.Writes == 1, "Replay requested elevation or dispatched");
        await Reject(() => Apply(live with { ReviewId = next.ReviewId }), 409);
        await Reject(() => Open().GetOperationAsync(grant with { Scope = grant.Scope with { SubjectId = Guid.NewGuid() } },
            live.OperationId, default), 403);
        manage = false;
        await Reject(() => Query(live.OperationId), 403);
        manage = elevated = true;
        await Reject(() => Apply(live with { OperationId = Guid.NewGuid() }), 409);
        host.Pause = null;
        host.Mode = "reject";
        TestAssert.Assert((await Apply(next)).Phase == NotDispatched, "Native CAS rejection reported success");

        foreach (var failure in new[] { "allow", "deny", "management" })
        {
            host.Mode = failure;
            var result = await Apply(await Request());
            var audit = await Journal().FindAsync(grant, result.OperationId, null, default);
            TestAssert.Assert(result.Phase == Restored && result.Checks?.Passed == true &&
                audit!.History.Single(h => h.Phase == Restoring).Checks?.Passed == false,
                "Failed path verification did not restore or lost failed evidence: " + failure);
        }
        TestAssert.Assert(host.Restores == 3, "Unexpected compensation count");
        host.Mode = "lost";
        var lost = await Apply(await Request());
        var writes = host.Writes;
        TestAssert.Assert(lost.Phase == Unconfirmed, "Missing acknowledgement promoted to verified");
        TestAssert.Assert(await WithoutHost().GetOperationAsync(grant, lost.OperationId, default) == lost,
            "Missing host changed an unresolved receipt");
        var receipt = host.Last;
        host.Last = null;
        TestAssert.Assert((await Query(lost.OperationId))?.Phase == Unconfirmed, "Invented completion from observation");
        host.Last = receipt! with { OperationId = Guid.NewGuid() };
        TestAssert.Assert((await Query(lost.OperationId))?.Phase == Unconfirmed, "Foreign acknowledgement accepted");
        host.Last = receipt;
        TestAssert.Assert((await Query(lost.OperationId))?.Phase == Verified && host.Writes == writes,
            "Receipt recovery executed a second write");

        var interrupted = await Apply(await Request());
        var original = await Journal().FindAsync(grant, interrupted.OperationId, null, default);
        var recovered = host.Last! with
        {
            Outcome = FirewallNativeOutcome.Restored, NativeRevision = original!.Plan.Approved.NativeRevision
        };
        host.Last = recovered with { RecoveryRevision = "different" };
        TestAssert.Assert((await Query(interrupted.OperationId))?.Phase == Unconfirmed, "Mismatched restore accepted");
        host.Last = recovered;
        host.FailRestoreCheck = true;
        TestAssert.Assert((await Query(interrupted.OperationId))?.Phase == RecoveryRequired,
            "Missing management probe accepted during autonomous recovery");
        host.Last = recovered with { Outcome = FirewallNativeOutcome.Applied, NativeRevision = original.Plan.ExpectedAfter };
        TestAssert.Assert((await Query(interrupted.OperationId))?.Phase == RecoveryRequired,
            "Stale application evidence superseded a confirmed restoration");
        host.Last = recovered;
        host.FailRestoreCheck = false;
        host.Mode = "";
        TestAssert.Assert((await Query(interrupted.OperationId))?.Phase == Restored && host.Restores == 3 &&
            host.Writes == writes + 1, "Receipt lookup dispatched or repeated a restoration");

        host.Mode = "lost";
        var disconnected = await Apply(await Request());
        var operation = disconnected.OperationId;
        var pending = await Journal().FindAsync(grant, operation, null, default);
        var restored = host.Last! with
        {
            Outcome = FirewallNativeOutcome.Restored, NativeRevision = pending!.Plan.Approved.NativeRevision
        };
        Task<bool> Recheck() => Journal().RecheckRestoredAsync(operation, host, default);
        TestAssert.Assert(!await Recheck(), "Host maintenance accepted applied receipt");
        host.Last = restored with { OperationId = Guid.NewGuid() };
        TestAssert.Assert(!await Recheck(), "Host maintenance accepted another operation");
        host.Last = restored with { RecoveryRevision = "other" };
        TestAssert.Assert(!await Recheck(), "Host maintenance accepted another review");
        host.Last = restored;
        host.FailRestoreCheck = true;
        TestAssert.Assert(!await Recheck(), "Host maintenance ignored lost management path");
        host.FailRestoreCheck = false;
        manage = false;
        TestAssert.Assert(await Recheck() && !await Recheck(), "Failed one-shot host confirmation");
        await Reject(() => Query(operation), 403);
        manage = true;
        TestAssert.Assert((await Query(operation))?.Phase == Restored && host.Restores == 3 &&
            host.Writes == writes + 2, "Host confirmation dispatched another edit");
        var checkId = Guid.NewGuid();
        var create = new FirewallRuleChange(FirewallRuleChangeKind.Create, change.ExpectedRuleSetRevision, null, null,
            new("allow", "in", "tcp", "192.0.2.8", "any", "18084"));
        var journal = Journal();
        var test = await journal.ReserveAsync(grant, new FirewallOperationRequest(checkId, create, "ticket"),
            pending.Plan with { OperationId = checkId, Approved = pending.Plan.Approved with { Change = create } }, default);
        await journal.AdvanceAsync(test, Dispatching, null, default);
        Task<bool> VerifyRemoval() => journal.RecheckRestoredAsync(checkId, host, default);
        host.Last = restored with { OperationId = checkId, Outcome = FirewallNativeOutcome.Unknown };
        TestAssert.Assert(!await VerifyRemoval(), "Unknown native state was sufficient to confirm removal");
        var now = clock.GetUtcNow();
        var evidence = host.Last with { Outcome = FirewallNativeOutcome.RemovalObserved,
            CreatedAt = now, RemovedAt = now.AddSeconds(-1) };
        host.Last = evidence;
        TestAssert.Assert(!await VerifyRemoval(), "Unordered firewall events accepted");
        host.Last = evidence with { CreatedAt = now.AddMinutes(-3), RemovedAt = now.AddMinutes(-2) };
        TestAssert.Assert(!await VerifyRemoval(), "Events before dispatch accepted");
        host.Last = evidence with { RemovedAt = now.AddDays(1) };
        TestAssert.Assert(!await VerifyRemoval(), "Future event accepted");
        var later = new FirewallOperationJournal<VerifiedFirewallChange>(ledger, DataProtectionProvider.Create(keys),
            new CheckTime(now.AddSeconds(20)));
        Task<bool> ConfirmRemoval() => later.RecheckRestoredAsync(checkId, host, default);
        host.Last = evidence with { RemovedAt = now.AddSeconds(8) };
        host.FailRestoreCheck = true;
        TestAssert.Assert(!await ConfirmRemoval(), "Matching native events bypassed management checks");
        host.FailRestoreCheck = false;
        var paired = host.Last;
        host.Last = paired with { NativeRevision = "another baseline" };
        TestAssert.Assert(!await ConfirmRemoval(), "Matching events bypassed the original snapshot");
        host.Last = paired;
        TestAssert.Assert(await ConfirmRemoval() && !await ConfirmRemoval() &&
            (await Query(checkId))?.Phase == Restored && host.Restores == 3 && host.Writes == writes + 2,
            "Audited removal was not confirmed exactly once without replay");
        Console.WriteLine("PASS Firewall event chronology, exact before-state, probe failure and one-shot removal confirmation.");
        host.Mode = "";

        await PolicyAsync(grant, ledger, keys, clock, live.OperationId, Query, async () => { await Apply(await Request()); });

        host.Mode = "drift";
        var drift = await Apply(await Request());
        TestAssert.Assert(drift.Phase == RecoveryRequired && (await Query(drift.OperationId))?.Phase == RecoveryRequired &&
            host.Restores == 3, "Concurrent edit overwritten during recovery");
        var blocked = await Request();
        await Reject(() => Apply(blocked), 409);
        Console.WriteLine("PASS Firewall durable dispatch, host exclusion, receipt recovery, three path checks and guarded restore.");
    }

    private static async Task PolicyAsync(FirewallReadGrant grant, FirewallReferenceLedger ledger, DirectoryInfo keys,
        TimeProvider clock, Guid ruleId, Func<Guid, Task<FirewallReceipt?>> ruleQuery, Func<Task> applyRule)
    {
        var host = new Host<VerifiedFirewallPolicy>();
        var reader = new FirewallRuleReviewChecks.Reader();
        var observer = new FirewallRuleObservation(reader, reader, clock, (_, _) => Task.FromResult(true));
        var revision = (await observer.ReadAsync(grant, default)).RuleSetRevision!;
        var proof = new FirewallPolicyEvidence(revision, "native", true, true, "management", "console",
            "recovery", "allow-test", "deny-test", clock.GetUtcNow().AddMinutes(1));
        var review = new FirewallPolicyReview(observer, clock, (_, _, _) => Task.FromResult(true),
            (_, _, _) => Task.FromResult<FirewallPolicyEvidence?>(proof));
        async Task<FirewallPolicyRequest> Request(FirewallPolicyIntent intent)
        {
            var preview = await review.PreviewAsync(grant, intent, default);
            return new(Guid.NewGuid(), intent, preview.ReviewId ?? throw new Exception("Missing policy approval"));
        }
        var disable = await Request(new(FirewallPolicyAction.SetEnabled, revision, false));
        var defaults = await Request(new(FirewallPolicyAction.SetDefaults, revision, null, "deny", "deny"));
        var allowed = disable;
        ReviewedPolicyDeployment Open() => new(review, new(ledger, DataProtectionProvider.Create(keys), clock),
            host, clock, (_, _) => Task.FromResult(true), (_, capability, target, _) =>
                Task.FromResult(allowed.Capability() == capability && allowed.ElevationTarget() == target));
        Task<FirewallReceipt> Apply(FirewallPolicyRequest request) => Open().ApplyPolicyAsync(grant, request, default);
        Task<FirewallReceipt?> Query(Guid id) => Open().GetOperationAsync(grant, id, default);
        async Task Reject(Func<Task> action, int status)
        {
            try { await action(); }
            catch (FirewallReviewException e) when (e.Status == status) { return; }
            catch (UnauthorizedAccessException) when (status == 403) { return; }
            throw new Exception("Policy operation failed to reject " + status);
        }
        TestAssert.Assert(disable.Capability() == HostElevationCapability.FirewallSetEnabled &&
            defaults.Capability() == HostElevationCapability.FirewallSetDefaults &&
            FirewallPolicyRequest.ValidElevationTarget(disable.Capability(), disable.ElevationTarget()) &&
            !FirewallPolicyRequest.ValidElevationTarget(defaults.Capability(), disable.ElevationTarget()) &&
            !FirewallOperationRequest.ValidElevationTarget(defaults.ElevationTarget()), "Elevation domains overlap");
        await Reject(() => Query(ruleId), 403);
        await Reject(() => Apply(defaults), 403);
        host.AfterPrepare = () => allowed = defaults;
        await Reject(() => Apply(disable), 403);
        TestAssert.Assert((await Query(disable.OperationId))?.Phase == NotDispatched && host.Writes == 0,
            "Revoked enablement approval dispatched");
        host.AfterPrepare = null;
        host.Mode = "lost";
        var lost = await Apply(defaults);
        TestAssert.Assert(lost.Phase == Unconfirmed && host.Writes == 1, "Policy response loss not recorded");
        await Reject(() => ruleQuery(lost.OperationId), 403);
        await Reject(applyRule, 409);
        var recovered = await Query(lost.OperationId);
        TestAssert.Assert(recovered?.Phase == Verified && await Apply(defaults) == recovered && host.Writes == 1,
            "Policy recovery or replay repeated a mutation");
        allowed = defaults with { OperationId = Guid.NewGuid() };
        await Reject(() => Apply(allowed), 409);
        allowed = await Request(disable.Change);
        host.Mode = "management";
        TestAssert.Assert((await Apply(allowed)).Phase == Restored && host.Restores == 1 && host.Writes == 2,
            "Policy management failure did not restore");
        Console.WriteLine("PASS Firewall policy elevation, shared exclusion, isolated receipts, replay and guarded recovery.");
    }

    internal sealed class Host<TApproval> : IConditionalFirewallHost<TApproval> where TApproval : IVerifiedFirewallChange
    {
        internal int Reads, Writes, Restores;
        internal bool FailRestoreCheck;
        internal string Mode = "";
        internal Action? AfterPrepare;
        internal FirewallNativeReceipt? Last;
        internal TaskCompletionSource? Pause;
        internal TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<FirewallRecoveryPlan<TApproval>> PrepareAsync(Guid id, TApproval approved, CancellationToken ct)
        {
            AfterPrepare?.Invoke();
            return Task.FromResult(new FirewallRecoveryPlan<TApproval>(id, approved, "post", "private-restore-data"));
        }

        public async Task<FirewallNativeReceipt> ApplyIfCurrentAsync(FirewallRecoveryPlan<TApproval> plan, CancellationToken ct)
        {
            if (Mode == "reject") return Proof(plan, FirewallNativeOutcome.Rejected);
            Writes++;
            Entered.TrySetResult();
            if (Pause != null) await Pause.Task.WaitAsync(ct);
            Last = Proof(plan, FirewallNativeOutcome.Applied);
            if (Mode == "lost") throw new IOException("Lost reply");
            return Last;
        }

        public Task<FirewallNativeReceipt?> ReadReceiptAsync(FirewallRecoveryPlan<TApproval> plan, CancellationToken ct)
        {
            Reads++;
            return Task.FromResult(Last);
        }

        public Task<FirewallChecks> CheckAsync(FirewallRecoveryPlan<TApproval> plan, bool original, CancellationToken ct) =>
            Task.FromResult(original ? new FirewallChecks(plan.Approved.NativeRevision!, true, true, !FailRestoreCheck)
                : new(Mode == "drift" ? "other" : plan.ExpectedAfter, Mode != "allow", Mode != "deny", Mode != "management"));

        public Task<FirewallNativeReceipt> RestoreIfCurrentAsync(FirewallRecoveryPlan<TApproval> plan, CancellationToken ct)
        {
            Restores++;
            if (Mode == "drift") throw new Exception("Unsafe restore");
            Last = Proof(plan, FirewallNativeOutcome.Restored);
            return Task.FromResult(Last);
        }

        private static FirewallNativeReceipt Proof(FirewallRecoveryPlan<TApproval> plan, FirewallNativeOutcome outcome) =>
            new(plan.OperationId, plan.Approved.RecoveryRevision!, outcome,
                outcome == FirewallNativeOutcome.Applied ? plan.ExpectedAfter : plan.Approved.NativeRevision!);
    }
}
