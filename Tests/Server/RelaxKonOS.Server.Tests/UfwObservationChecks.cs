using RelaxKonOS.ServerModule.Firewall.Contracts;

internal static class UfwObservationChecks
{
    private const string Verbose = "Status: active\nDefault: deny (incoming), allow (outgoing), disabled (routed)\n";
    private const string Header = "Status: active\nTo Action From\n-- ------ ----\n";
    private const string First = "[ 1] 443/tcp on eth0 ALLOW IN Anywhere # private-note\n";
    private const string Second = "[ 2] 443/tcp (v6) on eth0 ALLOW IN Anywhere (v6)\n";

    internal static async Task RunAsync()
    {
        var transport = new Reader();
        await using var execution = new CollectibleFirewallExecution(new(HostPlatformKind.Linux, transport,
            new FirewallExecutionLog(NullLogger.Instance)));
        var observer = (IUfwObservation)execution.Module.Firewall;
        async Task<UfwSnapshot> Read(string rows, string? changed = null, string policy = Verbose)
        {
            transport.Set(policy, rows, changed ?? rows, policy);
            return await observer.ObserveUfwAsync(default);
        }
        var rules = Header + First + Second +
            "[ 3] 192.0.2.1 1000:1100/udp DENY OUT 192.0.2.0/24 on eth1\n" +
            "[ 4] 443/tcp on eth0 ALLOW IN Anywhere # unrelated\n";
        var full = await Read(rules);
        TestAssert.Assert(full is { Coverage: UfwCoverage.Complete, Incoming: "deny", Outgoing: "allow", Rules.Count: 4 } &&
            full.Rules[0] is { Family: "IPv4", Ambiguous: true, DestinationInterface: "eth0" } &&
            full.Rules[1] is { Family: "IPv6", Ambiguous: false, DisplayNumber: 2 } &&
            full.Rules[2] is { Direction: "out", Action: "deny", SourceInterface: "eth1", Source: "192.0.2.0/24",
                Destination: "192.0.2.1", Port: "1000:1100", Protocol: "udp" } && full.Rules[3].Ambiguous &&
            !System.Text.Json.JsonSerializer.Serialize(full).Contains("private-note"), "UFW physical rules merged or leaked");
        TestAssert.Assert((await Read(rules)).Evidence == full.Evidence && full.Evidence != null &&
            (await Read(rules.Replace("private-note", "edited"))).Evidence != full.Evidence &&
            (await Read(rules, policy: Verbose.Replace("deny", "allow"))).Evidence != full.Evidence,
            "UFW changes not reflected in evidence");
        var aliases = await Read(Header + "[1] 443/tcp ALLOW IN 2001:db8::1\n" +
            "[2] 443/tcp ALLOW IN 2001:0db8:0000:0000:0000:0000:0000:0001/128");
        TestAssert.Assert(aliases.Rules.Count == 2 && aliases.Rules.All(r => r.Ambiguous && r.Family == "IPv6"),
            "Equivalent IPv6 addresses escaped duplicate detection");
        TestAssert.Assert((await Read(Header)) is { Coverage: UfwCoverage.Complete, Rules.Count: 0 } &&
            (await Read(Header, policy: "Status: inactive")) is { Coverage: UfwCoverage.Inactive, Evidence: null } &&
            (await Read(rules, Header + First)) is { Coverage: UfwCoverage.Changed, Rules.Count: 0 },
            "Disabled or torn observation counted as empty");
        foreach (var broken in new[] { Header + Second, Header + First + First, Header + "unexpected", Header + First + "To Action From",
            Header + First + "[ 2] application ALLOW IN Anywhere", Header + First.Replace("443", "99999"),
            Header + First.Replace("Anywhere", "192.0.2.1/56"), Header + First.Replace("eth0", "eth0?") })
            TestAssert.Assert(await Read(broken) is { Coverage: UfwCoverage.Partial, Evidence: null }, "Unsafe UFW rule accepted");
        transport.Set(Verbose, rules, rules, Verbose.Replace("deny", "reject"));
        TestAssert.Assert((await observer.ObserveUfwAsync(default)).Coverage == UfwCoverage.Changed, "Policy drift missed");
        transport.Set();
        TestAssert.Assert((await observer.ObserveUfwAsync(default)).Coverage == UfwCoverage.Unavailable,
            "Unavailable transport appeared complete");
        var before = transport.Calls;
        try { await observer.ObserveUfwAsync(new CancellationToken(true)); throw new Exception("Cancellation ignored"); }
        catch (OperationCanceledException) { }
        TestAssert.Assert(before == transport.Calls, "Cancelled read reached UFW");
        Console.WriteLine("PASS UFW ordered physical rules, duplicate identity, families, interfaces, inactive and torn reads.");
    }

    private sealed class Reader : IFirewallHostOperations
    {
        private Queue<string> replies = new();
        internal int Calls;
        internal void Set(params string[] output) => replies = new(output);
        public Task<FirewallHostResult> ExecuteAsync(FirewallHostRequest request, CancellationToken ct)
        {
            Calls++;
            var numbered = replies.Count is 3 or 2;
            TestAssert.Assert(request == new FirewallHostRequest(FirewallHostOperation.UfwStatus,
                FirewallNumberedStatus: numbered), "Observation reached a write or requested wrong status");
            return Task.FromResult(replies.TryDequeue(out var reply)
                ? new FirewallHostResult(true, Convert.ToBase64String(Encoding.UTF8.GetBytes(reply)))
                : new FirewallHostResult(false));
        }
    }
}
