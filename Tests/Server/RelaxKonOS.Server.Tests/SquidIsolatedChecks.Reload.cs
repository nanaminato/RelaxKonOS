using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.Protocol.GatewayProxy;

internal static partial class SquidIsolatedChecks
{
    // The private PID namespace has no systemd. Send SIGHUP only to the foreground
    // fixture process after verifying its executable, generation, arguments and namespaces.
    [DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int signal);

    private sealed class IsolatedReload(LinuxSquidListenerHost host, Func<SquidInstance> inspect, int pid, string? killAfterReceipt)
        : ISquidListenerHost
    {
        internal int Reloads;
        public Task<IDisposable> AcquireAsync(CancellationToken ct) => host.AcquireAsync(ct);
        public SquidListenerJournal OpenJournal()
        {
            if (killAfterReceipt == null) return host.OpenJournal();
            // A read-back of the new receipt happens only after file and directory fsync.
            return new(killAfterReceipt, File.ReadAllBytes(Path.Combine(killAfterReceipt, ".journal.key")), () => { },
                path =>
                {
                    if (path.EndsWith(".receipt", StringComparison.Ordinal)) Interrupt("durable receipt");
                });
        }
        public Task<bool> AuthorizedAsync(SquidPublishIntent intent, CancellationToken ct) => host.AuthorizedAsync(intent, ct);
        public Task<bool> ReadyAsync(SquidPublishIntent intent, CancellationToken ct) => host.ReadyAsync(intent, ct);
        public Task<SquidObservation> ObserveAsync(CancellationToken ct) => host.ObserveAsync(ct);
        public Task<SquidParseOutcome> ParseAsync(SquidValidationTree tree, CancellationToken ct) => host.ParseAsync(tree, ct);
        public Task<SquidSourceFile?> ReplaceAsync(SquidSourceFile expected, ReadOnlyMemory<byte> content, Func<Task<bool>> current)
            => host.ReplaceAsync(expected, content, current);
        public Task<bool> ValidateActiveAsync(SquidInstance instance) => host.ValidateActiveAsync(instance);
        public Task<SquidTrialEvidence?> ProbeAsync(SquidTrialRequest request, CancellationToken ct) => host.ProbeAsync(request, ct);
        public Task<bool> ReloadAsync(SquidInstance instance)
        {
            RequireIsolation();
            if (instance.State != SquidServiceState.Running || inspect() != instance || kill(pid, 1) != 0)
                throw new IOException("Isolated Squid instance changed");
            Reloads++;
            return Task.FromResult(true);
        }
    }

    private static void Interrupt(string stage)
    {
        RequireIsolation();
        Console.WriteLine($"Squid fixture stopping at {stage}");
        Console.Out.Flush();
        kill(Environment.ProcessId, 9);
        throw new Exception("Could not interrupt isolated test");
    }

