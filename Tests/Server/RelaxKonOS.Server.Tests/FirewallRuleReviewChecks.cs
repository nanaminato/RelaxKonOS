using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Firewall;
using RelaxKonOS.Server.Firewall;
using RelaxKonOS.ServerModule.Firewall.Contracts;
using static RelaxKonOS.Protocol.Firewall.FirewallRuleChangeKind;

internal static class FirewallRuleReviewChecks
{
    internal static async Task RunAsync(FirewallReadGrant grant)
    {
        var clock = new Clock();
        var source = new Reader();
        var observation = new FirewallRuleObservation(source, source, clock, (_, _) => Task.FromResult(true));
        var set = await observation.ReadAsync(grant, default);
        var primary = set.Rules.Items[0];
        var other = set.Rules.Items[1];
        var original = new FirewallChangeEvidence(set.RuleSetRevision!, null, "native", "refs", false, false,
            true, true, "management", "console", "restore", clock.Now.AddSeconds(50));
        FirewallChangeEvidence? proof = original;
        bool manage = true;
        Action? during = null;
        var service = new FirewallRuleReview(observation, clock, (_, _) => Task.FromResult(manage), (_, _, _) =>
        {
            during?.Invoke();
            return Task.FromResult(proof);
        });
        var desired = new FirewallRuleSpec("allow", "in", "tcp", "any", "any", "8443");
        var update = new FirewallRuleChange(Update, set.RuleSetRevision, primary.ResourceKey, primary.Revision, desired);
        Task<FirewallRulePreview> Preview(FirewallRuleChange intent) => service.PreviewRuleChangeAsync(grant, intent, default);
        async Task Reject(Func<Task> action, int status)
        {
            try { await action(); }
            catch (FirewallReviewException e) when (e.Status == status) { return; }
            catch (UnauthorizedAccessException) when (status == 403) { return; }
            throw new Exception("Firewall review did not reject " + status);
        }
        async Task Block(FirewallChangeEvidence? evidence, string reason)
        {
            proof = evidence;
            var blocked = await Preview(update);
            TestAssert.Assert(blocked.ReviewId == null && blocked.ExpiresAt == null && blocked.Blockers.Contains(reason),
                "Unsafe change received review: " + reason);
        }

        manage = false;
        await Reject(() => Preview(update), 403);
        manage = true;
        await Reject(() => Preview(update with { ExpectedRuleSetRevision = null }), 428);
        await Reject(() => Preview(update with { RuleRef = "1" }), 400);
        await Reject(() => Preview(update with { Kind = Remove }), 400);
        await Reject(() => Preview(update with { Kind = Create }), 400);
        foreach (var bad in new[] { desired with { Port = "99999" }, desired with { Port = "80;other" },
            desired with { Protocol = "any" }, desired with { Source = "192.0.2.1/24" },
            desired with { Source = "192.0.2.1", Destination = "::1" } })
            await Reject(() => Preview(update with { Desired = bad }), 400);

        var create = new FirewallRuleChange(Create, set.RuleSetRevision, null, null, desired);
        TestAssert.Assert(await Preview(create) is { ReviewId: not null, Affected.Count: 0 } &&
            await Preview(create with { Desired = desired with { Port = "443" } }) is { ReviewId: null } &&
            await Preview(update with { Kind = Remove, Desired = null }) is { ReviewId: not null, Affected.Count: 1 },
            "Create collision or unrelated family included");
        foreach (var action in new[] { "allow", "deny", "reject", "limit" })
        {
            var conflict = await Preview(create with { Desired = desired with { Port = "443", Action = action } });
            TestAssert.Assert(conflict.ReviewId == null && conflict.Blockers.Contains("rule_collision"),
                "UFW can skip an identical selector even when its action differs");
        }
        async Task CheckScope(string sourceAddress, string destination, bool allowed)
        {
            var result = await Preview(update with { Desired = desired with { Source = sourceAddress, Destination = destination } });
            TestAssert.Assert(allowed ? result.ReviewId != null :
                result.ReviewId == null && result.Blockers.Contains("unsupported_scope"), "Incorrect UFW address family scope");
        }
        await CheckScope("192.0.2.1", "any", true);
        await CheckScope("any", "2001:db8::1", false);
        await Block(null, "evidence_unavailable");
        await Block(original with { Referenced = true }, "references_unresolved");
        await Block(original with { ReferenceRevision = null }, "references_unresolved");
        await Block(original with { Collision = true }, "rule_collision");
        await Block(original with { IndependentConsole = "management" }, "independent_console_required");
        await Block(original with { IndependentConsole = null }, "independent_console_required");
        await Block(original with { ManagementPath = null }, "management_unverified");
        await Block(original with { RecoveryRevision = null }, "recovery_required");
        await Block(original with { ConditionalWrite = false }, "conditional_write_unavailable");
        await Block(original with { CanRepresent = false }, "unsupported_scope");
        proof = original with { CompanionRef = primary.ResourceKey };
        await Reject(() => Preview(update), 409);
        proof = original with { CompanionRef = other.ResourceKey };
        await CheckScope("192.0.2.1", "any", false);
        await CheckScope("any", "2001:db8::1", false);
        TestAssert.Assert(await Preview(update with { Desired = desired with { Port = "443", Action = "deny" } }) is
            { ReviewId: not null, Affected.Count: 2 }, "Explicitly paired rules must not collide with their own update");
        var review = await Preview(update);
        TestAssert.Assert(review.Affected.Count == 2 && review.ExpiresAt == proof.ValidUntil, "Dual-stack impact or expiry lost");
        var ticket = review.ReviewId!;
        Task<VerifiedFirewallChange> Verify() => service.RevalidateAsync(grant, update, ticket, default);
        var verified = await Verify();
        TestAssert.Assert(verified.Change == update && verified.ExpiresAt == review.ExpiresAt, "Approval renewed");
        await Reject(() => service.RevalidateAsync(grant, update, ticket + "bad", default), 409);
        await Reject(() => service.RevalidateAsync(grant, update with { Desired = desired with { Port = "9443" } }, ticket, default), 409);
        await Reject(() => service.RevalidateAsync(grant with { Generation = Guid.NewGuid() }, update, ticket, default), 409);
        var paired = proof;
        foreach (var changed in new[] { paired with { CompanionRef = null }, paired with { NativeRevision = "changed" },
            paired with { ReferenceRevision = "changed" }, paired with { IndependentConsole = "changed" },
            paired with { ManagementPath = "changed" }, paired with { RecoveryRevision = "changed" } })
        {
            proof = changed;
            await Reject(Verify, 409);
        }
        proof = paired;
        during = () => manage = false;
        await Reject(Verify, 403);
        manage = true;
        during = () => source.Changed = true;
        await Reject(Verify, 409);
        source.Changed = false;
        during = () => clock.Now = verified.ExpiresAt;
        await Reject(Verify, 409);
        await Reject(Verify, 409);
        Console.WriteLine("PASS Firewall review grant, revisions, collision, explicit dual stack, recovery, references, late drift and expiry.");
    }

