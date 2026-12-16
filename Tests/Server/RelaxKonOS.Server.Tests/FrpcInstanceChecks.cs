using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Server.Tunnels;

internal static class FrpcInstanceChecks
{
    internal static void Run()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var other = RandomNumberGenerator.GetBytes(32);
        var identities = new HashSet<string>();
        foreach (var owner in Enum.GetValues<FrpcOwner>())
        {
            var path = owner switch
            {
                FrpcOwner.LinuxSystemd => "/var/lib/relaxkonos-components/frp/instances/frpc-private/active.toml",
                FrpcOwner.WindowsComponent => @"C:\private\frpc.toml",
                _ => "/srv/data/tunnels/frp/private/frpc.toml"
            };
            var sample = new FrpcSample(owner, "private-service", "invocation", 42, 123,
                "executable", "file", new('A', 64), path, ["-c", path], true, true);
            var observed = FrpcInstanceEvidence.Resolve(sample, sample with { Arguments = ["-c", path] }, key)
                ?? throw new Exception("Missing stable instance");
            if (!identities.Add(observed.InstanceRef) || observed.StopsWithServer != (owner == FrpcOwner.ServerChild) ||
                JsonSerializer.Serialize(observed).Contains("private") || sample.ToString().Contains("private") ||
                FrpcInstanceEvidence.Resolve(sample, sample, other)?.InstanceRef == observed.InstanceRef)
                throw new Exception("Instance isolation failed");

            foreach (var drift in new[] { sample with { ProcessStart = 124 }, sample with { Pid = 41 },
                sample with { ServiceGeneration = "restart" }, sample with { ExecutableIdentity = "replacement" },
                sample with { Service = "different" }, sample with { ConfigIdentity = "new-file" } })
                if (FrpcInstanceEvidence.Resolve(sample, drift, key) != null ||
                    FrpcInstanceEvidence.Resolve(drift, drift, key)?.InstanceRef == observed.InstanceRef)
                    throw new Exception("Stale frpc identity");

            foreach (var invalid in new[] { sample with { Pid = 0 }, sample with { OwnerVerified = false },
                sample with { BinaryVerified = false }, sample with { Arguments = ["verify", "-c", path] },
                sample with { Arguments = ["-c", "other"] }, sample with { ConfigRevision = "" } })
                if (FrpcInstanceEvidence.Resolve(invalid, invalid, key) != null)
                    throw new Exception("Unverified frpc process");

            var changed = sample with { ConfigRevision = new('B', 64) };
            var next = FrpcInstanceEvidence.Resolve(changed, changed, key);
            if (FrpcInstanceEvidence.Resolve(sample, changed, key) != null ||
                next?.InstanceRef != observed.InstanceRef || next.Revision == observed.Revision)
                throw new Exception("frpc revision mismatch");
        }
        Console.WriteLine("PASS frpc scoped instance identity and generation drift across three simulated owners.");
    }
}
