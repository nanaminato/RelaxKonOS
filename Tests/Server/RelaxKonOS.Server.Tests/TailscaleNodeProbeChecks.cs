using System.Text.Json;
using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.Server.Tailscale;
using static RelaxKonOS.Server.Tailscale.TailscaleNodeState;

internal sealed class TailscaleNodeProbeChecks : ITailscaleStatusCommand
{
    private TailscaleCommandResult result = new("unavailable");
    private int calls;
    private Action? during;

    public Task<TailscaleCommandResult> ReadAsync(CancellationToken ct)
    {
        calls++;
        during?.Invoke();
        return Task.FromResult(result);
    }

    internal static async Task RunAsync()
    {
        var source = new TailscaleNodeProbeChecks();
        var service = new TailscaleServiceSample(TailscaleServiceState.Unsupported, null);
        var probe = new TailscaleNodeProbe(source, _ => Task.FromResult(service));
        async Task<TailscaleNodeEvidence> Expect(TailscaleNodeState expected, string? json = null)
        {
            if (json != null) source.result = new("observed", json);
            var value = await probe.ReadAsync(default);
            TestAssert.Assert(value.State == expected, $"Expected {expected}, got {value.State}");
            TestAssert.Assert(!(value.ToString() + JsonSerializer.Serialize(value)).Contains("sensitive"),
                "Private service or identity evidence leaked");
            return value;
        }

        await Expect(Unsupported);
        TestAssert.Assert(source.calls == 0, "Unsupported system launched a status command");
        service = new(TailscaleServiceState.Absent, null);
        source.result = new("not-installed");
        await Expect(NotInstalled);
        service = new(TailscaleServiceState.Stopped, null);
        source.result = new("unavailable");
        await Expect(ServiceStopped);
        service = new(TailscaleServiceState.Running, "sensitive-service");
        await Expect(Unreachable);
        source.result = new("timeout");
        await Expect(TimedOut);
        source.result = new("not-installed");
        await Expect(Unreachable);
        const string connected = """
            {"Version":"1.0","BackendState":"Running","CurrentTailnet":{"Name":"sensitive-network"},
             "Self":{"ID":"sensitive-node","Online":true},"Peer":{}}
            """;
        await Expect(InvalidResponse, "{");
        await Expect(InvalidResponse, connected.Replace("Running", "Unknown"));
        await Expect(InvalidResponse, connected.Replace("\"Online\":true", "\"Online\":true,\"Online\":false"));
        await Expect(InvalidResponse, connected.Replace("\"Online\":true", "\"Online\":0"));
        await Expect(InvalidResponse, connected.Replace("CurrentTailnet", "Other"));
        await Expect(Starting, connected.Replace("Running", "Starting"));
        await Expect(NeedsMachineAuth, connected.Replace("Running", "NeedsMachineAuth"));
        var pending = await Expect(NeedsLogin, connected.Replace("\"Running\"", "\"NeedsLogin\",\"AuthURL\":\"sensitive-challenge\""));
        TestAssert.Assert(pending is { PendingChallenge: true, Status: { Self: null, Peers: null, TailnetName: null } },
            "Pending login retained old node or exposed challenge");
        await Expect(Expired, connected.Replace("\"Online\":true", "\"Online\":true,\"Expired\":true"));
        await Expect(Offline, connected.Replace("true", "false"));
        await Expect(Offline, connected.Replace("Running", "Stopped").Replace("true", "false"));
        TestAssert.Assert(await Expect(Connected, connected) is { PeersComplete: true, Status.Peers.Count: 0 },
            "Explicit empty peer map was lost");
        var withPeer = connected.Replace("{}", """{"key":{"ID":"sensitive-peer","Online":false}}""");
        TestAssert.Assert(await Expect(Connected, withPeer) is { PeersComplete: true, Status.Peers.Count: 1 },
            "Valid offline peer was lost");
        foreach (var partial in new[] { connected.Replace("Peer", "Other"), connected.Replace("{}", "null"),
            connected.Replace("{}", """{"key":0}"""), withPeer.Replace("sensitive-peer", "sensitive-node") })
            TestAssert.Assert(await Expect(Connected, partial) is { PeersComplete: false,
                Status: { Self.Id: "sensitive-node", Peers: null } }, "Peer gap erased identity or became an empty list");
        source.during = () => service = service with { Instance = "replacement" };
        TestAssert.Assert((await Expect(Changed, connected)).Status == null, "Service restart leaked a late node");
        using var stop = new CancellationTokenSource();
        source.during = stop.Cancel;
        try { await probe.ReadAsync(stop.Token); throw new Exception("Cancelled probe returned a node"); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        Console.WriteLine("PASS Tailscale read-only probe: service continuity, sign-in states, peer gaps, privacy and cancellation.");
    }
}
