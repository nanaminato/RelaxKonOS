using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Firewall;
using RelaxKonOS.Server.Firewall;
using RelaxKonOS.ServerModule.Firewall.Contracts;
using static RelaxKonOS.Protocol.Firewall.FirewallPolicyAction;

internal sealed class FirewallPolicyReviewChecks : TimeProvider, IUfwObservation, IWindowsFirewallObservation
{
    private DateTimeOffset now = DateTimeOffset.UtcNow;
    public override DateTimeOffset GetUtcNow() => now;
    private UfwSnapshot linux = new(UfwCoverage.Complete, "deny", "allow", "first", []);
    private readonly WindowsPolicyProfile[] profiles =
    [
        new("domain", 1, 4, 2, 1, 1, []),
        new("Public", 0, 4, 4, 1, 1, []),
        new("private", 1, 2, 2, 1, 1, [])
    ];
    public Task<UfwSnapshot> ObserveUfwAsync(CancellationToken ct) => Task.FromResult(linux);
    public Task<WindowsFirewallSnapshot> ObserveWindowsAsync(CancellationToken ct) =>
        Task.FromResult(new WindowsFirewallSnapshot(profiles, [], WindowsFilterSources.All, WindowsFilterSources.None));

    internal static async Task RunAsync(FirewallReadGrant grant)
    {
        var source = new FirewallPolicyReviewChecks();
        var observer = new FirewallRuleObservation(source, source, source, (_, _) => Task.FromResult(true));
        var revision = (await observer.ReadAsync(grant, default)).RuleSetRevision!;
        var disable = new FirewallPolicyIntent(SetEnabled, revision, false);
        var defaults = new FirewallPolicyIntent(SetDefaults, revision, null, "deny", "deny");
        var original = new FirewallPolicyEvidence(revision, "native", true, true, "session", "console",
            "restore", "allowed", "denied", source.now.AddSeconds(45));
        FirewallPolicyEvidence? proof = original;
        FirewallPolicyAction? denied = null;
        Action? during = null;
        var service = new FirewallPolicyReview(observer, source, (_, action, _) => Task.FromResult(action != denied),
            (_, _, _) => { during?.Invoke(); return Task.FromResult(proof); });
        Task<FirewallPolicyPreview> Preview(FirewallPolicyIntent intent) => service.PreviewAsync(grant, intent, default);
        async Task Reject(Func<Task> invoke, int status)
        {
            try { await invoke(); }
            catch (FirewallReviewException e) when (e.Status == status) { return; }
            catch (UnauthorizedAccessException) when (status == 403) { return; }
            throw new Exception("Policy review should reject with " + status);
        }

        denied = SetDefaults;
        await Reject(() => Preview(defaults), 403);
        var review = await Preview(disable);
        TestAssert.Assert(review is { ReviewId: not null, Before.Enabled: true } &&
            review.ExpiresAt == original.ValidUntil, "Lost enabled state or proof expiry");
        denied = null;
        Task Verify() => service.RevalidateAsync(grant, disable, review.ReviewId!, default);
        await Verify();
        await Reject(() => service.RevalidateAsync(grant, defaults, review.ReviewId!, default), 409);
        await Reject(() => Preview(disable with { Incoming = "allow" }), 400);
        await Reject(() => Preview(defaults with { ExpectedRevision = "" }), 428);
        TestAssert.Assert((await Preview(disable with { Enabled = true })).Blockers.Contains("unchanged"),
            "Redundant enable was reviewable");
        foreach (var bad in new FirewallPolicyEvidence?[] { null, original with { IndependentConsole = "session" },
            original with { ManagementPath = "" }, original with { RecoveryRevision = "" },
            original with { LocalAuthority = false }, original with { CanConditionallyApply = false },
            original with { AllowProbe = "denied" }, original with { ValidUntil = source.now } })
        {
            proof = bad;
            TestAssert.Assert(await Preview(defaults) is { ReviewId: null, Blockers.Length: > 0 },
                "Unsafe default policy approved");
        }
        proof = original with { RequiredIncoming = "allow", RequiredOutgoing = "allow" };
        await Reject(() => Preview(defaults), 409);
        proof = original with { RequiredIncoming = "deny", RequiredOutgoing = "deny" };
        await Reject(() => Preview(defaults), 409);
        proof = original with { DenyProbe = "different" };
        await Reject(Verify, 409);
        proof = original;
        during = () => denied = SetEnabled;
        await Reject(Verify, 403);
        denied = null;
        var initial = source.linux;
        during = () => source.linux = initial with { Evidence = "different" };
        await Reject(Verify, 409);
        during = null;
        source.linux = initial with { Coverage = UfwCoverage.Inactive };
        TestAssert.Assert(await Preview(disable with { Enabled = true }) is
            { ReviewId: null, Before.Enabled: false, Blockers: ["incomplete_policy"] }, "Inactive rules treated as empty");
        source.linux = initial;
        source.now = original.ValidUntil;
        await Reject(Verify, 409);

        grant = grant with { Platform = HostPlatformKind.Windows };
        async Task<FirewallPolicyPreview> Windows()
        {
            var current = (await observer.ReadAsync(grant, default)).RuleSetRevision!;
            proof = original with { RuleSetRevision = current, ValidUntil = source.now.AddMinutes(5) };
            return await Preview(defaults with { ExpectedRevision = current });
        }
        var mixed = await Windows();
        TestAssert.Assert(mixed is { ReviewId: not null, Before.Profiles: [{ Enabled: 1 }, { Enabled: 0 }, { Enabled: 1 }] }
            && mixed.ExpiresAt == source.now.AddMinutes(2), "Windows mixed profiles flattened or review unbounded");
        var verified = await service.RevalidateAsync(grant, mixed.Change, mixed.ReviewId!, default);
        TestAssert.Assert(verified.ValidUntil == mixed.ExpiresAt, "Revalidation extended policy approval");
        await Reject(() => Preview(defaults with { Incoming = "reject" }), 400);
        TestAssert.Assert(mixed.Before.Project()[1] is { Profile: "public", Enabled: false },
            "Disabled public profile was not projected");
        var originalProfile = source.profiles[1];
        foreach (ushort? unknown in new ushort?[] { 2, 3, null })
        {
            source.profiles[1] = originalProfile with { Enabled = unknown };
            var unavailable = await Windows();
            TestAssert.Assert(unavailable is { ReviewId: null, Blockers: [var reason] } &&
                reason == (unknown == null ? "incomplete_policy" : "unsupported_profile") &&
                unavailable.Before.Project()[1].Enabled == null, "Unconfigured profile inferred a disabled policy");
        }
        source.profiles[1] = originalProfile with { AllowLocalRules = 2 };
        TestAssert.Assert(await Windows() is { ReviewId: null, Blockers: ["unsupported_profile"] },
            "Managed Windows profile received approval");
        Console.WriteLine("PASS Firewall policy review separation, stale grants, evidence, inactive UFW and mixed Windows profiles.");
    }
}
