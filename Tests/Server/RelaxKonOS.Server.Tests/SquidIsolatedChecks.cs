using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.Protocol.GatewayProxy;

internal static partial class SquidIsolatedChecks
{
    private static void RequireIsolation()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/etc/squid/.rk-test-namespace") ||
            !File.ReadAllLines("/proc/self/mountinfo").Any(line => line.Contains(" /var/lib ") && line.Contains(" - tmpfs ")) ||
            !File.ReadAllLines("/proc/self/mountinfo").Any(line =>
                line.Contains(" /etc/squid ") && line.Contains(" - tmpfs ")))
            throw new InvalidOperationException("Requires run-squid-isolated-linux.sh");
    }

    public static async Task TrafficAsync(bool challenge)
    {
        RequireIsolation();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var ct = timeout.Token;
        foreach (var trial in challenge ? new[] { SquidTrial.Challenge } : new[] { SquidTrial.Allow, SquidTrial.Deny })
        {
            var request = new SquidTrialRequest(Guid.NewGuid(), "isolated", 12345, trial);
            var evidence = await ProbeAsync(request,ct);
            if (!evidence.Matches(request)) throw new Exception($"Trial failed: {evidence}");
            Console.WriteLine($"PASS Squid {trial}: {evidence.Status}, proxy log and controlled origin agree");
        }
    }

    private static async Task<SquidTrialEvidence> ProbeAsync(SquidTrialRequest request, CancellationToken ct) =>
        await SquidLinuxSource.WitnessAsync(request, ct) ?? throw new IOException("Missing Squid traffic evidence");

    public static async Task RunAsync()
    {
        RequireIsolation();
        const string entry = SquidInstanceProbe.Default;
        const string recovery = "/run/rk-squid-test";
        var source = new SquidLinuxSource();
        var instance = SquidInstanceProbe.Bind(new(SquidServiceState.Stopped, 0, Guid.Empty, entry, "isolated"),
            SquidLinuxSource.BinaryStamp(default), null, null, false);
        Task<SquidObservation> Observe(CancellationToken token) =>
            SquidInstanceProbe.ObserveAsync(_ => Task.FromResult(instance), source, token);
        var baseline = await Observe(default);
        var graph = baseline.Graph ?? throw new Exception("No graph");
        var check = new SquidListenerCheck(instance.Identity!, graph.Revision!, 1, 12345);
        var result = await SquidListenerValidation.CheckAsync(check.Instance, check.Revision, 1, 12345,
            Observe, SquidLinuxSource.ParseAsync, default);
        if (result is not { Outcome: SquidParseOutcome.Accepted, CandidateHash.Length: 64 })
            throw new Exception($"Native sandbox parse: {result.Outcome}");
        var original = SquidValidationTree.Capture(baseline)!;
        if (await SquidLinuxSource.ParseAsync(original, default) != SquidParseOutcome.Accepted)
            throw new Exception("Baseline sandbox parse");
        Console.WriteLine("PASS bwrap native listener validation and unchanged original");
        LinuxSquidListenerHost Open() => new(entry, recovery, (intent, _) => Task.FromResult(intent.Scope == "isolated"),
            (intent, _) => Task.FromResult(intent.Check == check), Observe, SquidLinuxSource.ParseAsync);
        var host = Open();
        using (var gate = await host.AcquireAsync(default))
        {
            try
            {
                using var conflict = new FileStream("/etc/squid/relaxkonos.lock",FileMode.Open,FileAccess.ReadWrite,FileShare.None);
                throw new Exception("Squid domain gate did not exclude another maintenance writer");
            }
            catch (IOException) { }
        }
        SquidPublishIntent intent;
        using (var journal = host.OpenJournal())
            intent = journal.Reserve("isolated", check, result.CandidateHash, DateTimeOffset.UtcNow.AddMinutes(2));
        var tx = await new SquidListenerTransaction(host, TimeProvider.System).ApplyAsync(intent, default);
        if (tx is not { Commit: SquidCommitState.Published, Outcome: SquidPublishOutcome.ConfigurationOnly })
            throw new Exception($"Conditional publish: {tx}");
        var installed = await source.ReadAsync(entry, 4096, default);
        if (!OperatingSystem.IsLinux() || installed.Identity == graph.Sources[entry].Identity ||
            !File.ReadAllText(entry).StartsWith("http_port 127.0.0.1:12345\n") ||
            File.GetUnixFileMode(entry) != (UnixFileMode)0x1A0 ||
            await host.ReplaceAsync(graph.Sources[entry], installed.Bytes, () => Task.FromResult(true)) != null)
            throw new Exception("Inode / port / mode / stale-write check");
        using var reopened = Open().OpenJournal();
        if (reopened.Query(intent.Scope, intent.OperationId) != tx ||
            await new SquidListenerTransaction(Open(), TimeProvider.System).ApplyAsync(intent, default) != tx ||
            (await source.ReadAsync(entry, 4096, default)).Stamp != installed.Stamp)
            throw new Exception("Reopen or replay");
        Console.WriteLine("PASS conditional exchange, stale rejection, reopened receipt and replay");
    }
}
