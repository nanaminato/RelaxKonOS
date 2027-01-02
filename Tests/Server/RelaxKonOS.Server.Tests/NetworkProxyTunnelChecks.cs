using RelaxKonOS.Server.Observations;
using RelaxKonOS.ServerModule.Proxy.Contracts;
using RelaxKonOS.ServerModule.Tunnels.Contracts;
using RelaxKonOS.ServerModule.Tunnels;
using RelaxKonOS.Protocol.Proxy;
internal static class NetworkProxyTunnelChecks
{
internal static void VerifyTunnelProtocolContract()
{
    TestAssert.Assert(TunnelApiRoutes.Tunnels == "/api/v1.0/tunnels", "Tunnel API base route changed unexpectedly.");
    var profile = new TunnelServerProfileDto(Guid.NewGuid(), "edge", "frps.example.test", 7000,
        TunnelAuthKind.Token, true, TunnelTlsMode.Default, TunnelRuntimeMode.External, "/opt/frp/frpc", 3,
        DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, "fixture-profile-token");
    var json = JsonSerializer.Serialize(profile, RelaxKonOS.Protocol.Common.RelaxKonOsJsonOptions.Default);
    TestAssert.Assert(json.Contains("fixture-profile-token", StringComparison.Ordinal),
        "Tunnel profile DTO must return the saved Token.");
    TestAssert.Assert(json.Contains("tokenConfigured", StringComparison.Ordinal), "Safe tunnel profile DTO lost configured-state indicator.");
    var definition = new TunnelDefinitionDto(Guid.NewGuid(), profile.Id, "ssh", "frp", TunnelProtocol.Tcp, "127.0.0.1", 22, 6000, null, true, false, false, 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
    var roundTrip = JsonSerializer.Deserialize<TunnelDefinitionDto>(JsonSerializer.Serialize(definition, RelaxKonOS.Protocol.Common.RelaxKonOsJsonOptions.Default), RelaxKonOS.Protocol.Common.RelaxKonOsJsonOptions.Default);
    TestAssert.Assert(roundTrip?.Protocol == TunnelProtocol.Tcp && roundTrip.RemotePort == 6000, "Tunnel desired-state DTO JSON contract changed.");
}

internal static void VerifyProxyProtocolContract()
{
    TestAssert.Assert(ProxyApiRoutes.Proxy == "/api/v1.0/proxy" && ProxyApiRoutes.ProfilePattern.StartsWith("/profiles/", StringComparison.Ordinal),
        "Proxy routes must keep one versioned public base and group-relative patterns.");
    TestAssert.Assert(ProxyApiRoutes.Traffic == ProxyApiRoutes.Proxy + "/traffic", "Proxy traffic route changed unexpectedly.");
    var overview = new ProxyOverviewDto("test-engine", new(true, true, true, true, true, true), new(true, true, false, false, false, true, new(true, false, true, false)),
        new("test-engine", ProxyRuntimeMode.Managed, ProxyRuntimeState.Running, "1.0.0", null, true, false),
        new(ProxyRuntimeState.Running, ProxyTunState.Disabled, ProxyHealthState.Healthy, true, true, true), ProxyOperatingMode.ListenerOnly,
        new(Guid.NewGuid(), "profile", "test-engine", true, 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow), 0, new(false, false, null));
    var json = JsonSerializer.Serialize(overview, RelaxKonOS.Protocol.Common.RelaxKonOsJsonOptions.Default);
    TestAssert.Assert(!json.Contains("secret", StringComparison.OrdinalIgnoreCase) && !json.Contains("token", StringComparison.OrdinalIgnoreCase)
        && !json.Contains("yaml", StringComparison.OrdinalIgnoreCase) && !json.Contains("\"externalPath\"", StringComparison.OrdinalIgnoreCase),
        "Proxy public contracts must not serialize secret, raw configuration, or host-path material.");
    var codes = typeof(ProxyProblemCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(field => field.GetRawConstantValue() as string ?? string.Empty).ToArray();
    TestAssert.Assert(codes.Length > 0 && codes.All(code => code.StartsWith("proxy.", StringComparison.Ordinal)
        && code == code.ToLowerInvariant() && code.Count(character => character == '.') == 1), "Proxy problem codes must be lower-case dotted values.");
}

internal static async Task VerifyMihomoControllerSafetyAsync()
{
    var publicBindingRejected = false;
    try { _ = new MihomoControllerClient(new HttpClient(), new StaticProxySecretStore(), new MihomoControllerOptions { Endpoint = new Uri("http://198.51.100.9:9090") }); }
    catch (InvalidOperationException) { publicBindingRejected = true; }
    TestAssert.Assert(publicBindingRejected, "Public controller binding was accepted.");

    string? authorization = null;
    HttpMethod? routingMethod = null;
    string? routingPayload = null;
    var tunPayload = "{}";
    var handler = new DelegateHandler(async request =>
    {
        authorization = request.Headers.Authorization?.ToString();
        if (request.RequestUri!.AbsolutePath == "/configs" && request.Content is { } content)
        {
            routingMethod = request.Method;
            routingPayload = await content.ReadAsStringAsync();
        }
        var payload = request.RequestUri!.PathAndQuery switch
        {
            "/proxies" => "{\"proxies\":{\"AUTO\":{\"type\":\"Selector\",\"now\":\"node-a\",\"all\":[\"node-a\",\"node-b\"]}}}",
            "/traffic" => "{\"up\":12,\"down\":34}",
            "/connections" => "{\"downloadTotal\":78,\"uploadTotal\":56,\"connections\":null,\"memory\":90}",
            "/configs" => tunPayload,
            _ when request.RequestUri.PathAndQuery.StartsWith("/logs", StringComparison.Ordinal) => "{\"type\":\"info\",\"payload\":\"Authorization: Bearer controller-secret token=private-value\"}\n",
            _ => "{}",
        };
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(payload, Encoding.UTF8, "application/json") };
    });
    var client = new MihomoControllerClient(new HttpClient(handler), new StaticProxySecretStore(), new MihomoControllerOptions { Endpoint = new Uri("http://127.0.0.1:9090/") });
    TestAssert.Assert(string.IsNullOrEmpty(await client.SetRoutingModeAsync(ProxyRoutingMode.Direct, () => Task.FromResult(true), default))
        && routingMethod == HttpMethod.Patch && routingPayload == "{\"mode\":\"direct\"}",
        "Routing mode must send only a native config patch and avoid a full Mihomo reload.");
    TestAssert.Assert(await client.GetTunEnabledAsync(default) is { Succeeded: true, Value: false },
        "An omitted TUN block represents an unconfigured adapter.");
    foreach (var malformed in new[] { "[]", "{\"tun\":false}", "{\"tun\":{\"enable\":\"false\"}}" })
    {
        tunPayload = malformed;
        TestAssert.Assert((await client.GetTunEnabledAsync(default)).ProblemCode == ProxyProblemCodes.ControllerResponseInvalid,
            "An invalid TUN response must not become proof of a disabled adapter.");
    }
    var groups = await client.GetGroupsAsync(CancellationToken.None);
    TestAssert.Assert(groups.Succeeded && groups.Value!.Single().Selected == "node-a", "Mihomo groups were not mapped to neutral contracts.");
    var traffic = await client.GetTrafficAsync(CancellationToken.None);
    TestAssert.Assert(traffic is { UploadBytesPerSecond: 12, DownloadBytesPerSecond: 34, UploadTotalBytes: 56, DownloadTotalBytes: 78, MemoryBytes: 90 },
        "Mihomo traffic was not mapped to neutral counters.");
    var emptyConnections = await client.GetConnectionsAsync(CancellationToken.None);
    TestAssert.Assert(emptyConnections.Succeeded && emptyConnections.Value!.Count == 0, "Mihomo null tracker slice must represent an empty connection list.");
    TestAssert.Assert(await client.GetConnectionCountAsync(default) is { Succeeded: true, Value: 0 },
        "Mihomo null tracker slice must also represent a zero overview count.");
    var logs = await client.GetLogsAsync(10, CancellationToken.None);
    var log = logs.Value?.Single();
    TestAssert.Assert(logs.Succeeded && log is not null && !log.Message.Contains("controller-secret", StringComparison.Ordinal)
        && !log.Message.Contains("private-value", StringComparison.Ordinal), "Mihomo controller logs were not sanitized.");
    TestAssert.Assert(authorization == "Bearer controller-secret", "Controller secret was not kept in the Server-only authorization header.");

    var unauthorizedHandler = new DelegateHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)));
    var unauthorizedClient = new MihomoControllerClient(new HttpClient(unauthorizedHandler), new StaticProxySecretStore(), new MihomoControllerOptions { Endpoint = new Uri("http://127.0.0.1:9090/") });
    var unauthorized = await unauthorizedClient.IsReachableAsync(CancellationToken.None);
    TestAssert.Assert(!unauthorized.Succeeded && unauthorized.ProblemCode == ProxyProblemCodes.ControllerAuthenticationFailed,
        "A controller 401 was not exposed as an authentication failure.");

    var calls = 0;
    string? reloadPayload = null;
    var interruptedReloadHandler = new DelegateHandler(async request =>
    {
        calls++;
        if (calls == 1)
        {
            reloadPayload = await request.Content!.ReadAsStringAsync();
            throw new HttpRequestException("The controller restarted during reload.");
        }
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
    });
    var interruptedReloadClient = new MihomoControllerClient(new HttpClient(interruptedReloadHandler), new StaticProxySecretStore(), new MihomoControllerOptions { Endpoint = new Uri("http://127.0.0.1:9090/") });
    TestAssert.Assert(await interruptedReloadClient.ReloadAsync(CancellationToken.None) == ProxyProblemCodes.RecoveryRequired
        && calls == 1 && reloadPayload == "{\"path\":\"\",\"payload\":\"\"}",
        "An interrupted reload must preserve its unknown outcome without a liveness substitution or another write.");

    var rejectedReloadHandler = new DelegateHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
    {
        Content = new StringContent("{\"message\":\"invalid TUN configuration\"}"),
    }));
    var rejectedReloadClient = new MihomoControllerClient(new HttpClient(rejectedReloadHandler), new StaticProxySecretStore(), new MihomoControllerOptions { Endpoint = new Uri("http://127.0.0.1:9090/") });
    TestAssert.Assert(await rejectedReloadClient.ReloadAsync(CancellationToken.None) == ProxyProblemCodes.ConfigApplyFailed,
        "An HTTP configuration rejection was misclassified as an unavailable controller.");
    using var failedReloadClient = new MihomoControllerClient(new HttpClient(new DelegateHandler(_ =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)))), new StaticProxySecretStore(),
        new MihomoControllerOptions { Endpoint = new Uri("http://127.0.0.1:9090/") });
    TestAssert.Assert(await failedReloadClient.ReloadAsync(CancellationToken.None) == ProxyProblemCodes.RecoveryRequired,
        "A server failure must leave the reload outcome unknown.");
}