    public static async Task ReloadAsync(int pid, string stage)
    {
        RequireIsolation();
        if (pid <= 1 || !OperatingSystem.IsLinux()) throw new InvalidOperationException();
        const string entry = SquidInstanceProbe.Default;
        const string recovery = LinuxSquidListenerHost.Root;
        using var process = Process.GetProcessById(pid);
        var start = process.StartTime;
        var generation = Guid.Parse(File.ReadAllText("/run/rk-squid-generation").Trim());
        var binary = SquidLinuxSource.BinaryStamp(default);
        var expected = File.ResolveLinkTarget(SquidInstanceProbe.Binary, true)?.FullName ?? SquidInstanceProbe.Binary;
        SquidInstance Inspect()
        {
            process.Refresh();
            string proc = "/proc/" + pid;
            if (process.HasExited || process.StartTime != start || new FileInfo(proc + "/exe").LinkTarget != expected ||
                SquidLinuxSource.BinaryStamp(default) != binary ||
                new[] { "mnt", "net", "pid" }.Any(ns => new FileInfo(proc + "/ns/" + ns).LinkTarget !=
                    new FileInfo("/proc/self/ns/" + ns).LinkTarget))
                throw new IOException("Unverified isolated Squid generation");
            var command = File.ReadAllText(proc + "/cmdline");
            var instance = SquidInstanceProbe.Bind(new(SquidServiceState.Running, pid, generation, entry, "isolated"),
                binary, binary, command, false);
            if (instance.Identity == null) throw new IOException("Unrecognized foreground Squid arguments");
            return instance;
        }

        var source = new SquidLinuxSource();
        Task<SquidObservation> Observe(CancellationToken ct) =>
            SquidInstanceProbe.ObserveAsync(_ => Task.FromResult(Inspect()), source, ct);
        var original = Inspect();
        var observed = new List<(int Port, SquidTrial Trial)>();
        async Task<SquidTrialEvidence?> Probe(SquidTrialRequest request, CancellationToken ct)
        {
            if (request.Instance != original.Identity || Inspect() != original) throw new IOException("Wrong instance");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            var evidence = await ProbeAsync(request, timeout.Token);
            if (!evidence.Matches(request)) throw new IOException("Real Squid traffic did not match");
            observed.Add((request.Port,request.Trial));
            if (stage == "pending" && request is { Port: 12345, Trial: SquidTrial.Deny })
                Interrupt("verified traffic before receipt");
            // Deliberately lose the evidence after the candidate has really served a request.
            return request.Port == 12347 ? null : evidence;
        }

        async Task Change(int from, int to, bool compensate)
        {
            var snapshot = await Observe(default);
            var check = new SquidListenerCheck(original.Identity!, snapshot.Graph!.Revision!, 1, to);
            var parsed = await SquidListenerValidation.CheckAsync(check.Instance,check.Revision,1,to,
                Observe,SquidLinuxSource.ParseAsync,default);
            if (parsed.Outcome != SquidParseOutcome.Accepted) throw new IOException("Squid candidate rejected");
            IsolatedReload Open() => new(new LinuxSquidListenerHost(entry, recovery,
                (intent,_) => Task.FromResult(intent.Scope == "isolated-online"),
                (intent,_) => Task.FromResult(intent.Check == check && Inspect() == original),
                Observe, SquidLinuxSource.ParseAsync, Probe), Inspect, pid, stage == "receipt" ? recovery : null);
            var host = Open();
            SquidPublishIntent intent;
            using (var lease = await host.AcquireAsync(default))
            using (var journal = host.OpenJournal())
                intent = journal.Reserve("isolated-online",check,parsed.CandidateHash!,DateTimeOffset.UtcNow.AddMinutes(2));
            observed.Clear();
            var result = await new SquidListenerTransaction(host,TimeProvider.System).ApplyAsync(intent,default);
            var expectedResult = compensate
                ? new SquidPublishResult(SquidCommitState.Restored,SquidPublishOutcome.Compensated)
                : new SquidPublishResult(SquidCommitState.Published,SquidPublishOutcome.Verified);
            int final = compensate ? from : to;
            var trials = new List<(int,SquidTrial)> { (from,SquidTrial.Allow), (from,SquidTrial.Deny), (to,SquidTrial.Allow) };
            if (compensate) trials.Add((from,SquidTrial.Allow));
            trials.Add((final,SquidTrial.Deny));
            if (result != expectedResult || !observed.SequenceEqual(trials) || host.Reloads != (compensate ? 2 : 1) ||
                Inspect() != original || !File.ReadAllText(entry).StartsWith($"http_port 127.0.0.1:{final}\n"))
                throw new IOException($"Online transaction {result}, reloads {host.Reloads}, trials {observed.Count}");
            using var closed = new TcpClient();
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await closed.ConnectAsync(IPAddress.Loopback, compensate ? to : from, timeout.Token);
                throw new IOException("Former listener remains active");
            }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.ConnectionRefused) { }
            var reopened = Open();
            using (var journal = reopened.OpenJournal())
                if (journal.Query(intent.Scope,intent.OperationId) != result) throw new IOException("Lost durable receipt");
            if (await new SquidListenerTransaction(reopened,TimeProvider.System).ApplyAsync(intent,default) != result ||
                reopened.Reloads != 0 || observed.Count != trials.Count) throw new IOException("Online receipt replayed");
            Console.WriteLine($"PASS Squid {from} -> {to}: {result.Outcome}, {trials.Count} correlated trials, original PID, former port closed, replay inert");
        }

        if (stage == "receipt")
        {
            await Change(12345,12348,false);
            throw new Exception("Missing receipt interruption");
        }
        if (stage is "pending" or "verify")
        {
            var host = new IsolatedReload(new(entry,recovery,(_,_) => Task.FromResult(true),
                (_,_) => Task.FromResult(true),Observe,SquidLinuxSource.ParseAsync,Probe), Inspect,pid,null);
            const string scope = "isolated-online";
            using var journal = host.OpenJournal();
            if (SquidLinuxSource.ListenerMarker() != SquidMarkerState.Present) throw new IOException("Missing maintenance interlock");
            var pending = journal.PendingIntent(scope) ?? throw new IOException("Expected remaining recovery image");
            var expectedOutcome = stage == "pending" ? SquidPublishOutcome.Verified : SquidPublishOutcome.Reconcile;
            var receipt = journal.Query(scope,pending.OperationId);
            if (pending.Check.Instance != original.Identity || receipt.Outcome != expectedOutcome ||
                journal.PendingIntent("another-user") != null || journal.Recovery(pending)?.Original.Bytes.Length is not > 0 ||
                await new SquidListenerTransaction(host,TimeProvider.System).ApplyAsync(pending,default) != receipt ||
                host.Reloads != 0 || observed.Count != 0 || journal.PendingIntent(scope) != pending)
                throw new IOException("Reopen or replay changed evidence");
            if (stage == "pending")
            {
                Console.WriteLine("PASS reopened durable Squid receipt after SIGKILL, no replay");
                await Change(12348,12345,false);
                throw new Exception("Missing pre-receipt interruption");
            }
            using var lease = await host.AcquireAsync(default);
            try
            {
                journal.Reserve(scope,pending.Check,pending.CandidateHash,DateTimeOffset.UtcNow.AddMinutes(2));
                throw new Exception("Ambiguous operation allowed a new permit");
            }
            catch (IOException) when (journal.PendingIntent(scope) == pending) { }
            if (!File.ReadAllText(entry).StartsWith("http_port 127.0.0.1:12345\n"))
                throw new IOException("Interrupted switch changed unexpectedly");
            await TrafficAsync(false);
            Console.WriteLine("PASS pre-receipt SIGKILL leaves Squid serving, result unknown, recovery preserved, replay and new permit blocked");
            return;
        }
        await Change(12345,12346,false);
        await Change(12346,12347,true);
        await Change(12346,12345,false);
    }
}