    internal static async Task CheckLedgerAsync(FirewallReferenceLedger ledger, DirectoryInfo keys)
    {
        var scope = new RelaxKonOS.Server.Observations.ObservationScope("fixture", Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), "firewall", RelaxKonOS.Server.Observations.ObservationPolicy.Firewall, null);
        var grant = new FirewallReadGrant(scope, Guid.NewGuid(), HostPlatformKind.Linux);
        var clock = new Clock();
        var source = new Reader();
        var observer = new FirewallRuleObservation(source, source, clock, (_, _) => Task.FromResult(true));
        var set = await observer.ReadAsync(grant, default);
        var first = set.Rules.Items[0];
        var second = set.Rules.Items[1];
        var remove = new FirewallRuleChange(Remove, set.RuleSetRevision, first.ResourceKey, first.Revision, null);
        var evidence = new FirewallChangeEvidence(set.RuleSetRevision!, second.ResourceKey, "native", "external",
            false, false, true, true, "primary", "independent", "rollback", clock.Now.AddMinutes(1));
        FirewallReferenceTarget Target(string name, string key)
        {
            var binding = new FirewallBinding(scope.HostId, grant.Platform, "fixture", name);
            var state = new FirewallNativeState(binding, new string('A', 64),
                new("allow", "in", "tcp", "any", "any", "443"), null);
            return new(key, binding, state);
        }
        var companion = Target("ipv6", second.ResourceKey);
        var inspection = new FirewallInspection(evidence, [Target("ipv4", first.ResourceKey), companion]);
        var review = new FirewallRuleReview(observer, clock, (_, _) => Task.FromResult(true),
            (g, change, ct) => ledger.InspectAsync(g, change, inspection, ct));
        var approved = await review.PreviewRuleChangeAsync(grant, remove, default);
        var consumer = new FirewallConsumer(Guid.NewGuid(), "fixture.owner");
        TestAssert.Assert(approved.ReviewId != null &&
            await ledger.RecordAsync(Guid.NewGuid(), consumer, companion.Current, companion.Current!, default),
            "Could not prepare independent dual-stack reference check");
        async Task Stale()
        {
            try
            {
                await review.RevalidateAsync(grant, remove, approved.ReviewId!, default);
                throw new Exception("Stale dual-stack review survived a reference change");
            }
            catch (FirewallReviewException error) when (error.Status == 409) { }
        }
        await Stale();
        var release = await ledger.PreviewReleaseAsync(companion.Binding, consumer, companion.Current, default);
        TestAssert.Assert(await ledger.ReleaseAsync(companion.Binding, consumer, companion.Current, release, default)
            is { Decision: FirewallReleaseDecision.Reused }, "External rule acquired deletion authority");
        await Stale();
        TestAssert.Assert((await review.PreviewRuleChangeAsync(grant, remove, default)).ReviewId != null,
            "Fresh explicit review remained blocked after release");
        await FirewallDeploymentChecks.RunAsync(grant, review, remove, ledger, keys, clock);
        Console.WriteLine("PASS Firewall linked-family approval invalidated after dependency acquire and release.");
    }

    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    internal sealed class Reader : IUfwObservation, IWindowsFirewallObservation
    {
        internal bool Changed;
        public Task<UfwSnapshot> ObserveUfwAsync(CancellationToken ct)
        {
            var first = new UfwPhysicalRule(1, "allow", "in", "IPv4", "Anywhere", "Anywhere", "443", "tcp", null, null, false);
            return Task.FromResult(new UfwSnapshot(UfwCoverage.Complete, "deny", "allow", Changed ? "changed" : "stable",
                [first, first with { DisplayNumber = 2, Family = "IPv6" }]));
        }
        public Task<WindowsFirewallSnapshot> ObserveWindowsAsync(CancellationToken ct) => throw new NotSupportedException();
    }
}
