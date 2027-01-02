using System.Text.Json;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Observability;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.Server.Tailscale;
using RelaxKonOS.Protocol.Tailscale;
using static RelaxKonOS.Protocol.Tailscale.TailscaleNodeState;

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

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static async Task PersonalAsync()
    {
        var transport = WindowsPersonalHelperProbe.Connect(Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance);
        var node = await TailscaleConnectedPipeProbe.ReadAsync(transport);
        if (node == null) { Environment.ExitCode = 1; return; }
        await TailscaleObservationHttpChecks.CheckNativeProjectionAsync(node);
    }

    internal static async Task LiveNodeAsync()
    {
        var id = Guid.NewGuid();
        var request = new PrivilegedOperationRequest(PrivilegedOperationKind.TailscaleObserveNode,
            OperationId: id, Correlation: CorrelationContext.Create(id, "privileged.operation"));
        var response = await TailscaleServiceProbe.ExecuteAsync(request,
            new TailscaleOperations.ProtectedStatusCommand(), TailscaleServiceProbe.ReadAsync);
        var node = JsonSerializer.Deserialize<PrivilegedOperationResult>(
            JsonSerializer.SerializeToUtf8Bytes(response))!.TailscaleNode!;
        Console.WriteLine($"Tailscale native read: service={node.Service}, state={node.State}, peersComplete={node.PeersComplete}.");
        TestAssert.Assert(response.Success && node.Status != null, "Native status not confirmed");
        await TailscaleObservationHttpChecks.CheckNativeProjectionAsync(node);
    }

    internal static async Task SampleServiceAsync()
    {
        var first = await TailscaleServiceProbe.ReadAsync(default);
        var second = await TailscaleServiceProbe.ReadAsync(default);
        TestAssert.Assert(first == second && first.State is not (TailscaleServiceState.Unknown or TailscaleServiceState.Unsupported) &&
            (first.State == TailscaleServiceState.Running) == !string.IsNullOrWhiteSpace(first.Instance),
            "Native service sampling unavailable or changed");
        Console.WriteLine($"PASS Tailscale service samples agree: {first.State}.");
    }

    private sealed class Transport(ITailscaleStatusCommand command, TailscaleServiceSample service) : IPrivilegedOperationTransport
    {
        internal Func<PrivilegedOperationResult, PrivilegedOperationResult> Alter = r => r;

        public async Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request, CancellationToken cancellationToken)
        {
            var mapped = request with { Correlation = CorrelationContext.Create(request.OperationId, "privileged.operation") };
            var bytes = JsonSerializer.SerializeToUtf8Bytes(mapped);
            var response = await TailscaleServiceProbe.ExecuteAsync(JsonSerializer.Deserialize<PrivilegedOperationRequest>(bytes)!,
                command, _ => Task.FromResult(service));
            var wire = JsonSerializer.Serialize(Alter(response));
            TestAssert.Assert(!wire.Contains("sensitive-challenge") && !wire.Contains(service.Instance!),
                "Raw challenge or process instance crossed the IPC boundary");
            return JsonSerializer.Deserialize<PrivilegedOperationResult>(wire)!;
        }
    }

    private static async Task TransportAsync(string json)
    {
        const string systemd = "LoadState=loaded\nActiveState=active\nMainPID=123\nInvocationID=abcdef0123456789abcdef0123456789\n";
        var sample = TailscaleServiceProbe.ParseLinux(systemd);
        TestAssert.Assert(sample.State == TailscaleServiceState.Running && sample.Instance != null &&
            sample != TailscaleServiceProbe.ParseLinux(systemd.Replace("abcdef", "eeeeee")) &&
            TailscaleServiceProbe.ParseLinux(systemd + "MainPID=123").State == TailscaleServiceState.Unknown &&
            TailscaleServiceProbe.ParseLinux(systemd.Replace("InvocationID", "Other")).State == TailscaleServiceState.Unknown &&
            TailscaleServiceProbe.ParseLinux("LoadState=not-found\nActiveState=inactive\nMainPID=0").State == TailscaleServiceState.Absent &&
            TailscaleServiceProbe.ParseLinux("LoadState=loaded\nActiveState=inactive\nMainPID=0").State == TailscaleServiceState.Stopped,
            "Service identity missing, duplicated or misclassified");

        var command = new TailscaleNodeProbeChecks { result = new("observed", json) };
        var id = Guid.NewGuid();
        var request = new PrivilegedOperationRequest(PrivilegedOperationKind.TailscaleObserveNode,
            OperationId: id, Correlation: CorrelationContext.Create(id, "privileged.operation"));
        TestAssert.Assert(!Enum.IsDefined((PrivilegedOperationKind)101) &&
            !Enum.TryParse<PrivilegedOperationKind>("TailscaleStatus", out _), "Retired status operation restored");
        foreach (var bad in new[] { request with { Path = "arbitrary" }, request with { ExpectedRevision = "unexpected" },
            request with { OperationId = Guid.NewGuid() }, request with { Version = "unknown" },
            request with { FirewallNumberedStatus = true }, request with { Correlation = null },
            request with { Operation = (PrivilegedOperationKind)101 } })
            TestAssert.Assert(await TailscaleServiceProbe.ExecuteAsync(bad, command, _ => throw new Exception("Service sampled")) is
                { Success: false, ProblemCode: PrivilegedProblemCode.InvalidRequest } && command.calls == 0,
                "Mixed or uncorrelated read reached native status");

        var channel = new Transport(command, sample);
        var reader = new HelperTailscaleNodeReader(channel);
        var evidence = await reader.ReadAsync(default);
        TestAssert.Assert(evidence is { State: Connected, Instance.Length: 64, PeersComplete: true } &&
            command.calls == 1, "Helper lost native evidence");
        command.result = new("observed", json.Replace("\"Running\"", "\"NeedsLogin\",\"AuthURL\":\"sensitive-challenge\""));
        TestAssert.Assert(await reader.ReadAsync(default) is { State: NeedsLogin, PendingChallenge: true, Status.Self: null },
            "Challenge missing or stale account exposed");
        channel.Alter = r => r with { TailscaleNode = r.TailscaleNode! with { State = Connected } };
        TestAssert.Assert((await reader.ReadAsync(default)).State == InvalidResponse, "Contradictory node accepted");
        channel.Alter = r => r with { Version = "wrong" };
        TestAssert.Assert((await reader.ReadAsync(default)).State == InvalidResponse, "Foreign version accepted");
        channel.Alter = r => r with { OutputBase64 = "extra" };
        TestAssert.Assert((await reader.ReadAsync(default)).State == InvalidResponse, "Mixed Helper reply accepted");
        channel.Alter = _ => new(false, ProblemCode: PrivilegedProblemCode.TimedOut);
        TestAssert.Assert((await reader.ReadAsync(default)).State == TimedOut, "Helper timeout implied logout");
        Console.WriteLine("PASS Tailscale fixed service identity, closed Helper request, private roundtrip and malformed responses.");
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
            connected.Replace("{}", """{"key":0}"""), withPeer.Replace("sensitive-peer", "sensitive-node"),
            withPeer.Replace("\"Online\":false", "\"Online\":false,\"Expired\":\"true\""),
            withPeer.Replace("\"Online\":false", "\"Online\":false,\"ExitNodeOption\":1"),
            withPeer.Replace("\"Online\":false", "\"Online\":false,\"KeyExpiry\":false"),
            withPeer.Replace("\"Online\":false", "\"Online\":false,\"TailscaleIPs\":[42]"),
            withPeer.Replace("\"Online\":false", "\"Online\":false,\"ExitNode\":null") })
            TestAssert.Assert(await Expect(Connected, partial) is { PeersComplete: false,
                Status: { Self.Id: "sensitive-node", Peers: null } }, "Peer gap erased identity or became an empty list");
        await TransportAsync(connected);
        source.during = () => service = service with { Instance = "replacement" };
        TestAssert.Assert((await Expect(Changed, connected)).Status == null, "Service restart leaked a late node");
        using var stop = new CancellationTokenSource();
        source.during = stop.Cancel;
        try { await probe.ReadAsync(stop.Token); throw new Exception("Cancelled probe returned a node"); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        Console.WriteLine("PASS Tailscale read-only probe: service continuity, sign-in states, peer gaps, privacy and cancellation.");
    }
}