internal static async Task VerifyMihomoLiveStreamsAsync()
{
    var options = new MihomoControllerOptions { Endpoint = new Uri("http://127.0.0.1:9090/"), TimeoutSeconds = 2 };
    var handler = new DelegateHandler(request => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StreamContent(new OpenControllerStream(request.RequestUri!.AbsolutePath switch
        {
            "/traffic" => "{\"up\":12,\"down\":34,\"upTotal\":999,\"downTotal\":999}\n",
            "/connections" => "{\"downloadTotal\":78,\"uploadTotal\":56,\"connections\":[{\"id\":\"fixture\",\"metadata\":{\"network\":\"tcp\",\"sourceIP\":\"::1\",\"sourcePort\":\"1234\",\"destinationIP\":\"192.0.2.1\",\"destinationPort\":\"443\",\"host\":\"example.test\"},\"rule\":\"Domain\",\"chains\":[\"DIRECT\"],\"start\":\"2026-10-02T00:00:00Z\"}],\"memory\":90}",
            _ => "{\"type\":\"info\",\"payload\":\"token=private-value\"}\n",
        }, complete: request.RequestUri.AbsolutePath == "/connections")),
    }));
    var client = new MihomoControllerClient(new HttpClient(handler), new StaticProxySecretStore(), options);
    var watch = System.Diagnostics.Stopwatch.StartNew();
    var traffic = await client.GetTrafficAsync(CancellationToken.None);
    TestAssert.Assert(traffic is { ProblemCode: "", UploadTotalBytes: 56, DownloadTotalBytes: 78, MemoryBytes: 90 }
        && watch.Elapsed < TimeSpan.FromSeconds(1),
        "An endless flow stream must return its first sample without waiting for EOF.");
    async Task<ProxyTrafficDto> SampleAsync(string snapshot)
    {
        using var sampler = new MihomoControllerClient(new HttpClient(new DelegateHandler(request =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new OpenControllerStream(
                    request.RequestUri!.AbsolutePath == "/traffic" ? "{\"up\":12,\"down\":34}\n" : snapshot,
                    complete: true, chunkSize: 7))
            }))), new StaticProxySecretStore(), options);
        return await sampler.GetTrafficAsync(default);
    }
    var many = string.Join(",", Enumerable.Repeat("""{"id":"ignored","metadata":{"memory":111}}""", 2_001));
    TestAssert.Assert(await SampleAsync("{\"uploadTotal\":56,\"downloadTotal\":78,\"connections\":[" + many + "],\"memory\":90}")
        is { ProblemCode: "", UploadTotalBytes: 56, DownloadTotalBytes: 78, MemoryBytes: 90 },
        "Statistics must read the fragmented root footer without projecting the connection array.");
    foreach (var malformed in new[]
    {
        """{"uploadTotal":56,"downloadTotal":78,"connections":null}""",
        """{"uploadTotal":56,"uploadTotal":57,"downloadTotal":78,"memory":90,"connections":null}""",
        """{"uploadTotal":56,"downloadTotal":-1,"memory":90,"connections":null}""",
        """{"uploadTotal":56,"downloadTotal":78,"memory":90,"connections":[{"id":"truncated"}"""
    })
        TestAssert.Assert((await SampleAsync(malformed)).ProblemCode == ProxyProblemCodes.ControllerResponseInvalid,
            "Invalid or incomplete statistics must not be published as complete traffic metrics.");
    var connections = await client.GetConnectionsAsync(CancellationToken.None);
    TestAssert.Assert(connections.Value?.Single() is { Id: "fixture", Network: "tcp", Source: "[::1]:1234",
            Destination: "example.test:443", Rule: "Domain", Chains: "DIRECT" } entry
        && entry.StartedAt == new DateTimeOffset(2026, 10, 2, 0, 0, 0, TimeSpan.Zero),
        "Connection metadata, host and endpoint ports were not mapped.");
    TestAssert.Assert(await client.GetConnectionCountAsync(default) is { Succeeded: true, Value: 1 },
        "Overview counts the same bounded connection records as the detailed view.");
    MihomoControllerClient Snapshot(string payload, bool complete = true, int chunkSize = int.MaxValue) =>
        new(new HttpClient(new DelegateHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StreamContent(new OpenControllerStream(payload, complete, chunkSize)) }))),
            new StaticProxySecretStore(), new MihomoControllerOptions { TimeoutSeconds = 1 });
    using (var fragmented = Snapshot("""{"other":{"connections":null},"connections":[{"id":"first"},{"id":""},{"id":"second"}],"tail":[true]}""", chunkSize: 7))
    {
        TestAssert.Assert(await fragmented.GetConnectionCountAsync(default) is { Succeeded: true, Value: 2 }
            && (await fragmented.GetConnectionsAsync(default)).Value?.Select(item => item.Id).SequenceEqual(["first", "second"]) == true,
            "Split JSON tokens and records must preserve count and detail order.");
    }
    using (var ids = Snapshot("""
        {"connections":[{"id":"lost","id":null},{"metadata":{"id":"nested"}},{"id":"\u2003"},
          {"id":["",null," "]},{"id":["",["nested"],9]},{"id":42,"\u0069d":"last"},{"id":["one",{},["nested"]]}]}
        """, chunkSize: 5))
    {
        var detail = await ids.GetConnectionsAsync(default);
        TestAssert.Assert(await ids.GetConnectionCountAsync(default) is { Succeeded: true, Value: 3 }
            && detail.Value?.Select(item => item.Id).SequenceEqual([", ", "last", "one"]) == true,
            "Token-only counting must preserve detail semantics for duplicate, escaped, nested and array IDs.");
    }
    using (var projected = Snapshot("""
        {"connections":[{"id":"projected","metadata":null,"start":42,"start":"invalid-date",
          "\u006detadata":{"network":"tcp","network":"udp","host":" ","sourceIP":"192.0.2.1",
            "sourcePort":"22","destinationIP":"2001:db8::1","destinationPort":"443"},
          "unknown":{"metadata":{"network":"ignored"}},"rule":["Domain",null,"Exact"],
          "chains":["PROXY",["ignored"],"DIRECT"]},{"id":" ","metadata":null}]}
        """, chunkSize: 7))
    using (var badMetadata = Snapshot("""{"connections":[{"id":"invalid","metadata":{},"metadata":null}]}"""))
    {
        TestAssert.Assert((await projected.GetConnectionsAsync(default)).Value?.Single() is
            { Id: "projected", Network: "udp", Source: "192.0.2.1:22", Destination: "[2001:db8::1]:443",
                Rule: "Domain,Exact", Chains: "PROXY,DIRECT" } projection && projection.StartedAt == DateTimeOffset.MinValue,
            "Fragmented projection must decode only the final matching fields and keep the existing endpoint and array semantics.");
        TestAssert.Assert((await badMetadata.GetConnectionsAsync(default)).ProblemCode == ProxyProblemCodes.ControllerResponseInvalid,
            "A non-object final metadata value must still invalidate the detail response for a projected connection.");
    }
    var capped = string.Join(",", Enumerable.Repeat("""{"id":"one"}""", 2_001));
    using (var large = Snapshot("{\"connections\":[" + capped + "]}"))
    using (var truncated = Snapshot("{\"connections\":[" + capped + "]"))
    {
        TestAssert.Assert(await large.GetConnectionCountAsync(default) is { Succeeded: true, Value: 2_000 }
            && (await truncated.GetConnectionCountAsync(default)).ProblemCode == ProxyProblemCodes.ControllerResponseInvalid,
            "The record cap must preserve output bounds while still rejecting a truncated response.");
    }
    using (var oversizedRecord = Snapshot("{\"connections\":[{\"id\":\"" + new string('x', 262_145) + "\"}]}"))
    using (var duplicate = Snapshot("""{"connections":null,"connections":[]}"""))
    using (var stalled = Snapshot("""{"connections":[{"id":"one"}""", complete: false))
    {
        TestAssert.Assert((await oversizedRecord.GetConnectionCountAsync(default)).ProblemCode == ProxyProblemCodes.ControllerResponseInvalid
            && (await duplicate.GetConnectionCountAsync(default)).ProblemCode == ProxyProblemCodes.ControllerResponseInvalid,
            "Oversized records and ambiguous envelopes must be rejected.");
        TestAssert.Assert((await stalled.GetConnectionCountAsync(default)).ProblemCode == ProxyProblemCodes.ControllerTimeout,
            "A stalled snapshot must not return a partial count.");
        using var caller = new CancellationTokenSource();
        var pending = stalled.GetConnectionsAsync(caller.Token);
        caller.Cancel();
        try { await pending; throw new InvalidOperationException("A cancelled snapshot returned a result."); }
        catch (OperationCanceledException) when (pending.IsCanceled) { }
    }
    var logs = await client.GetLogsAsync(1, CancellationToken.None);
    TestAssert.Assert(logs.Succeeded && logs.Value!.Count == 1 && !logs.Value[0].Message.Contains("private-value"),
        "A live NDJSON log must be sampled and sanitized without EOF.");
    var quietClient = new MihomoControllerClient(new HttpClient(new QuietControllerHandler()), new StaticProxySecretStore(), options);
    var quietLogs = await quietClient.GetLogsAsync(10, CancellationToken.None);
    TestAssert.Assert(quietLogs.Succeeded && quietLogs.Value!.Count == 0, "A quiet log window was reported as a timeout failure.");
    using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
    var propagated = false;
    try { await client.GetTrafficAsync(cancelled.Token); } catch (OperationCanceledException) { propagated = true; }
    TestAssert.Assert(propagated, "Caller cancellation must propagate out of live sampling.");
    var oversized = new MihomoControllerClient(new HttpClient(new DelegateHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StreamContent(new OpenControllerStream(new string('x', 65_537))) }))), new StaticProxySecretStore(), options);
    TestAssert.Assert((await oversized.GetTrafficAsync(CancellationToken.None)).ProblemCode == ProxyProblemCodes.ControllerResponseInvalid,
        "A stream without a bounded JSON line was accepted.");
    var unauthorized = new MihomoControllerClient(new HttpClient(new DelegateHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)))), new StaticProxySecretStore(), options);
    TestAssert.Assert((await unauthorized.GetLogsAsync(10, CancellationToken.None)).ProblemCode == ProxyProblemCodes.ControllerAuthenticationFailed,
        "Stream authentication errors must remain distinguishable from quiet logs.");
    var failedRead = await unauthorized.GetConnectionsAsync(CancellationToken.None);
    TestAssert.Assert(!failedRead.Succeeded && failedRead.ProblemCode == ProxyProblemCodes.ControllerAuthenticationFailed,
        "A failed connection read must retain its authentication error.");
    var gate = new ProxyConnectionExecutionGate(TimeSpan.FromMilliseconds(50));
    var (code, retainedEntry) = await VerifyConnectionParserDrainAsync(gate);
    for (var i = 0; code.IsAlive && i < 50; i++)
    {
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        await Task.Delay(20);
    }
    TestAssert.Assert(!code.IsAlive && retainedEntry.Id == "kept",
        "The idle connection parser must release its private assembly even while the Host keeps a projected entry.");
    var awake = await gate.ReadAsync(new MemoryStream("""{"connections":[{"id":"new"}]}"""u8.ToArray()), null, default);
    TestAssert.Assert(awake == 1 && gate.CurrentCode is { } next && !ReferenceEquals(next, code),
        "A subsequent connection snapshot must wake fresh parser code.");
    await VerifyConnectionParserBudgetAsync();
    await VerifyOverviewFailureCollectionAsync();
}

