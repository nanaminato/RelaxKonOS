using System.IO.Pipes;
using Microsoft.Extensions.Logging;
using RelaxKonOS.ServerModule.Firewall.Contracts;
using System.Text.Json;
using RelaxKonOS.Protocol.Firewall;

internal static class WindowsFirewallChecks
{
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static async Task ReadPersonalAsync()
    {
        using var logging = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Warning).AddSimpleConsole());
        var transport = WindowsPersonalHelperProbe.Connect(logging);
        await using var execution = new CollectibleFirewallExecution(new(HostPlatformKind.Windows, new FirewallHostOperations(transport)));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var real = await ((IWindowsFirewallObservation)execution.Module).ObserveWindowsAsync(timeout.Token);
        Console.WriteLine("PASS WindowsUser authenticated Firewall observation via installed personal Helper.");
        await VerifyNativeAsync(real);
        TestAssert.Assert(real.ReadFilters == WindowsFilterSources.All && real.Profiles is { Length: 3 }
            && real.Rules.Any(r => r is { Application: not null, Service: not null, Ports: not null, Addresses: not null,
                Interfaces: not null, InterfaceType: not null }), "Incomplete WindowsUser native filter evidence.");
        Console.WriteLine("PASS WindowsUser all six filter sources and at least one fully joined rule.");
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static async Task RunAsync()
    {
        foreach (var scenario in new[] { "deadline", "cancel", "oversize", "empty-envelope", "malformed" })
            await VerifyReadFailureAsync(scenario);
        var transport = new Transport();
        await using var firewallExecution = new CollectibleFirewallExecution(new(HostPlatformKind.Windows,
            new FirewallHostOperations(transport)));
        await VerifyObservationAsync(firewallExecution.Module, transport);
        Console.WriteLine("Windows firewall validation, routing, failed-read and native read checks passed.");
    }
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static async Task VerifyObservationAsync(IWindowsFirewallObservation observer, Transport transport)
    {
        var request = new PrivilegedOperationRequest(PrivilegedOperationKind.FirewallObserveWindowsRules);
        TestAssert.Assert(RelaxKonOS.PrivilegedHelper.WindowsFirewallOperations.ValidRequest(request) &&
            !RelaxKonOS.PrivilegedHelper.WindowsFirewallOperations.ValidRequest(request with { FirewallNumberedStatus = true }) &&
            !RelaxKonOS.PrivilegedHelper.WindowsFirewallOperations.ValidRequest(request with { Path = "foreign" }),
            "Helper accepted arguments for native rule observation");
        var port = new FirewallHostOperations(transport);
        var before = transport.Calls;
        TestAssert.Assert(!(await port.ExecuteAsync(new(FirewallHostOperation.WindowsObserveRules,
            FirewallNumberedStatus: true), default)).Success && transport.Calls == before, "Mixed operation reached Helper");

        async Task Reject(PrivilegedOperationResult result)
        {
            transport.Result = result;
            try { await observer.ObserveWindowsAsync(default); throw new Exception("Invalid native observation accepted"); }
            catch (FirewallRulesUnavailableException) { }
        }
        await Reject(new(false, ProblemCode: PrivilegedProblemCode.AccessDenied));
        await Reject(new(true, OutputBase64: "bad-base64"));
        foreach (var malformed in new[] { "{}", """{"Rules":[],"Profiles":null,"ReadFilters":0}""",
            """{"Rules":[],"Rules":[],"Profiles":null,"ReadFilters":0,"DeniedFilters":0}""",
            """{"Rules":[],"Profiles":null,"ReadFilters":0,"DeniedFilters":0,"Extra":1}""" })
            await Reject(new(true, OutputBase64: Convert.ToBase64String(Encoding.UTF8.GetBytes(malformed))));

        WindowsNativeRule Rule(string id) => new(id, "Repeated name", "Store", 1, 1, 2, 1, 7,
            false, null, null, null, null, null, null);
        static string[] Range(bool typed, object? value) =>
            RelaxKonOS.PrivilegedHelper.WindowsFirewallObservation.FilterRange(typed, value);
        TestAssert.Assert(Range(true, null) is ["Any"] &&
            Range(true, new[] { "443", "123" }) is ["123", "443"], "Typed Windows filter range changed");
        foreach (var (typed, raw) in new (bool, object?)[]
            { (false, null), (true, "Any"), (true, Array.Empty<string>()), (true, new[] { " " }), (true, new[] { "a\nb" }) })
        {
            try { Range(typed, raw); throw new Exception("Malformed scope admitted"); }
            catch (InvalidDataException) { }
        }
        var id = "RelaxKonOS-Rule-" + Guid.NewGuid().ToString("N");
        var definition = "v2.33|Action=Allow|Active=TRUE|Dir=In|Protocol=6|LPort=51981|RA4=192.0.2.2|Name=RelaxKonOS TCP 51981|";
        WindowsNativeRule candidate = new(id, "RelaxKonOS TCP 51981", "PersistentStore", 1, 1, 2, 1, 0, false,
            new(null, null, null), new(null, null), new("TCP", ["51981"], ["Any"], null, 0, null),
            new(["Any"], ["192.0.2.2"], null), new(["Any"], null), new(0, null));
        WindowsNativeRule Resolve(WindowsNativeRule rule, string value) =>
            RelaxKonOS.PrivilegedHelper.WindowsFirewallLocalRule.Resolve(rule, value);
        TestAssert.Assert(Resolve(candidate, definition) is { Application.Negated: false, Service.Negated: false,
            Addresses.Negated: false, Ports.Negated: false, Interfaces.Negated: false, InterfaceType.Negated: false },
            "Local positive defaults lack independent proof");
        foreach (var value in new[] { definition + "App=other|", definition.Replace("2.33", "2.34"), definition.Replace("Allow", "Block"),
            definition.Replace("192.0.2.2", "192.0.2.3"), definition.Replace("Protocol=6", "Protocol=6|Protocol=6") })
            TestAssert.Assert(Resolve(candidate, value) == candidate, "Unknown native clause or mismatch admitted");
        foreach (var rule in new[] { candidate with { Id = "external" }, candidate with { DuplicateId = true },
            candidate with { Profiles = 4 }, candidate with { StoreType = 2 }, candidate with { Service = null },
            candidate with { Application = new("unexpected", null, null) }, candidate with { InterfaceType = new(0, true) },
            candidate with { Addresses = new(["Any"], ["192.0.2.2"], true) } })
            TestAssert.Assert(Resolve(rule, definition) == rule, "CIM restrictions or missing evidence overridden");
        Console.WriteLine("PASS Windows local rule exact predicate, missing and contradictory evidence.");
        var joined = RelaxKonOS.PrivilegedHelper.WindowsFirewallObservation.Join(
            [Rule("a"), Rule("b"), Rule("C"), Rule("c")], id => new(
                new(id + ".exe", null, false), new(id, false), new("TCP", ["443"], ["Any"], null, 0, false),
                new(["Any"], ["192.0.2.0/24"], false), new(["Ethernet"], false), new(1, false)));
        var sample = new WindowsFirewallSnapshot(null, joined, WindowsFilterSources.All, WindowsFilterSources.None);
        await Reject(new(true, OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(
            sample with { ReadFilters = WindowsFilterSources.None }))));
        foreach (var mask in new[] { WindowsFilterSources.Port, (WindowsFilterSources)64 })
            await Reject(new(true, OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(
                sample with { DeniedFilters = mask }))));
        transport.Result = new(true, OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(sample)));
        var snapshot = await observer.ObserveWindowsAsync(default);
        TestAssert.Assert(transport.Last?.Operation == request.Operation && snapshot.Rules.Length == 4 &&
            snapshot.Rules.Single(r => r.Id == "a").Application?.Program == "a.exe" &&
            snapshot.Rules.Single(r => r.Id == "b") is { Service.Service: "b", Ports.Local: ["443"],
                Addresses.Remote: ["192.0.2.0/24"], Interfaces.Aliases: ["Ethernet"], InterfaceType.Types: 1 } &&
            snapshot.Rules.Count(r => r.DuplicateId && r.Application == null && r.Service == null) == 2,
            "Rule identity lost, display names merged or duplicate native IDs joined");
        transport.Result = RelaxKonOS.PrivilegedHelper.WindowsFirewallOperations.Execute(request);
        TestAssert.Assert(RelaxKonOS.PrivilegedHelper.WindowsFirewallObservation.DisplayName("invalid\r\nlabel") == null &&
            RelaxKonOS.PrivilegedHelper.WindowsFirewallObservation.DisplayName("safe") == "safe", "Invalid display text leaked");
        TestAssert.Assert(transport.Result.Success, "Windows native observation failed: " + transport.Result.ProblemCode);
        var real = await observer.ObserveWindowsAsync(default);
        await VerifyNativeAsync(real);
    }

    private static async Task VerifyNativeAsync(WindowsFirewallSnapshot real)
    {
        await FirewallRuleObservationChecks.CheckNativeAsync(real);
        if (real.Profiles is { Length: 3 } profiles)
        {
            var policy = new RelaxKonOS.Server.Firewall.FirewallPolicyState(null, null, null, profiles);
            TestAssert.Assert(policy.Project().Select(p => p.Profile).ToHashSet().SetEquals(["domain", "private", "public"]),
                "Windows native profile identities were not recognized");
            Console.WriteLine("PASS Windows domain, private and public profiles identified.");
        }
        Console.WriteLine($"PASS Windows native read: rules={real.Rules.Length}, profiles={real.Profiles?.Length}, tables={real.ReadFilters}, denied={real.DeniedFilters}, " +
            $"application={real.Rules.Count(r => r.Application != null)}, service={real.Rules.Count(r => r.Service != null)}, " +
            $"ports={real.Rules.Count(r => r.Ports != null)}, addresses={real.Rules.Count(r => r.Addresses != null)}, " +
            $"interfaces={real.Rules.Count(r => r.Interfaces != null)}, type={real.Rules.Count(r => r.InterfaceType != null)}.");
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static async Task VerifyReadFailureAsync(string scenario)
    {
        var name = "rk-firewall-read-" + Guid.NewGuid().ToString("N");
        await using var peer = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var options = new PrivilegedHelperOptions { PipeName = name, TimeoutSeconds = scenario == "deadline" ? 1 : 30,
            SharedSecret = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)) };
        var transport = new WindowsNamedPipePrivilegedOperationTransport(options,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<WindowsNamedPipePrivilegedOperationTransport>.Instance);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        using var caller = new CancellationTokenSource();
        var connected = peer.WaitForConnectionAsync(limit.Token);
        var read = transport.ExecuteAsync(new(PrivilegedOperationKind.FirewallObserveWindowsRules), caller.Token);
        await connected;
        var header = new byte[4];
        await peer.ReadExactlyAsync(header, limit.Token);
        var length = BitConverter.ToInt32(header);
        TestAssert.Assert(length is > 0 and < 65536, "Unexpected read frame.");
        await peer.ReadExactlyAsync(new byte[length], limit.Token);
        var stalled = scenario is "deadline" or "cancel";
        var size = scenario == "oversize" ? int.MaxValue : stalled ? 100 : 2;
        await peer.WriteAsync(BitConverter.GetBytes(size), limit.Token);
        if (size == 2)
            await peer.WriteAsync(scenario == "malformed" ? "!!"u8.ToArray() : "{}"u8.ToArray(), limit.Token);
        if (scenario == "cancel") caller.Cancel();
        var result = await read.WaitAsync(limit.Token);
        var expected = stalled ? PrivilegedProblemCode.TimedOut : PrivilegedProblemCode.InvalidProtocol;
        TestAssert.Assert(!result.Success && result.ProblemCode == expected &&
            result.OutputBase64 == null && peer.IsConnected, "Invalid or stalled firewall reply escaped handling.");
        Console.WriteLine($"PASS Windows Firewall pipe {scenario}, {expected}, no snapshot.");
    }

    private sealed class Transport : IPrivilegedOperationTransport
    {
        internal int Calls;
        internal PrivilegedOperationRequest? Last;
        internal PrivilegedOperationResult Result = new(true);
        public Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request, CancellationToken cancellationToken = default)
        { Calls++; Last = request; return Task.FromResult(Result); }
    }
}
