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
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(105));
        var ct = budget.Token;
        if (phase is "seed" or "verify")
        {
            if (Environment.IsPrivilegedProcess || Environment.GetEnvironmentVariable("HOME") != Home)
                throw new InvalidOperationException("Domain state must be accessed as the installed service user.");
            var provider = DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(Home, ".aspnet/DataProtection-Keys")),
                options => options.SetApplicationName(HostDataProtection.ApplicationName));
            var store = new ProxyServerStore(new ProxyPlatformPaths(), provider);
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
                }
                else if (state.PendingPublication is not null || state.Published?.Credentials.Single().Id != input.Credentials[1].Id ||
                         state.PreviousPublished?.Credentials.Count != 2 || state.Credentials[0].ExpiresAt > DateTimeOffset.UtcNow)
                    throw new InvalidDataException("The expiry publication did not commit.");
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
        var retained = Issue();
        var material = traffic.CreateMaterial(new(new(1, [new(id, "offline", ProxyServerProtocol.VlessTls,
            "127.0.0.1", number, "127.0.0.1", number, "proxy-fixture.example")]), [expiring, retained], []));
        var (binary, hash) = await ProxySystemdRecoveryChecks.SeedSingBoxAsync("/opt/sing-box", material, states);
        await host.ConfigureAsync(binary, Root + "/config.json", hash, false, ct);
        try
        {
            await host.StartAsync(ct);
            var initial = await host.ObserveAsync(ct);
            if (!initial.Running || initial.AppliedConfigurationIdentity != hash) throw new InvalidOperationException("Initial publish failed.");
            var revision = states.Read()!.Installation.StateRevision;
            using var live = await traffic.ForwardAsync(expiring.Value, ct);
            using var other = await traffic.ForwardAsync(retained.Value, ct);
            Console.WriteLine("PASS managed sing-box under systemd, both grants reached the private origin");
            await DomainAsync("seed", material, ct);
            var started = Stopwatch.StartNew();
            var expected = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                SingBoxConfiguration.Render(material with { Credentials = [retained] }))));
            await ProxyFullServerTrafficProbe.ClosedAsync(live, ct);
            if (started.Elapsed < TimeSpan.FromSeconds(5)) throw new InvalidOperationException("Premature disconnection.");
            while (states.Read()?.ConfigurationIdentity != expected) await Task.Delay(250, ct);
            var applied = await host.ObserveAsync(ct);
            if (!applied.Running || applied.AppliedConfigurationIdentity != expected ||
                states.Read()!.Installation.StateRevision != revision + 1)
                throw new InvalidOperationException("Expected exactly one managed configuration change.");
            await DomainAsync("verify", material, ct);
            await traffic.DeniedAsync(expiring.Value, ct);
            using var allowed = await traffic.ForwardAsync(retained.Value, ct);
            var receipt = states.Read()!.ProxyPublication;
            if (receipt is not { Outcome: ProxyServerPublicationOutcome.Committed } || receipt.OperationId == Guid.Empty ||
                receipt.PreviousHash != hash || receipt.CandidateHash != expected)
                throw new InvalidOperationException("Missing proof of the exact Helper publication.");
            async Task<string> Pid(string unit) => (await SingBoxOperations.RunAsync("/usr/bin/systemctl",
                ["show", unit, "--property=MainPID", "--value"])).Trim();
            var active = await Pid(LinuxSingBoxArchiveHost.Unit);
            if (active == "0" || await Pid("relaxkonos-server") != "0") throw new InvalidOperationException("Unexpected service state.");
            Console.WriteLine("PASS offline expiry, one managed revision, revoked connection closed, expired denied, retained forwarded");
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
            await DomainAsync("verify", material, ct);
            var final = states.Read()!;
            if (await Pid(LinuxSingBoxArchiveHost.Unit) != active || final.ProxyPublication != receipt ||
                final.Installation.StateRevision != revision + 1 || final.ConfigurationIdentity != expected)
                throw new InvalidOperationException("Core activation replaced the original runtime or receipt.");
            await traffic.DeniedAsync(expiring.Value, ct);
            using var renewed = await traffic.ForwardAsync(retained.Value, ct);
            Console.WriteLine("PASS Core rejoined, original receipt, same process and revision, expired denied, retained forwarded");
        }
        finally
        {
            await host.StopAsync(default);
            await host.RemoveOwnedRegistrationAsync(default);
        }
    }

    private static async Task DomainAsync(string phase, ProxyServerMaterial material, CancellationToken ct)
    {
        var start = new ProcessStartInfo("/usr/bin/setpriv")
        {
            UseShellExecute = false, RedirectStandardInput = true,
            ArgumentList = { "--reuid=relaxkonos-server", "--regid=relaxkonos-server", "--clear-groups",
                "--no-new-privs", Environment.ProcessPath!, "runtime-proxy-offline-expiry", phase }
        };
        start.Environment["HOME"] = Home;
        using var child = Process.Start(start) ?? throw new InvalidOperationException();
        await JsonSerializer.SerializeAsync(child.StandardInput.BaseStream, material, cancellationToken: ct);
        child.StandardInput.Close();
        await child.WaitForExitAsync(ct);
        if (child.ExitCode != 0) throw new InvalidOperationException("Domain " + phase + " failed.");
    }
}