private static async Task VerifyOverviewFailureCollectionAsync()
{
    var gate = new ProxyConnectionExecutionGate(TimeSpan.FromMilliseconds(50));
    var (code, failure) = await FailAsync();
    for (var i = 0; code.IsAlive && i < 50; i++)
    {
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        await Task.Delay(20);
    }
    TestAssert.Assert(!code.IsAlive && failure.InnerException is null
        && !failure.ToString().Contains("fixture-private-error", StringComparison.Ordinal),
        "A retained overview failure must carry a neutral Host exception and permit collection of the old code.");
    Console.WriteLine("PASS PROXY OVERVIEW FAILURE COLLECTION: retained Host error does not keep the old read code alive");

    async Task<(WeakReference Code, Exception Failure)> FailAsync()
    {
        using var lease = gate.AcquireOverview();
        var code = gate.CurrentCode ?? throw new InvalidOperationException("Expected the shared read code.");
        var reads = new ProxyOverviewReads(_ => Task.FromException(new IOException("fixture-private-error")),
            _ => throw new NotSupportedException(), _ => throw new NotSupportedException(),
            _ => throw new NotSupportedException(), _ => throw new NotSupportedException(), _ => throw new NotSupportedException());
        try { await lease.ReadAsync(reads, default); }
        catch (InvalidOperationException failure) when (failure.Message == "Proxy overview observation failed.") { return (code, failure); }
        throw new InvalidOperationException("The overview execution unexpectedly succeeded.");
    }
}

private static async Task VerifyConnectionParserBudgetAsync()
{
    var gate = new ProxyConnectionExecutionGate(TimeSpan.FromMilliseconds(100));
    using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    var retained = new List<object>();
    for (var i = 0; i < ProxyConnectionExecutionGate.MaximumOutstandingGenerations; i++)
    {
        var (reference, _) = await VerifyConnectionParserDrainAsync(gate);
        retained.Add(reference.Target ?? throw new InvalidOperationException("Expected the current parser generation."));
        if (i + 1 < ProxyConnectionExecutionGate.MaximumOutstandingGenerations)
            while (gate.CurrentCode is not null) await Task.Delay(10, budget.Token);
    }
    var current = gate.CurrentCode;
    await Task.Delay(250, budget.Token);
    await gate.ReadAsync(new MemoryStream("""{"connections":null}"""u8.ToArray()), null, budget.Token);
    TestAssert.Assert(current is not null && ReferenceEquals(current, gate.CurrentCode),
        "A full pending-collection budget must retain the current parser and continue serving reads.");
    GC.KeepAlive(retained);
}

