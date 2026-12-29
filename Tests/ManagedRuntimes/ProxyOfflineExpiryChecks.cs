using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.ManagedRuntimes;
using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.Protocol.ProxyServer;
using RelaxKonOS.Server.Proxy.Platform;
using RelaxKonOS.Server.ProxyServer;
using RelaxKonOS.Server.Secrets;

[SupportedOSPlatform("linux")]
internal static class ProxyOfflineExpiryChecks
{
    private const string Home = "/var/lib/relaxkonos/server-home";
    private const string Root = LinuxSingBoxArchiveHost.Root;

    public static async Task RunAsync(string phase)
    {
        if (File.ReadAllText("/run/systemd/container").Trim() != "systemd-nspawn" ||
            !File.Exists("/opt/expiry-private-boot") || NetworkInterface.GetAllNetworkInterfaces().Any(n => n.Name != "lo") ||
            !NetworkInterface.GetAllNetworkInterfaces().Single().GetIPProperties().UnicastAddresses
                .Any(a => a.Address.Equals(IPAddress.Parse("93.184.216.34"))))
            throw new InvalidOperationException("Requires the private expiry boot with a local test origin.");
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(135));
        var ct = budget.Token;
        if (phase is "seed" or "verify" or "schedule" or "caught-up" or "core-schedule" or "core-verified" or "verify-recipient")
        {
            if (Environment.IsPrivilegedProcess || Environment.GetEnvironmentVariable("HOME") != Home)
                throw new InvalidOperationException("Domain state must be accessed as the installed service user.");
            var provider = DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(Home, ".aspnet/DataProtection-Keys")),
                options => options.SetApplicationName(HostDataProtection.ApplicationName));
            var instance = Guid.ParseExact(File.ReadAllText("/opt/proxy-instance"), "D");
            if (instance == Guid.Empty) throw new InvalidDataException();
            var store = new ProxyServerStore(new ProxyPlatformPaths(), provider, instance);
            if (phase == "verify-recipient")
            {
                // Both schedulers are stopped. The positive control must read the
                // actual old snapshot using this recipient's restored key ring.
                var original = Guid.ParseExact(File.ReadAllText("/opt/source-instance"), "D");
                if (original == instance || original == Guid.Empty) throw new InvalidDataException();
                var control = new ProxyServerStore(new ProxyPlatformPaths(), provider, original);
                var prior = await control.ReadAsync(ct);
                if (prior.Credentials.Length != 4 || prior.Published?.Credentials.Count != 4 ||
                    prior.LastExpiryClaim != null || !(await control.ReadExpiryScheduleAsync(ct)).RequiresPass(DateTimeOffset.UtcNow))
                    throw new InvalidDataException("Expected the source pre-expiry snapshot.");
                async Task RequireRejection(Func<Task> operation)
                {
                    try { await operation(); }
                    catch (ProxyServerStore.ProtectionFailure) { return; }
                    throw new InvalidDataException("The recipient accepted another installation's grant.");
                }
                await RequireRejection(() => store.ReadAsync(ct));
                await RequireRejection(() => store.ReadExpiryScheduleAsync(ct));
                Console.WriteLine("recipient-verified");
                return;
            }
            var input = await JsonSerializer.DeserializeAsync<ProxyServerMaterial>(Console.OpenStandardInput(), cancellationToken: ct)
                ?? throw new InvalidDataException();
            await store.Gate.WaitAsync(ct);
            try
            {
                var state = await store.ReadAsync(ct);
                if (phase == "seed")
                {
                    if (state.Published is not null || state.Credentials.Length != 0 || state.PendingPublication is not null)
                        throw new InvalidDataException("Expected empty domain state.");
                    var due = DateTimeOffset.UtcNow.AddSeconds(7);
                    await store.WriteAsync(state with
                    {
                        Configuration = input.Configuration, Published = input,
                        Credentials = input.Credentials.Select((grant, index) => new StoredCredential(
                            grant.Id, Guid.NewGuid(), "fixture", grant.InboundIds.ToArray(), grant.Value, true,
                            index == 0 ? due : null)).ToArray()
                    }, ct);
                    if (File.Exists("/opt/replay-source"))
                    {
                        // Hold the publication gate until all three artifacts describe the
                        // same pre-expiry revision. Never transfer the key ring.
                        var snapshot = Path.Combine(Home, "replay-source");
                        Directory.CreateDirectory(snapshot, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                        var paths = new ProxyPlatformPaths();
                        foreach (var name in new[] { "proxy-server.protected", "proxy-server.protected.expiry", "proxy-server.head" })
                        {
                            var directory = name.EndsWith(".head", StringComparison.Ordinal)
                                ? paths.GetProtectedConfigurationDirectory() : paths.GetStateDirectory();
                            File.Copy(Path.Combine(directory, name), Path.Combine(snapshot, name));
                        }
                        await File.WriteAllTextAsync(Path.Combine(snapshot, "grant-id"), input.Credentials[1].Id.ToString("D"), ct);
                    }
                }
                else
                {
                    var removed = phase switch { "caught-up" => 3, "schedule" or "core-verified" => 2, _ => 1 };
                    if (state.PendingPublication is not null || state.Published is null || state.PreviousPublished is null ||
                        !state.Published.Credentials.Select(c => c.Id).SequenceEqual(input.Credentials.Skip(removed).Select(c => c.Id)) ||
                        !state.PreviousPublished.Credentials.Select(c => c.Id).SequenceEqual(input.Credentials.Skip(removed - 1).Select(c => c.Id)) ||
                        state.Credentials.Length != 4 ||
                        state.Credentials.Take(removed).Any(c => c.ExpiresAt is null || c.ExpiresAt > DateTimeOffset.UtcNow))
                        throw new InvalidDataException("The expiry publication did not commit.");
                    var index = Path.Combine(new ProxyPlatformPaths().GetStateDirectory(), "proxy-server.protected.expiry");
                    if (phase is "schedule" or "core-schedule")
                    {
                        var grants = state.Credentials.ToArray();
                        grants[removed] = grants[removed] with { ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(2) };
                        await store.WriteAsync(state with { Credentials = grants }, ct);
                        if (!File.Exists(index)) throw new InvalidDataException("Missing initial expiry index.");
                        if (phase == "schedule") File.Delete(index);
                    }
                    else if (!File.Exists(index)) throw new InvalidDataException("Missing rebuilt expiry index.");
                }
                Console.WriteLine(JsonSerializer.Serialize(state.LastExpiryClaim));
            }
            finally { store.Gate.Release(); }
            return;
        }
        if (phase != "run" || !Environment.IsPrivilegedProcess || Directory.Exists(Root) ||
            File.Exists("/etc/systemd/system/relaxkonos-sing-box.service"))
            throw new InvalidOperationException("Expected a fresh isolated runtime.");
        var states = new RuntimeArchiveStateStore(Root + "/state", RuntimeSourceProtection.Protect);
        var host = new LinuxSingBoxArchiveHost();
        using var traffic = new ProxyFullServerTrafficProbe();
        using var port = new TcpListener(IPAddress.Loopback, 0);
        port.Start();
        var number = ((IPEndPoint)port.LocalEndpoint).Port;
        port.Stop();
        var id = Guid.NewGuid();
        ProxyServerSecret Issue() => new(Guid.NewGuid(), [id], Guid.NewGuid().ToString("D"));
        var expiring = Issue();
        var coreDue = Issue();
        var missed = Issue();
        var retained = Issue();
        var material = traffic.CreateMaterial(new(new(1, [new(id, "offline", ProxyServerProtocol.VlessTls,
            "127.0.0.1", number, "127.0.0.1", number, "proxy-fixture.example")]), [expiring, coreDue, missed, retained], []));
        var (binary, hash) = await ProxySystemdRecoveryChecks.SeedSingBoxAsync("/opt/sing-box", material, states);
        await host.ConfigureAsync(binary, Root + "/config.json", hash, false, ct);
        try
        {
            await host.StartAsync(ct);
            var initial = await host.ObserveAsync(ct);
            if (!initial.Running || initial.AppliedConfigurationIdentity != hash) throw new InvalidOperationException("Initial publish failed.");
            var revision = states.Read()!.Installation.StateRevision;
            using var live = await traffic.ForwardAsync(expiring.Value, ct);
            using var coreOriginal = await traffic.ForwardAsync(coreDue.Value, ct);
            using var second = await traffic.ForwardAsync(missed.Value, ct);
            using var other = await traffic.ForwardAsync(retained.Value, ct);
            Console.WriteLine("PASS managed sing-box under systemd, all four grants reached the private origin");
            await DomainAsync("seed", material, ct);
            var started = Stopwatch.StartNew();
            var expected = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                SingBoxConfiguration.Render(material with { Credentials = [coreDue, missed, retained] }))));
            await ProxyFullServerTrafficProbe.ClosedAsync(live, ct);
            if (started.Elapsed < TimeSpan.FromSeconds(5)) throw new InvalidOperationException("Premature disconnection.");
            while (states.Read()?.ConfigurationIdentity != expected) await Task.Delay(250, ct);
            var applied = await host.ObserveAsync(ct);
            if (!applied.Running || applied.AppliedConfigurationIdentity != expected ||
                states.Read()!.Installation.StateRevision != revision + 1)
                throw new InvalidOperationException("Expected exactly one managed configuration change.");
            var firstClaim = await DomainAsync("verify", material, ct);
            await traffic.DeniedAsync(expiring.Value, ct);
            using var next = await traffic.ForwardAsync(missed.Value, ct);
            using var allowed = await traffic.ForwardAsync(retained.Value, ct);
            var receipt = states.Read()!.ProxyPublication;
            if (receipt is not { Outcome: ProxyServerPublicationOutcome.Committed } || receipt.OperationId == Guid.Empty ||
                receipt.PreviousHash != hash || receipt.CandidateHash != expected ||
                firstClaim is not { Outcome: ProxyServerPublicationOutcome.Committed, ExecutorId: ProxyExpiryClaim.Worker, PreviousExecutorId: null, PreviousOperationId: null } ||
                firstClaim.OperationId != receipt.OperationId || firstClaim.TaskId == Guid.Empty)
                throw new InvalidOperationException("Missing proof of the exact Helper publication.");
            async Task<string> Pid(string unit) => (await SingBoxOperations.RunAsync("/usr/bin/systemctl",
                ["show", unit, "--property=MainPID", "--value"])).Trim();
            var active = await Pid(LinuxSingBoxArchiveHost.Unit);
            if (active == "0" || await Pid("relaxkonos-server") != "0") throw new InvalidOperationException("Unexpected service state.");
            Console.WriteLine("PASS offline expiry, one managed revision, revoked connection closed, expired denied, retained forwarded");
            async Task StartCoreAsync()
            {
                await SingBoxOperations.RunAsync("/usr/bin/systemctl", ["start", "relaxkonos-server"]);
                using var health = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
                {
                    Timeout = TimeSpan.FromSeconds(2)
                };
                for (var attempt = 0; ; attempt++)
                {
                    if (attempt == 80) throw new InvalidOperationException("Core did not recover.");
                    try
                    {
                        using var response = await health.GetAsync("http://127.0.0.1:5000/healthz", ct);
                        if (response.IsSuccessStatusCode) break;
                    }
                    catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { }
                    await Task.Delay(250, ct);
                }
                await Task.Delay(3000, ct);
            }
            await StartCoreAsync();
            if (await DomainAsync("verify", material, ct) != firstClaim) throw new InvalidDataException("Replayed initial claim.");
            var final = states.Read()!;
            if (await Pid(LinuxSingBoxArchiveHost.Unit) != active || final.ProxyPublication != receipt ||
                final.Installation.StateRevision != revision + 1 || final.ConfigurationIdentity != expected)
                throw new InvalidOperationException("Core activation replaced the original runtime or receipt.");
            await traffic.DeniedAsync(expiring.Value, ct);
            using var renewed = await traffic.ForwardAsync(retained.Value, ct);
            Console.WriteLine("PASS Core rejoined, original receipt, same process and revision, expired denied, retained forwarded");

            // Leave Core as the only scheduler for the next deadline.
            const string worker = "relaxkonos-proxy-expiry";
            await SingBoxOperations.RunAsync("/usr/bin/systemctl", ["stop", worker]);
            if (await Pid(worker) != "0" || await Pid("relaxkonos-server") == "0")
                throw new InvalidOperationException("Expected only Core.");
            using var online = await traffic.ForwardAsync(coreDue.Value, ct);
            if (await DomainAsync("core-schedule", material, ct) != firstClaim) throw new InvalidDataException();
            var middleHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                SingBoxConfiguration.Render(material with { Credentials = [missed, retained] }))));
            while (states.Read()?.ConfigurationIdentity != middleHash) await Task.Delay(250, ct);
            await ProxyFullServerTrafficProbe.ClosedAsync(online, ct);
            var middle = await DomainAsync("core-verified", material, ct);
            var onlinePid = await Pid(LinuxSingBoxArchiveHost.Unit);
            if (middle is not { Outcome: ProxyServerPublicationOutcome.Committed, ExecutorId: ProxyExpiryClaim.Core, PreviousExecutorId: ProxyExpiryClaim.Worker } ||
                middle.TaskId != firstClaim.TaskId || middle.PreviousOperationId != receipt.OperationId ||
                middle.OperationId == receipt.OperationId || middle.OperationId == Guid.Empty ||
                states.Read()?.ProxyPublication is not { Outcome: ProxyServerPublicationOutcome.Committed } onlineReceipt ||
                onlineReceipt.OperationId != middle.OperationId || onlineReceipt.PreviousHash != expected ||
                onlineReceipt.CandidateHash != middleHash || states.Read()?.Installation.StateRevision != revision + 2 ||
                onlinePid == "0" || await Pid(worker) != "0")
                throw new InvalidOperationException("Core did not take over the original expiry task.");
            await traffic.DeniedAsync(coreDue.Value, ct);
            using var nextDue = await traffic.ForwardAsync(missed.Value, ct);
            Console.WriteLine($"PASS worker to Core expiry task {middle.TaskId:N} receipts {receipt.OperationId:N} {middle.OperationId:N}");

            // Miss a deadline with both schedulers down. The index is disposable, the protected grant ledger is not.
            await SingBoxOperations.RunAsync("/usr/bin/systemctl", ["stop", "relaxkonos-server", worker]);
            if (await Pid("relaxkonos-server") != "0" || await Pid(worker) != "0")
                throw new InvalidOperationException("Expected both expiry schedulers to be stopped.");
            if (await DomainAsync("schedule", material, ct) != middle) throw new InvalidDataException();
            await Task.Delay(3000, ct);
            if (states.Read()!.Installation.StateRevision != revision + 2 || await Pid(LinuxSingBoxArchiveHost.Unit) != onlinePid)
                throw new InvalidOperationException("Runtime changed while both schedulers were stopped.");
            await SingBoxOperations.RunAsync("/usr/bin/systemctl", ["start", worker]);
            await ProxyFullServerTrafficProbe.ClosedAsync(nextDue, ct);
            var recoveredHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                SingBoxConfiguration.Render(material with { Credentials = [retained] }))));
            while (states.Read()?.ConfigurationIdentity != recoveredHash) await Task.Delay(250, ct);
            var last = await DomainAsync("caught-up", material, ct);
            var recovered = states.Read()!;
            var recoveredPid = await Pid(LinuxSingBoxArchiveHost.Unit);
            if (await Pid("relaxkonos-server") != "0" || await Pid(worker) == "0" || recoveredPid == "0" ||
                recovered.Installation.StateRevision != revision + 3 ||
                (await host.ObserveAsync(ct)).AppliedConfigurationIdentity != recoveredHash ||
                recovered.ProxyPublication is not { Outcome: ProxyServerPublicationOutcome.Committed } proof ||
                proof.OperationId == Guid.Empty || proof.OperationId == receipt.OperationId ||
                proof.PreviousHash != middleHash || proof.CandidateHash != recoveredHash ||
                last is not { Outcome: ProxyServerPublicationOutcome.Committed, ExecutorId: ProxyExpiryClaim.Worker, PreviousExecutorId: ProxyExpiryClaim.Core } ||
                last.TaskId != middle.TaskId || last.PreviousOperationId != middle.OperationId ||
                last.OperationId == middle.OperationId || last.OperationId != proof.OperationId)
                throw new InvalidOperationException("Missing independent catch-up publication.");
            await traffic.DeniedAsync(expiring.Value, ct);
            await traffic.DeniedAsync(missed.Value, ct);
            using var surviving = await traffic.ForwardAsync(retained.Value, ct);
            await traffic.DeniedAsync(coreDue.Value, ct);
            Console.WriteLine($"PASS Core to worker expiry task {last.TaskId:N} receipt {last.OperationId:N}");
            Console.WriteLine("PASS missed deadline, missing index, worker alone recovered, all expired denied, survivor forwarded");
            await StartCoreAsync();
            if (await DomainAsync("caught-up", material, ct) != last) throw new InvalidDataException("Repeated expiry.");
            var rejoined = states.Read()!;
            if (await Pid(LinuxSingBoxArchiveHost.Unit) != recoveredPid || rejoined.ProxyPublication != proof ||
                rejoined.Installation.StateRevision != revision + 3 || rejoined.ConfigurationIdentity != recoveredHash)
                throw new InvalidOperationException("Core replayed the catch-up publication.");
            await traffic.DeniedAsync(missed.Value, ct);
            using var restored = await traffic.ForwardAsync(retained.Value, ct);
            Console.WriteLine("PASS second Core rejoin retained the catch-up receipt, runtime PID, grants and revision");

            // The private boot supplies the one-time PAM input via stdin. The installed Core handles the HTTP queue.
            var version = Directory.ResolveLinkTarget("/opt/relaxkonos/current", true)!.Name;
            using var api = Process.Start(new ProcessStartInfo("/usr/bin/python3")
            {
                UseShellExecute = false, RedirectStandardInput = true,
                ArgumentList = { "-IBu", "/opt/activation.py", version, "rktest", "--proxy-activation" }
            }) ?? throw new InvalidOperationException("Failed to start the activation probe.");
            await api.StandardInput.WriteLineAsync(await Console.In.ReadLineAsync(ct));
            api.StandardInput.Close();
            await api.WaitForExitAsync(ct);
            if (api.ExitCode != 0) throw new InvalidOperationException("Authenticated activation failed.");
            var activated = states.Read()!;
            if (await Pid(LinuxSingBoxArchiveHost.Unit) == recoveredPid || activated.ProxyPublication != proof ||
                activated.Installation.StateRevision != revision + 3 || activated.ConfigurationIdentity != recoveredHash)
                throw new InvalidOperationException("Manual activation replayed or replaced the publication.");
            if (await DomainAsync("caught-up", material, ct) != last) throw new InvalidDataException("Repeated expiry.");
            await traffic.DeniedAsync(expiring.Value, ct);
            await traffic.DeniedAsync(missed.Value, ct);
            using var restarted = await traffic.ForwardAsync(retained.Value, ct);
            Console.WriteLine("PASS authenticated restart preserved denials, survivor traffic and the publication receipt");
        }
        finally
        {
            await host.StopAsync(default);
            await host.RemoveOwnedRegistrationAsync(default);
        }
    }

    private static async Task<ProxyExpiryClaim?> DomainAsync(string phase, ProxyServerMaterial material, CancellationToken ct)
    {
        var start = new ProcessStartInfo("/usr/bin/setpriv")
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            ArgumentList = { "--reuid=relaxkonos-server", "--regid=relaxkonos-server", "--clear-groups",
                "--no-new-privs", Environment.ProcessPath!, "runtime-proxy-offline-expiry", phase }
        };
        start.Environment["HOME"] = Home;
        using var child = Process.Start(start) ?? throw new InvalidOperationException();
        await JsonSerializer.SerializeAsync(child.StandardInput.BaseStream, material, cancellationToken: ct);
        child.StandardInput.Close();
        var output = await child.StandardOutput.ReadToEndAsync(ct);
        await child.WaitForExitAsync(ct);
        if (child.ExitCode != 0) throw new InvalidOperationException("Domain " + phase + " failed.");
        return JsonSerializer.Deserialize<ProxyExpiryClaim>(output);
    }
}
