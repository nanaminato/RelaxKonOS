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

    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Reader : IUfwObservation, IWindowsFirewallObservation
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