private static async Task<(WeakReference Code, ProxyConnectionSnapshotEntry Entry)> VerifyConnectionParserDrainAsync(ProxyConnectionExecutionGate gate)
{
    var stream = new CleanupSnapshotStream();
    ProxyConnectionSnapshotEntry entry = default;
    var pending = gate.ReadAsync(stream, result => entry = result, default);
    try
    {
        await stream.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var original = gate.CurrentCode ?? throw new InvalidOperationException("The parser generation was not admitted.");
        await Task.Delay(150);
        await gate.ReadAsync(new MemoryStream("""{"connections":null}"""u8.ToArray()), null, default);
        TestAssert.Assert(!pending.IsCompleted && ReferenceEquals(original, gate.CurrentCode),
            "A pending stream cleanup must hold the same parser generation for overlapping reads.");
        return (original, entry);
    }
    finally { stream.Release.TrySetResult(); await pending.WaitAsync(TimeSpan.FromSeconds(5)); }
}

private sealed class CleanupSnapshotStream() : MemoryStream("""{"connections":[{"id":"kept"}]}"""u8.ToArray())
{
    internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public override async ValueTask DisposeAsync()
    {
        Entered.TrySetResult();
        await Release.Task;
        await base.DisposeAsync();
    }
}

internal static async Task VerifyMihomoProxyGroupOrderingAsync(string root)
{
    var paths = new TestProxyPaths(Path.Combine(root, "mihomo-group-order"));
    Directory.CreateDirectory(paths.GetProtectedConfigurationDirectory());
    await File.WriteAllTextAsync(Path.Combine(paths.GetProtectedConfigurationDirectory(), "active.yaml"), """
        proxy-groups:
          - { name: 节点选择, type: select, proxies: [自动选择] }
          - name: 自动选择
            type: url-test
          - { name: ChatGPT, type: select, proxies: [节点选择] }
        rules: []
        """);

    var controller = new StaticGroupMihomoController(
    [
        new ProxyGroupDto("自动选择", "url-test", null, []),
        new ProxyGroupDto("ChatGPT", "select", null, []),
        new ProxyGroupDto("节点选择", "select", null, []),
    ]);
    var groups = await MihomoProxyGroupOrder.ReadGroupsAsync(controller, paths, CancellationToken.None);
    TestAssert.Assert(groups.Select(group => group.Name).SequenceEqual(["节点选择", "自动选择", "ChatGPT"]),
        "Mihomo proxy groups did not retain the order from active.yaml.");
}

internal static async Task VerifyProxyDiagnosticLogsAsync(string root)
{
    var diagnostics = new ProxyDiagnosticLogStore(new TestProxyPaths(Path.Combine(root, "proxy-diagnostics")));
    await diagnostics.WriteAsync("warning", "Managed Mihomo service start failed: token=private-value", CancellationToken.None);
    var entries = await diagnostics.ReadAsync(10, CancellationToken.None);
    TestAssert.Assert(entries.Count == 1 && entries[0].Level == "warning" && !entries[0].Message.Contains("private-value", StringComparison.Ordinal)
        && entries[0].Message.Contains("[REDACTED]", StringComparison.Ordinal), "Proxy installation diagnostics were not retained and sanitized.");

    var combined = await MihomoLogReader.ReadAsync(new HealthyMihomoController(), diagnostics, 10, CancellationToken.None);
    TestAssert.Assert(combined.Any(entry => entry.Message.Contains("Managed Mihomo service start failed", StringComparison.Ordinal)),
        "Proxy diagnostic logs were not exposed when the controller log was unavailable.");
}

// The fixed-manifest Mihomo installer was deleted when the MR-03 ledger took over installing
// Mihomo (Mihomo runtime status stays read-only). Redirect refusal,
// archive traversal and controller readiness are covered on the ledger path, so those old
// fixed-manifest assertions were removed rather than kept as permanently failing stubs.
internal static async Task VerifyLinuxMihomoRuntimeLinkActivationAsync(string root)
{
    if (!OperatingSystem.IsLinux() || MihomoRuntimeManifest.CurrentRid() != "linux-x64") return;

    var paths = new TestProxyPaths(Path.Combine(root, "mihomo-link-activation"));
    var versions = paths.GetEngineVersionsDirectory(MihomoEngine.Id);
    var releaseId = MihomoRuntimeManifest.SupportedVersion + "-linux-x64";
    var release = Path.Combine(versions, releaseId);
    var previous = Path.Combine(versions, "previous-release");
    var active = Path.Combine(versions, "current");
    var temporary = active + ".new";
    Directory.CreateDirectory(release);
    Directory.CreateDirectory(previous);
    await File.WriteAllTextAsync(Path.Combine(release, "mihomo"), "fixture");
    Directory.CreateSymbolicLink(active, previous);
    Directory.CreateSymbolicLink(temporary, previous);

    var operations = new NativeMihomoPrivilegedOperations(paths);
    var result = await operations.InstallRuntimeAsync(new InstallProxyRuntimeOperation(MihomoEngine.Id, MihomoRuntimeManifest.SupportedVersion, releaseId), CancellationToken.None);

    TestAssert.Assert(result.Succeeded, "Managed Mihomo could not atomically activate a directory symbolic link on Linux.");
    TestAssert.Assert(!File.Exists(temporary) && !Directory.Exists(temporary), "Managed Mihomo activation left its temporary symbolic link behind.");
    TestAssert.Assert(Path.GetFullPath(Path.Combine(versions, new DirectoryInfo(active).LinkTarget!)) == Path.GetFullPath(release),
        "Managed Mihomo activation did not atomically replace the active runtime link.");
}

