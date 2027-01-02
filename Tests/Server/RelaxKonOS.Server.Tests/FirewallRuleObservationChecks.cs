using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Firewall;
using RelaxKonOS.Server.Firewall;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.ServerModule.Firewall.Contracts;

internal static class FirewallRuleObservationChecks
{
    internal static async Task CheckNativeAsync(WindowsFirewallSnapshot snapshot)
    {
        var source = new Provider { Windows = snapshot };
        var scope = new ObservationScope("fixture", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), "fixture", ObservationPolicy.Firewall, null);
        var observer = new FirewallRuleObservation(source, source, TimeProvider.System, (_, _) => Task.FromResult(true));
        var projected = await observer.ReadAsync(new(scope, Guid.NewGuid(), HostPlatformKind.Windows), default);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(projected, RelaxKonOsJsonOptions.Default);
        var read = JsonSerializer.Deserialize<FirewallRuleSet>(bytes, RelaxKonOsJsonOptions.Default)!;
        TestAssert.Assert(read.Rules.Items.Count == snapshot.Rules.Length &&
            (snapshot.ReadFilters == WindowsFilterSources.All || read.Rules.Summary.Outcome == ObservationOutcome.Partial &&
                read.RuleSetRevision == null && read.Rules.Items.All(i => i.Revision == null)),
            "Native Windows projection disclosed incomplete revisions or hid rules");
        var denied = read.Rules.Summary.Sources.SelectMany(s => s.Issues).Count(i => i is { Code: "access_denied", Retryable: false });
        TestAssert.Assert(denied == System.Numerics.BitOperations.PopCount((uint)snapshot.DeniedFilters),
            "Native access denial lost during projection");
        Console.WriteLine($"PASS Windows native rule projection: denied={denied}, {read.Rules.Summary.Outcome}, rows={read.Rules.Items.Count}.");
    }

    internal static async Task RunAsync(ObservationScope scope)
    {
        var grant = new FirewallReadGrant(scope, Guid.NewGuid(), HostPlatformKind.Linux);
        await FirewallGuardChecks.RunAsync(grant);
        await FirewallRuleReviewChecks.RunAsync(grant);
        await FirewallPolicyReviewChecks.RunAsync(grant);
        var source = new Provider();
        var observer = new FirewallRuleObservation(source, source, TimeProvider.System, (_, _) => Task.FromResult(source.Allowed));
        Task<FirewallRuleSet> Read() => observer.ReadAsync(grant, default);
        async Task Reject(FirewallReadGrant denied)
        {
            try { await observer.ReadAsync(denied, default); throw new Exception("Unauthorized firewall read"); }
            catch (UnauthorizedAccessException) { }
        }

        await Reject(grant with { Scope = scope with { Policy = ObservationPolicy.Docker } });
        await Reject(grant with { Generation = Guid.Empty });
        source.Allowed = false;
        await Reject(grant);
        TestAssert.Assert(source.Reads == 0, "Denied read reached provider");
        source.Allowed = true;
        var a = new UfwPhysicalRule(1, "allow", "in", "IPv4", "Anywhere", "Anywhere", "443", "tcp", null, "eth0", false);
        var b = a with { DisplayNumber = 2, Family = "IPv6" };
        source.Linux = new(UfwCoverage.Complete, "deny", "allow", "private-evidence", [a, b]);
        var full = await Read();
        var first = full.Rules.Items[0];
        TestAssert.Assert(full.RuleSetRevision != null && first.Revision != null &&
            first.ResourceKey == (await Read()).Rules.Items[0].ResourceKey &&
            full.Rules.Items[1].ResourceKey != first.ResourceKey, "Unstable UFW identity or merged families");
        CheckWire(full);
        source.Linux = source.Linux with { Rules = [b with { DisplayNumber = 1 }, a with { DisplayNumber = 2 }] };
        var moved = await Read();
        TestAssert.Assert(moved.RuleSetRevision != full.RuleSetRevision &&
            moved.Rules.Items[1].ResourceKey == first.ResourceKey && moved.Rules.Items[0].ResourceKey != first.ResourceKey,
            "Display number reused as identity or reorder ignored");
        source.Linux = source.Linux with { Rules = [a with { Port = "22" }, b with { DisplayNumber = 2 }, a with { DisplayNumber = 3 }] };
        var inserted = await Read();
        TestAssert.Assert(inserted.RuleSetRevision != moved.RuleSetRevision &&
            inserted.Rules.Items[2].ResourceKey == first.ResourceKey && inserted.Rules.Items[0].ResourceKey != first.ResourceKey,
            "Inserted rule inherited the first visible reference");
        source.Linux = source.Linux with { Rules = [a with { Ambiguous = true }, a with { DisplayNumber = 2, Ambiguous = true }] };
        var duplicates = await Read();
        TestAssert.Assert(duplicates.Rules.Items.All(i => i.Revision == null && i.Actions.All(x => x.ReasonCode == "ambiguous_rule")),
            "Duplicate UFW rules acquired stable write evidence");
        source.Linux = source.Linux with { Coverage = UfwCoverage.Partial, Rules = [a] };
        var partial = await Read();
        TestAssert.Assert(partial is { RuleSetRevision: null, Rules.Summary.Outcome: ObservationOutcome.Partial } &&
            partial.Rules.Items.Single().Revision == null, "Unknown UFW evidence admitted");
        CheckWire(partial);
        source.Linux = source.Linux with { Coverage = UfwCoverage.Inactive };
        TestAssert.Assert((await Read()).Rules.Summary.Outcome == ObservationOutcome.Unavailable, "Inactive UFW appeared empty");

        grant = grant with { Platform = HostPlatformKind.Windows };
        WindowsNativeRule Rule(string name) => new(name, "same name", "private-store", 1, 1, 2, 1, 7, false,
            new("private-program", null, false), new("private-service", false), new("TCP", ["80"], ["Any"], null, 0, false),
            new(["Any"], ["Any"], false), new(["Any"], false), new(1, false));
        var windows = new WindowsFirewallSnapshot(new[] { "domain", "private", "public" }.Select(name =>
            new WindowsPolicyProfile(name, 1, 4, 2, 1, 1, [])).ToArray(),
            [Rule("private-a"), Rule("private-b")], WindowsFilterSources.All, WindowsFilterSources.None);
        source.Windows = windows;
        var native = await Read();
        CheckWire(native);
        var restricted = FirewallRuleObservation.ForController(native);
        TestAssert.Assert(restricted.Create.Availability == ActionAvailability.RequiresConfirmation &&
            restricted.Rules.Items.All(i => i.Actions.All(a => a.Availability == ActionAvailability.Denied)),
            "Restricted Windows rule advertised an editable range");
        var simple = native.Rules.Items[0].Value;
        var range = simple.Windows! with { Application = new(false, false), Service = new(false, false),
            Interfaces = new(["Any"], false), InterfaceType = new(0, false) };
        TestAssert.Assert((simple with { Windows = range }).EditableSpec() ==
            new FirewallRuleSpec("allow", "in", "tcp", "any", "any", "80") &&
            (simple with { Windows = range with { Interfaces = new(["Ethernet"], false) } }).EditableSpec() == null &&
            (simple with { Windows = range with { Profiles = 1 } }).EditableSpec() == null,
            "Windows draft discarded an interface or profile constraint");
        TestAssert.Assert(native.Rules.Items[0].ResourceKey != native.Rules.Items[1].ResourceKey &&
            native.RuleSetRevision != null, "Windows display name collision");
        var any = windows.Rules[0] with
        {
            Application = new(null, null, false), Service = new("Any", false), InterfaceType = new(0, false)
        };
        foreach (var candidate in new[] {
            any, any with { Application = new(null, "private-package", false) },
            any with { Application = new(null, null, true) }, any with { Application = new(null, null, null) },
            any with { Service = new("*", true) }, any with { Service = new(null, null) },
            any with { Ports = any.Ports! with { Icmp = ["8"] } }
        })
        {
            source.Windows = windows with { Rules = [candidate] };
            var view = FirewallRuleObservation.ForController(await Read());
            CheckWire(view);
            var row = view.Rules.Items.Single();
            var projected = row.Value.Windows!;
            TestAssert.Assert(row.Revision != null && projected.Application!.Negated == candidate.Application!.Negated &&
                projected.Service!.Negated == candidate.Service!.Negated &&
                row.Actions.All(x => x.Availability == (candidate == any
                    ? ActionAvailability.RequiresConfirmation : ActionAvailability.Denied)) &&
                (row.Value.EditableSpec() != null) == (candidate == any),
                "A hidden identity restriction, unknown exclusion or ICMP selector escaped the Windows review boundary.");
        }
        source.Windows = windows;
        Console.WriteLine("PASS Windows application, package and service exclusions preserved without identity disclosure.");
        var reconnect = await observer.ReadAsync(grant with { Generation = Guid.NewGuid() }, default);
        var other = await observer.ReadAsync(grant with { Scope = scope with { SubjectId = Guid.NewGuid() } }, default);
        TestAssert.Assert(new[] { reconnect, other }.All(set => set.RuleSetRevision != native.RuleSetRevision &&
            set.Rules.Items[0].ResourceKey != native.Rules.Items[0].ResourceKey), "Cross-scope firewall reference");
        source.Windows = windows with { Rules = [windows.Rules[0] with { Application = new("changed", null, false) }, windows.Rules[1]] };
        var changed = await Read();
        TestAssert.Assert(changed.RuleSetRevision != native.RuleSetRevision &&
            changed.Rules.Items[0].ResourceKey == native.Rules.Items[0].ResourceKey &&
            changed.Rules.Items[0].Revision != native.Rules.Items[0].Revision, "Hidden program change escaped revision");
        source.Windows = windows with { Rules = [windows.Rules[0] with { StoreType = 2 }, windows.Rules[1]] };
        var policy = await Read();
        TestAssert.Assert(policy.RuleSetRevision != native.RuleSetRevision &&
            policy.Rules.Items[0].ResourceKey != native.Rules.Items[0].ResourceKey &&
            policy.Rules.Items[0].Actions.All(x => x.ReasonCode == "managed_policy"), "Policy takeover ignored");
        var managed = policy.Rules.Items[0];
        var review = new FirewallRuleReview(observer, TimeProvider.System, (_, _) => Task.FromResult(true),
            (_, _, _) => Task.FromResult<FirewallChangeEvidence?>(new(policy.RuleSetRevision!, null, "native", "refs",
                false, false, true, true, "management", "console", "recovery", DateTimeOffset.UtcNow.AddMinutes(1))));
        var blocked = await review.PreviewRuleChangeAsync(grant, new(FirewallRuleChangeKind.Remove,
            policy.RuleSetRevision, managed.ResourceKey, managed.Revision, null), default);
        TestAssert.Assert(blocked.ReviewId == null && blocked.Blockers.Contains("managed_policy") &&
            blocked.Blockers.Contains("unsupported_scope"), "Managed or application-restricted rule was approved");
        var observed = windows.Rules[0];
        foreach (var unknown in new[]
        {
            observed with { Addresses = null },
            observed with { Addresses = observed.Addresses! with { Remote = [] } },
            observed with { Interfaces = new(null, false) },
            observed with { Ports = observed.Ports! with { Local = null } }
        })
        {
            source.Windows = windows with { Rules = [unknown] };
            var gap = await Read();
            CheckWire(gap);
            TestAssert.Assert(gap.RuleSetRevision == null && gap.Rules.Summary.Outcome == ObservationOutcome.Partial &&
                gap.Rules.Items.Single().Revision == null, "Unresolved Windows scope granted a revision");
        }
        TestAssert.Assert((simple with { Windows = range with { Addresses = range.Addresses! with { Negated = null } } })
            .EditableSpec() == null, "Unknown filter negation became editable");
        Console.WriteLine("PASS Windows missing or empty scope withheld revisions, unknown negation refused editing.");
        source.Windows = windows with { ReadFilters = WindowsFilterSources.All & ~WindowsFilterSources.Port,
            Rules = [windows.Rules[0] with { Ports = null }] };
        partial = await Read();
        TestAssert.Assert(partial.RuleSetRevision == null && partial.Rules.Items.Single().Value.Windows!.Ports == null &&
            partial.Rules.Summary.Outcome == ObservationOutcome.Partial, "Missing port filter hidden");
        TestAssert.Assert(partial.Rules.Summary.Sources.SelectMany(s => s.Issues)
            .Any(i => i is { SourceId: "firewall.port", Code: "filter_unavailable", Retryable: true }), "Missing port classified as denial");
        source.Windows = source.Windows with { DeniedFilters = WindowsFilterSources.Port };
        partial = await Read();
        TestAssert.Assert(partial.RuleSetRevision == null && partial.Rules.Items.Single().Revision == null &&
            partial.Rules.Summary.Sources.SelectMany(s => s.Issues)
                .Any(i => i is { SourceId: "firewall.port", Code: "access_denied", Retryable: false }),
            "Denied port filter issued revision or hid reason");
        source.Next = windows;
        TestAssert.Assert((await Read()).Rules.Summary.Outcome == ObservationOutcome.Unavailable, "Torn Windows read published");
        source.Revoke = true;
        var calls = source.Reads;
        await Reject(grant);
        TestAssert.Assert(source.Reads == calls + 1, "Revoked scope reached second native query");
        Console.WriteLine("PASS Firewall scoped references, reorder, duplicate families, policy takeover, filter gaps and revocation.");
    }

    private static void CheckWire(FirewallRuleSet set)
    {
        var options = RelaxKonOsJsonOptions.Default;
        var wire = JsonSerializer.Serialize(set, options);
        TestAssert.Assert(!wire.Contains("private-") && JsonSerializer.Deserialize<FirewallRuleSet>(wire, options)!
            .Rules.Items.Count == set.Rules.Items.Count, "Firewall projection disclosed native evidence");
        try
        {
            var forged = wire.Replace("\"denied\"", "\"allowed\"").Replace("\"requiresConfirmation\"", "\"allowed\"");
            TestAssert.Assert(forged != wire, "Test did not change an action");
            JsonSerializer.Deserialize<FirewallRuleSet>(forged, options);
            throw new Exception("Untrusted action flag accepted");
        }
        catch (JsonException) { }
    }

    private sealed class Provider : IUfwObservation, IWindowsFirewallObservation
    {
        internal int Reads;
        internal bool Allowed = true;
        internal bool Revoke;
        internal UfwSnapshot Linux = null!;
        internal WindowsFirewallSnapshot Windows = null!;
        internal WindowsFirewallSnapshot? Next;
        public Task<UfwSnapshot> ObserveUfwAsync(CancellationToken ct) { Reads++; return Task.FromResult(Linux); }
        public Task<WindowsFirewallSnapshot> ObserveWindowsAsync(CancellationToken ct)
        {
            Reads++;
            if (Revoke) Allowed = false;
            var result = Windows;
            Windows = Next ?? Windows;
            return Task.FromResult(result);
        }
    }
}
