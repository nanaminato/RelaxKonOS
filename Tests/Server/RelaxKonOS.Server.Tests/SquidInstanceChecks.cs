using System.Text.Json;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Observability;
using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.Protocol.GatewayProxy;
using static RelaxKonOS.PrivilegedHelper.SquidInstanceProbe;

internal sealed class SquidInstanceChecks : ISquidSource
{
    private int reads;
    private bool change;
    public Task<SquidSourceFile> ReadAsync(string path, int remainingBytes, CancellationToken ct)
    {
        if (path != "/etc/squid/custom.conf") throw new Exception("Unexpected Squid entry");
        reads++;
        return Task.FromResult(new SquidSourceFile(change ? reads.ToString() : "same", "http_port 3128\n"u8.ToArray()));
    }

    public Task<IReadOnlyList<string>> MatchAsync(string pattern, int remainingFiles, CancellationToken ct) =>
        throw new InvalidOperationException();

    internal static async Task RunAsync()
    {
        static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
        }
        const string options = "--foreground -sYC -f /etc/squid/custom.conf";
        const string unit = "Id=squid.service\nLoadState=loaded\nActiveState=active\nMainPID=42\n" +
            "InvocationID=0123456789abcdef0123456789abcdef\nNeedDaemonReload=no\nRootDirectory=\nRootImage=\n" +
            "ExecStart={ path=/usr/sbin/squid ; argv[]=/usr/sbin/squid " + options + " ; ignore_errors=no ; pid=42 }\n";
        const string argv = "/usr/sbin/squid\0--foreground\0-sYC\0-f\0/etc/squid/custom.conf\0";
        var running = ParseUnit(unit);
        var first = Bind(running, "binary", "binary", argv, false);
        Check(first is { State: SquidServiceState.Running, Entry: "/etc/squid/custom.conf", Identity.Length: 64 },
            "Explicit service entry not recognized");
        foreach (var invalid in new[] { unit + "MainPID=42\n", unit.Replace("MainPID=42", "MainPID=0"),
            unit.Replace("Reload=no", "Reload=yes"), unit.Replace("RootImage=", "RootImage=/image"),
            unit.Replace(options, "-f /etc/squid/a -f /etc/squid/b"), unit.Replace(options, "-f /tmp/squid.conf"),
            unit.Replace(options, "-f /etc/squid/../secret"), unit.Replace(options, "$OPTIONS"),
            unit.Replace("pid=42 }", "pid=42 } { path=other }") })
            Check(ParseUnit(invalid).State == SquidServiceState.Unknown, "Ambiguous service accepted");
        Check(Bind(running, "binary", "other", argv, false).Entry == null &&
            Bind(running, "binary", "binary", argv.Replace("custom", "other"), false).Entry == null &&
            Bind(running, "binary", "binary", argv.TrimEnd('\0'), false).Entry == null,
            "Process mismatch accepted");
        var inactive = unit.Replace("active", "inactive").Replace("MainPID=42", "MainPID=0");
        var stopped = ParseUnit(inactive.Replace(options, "--foreground"));
        Check(Bind(stopped, "binary", null, null, false).Entry == null &&
            Bind(stopped, "binary", null, null, true) is { State: SquidServiceState.Stopped, Entry: Default } &&
            ParseUnit(inactive.Replace("loaded", "not-found")).State == SquidServiceState.Absent,
            "Stopped or absent service confused with verified default");
        const string ownership = "squid:amd64: /usr/sbin/squid-gnutls\nsquid-common: /etc/squid/squid.conf\n";
        Check(SquidLinuxSource.PackageDefault(ownership, Binary + "-gnutls") &&
            !SquidLinuxSource.PackageDefault(ownership, Binary) &&
            !SquidLinuxSource.PackageDefault(ownership.Replace("squid-common:", "other:"), Binary + "-gnutls") &&
            !SquidLinuxSource.PackageDefault(ownership + ownership, Binary + "-gnutls"),
            "Ambiguous default ownership accepted");
        var source = new SquidInstanceChecks();
        var unknown = await ObserveAsync(_ => Task.FromResult(new SquidInstance(SquidServiceState.Unknown)), source, default);
        Check(unknown.Graph == null && source.reads == 0, "Unverified instance triggered a file read");
        var stable = await ObserveAsync(_ => Task.FromResult(first), source, default);
        Check(stable.Graph?.Revision != null && source.reads == 2, "No stable reread");
        var id = Guid.NewGuid();
        var request = new PrivilegedOperationRequest(PrivilegedOperationKind.SquidObserveConfiguration,
            OperationId: id, Correlation: CorrelationContext.Create(id, "privileged.operation"));
        var calls = 0;
        Task<SquidObservation> Observe(CancellationToken _) { calls++; return Task.FromResult(stable); }
        foreach (var invalid in new[] { request with { Path = "/etc/squid/squid.conf" }, request with { ContentBase64 = "YQ==" },
            request with { SquidConfiguration = new(new SquidConfiguration()) }, request with { OperationId = Guid.NewGuid() },
            request with { Correlation = null }, request with { Correlation = CorrelationContext.Create(id, "other") } })
            Check(await SquidObservationOperation.ExecuteAsync(invalid, Observe) is { Success: false, ProblemCode: PrivilegedProblemCode.InvalidRequest },
                "Squid observation accepted input");
        Check(calls == 0, "Malformed observation invoked discovery");
        var result = await SquidObservationOperation.ExecuteAsync(request, Observe);
        var json = JsonSerializer.Serialize(result);
        Check(calls == 1 && !json.Contains("custom.conf") && !json.Contains("/etc/") &&
            JsonSerializer.Deserialize<PrivilegedOperationResult>(json)?.SquidNative is
            { State: SquidServiceState.Running, Items: [{ Port: 3128 }], Gaps.Length: 0 }, "Squid wire roundtrip");
        var wire = result.SquidNative!;
        foreach (var bad in new[] { wire with { Instance = "private" }, wire with { Gaps = ["private"] },
            wire with { Items = [wire.Items[0] with { Order = 2 }] }, wire with { Items = [wire.Items[0] with { Category = "private" }] },
            wire with { Authentication = SquidAuthenticationSource.NcsaFile }, wire with { State = SquidServiceState.Absent } })
        {
            try { JsonSerializer.Deserialize<SquidNativeSample>(JsonSerializer.Serialize(bad)); throw new Exception("Bad sample accepted"); }
            catch (JsonException) { }
        }
        Console.WriteLine("PASS Squid fixed observation request, private IPC shape and malformed responses.");
        var listener = new SquidListenerCheck(wire.Instance!, wire.Revision!, 1, 12345);
        var validate = request with { Operation = PrivilegedOperationKind.SquidValidateListener, SquidListener = listener };
        var validations = 0;
        Task<SquidListenerValidation> Parse(string instance, string revision, int order, int port, CancellationToken ct)
        {
            validations++;
            if (new SquidListenerCheck(instance, revision, order, port) != listener)
                throw new Exception("Changed listener request");
            return Task.FromResult(new SquidListenerValidation(SquidParseOutcome.Accepted, new('A', 64)));
        }
        foreach (var malformed in new[] { validate with { Path = "/private" }, validate with { ContentBase64 = "YQ==" },
            validate with { SquidConfiguration = new(new SquidConfiguration()) }, validate with { SquidListener = null },
            validate with { SquidListener = listener with { Order = 0 } }, validate with { OperationId = Guid.NewGuid() },
            validate with { SquidListener = listener with { Instance = "other" } },
            validate with { SquidListener = listener with { DesiredPort = 80 } } })
            Check(await SquidListenerValidation.ExecuteAsync(malformed, Parse) is { Success: false, ProblemCode: PrivilegedProblemCode.InvalidRequest },
                "Unexpected listener validation input accepted");
        Check(validations == 0, "Invalid input reached validator");
        var parsed = await SquidListenerValidation.ExecuteAsync(
            JsonSerializer.Deserialize<PrivilegedOperationRequest>(JsonSerializer.Serialize(validate))!, Parse);
        var proof = JsonSerializer.Deserialize<PrivilegedOperationResult>(JsonSerializer.Serialize(parsed))!.SquidListenerResult!;
        Check(validations == 1 && proof.Request == listener && proof.Outcome == SquidParseOutcome.Accepted &&
            !proof.ToString().Contains(proof.CandidateHash!), "Listener validation receipt lost binding");
        foreach (var invalid in new[] { proof with { CandidateHash = null }, proof with { Outcome = SquidParseOutcome.Unavailable } })
        {
            try { invalid.OnDeserialized(); throw new Exception("Invalid proof accepted"); }
            catch (JsonException) { }
        }
        Console.WriteLine("PASS Squid fixed listener validation IPC, input restrictions and bound candidate hash.");
        var samples = 0;
        var restarted = await ObserveAsync(_ => Task.FromResult(++samples == 1 ? first :
            Bind(running with { Invocation = Guid.NewGuid() }, "binary", "binary", argv, false)), source, default);
        Check(restarted is { Problem: "instance_changed", Graph: null }, "Service restart retained graph");
        source.change = true;
        var replaced = await ObserveAsync(_ => Task.FromResult(first), source, default);
        Check(replaced is { Problem: "configuration_changed", Graph: null }, "Mid-read replacement retained graph");
        if (!OperatingSystem.IsLinux())
            Check((await SquidLinuxSource.ObserveInstanceAsync(default)).Instance.State == SquidServiceState.Unsupported,
                "Unsupported platform touched the Linux service");
        Console.WriteLine("PASS Squid service entry, package default, process conflicts and observation continuity.");
    }
}