internal static void VerifyFrpTomlSafety()
{
    using var execution = new CollectibleTunnelExecution();
    TestAssert.Assert(execution.Module.ValidateDefinition(new(Guid.Empty, "bad\nname", TunnelProtocol.Tcp, "127.0.0.1", 22, 6000, null, true, false, false)) == "tunnel.definition_invalid",
        "Tunnel name validation allowed TOML control characters.");
    TestAssert.Assert(execution.Module.ValidateDefinition(new(Guid.Empty, "http", TunnelProtocol.Http, "::1", 8080, null, "app.example.test", true, false, false)) is null,
        "IPv6 loopback HTTP tunnel was rejected.");
    var profile = new TunnelServerProfileDto(Guid.NewGuid(), "edge", "frps.example.test", 7000, TunnelAuthKind.Token, true,
        TunnelTlsMode.Force, TunnelRuntimeMode.Managed, null, 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
    var tunnel = new TunnelDefinitionDto(Guid.NewGuid(), profile.Id, "api", "frp", TunnelProtocol.Https, "::1", 8443,
        null, "app.example.test", true, true, true, 1, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
    var toml = execution.Module.GenerateConfiguration(profile, [tunnel], "token-with-\\-and-\"quote");
    TestAssert.Assert(toml.Contains("token = \"token-with-\\\\-and-\\\"quote\"", StringComparison.Ordinal), "FRP TOML token escaping changed.");
    TestAssert.Assert(toml.Contains("customDomains = [\"app.example.test\"]", StringComparison.Ordinal) && toml.Contains("[proxies.transport]", StringComparison.Ordinal),
        "FRP TOML generator lost HTTPS domain or transport options.");
    var key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
    var parsed = FrpcConfigurationReader.Read(System.Text.Encoding.UTF8.GetBytes(toml), key);
    TestAssert.Assert(parsed is { TokenDeclared: true, ServerPort: 7000,
        Proxies: [{ Name: "api", Protocol: TunnelProtocol.Https, LocalPort: 8443, RemotePort: null }] },
        "Generated HTTPS configuration not recognized.");
    var projection = System.Text.Json.JsonSerializer.Serialize(parsed);
    TestAssert.Assert(!projection.Contains("token-with-") && !projection.Contains("example.test") && !projection.Contains("::1"),
        "Native projection exposed private fields.");
    var plain = execution.Module.GenerateConfiguration(profile with { AuthKind = TunnelAuthKind.None, TlsMode = TunnelTlsMode.Default },
        [tunnel with { Protocol = TunnelProtocol.Tcp, RemotePort = 6000, Domain = null, Compression = false, Encryption = false }], null);
    var tcp = FrpcConfigurationReader.Read(System.Text.Encoding.UTF8.GetBytes(plain), key);
    TestAssert.Assert(tcp is { TokenDeclared: false, Proxies: [{ Protocol: TunnelProtocol.Tcp, RemotePort: 6000 }] }
        && tcp.ServerRef == parsed!.ServerRef, "Unexpected TCP projection.");
    foreach (var unsupported in new[] { toml + "\nincludes = [\"other.toml\"]", toml.Replace("api", "{{ .Envs.NAME }}"),
        toml.Replace("api", "$" + "{NAME}"), toml.Replace("https", "plugin"), toml.Replace("8443", "65536"),
        toml.Replace("7000", "07000"), toml + toml[toml.IndexOf("[[proxies]]", StringComparison.Ordinal)..],
        toml.Replace("serverAddr", "unknown"), toml.Replace("token = ", "token = \"first\"\ntoken = ") })
        TestAssert.Assert(FrpcConfigurationReader.Read(System.Text.Encoding.UTF8.GetBytes(unsupported), key) == null,
            "Ambiguous frpc configuration accepted.");
    TestAssert.Assert(FrpcConfigurationReader.Read([0xff], key) == null &&
        FrpcConfigurationReader.Read(new byte[1048577], key) == null, "Invalid FRP input accepted.");
}

internal static async Task VerifyFrpRuntimeInstallAndRollbackAsync(string root)
{
    if (OperatingSystem.IsWindows())
        await VerifyFrpApplyLifecycleAsync(root, new TestHostEnvironment(root), new ManagedFrpsChecks.FixtureRuntime("fixture"));
    if (!OperatingSystem.IsLinux()) return;
    var archive = CreateFrpFixtureArchive();
    var secondArchive = CreateFrpFixtureArchive("0.71.1");
    var secondDigest = Convert.ToHexString(SHA256.HashData(secondArchive)).ToLowerInvariant();
    var digest = Convert.ToHexString(SHA256.HashData(archive)).ToLowerInvariant();
    var releases = new[]
    {
        new FrpRuntimeRelease { Version = "v0.71.0", Rid = "linux-x64", Url = "https://github.com/fatedier/frp/releases/download/v0.71.0/frp_0.71.0_linux_amd64.tar.gz", Sha256 = digest, ArchiveFormat = "tar.gz" },
        new FrpRuntimeRelease { Version = "v0.71.1", Rid = "linux-x64", Url = "https://github.com/fatedier/frp/releases/download/v0.71.1/frp_0.71.1_linux_amd64.tar.gz", Sha256 = secondDigest, ArchiveFormat = "tar.gz" },
    };
    var runtimeRoot = Path.Combine(root, "frp-runtime"); Directory.CreateDirectory(runtimeRoot);
    var env = new TestHostEnvironment(runtimeRoot);
    var manager = new FrpRuntimeManager(env, new FixtureHttpClientFactory(archive, pinnedPayloads: new Dictionary<string, byte[]> { ["v0.71.0"] = archive, ["v0.71.1"] = secondArchive }), Options.Create(new FrpRuntimeOptions { Releases = releases }), new RelaxKonOS.Server.Privileged.ManagedRuntimeOperations(new CapturingPrivilegedTransport()), new TestRuntimeDownloadProxyProvider());
    var first = await manager.InstallManagedFrpcAsync("v0.71.0", new SilentInstallationProgress(), CancellationToken.None);
    TestAssert.Assert(first.Succeeded, "Verified FRP fixture did not install.");
    await VerifyFrpApplyLifecycleAsync(root, env, manager);
    var second = await manager.InstallManagedFrpcAsync("v0.71.1", new SilentInstallationProgress(), CancellationToken.None);
    TestAssert.Assert(second.Succeeded, "Second verified FRP fixture did not install.");
    var active = await manager.GetManagedFrpcStatusAsync(CancellationToken.None);
    TestAssert.Assert(active.Version == "v0.71.1" && active.PreviousVersion == "v0.71.0" && active.IntegrityVerified, "Runtime activation did not preserve previous version state.");
    var rolledBack = await manager.RollbackManagedFrpcAsync(CancellationToken.None);
    TestAssert.Assert(rolledBack.Succeeded && (await manager.GetManagedFrpcStatusAsync(CancellationToken.None)).Version == "v0.71.0", "Runtime rollback did not restore verified previous version.");
    var cache = Path.Combine(runtimeRoot, "data", "runtimes", "frp");
    var extra = Path.Combine(cache, "versions", "v0.71.1-linux-x64", "external");
    await File.WriteAllTextAsync(extra, "keep");
    var blocked = await manager.UninstallManagedFrpcAsync(true, CancellationToken.None);
    TestAssert.Assert(!blocked.Succeeded && await File.ReadAllTextAsync(extra) == "keep" &&
        (await manager.GetManagedFrpcStatusAsync(CancellationToken.None)).Version == "v0.71.0",
        "An unknown runtime cache entry must prevent cleanup.");
    File.Delete(extra);
    var uninstalled = await manager.UninstallManagedFrpcAsync(false, CancellationToken.None);
    TestAssert.Assert(uninstalled.Succeeded && (await manager.GetManagedFrpcStatusAsync(CancellationToken.None)).State == TunnelRuntimeState.NotInstalled,
        "Runtime uninstall did not clear the managed runtime state.");
    TestAssert.Assert(!Directory.Exists(Path.Combine(runtimeRoot, "data", "runtimes", "frp")), "Runtime uninstall left managed runtime files behind.");

    var invalidChecksum = await manager.InstallManagedFrpcAsync("v0.99.0", new SilentInstallationProgress(), CancellationToken.None);
    TestAssert.Assert(!invalidChecksum.Succeeded && invalidChecksum.ProblemCode == "tunnel.runtime_release_not_configured", "Unconfigured runtime version was accepted.");

    var badChecksumRoot = Path.Combine(root, "frp-runtime-bad-checksum"); Directory.CreateDirectory(badChecksumRoot);
    var badChecksumManager = new FrpRuntimeManager(new TestHostEnvironment(badChecksumRoot), new FixtureHttpClientFactory(archive), Options.Create(new FrpRuntimeOptions
    {
        Releases = [new FrpRuntimeRelease { Version = "v0.71.0", Rid = "linux-x64", Url = "https://github.com/fatedier/frp/releases/download/v0.71.0/frp_0.71.0_linux_amd64.tar.gz", Sha256 = new string('0', 64), ArchiveFormat = "tar.gz" }],
    }), new RelaxKonOS.Server.Privileged.ManagedRuntimeOperations(new CapturingPrivilegedTransport()), new TestRuntimeDownloadProxyProvider());
    var badChecksum = await badChecksumManager.InstallManagedFrpcAsync("v0.71.0", new SilentInstallationProgress(), CancellationToken.None);
    TestAssert.Assert(!badChecksum.Succeeded && badChecksum.ProblemCode == "tunnel.runtime_checksum_failed", "Wrong checksum was accepted.");
    TestAssert.Assert((await badChecksumManager.GetManagedFrpcStatusAsync(CancellationToken.None)).State == TunnelRuntimeState.NotInstalled, "Checksum failure changed the active runtime.");

    var maliciousArchive = CreateMaliciousFrpFixtureArchive();
    var maliciousDigest = Convert.ToHexString(SHA256.HashData(maliciousArchive)).ToLowerInvariant();
    var maliciousRoot = Path.Combine(root, "frp-runtime-malicious"); Directory.CreateDirectory(maliciousRoot);
    var maliciousManager = new FrpRuntimeManager(new TestHostEnvironment(maliciousRoot), new FixtureHttpClientFactory(maliciousArchive), Options.Create(new FrpRuntimeOptions
    {
        Releases = [new FrpRuntimeRelease { Version = "v0.71.0", Rid = "linux-x64", Url = "https://github.com/fatedier/frp/releases/download/v0.71.0/frp_0.71.0_linux_amd64.tar.gz", Sha256 = maliciousDigest, ArchiveFormat = "tar.gz" }],
    }), new RelaxKonOS.Server.Privileged.ManagedRuntimeOperations(new CapturingPrivilegedTransport()), new TestRuntimeDownloadProxyProvider());
    var malicious = await maliciousManager.InstallManagedFrpcAsync("v0.71.0", new SilentInstallationProgress(), CancellationToken.None);
    TestAssert.Assert(!malicious.Succeeded && malicious.ProblemCode == "tunnel.runtime_archive_unexpected_entry", "Unexpected archive content was accepted.");
    TestAssert.Assert((await maliciousManager.GetManagedFrpcStatusAsync(CancellationToken.None)).State == TunnelRuntimeState.NotInstalled, "Rejected archive changed the active runtime.");
}

internal static byte[] CreateFrpFixtureArchive(string version = "0.71.0")
{
    using var target = new MemoryStream();
    using (var gzip = new GZipStream(target, CompressionLevel.SmallestSize, leaveOpen: true))
    using (var writer = new TarWriter(gzip, leaveOpen: true))
    {
        Write("frp/frpc", "#!/bin/sh\nif [ \"$1\" = \"--version\" ]; then echo __VERSION__; exit 0; fi\nif [ \"$1\" = \"verify\" ]; then exit 0; fi\nif [ \"$1\" = \"-c\" ]; then echo 'login to server success'; sleep 30; fi\n");
        Write("frp/frps", "#!/bin/sh\necho __VERSION__\n");
        void Write(string name, string content) => writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = new MemoryStream(Encoding.UTF8.GetBytes(content.Replace("__VERSION__", version))) });
    }
    return target.ToArray();
}

internal static byte[] CreateMaliciousFrpFixtureArchive()
{
    using var target = new MemoryStream();
    using (var gzip = new GZipStream(target, CompressionLevel.SmallestSize, leaveOpen: true))
    using (var writer = new TarWriter(gzip, leaveOpen: true))
    {
        writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "frp/frpc") { DataStream = new MemoryStream(Encoding.UTF8.GetBytes("#!/bin/sh\necho frpc-fixture\n")) });
        writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "frp/frps") { DataStream = new MemoryStream(Encoding.UTF8.GetBytes("#!/bin/sh\necho frps-fixture\n")) });
        writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "frp/unexpected-plugin") { DataStream = new MemoryStream(Encoding.UTF8.GetBytes("not allowed")) });
    }
    return target.ToArray();
}

internal static async Task VerifyFrpApplyLifecycleAsync(string root, IHostEnvironment environment, IRuntimeManager runtime)
{
    var independentTransport = new IndependentManagedRuntimeTransport();
    var path = Path.Combine(root, "frp-apply-lifecycle.db");
    var services = new ServiceCollection();
    services.AddDbContext<RelaxKonOsDbContext>(options => options.UseSqlite($"Data Source={path}"));
    services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(root, "frp-apply-keys")));
    services.AddScoped<DataProtectionSecretStore>();
    services.AddScoped<ISecretStore>(sp => sp.GetRequiredService<DataProtectionSecretStore>());
    services.AddScoped<ITunnelAudit, TunnelAudit>();
    services.AddScoped<ITunnelService, TunnelService>();
    using var execution = new CollectibleTunnelExecution();
    services.AddSingleton(execution.Module);
    services.AddSingleton<IRuntimeManager>(runtime);
    var options = Microsoft.Extensions.Options.Options.Create(new FrpRuntimeOptions());
    services.AddSingleton<ITunnelProvider>(provider => new FrpTunnelProvider(provider.GetRequiredService<IServiceScopeFactory>(), environment, provider.GetRequiredService<IRuntimeManager>(), new RelaxKonOS.Server.Privileged.ManagedRuntimeOperations(independentTransport), () => execution.Module, options));
    await using var container = services.BuildServiceProvider();
    await using (var scope = container.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<RelaxKonOsDbContext>(); await db.Database.EnsureCreatedAsync();
        var service = scope.ServiceProvider.GetRequiredService<ITunnelService>();
        var profile = await service.UpsertProfileAsync(null, new UpsertTunnelServerProfileRequest("managed", "frps.example.test", 7000, TunnelAuthKind.None, TunnelTlsMode.Default, TunnelRuntimeMode.Managed, null), "apply-user", () => Task.FromResult(true), CancellationToken.None);
        await service.UpsertTunnelAsync(null, new UpsertTunnelDefinitionRequest(profile.Id, "ssh", TunnelProtocol.Tcp, "127.0.0.1", 22, 6000, null, true, false, false), "apply-user", () => Task.FromResult(true), CancellationToken.None);
        var provider = scope.ServiceProvider.GetRequiredService<ITunnelProvider>();
        static Task<bool> Managed(TunnelRuntimeMode mode) => Task.FromResult(mode == TunnelRuntimeMode.Managed);
        static async Task Denied(Task<TunnelOperationResultDto> action)
        {
            try { await action; throw new Exception("Provider accepted revoked dispatch."); }
            catch (TunnelAccessDeniedException) { }
        }
        var allowed = true;
        Task<TunnelOperationResultDto> waiting;
        using (var held = await ((FrpTunnelProvider)provider).HoldStoppedAsync(profile.Id, TunnelRuntimeMode.Managed, default))
        {
            TestAssert.Assert(held != null, "Unable to lock stopped profile.");
            waiting = provider.ApplyAsync(profile.Id, "apply-user", _ => Task.FromResult(allowed), default);
            TestAssert.Assert(!waiting.IsCompleted, "Apply bypassed profile removal lock.");
            allowed = false;
        }
        await Denied(waiting);
        TestAssert.Assert(independentTransport.Starts == 0, "Queued request retained revoked authority.");
        Console.WriteLine("PASS FRPC revocation while waiting on stopped-profile lease.");
        var checks = 0;
        await Denied(provider.ApplyAsync(profile.Id, "apply-user", _ => Task.FromResult(++checks < 2), default));
        TestAssert.Assert(checks == 2 && independentTransport.Starts == 0, "Revoked request reached Helper.");
        checks = 0;
        try
        {
            await provider.ApplyAsync(profile.Id, "apply-user", async _ =>
            {
                if (++checks == 2)
                    await db.TunnelDefinitions.Where(d => d.ServerProfileId == profile.Id)
                        .ExecuteUpdateAsync(update => update.SetProperty(d => d.Revision, d => d.Revision + 1));
                return true;
            }, default);
            throw new Exception("Stale FRPC dispatch accepted.");
        }
        catch (TunnelRevisionConflictException) { }
        TestAssert.Assert(independentTransport.Starts == 0, "Drift reached Helper.");
        Console.WriteLine("PASS FRPC revocation after runtime lookup and concurrent definition edit blocked Helper dispatch.");
        try
        {
            using var disconnected = new CancellationTokenSource();
            independentTransport.OnDispatch = disconnected.Cancel;
            var applied = await provider.ApplyAsync(profile.Id, "apply-user", Managed, disconnected.Token);
            independentTransport.OnDispatch = null;
            await Denied(provider.StopAsync(profile.Id, "apply-user", _ => Task.FromResult(false), default));
            TestAssert.Assert(disconnected.IsCancellationRequested && independentTransport.Starts == 1 &&
                independentTransport.Stops == 0 && await db.TunnelAuditEntries.CountAsync(a => a.Action == "profile.apply") == 1,
                "Disconnect lost dispatch or denied stop reached Helper.");
            TestAssert.Assert(applied.Succeeded && applied.State == TunnelConnectionState.Connected,
                $"Managed FRP did not report the fixture Helper connection: {applied.State}, {applied.ProblemCode}.");
            IReadOnlyList<TunnelDefinitionDto> current = [];
            for (var attempt = 0; attempt < 10; attempt++)
            {
                current = await provider.ListAsync("apply-user", CancellationToken.None);
                if (current.Single().State == TunnelConnectionState.Connected) break;
                await Task.Delay(100);
            }
            TestAssert.Assert(current.Single().State == TunnelConnectionState.Connected, "Successful FRP login was overwritten by the startup state.");
            var reopened = new FrpTunnelProvider(container.GetRequiredService<IServiceScopeFactory>(), environment, runtime,
                new RelaxKonOS.Server.Privileged.ManagedRuntimeOperations(independentTransport), () => execution.Module, options);
            TestAssert.Assert((await reopened.ListAsync("apply-user", CancellationToken.None)).Single().State == TunnelConnectionState.Connected,
                "Reopening the FRPC provider lost its independent service applied identity.");
            foreach (var mode in new[] { TunnelRuntimeMode.Managed, TunnelRuntimeMode.External })
            {
                using var unsafeLease = await reopened.HoldStoppedAsync(profile.Id, mode, default);
                TestAssert.Assert(unsafeLease == null, "Changing draft mode hid the active managed process from removal.");
            }
            var original = current.Single();
            await service.UpsertTunnelAsync(original.Id, new UpsertTunnelDefinitionRequest(profile.Id, original.Name, original.Protocol,
                original.LocalHost, 23, original.RemotePort, null, true, false, false, original.Revision), "apply-user", () => Task.FromResult(true), CancellationToken.None);
            current = await provider.ListAsync("apply-user", CancellationToken.None);
            TestAssert.Assert(current.Single().State == TunnelConnectionState.SavedNotApplied && current.Single().ProblemCode == "tunnel.definition_not_applied",
                "Live FRP login incorrectly proved a newer desired definition was applied.");
            TestAssert.Assert((await provider.ApplyAsync(profile.Id, "apply-user", Managed, CancellationToken.None)).Succeeded, "Changed desired state could not reapply.");
            for (var attempt = 0; attempt < 10; attempt++)
            {
                current = await provider.ListAsync("apply-user", CancellationToken.None);
                if (current.Single().State == TunnelConnectionState.Connected) break;
                await Task.Delay(100);
            }
            TestAssert.Assert(current.Single().State == TunnelConnectionState.Connected, "Reapplied desired revision did not connect.");
            TestAssert.Assert((await provider.GetLogsAsync(profile.Id, "apply-user", CancellationToken.None))?.All(entry => !entry.Message.Contains("token", StringComparison.OrdinalIgnoreCase)) == true, "Runtime log exposed a token.");
            TestAssert.Assert((await provider.StopAsync(profile.Id, "apply-user", Managed, CancellationToken.None)).Succeeded, "Managed FRP process could not be stopped.");
            TestAssert.Assert(await db.TunnelAuditEntries.CountAsync(a => a.Action == "profile.stop") == 1 &&
                await db.TunnelAuditEntries.CountAsync(a => a.Action == "profile.apply") == 2, "Wrong FRPC lifecycle audit.");
            Console.WriteLine("PASS FRPC disconnect after dispatch, denied stop and independent apply/stop audits.");
            using var stopped = await reopened.HoldStoppedAsync(profile.Id, TunnelRuntimeMode.External, default);
            TestAssert.Assert(stopped != null, "A stopped process retained a false removal block.");
            Console.WriteLine("PASS simulated managed instance blocks removal after reopen and draft mode change until stopped.");
        }
        finally { await provider.StopAsync(profile.Id, "apply-user", Managed, CancellationToken.None); }
        if (OperatingSystem.IsLinux())
        {
            var executable = (await runtime.GetManagedFrpcStatusAsync(default)).ExecutablePath!;
            var external = await service.UpsertProfileAsync(null, new("external", "frps.example.test", 7000,
                TunnelAuthKind.None, TunnelTlsMode.Default, TunnelRuntimeMode.External, executable), "apply-user",
                () => Task.FromResult(true), default);
            await service.UpsertTunnelAsync(null, new(external.Id, "external", TunnelProtocol.Tcp,
                "127.0.0.1", 22, 6001, null, true, false, false), "apply-user", () => Task.FromResult(true), default);
            var folder = Path.Combine(environment.ContentRootPath, "data", "tunnels", "frp", external.Id.ToString("N"));
            Directory.CreateDirectory(folder);
            var existing = Path.Combine(folder, "frpc.toml");
            await File.WriteAllTextAsync(existing, "previous");
            checks = 0;
            await Denied(provider.ApplyAsync(external.Id, "apply-user",
                mode => Task.FromResult(mode == TunnelRuntimeMode.External && ++checks < 4), default));
            TestAssert.Assert(checks == 4 && await File.ReadAllTextAsync(existing) == "previous" &&
                Directory.EnumerateFiles(folder).Single() == existing, "Revoked verification leaked staging or replaced active configuration.");
            Console.WriteLine("PASS Linux external FRPC revocation after verify kept previous configuration and removed staging.");
        }
    }
}

internal static async Task VerifyTunnelSecretLifecycleAsync(string root)
{
    var path = Path.Combine(root, "tunnel-secret-lifecycle.db");
    var dbOptions = new DbContextOptionsBuilder<RelaxKonOsDbContext>().UseSqlite($"Data Source={path}").Options;
    await using var db = new RelaxKonOsDbContext(dbOptions); await db.Database.EnsureCreatedAsync();
    var protection = DataProtectionProvider.Create(Path.Combine(root, "data-protection"));
    var secrets = new DataProtectionSecretStore(db, protection);
    using var execution = new CollectibleTunnelExecution();
    var service = new TunnelService(db, secrets, new TunnelAudit(db), execution.Module);
    var actor = new ObservationScope("host", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
        "tunnels", ObservationPolicy.Tunnels, null);
    var user = actor.SubjectId.ToString("D");
    var store = new FrpcAccessStore(db, TimeProvider.System);
    await store.ProvisionAsync(default);
    Task<IDisposable?> Lease(Guid id, TunnelRuntimeMode mode, CancellationToken ct) =>
        Task.FromResult<IDisposable?>(new MemoryStream());
    Task<bool> Authorized() => Task.FromResult(true);
    async Task<ApplyTunnelRemovalRequest> Review(TunnelServerProfileDto profile)
    {
        var review = await store.ReviewRemovalAsync(actor, new(profile.Id, profile.Id, profile.Revision, TunnelRemovalReview.Profile),
            Lease, Authorized, default) ?? throw new Exception("No profile removal review");
        return new(review, TunnelRemovalReview.Profile);
    }
    var created = await service.UpsertProfileAsync(null, new UpsertTunnelServerProfileRequest("edge", "frps.example.test", 7000,
        TunnelAuthKind.Token, TunnelTlsMode.Default, TunnelRuntimeMode.Managed, null), user, Authorized, CancellationToken.None);
    try
    {
        await service.UpsertTunnelAsync(null, new UpsertTunnelDefinitionRequest(created.Id, "invalid", TunnelProtocol.Http, "127.0.0.1", 8080, 6000, null, true, false, false), user, Authorized, CancellationToken.None);
        throw new InvalidOperationException("Invalid HTTP tunnel was accepted.");
    }
    catch (TunnelValidationException exception) { TestAssert.Assert(exception.ProblemCode == "tunnel.domain_required", "Invalid tunnel did not return stable problem code."); }
    await service.SetProfileTokenAsync(created.Id, new("saved-profile-token", created.Revision), user, Authorized, CancellationToken.None);
    var safe = await service.GetProfileAsync(created.Id, user, CancellationToken.None) ?? throw new InvalidOperationException("Tunnel profile disappeared.");
    TestAssert.Assert(safe.TokenConfigured && safe.Token == "saved-profile-token", "Profile reads omitted the saved Token.");
    var auditCount = await db.TunnelAuditEntries.CountAsync();
    Task<bool> Denied() => Task.FromResult(false);
    foreach (var write in new Func<Task>[]
    {
        () => service.SetProfileTokenAsync(created.Id, new("denied", safe.Revision), user, Denied, default),
        () => service.UpsertProfileAsync(created.Id, new("edge", "frps.example.test", 7000, TunnelAuthKind.None,
            TunnelTlsMode.Default, TunnelRuntimeMode.Managed, null, safe.Revision), user, Denied, default),
        () => service.UpsertTunnelAsync(null, new(created.Id, "denied", TunnelProtocol.Tcp, "127.0.0.1", 22,
            6000, null, true, false, false), user, Denied, default)
    })
    {
        try { await write(); throw new InvalidOperationException("Revoked tunnel write committed."); }
        catch (TunnelAccessDeniedException) { }
        var observed = await service.GetProfileAsync(created.Id, user, default);
        TestAssert.Assert(observed is not null && observed.Token == safe.Token && observed.Revision == safe.Revision &&
            !await db.TunnelDefinitions.AnyAsync(x => x.ServerProfileId == created.Id) &&
            await db.TunnelAuditEntries.CountAsync() == auditCount, "Denied tunnel mutation escaped its transaction.");
    }
    Console.WriteLine("PASS FRPC denied profile, credential and definition writes rolled back with audit.");
    var stale = await Review(safe);
    TestAssert.Assert(safe.Revision == 2, "Initial token did not advance the profile revision.");
    await using (var concurrent = new RelaxKonOsDbContext(dbOptions))
    {
        var successor = new TunnelService(concurrent, new DataProtectionSecretStore(concurrent, protection),
            new TunnelAudit(concurrent), execution.Module);
        await successor.SetProfileTokenAsync(created.Id, new("saved-profile-token", safe.Revision), user, Authorized, default);
    }
    foreach (var expected in new[] { 0, created.Revision, safe.Revision })
    {
        try
        {
            await service.SetProfileTokenAsync(created.Id, new("unexpected", expected), user, Authorized, default);
            throw new InvalidOperationException("Stale token overwrote another writer.");
        }
        catch (TunnelRevisionConflictException) { }
    }
    try
    {
        await service.UpsertProfileAsync(created.Id, new("edge", "frps.example.test", 7000, TunnelAuthKind.None,
            TunnelTlsMode.Default, TunnelRuntimeMode.Managed, null, safe.Revision), user, Authorized, default);
        throw new InvalidOperationException("Stale profile disabled token authentication.");
    }
    catch (TunnelRevisionConflictException) { }
    safe = await service.GetProfileAsync(created.Id, user, default) ?? throw new InvalidOperationException();
    TestAssert.Assert(safe.Revision == 3 && safe.Token == "saved-profile-token" &&
        await db.TunnelAuditEntries.CountAsync(a => a.Action == "profile.token.write") == 2,
        "Rejected writes changed the token, revision or audit count.");
    Console.WriteLine("PASS conditional token rotation across contexts, stale token and profile rejection, unchanged audit count.");
    TestAssert.Assert(await store.ApplyRemovalAsync(actor, stale, Lease, Authorized, default) == null,
        "Ciphertext rotation did not invalidate a reviewed removal.");
    var approved = await Review(safe);
    await db.Database.ExecuteSqlRawAsync("""
        CREATE TRIGGER reject_tunnel_audit BEFORE INSERT ON tunnel_audit_entries
        BEGIN SELECT RAISE(ABORT, 'fixture audit failure'); END;
        """);
    try
    {
        foreach (var action in new[] { "rotate", "delete", "disable" })
        {
            await using var writer = new RelaxKonOsDbContext(dbOptions);
            var rejected = new TunnelService(writer, new DataProtectionSecretStore(writer, protection),
                new TunnelAudit(writer), execution.Module);
            try
            {
                if (action == "rotate") await rejected.SetProfileTokenAsync(created.Id, new("replacement", safe.Revision), user, Authorized, default);
                else if (action == "delete")
                {
                    TestAssert.Assert(await new FrpcAccessStore(writer, TimeProvider.System)
                            .ApplyRemovalAsync(actor, approved, Lease, Authorized, default) == null,
                        "A profile was deleted despite an untrusted audit trigger.");
                }
                else await rejected.UpsertProfileAsync(created.Id, new UpsertTunnelServerProfileRequest("edge",
                    "frps.example.test", 7000, TunnelAuthKind.None, TunnelTlsMode.Default, TunnelRuntimeMode.Managed,
                    null, safe.Revision), user, Authorized, default);
                if (action != "delete") throw new InvalidOperationException("A profile mutation committed without its audit.");
            }
            catch (DbUpdateException error) when (error.InnerException?.Message.Contains("fixture audit failure") == true) { }
            var persisted = await service.GetProfileAsync(created.Id, user, default);
            TestAssert.Assert(persisted == safe, "Audit failure left a modified profile or credential.");
        }
    }
    finally { await db.Database.ExecuteSqlRawAsync("DROP TRIGGER reject_tunnel_audit"); }

    // Fail at the actual audit insert after the profile and token have been
    // deleted. A tampered trigger now fails earlier at the schema check.
    await db.Database.ExecuteSqlRawAsync("""
        CREATE UNIQUE INDEX deny_delete_audit ON tunnel_audit_entries ((1))
        WHERE Action IN ('profile.delete','fixture.anchor');
        INSERT INTO tunnel_audit_entries (Id,ActorUserId,Action,Result,CreatedAt)
        VALUES ('561F1015-B3B1-4DA2-8D51-B70D9707C0EA','fixture','fixture.anchor','succeeded',CURRENT_TIMESTAMP);
        """);
    try
    {
        await using var writer = new RelaxKonOsDbContext(dbOptions);
        await new FrpcAccessStore(writer, TimeProvider.System).ApplyRemovalAsync(actor, approved, Lease, Authorized, default);
        throw new InvalidOperationException("Audit conflict missed.");
    }
    catch (Microsoft.Data.Sqlite.SqliteException error) when (error.SqliteExtendedErrorCode == 2067 &&
        error.Message.Contains("deny_delete_audit", StringComparison.Ordinal)) { }
    finally
    {
        await db.Database.ExecuteSqlRawAsync("""
            DROP INDEX deny_delete_audit;
            DELETE FROM tunnel_audit_entries WHERE Action='fixture.anchor';
            """);
    }
    TestAssert.Assert(await service.GetProfileAsync(created.Id, user, default) == safe &&
        await store.RemovalReceiptAsync(actor, approved.Review.OperationId, default) == null,
        "Audit conflict left a deletion or receipt.");
    Console.WriteLine("PASS tunnel profile, encrypted token and receipt rolled back on audit insert conflict.");
    var observedProfile = (await service.ListProfilesAsync(user, false, CancellationToken.None)).Single();
    TestAssert.Assert(observedProfile.Token is null && observedProfile.TokenConfigured, "Observer received a token or lost configuration status.");
    TestAssert.Assert((await service.ListProfilesAsync(user, true, CancellationToken.None)).Single().Token == safe.Token, "Profile list omitted the saved Token.");
    var oldestAudit = DateTimeOffset.UtcNow.AddMinutes(-2);
    db.TunnelAuditEntries.AddRange(
        new TunnelAuditEntry { Id = Guid.NewGuid(), ActorUserId = user, Action = "frps.start", Result = "succeeded", CreatedAt = oldestAudit },
        new TunnelAuditEntry { Id = Guid.NewGuid(), ActorUserId = user, Action = "frps.stop", Result = "succeeded", CreatedAt = oldestAudit.AddMinutes(1) });
    await db.SaveChangesAsync();
    var frpsAudit = await new TunnelAudit(db).ListFrpsAsync(CancellationToken.None);
    TestAssert.Assert(frpsAudit.Count == 2 && frpsAudit[0].Action == "frps.stop" && frpsAudit[1].Action == "frps.start",
        "FRPS audit history was not returned in descending timestamp order.");
    var updated = await service.UpsertProfileAsync(created.Id, new UpsertTunnelServerProfileRequest("edge", "frps.example.test", 7000,
        TunnelAuthKind.None, TunnelTlsMode.Default, TunnelRuntimeMode.Managed, null, safe.Revision), user, Authorized, CancellationToken.None);
    TestAssert.Assert(!updated.TokenConfigured && !await db.TunnelSecrets.AnyAsync(), "Changing auth away from token left an orphan secret.");
    TestAssert.Assert(await store.ApplyRemovalAsync(actor, approved, Lease, Authorized, default) == null,
        "An updated profile matched the old review.");
    var confirmed = await Review(updated);
    TestAssert.Assert(await store.ApplyRemovalAsync(actor, confirmed, Lease, Authorized, default) is { DataId: TunnelRemovalReview.Profile }
        && !await db.TunnelServerProfiles.AnyAsync(), "Unused profile could not be deleted.");
    Console.WriteLine("PASS profile removal rejected ciphertext rotation and revision drift, refused an unexpected audit trigger and committed the fresh review.");
}

}

internal sealed class QuietControllerHandler : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.Infinite, cancellationToken);
        throw new InvalidOperationException();
    }
}
internal sealed class OpenControllerStream(string payload, bool complete = false, int chunkSize = int.MaxValue) : Stream
{
    private readonly byte[] _payload = Encoding.UTF8.GetBytes(payload);
    private int _position;
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => _position; set => throw new NotSupportedException(); }
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_position == _payload.Length)
        {
            if (complete) return 0;
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }
        var length = Math.Min(chunkSize, Math.Min(buffer.Length, _payload.Length - _position));
        _payload.AsMemory(_position, length).CopyTo(buffer); _position += length;
        return length;
    }
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
