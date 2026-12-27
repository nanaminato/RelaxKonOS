extern alias modulehelper;
using System.IO.Compression;
using System.Net;
using System.Text.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using RelaxKonOS.ManagedRuntimes;
using RelaxKonOS.Protocol.ManagedRuntimes;
using RelaxKonOS.Protocol.ProxyServer;
using RelaxKonOS.Server.ProxyServer;
using modulehelper::RelaxKonOS.PrivilegedHelper;

/// <summary>Only for WindowsManagedExpiryAcceptance.ps1 on an empty disposable Windows installation.</summary>
internal static class WindowsManagedExpiry
{
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static string Fixture => Path.Combine(AppContext.BaseDirectory, "fixture");

    internal static void CreateLedger(ProxyServerStore store, string directory)
    {
        using var listen = new TcpListener(IPAddress.Loopback, 0);
        listen.Start();
        var port = ((IPEndPoint)listen.LocalEndpoint).Port;
        using var rsa = RSA.Create(2048);
        const string name = "expiry.example";
        var csr = new CertificateRequest("CN=" + name, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(name);
        csr.CertificateExtensions.Add(san.Build());
        using var certificate = csr.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
        var id = Guid.NewGuid();
        var inbound = new ProxyServerInbound(id, "offline", ProxyServerProtocol.VlessTls, "127.0.0.1", port,
            "127.0.0.1", port, name, CertificateId: Guid.NewGuid());
        File.WriteAllLines(Path.Combine(directory, "listener"),
            [port.ToString(), certificate.GetCertHashString(HashAlgorithmName.SHA256)]);
        var now = DateTimeOffset.UtcNow;
        StoredCredential Issue(DateTimeOffset? due) =>
            new(Guid.NewGuid(), Guid.NewGuid(), "fixture", [id], Guid.NewGuid().ToString("D"), true, due);
        DateTimeOffset[] due = [now.AddSeconds(75), now.AddSeconds(150)];
        StoredCredential[] grants = [Issue(now.AddSeconds(-1)), Issue(due[0]), Issue(due[1]), Issue(null)];
        File.WriteAllLines(Path.Combine(directory, "due"), due.Select(value => value.ToString("O")));
        var initial = new ProxyServerMaterial(new(1, [inbound]),
            grants.Select(g => new ProxyServerSecret(g.Id, [id], g.Value)).ToArray(), [],
            [new(id, certificate.ExportCertificatePem(), rsa.ExportPkcs8PrivateKeyPem(), "fixture")]);
        var hashes = new List<string>();
        for (var removed = 0; removed < grants.Length; removed++)
        {
            var bytes = Encoding.UTF8.GetBytes(SingBoxConfiguration.Render(initial with
                { Credentials = initial.Credentials.Skip(removed).ToArray() }));
            if (removed == 0) File.WriteAllBytes(Path.Combine(directory, "initial.json"), bytes);
            hashes.Add(Hash(bytes));
        }
        File.WriteAllLines(Path.Combine(directory, "expected"), hashes);
        store.WriteAsync(ProxyServerState.Empty with
            { Configuration = initial.Configuration, Credentials = grants, Published = initial }, default).GetAwaiter().GetResult();
    }

    // Only the archive revision is seeded. Registration and all publications use the installed Helper.
    private static void Seed(string archive, string root, RuntimeArchiveStateStore states, string expected)
    {
        var manifest = SingBoxManifest.Current ?? throw new PlatformNotSupportedException();
        using var input = File.OpenRead(archive);
        if (Directory.Exists(root) || input.Length > SingBoxManifest.MaximumArchiveBytes ||
            !Convert.ToHexString(SHA256.HashData(input)).Equals(manifest.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Expected an empty instance and the pinned Windows archive.");
        input.Position = 0;
        using var zip = new ZipArchive(input);
        var revision = Guid.NewGuid();
        var directory = Path.Combine(root, "versions", revision.ToString("N"));
        WindowsComponentService.ProtectDirectory(root);
        WindowsComponentService.ProtectDirectory(directory);
        var files = new List<RuntimeArchiveFile>();
        foreach (var file in new[] { "sing-box.exe", "libcronet.dll" })
        {
            var entry = zip.Entries.Single(e => e.Name == file);
            var path = Path.Combine(directory, file);
            entry.ExtractToFile(path, overwrite: false);
            files.Add(new(file, entry.Length, Hash(File.ReadAllBytes(path)), file == "sing-box.exe"));
        }
        var bytes = File.ReadAllBytes(Path.Combine(Fixture, "initial.json"));
        if (Hash(bytes) != expected) throw new InvalidDataException("Initial publication mismatch.");
        File.WriteAllBytes(Path.Combine(root, "config.json"), bytes);
        var target = new RuntimeTarget("windows", manifest.Architecture, null, null, RuntimeInstallMode.Archive, "scm");
        var artifact = new RuntimeArtifact("fixture", manifest.Sha256, input.Length, "zip", "sing-box.exe", "fixture",
            new(files.Sum(f => f.Length), 8, files));
        const string version = SingBoxManifest.Version;
        var release = new RuntimeRelease("fixture-release", "sing-box", "v" + version, version, RuntimeChannel.Stable,
            "fixture-source", target, artifact, SingBoxRuntimeSupport.Capability, true,
            RuntimeTrust.Confirmed, RuntimeEvidence.Unverified, DateTimeOffset.UtcNow);
        var initial = states.Initialize(new(Guid.NewGuid(), "expiry-acceptance", "sing-box", 0,
            RuntimeOwnership.Absent, target, null, false), expected);
        using var session = states.Acquire();
        var active = new RuntimeStoredRevision(revision, release, version, expected, 1, 1);
        session.Save(initial with
        {
            Installation = initial.Installation with { StateRevision = 1, Ownership = RuntimeOwnership.Managed,
                ActiveReleaseId = release.ReleaseId },
            Active = active, ConfigurationIdentity = expected, Revisions = [active]
        });
    }

    internal static async Task RunAsync(string phase, string archive)
    {
        var root = SingBoxOperations.Root;
        var expected = File.ReadAllLines(Path.Combine(Fixture, "expected"));
        var states = new RuntimeArchiveStateStore(Path.Combine(root, "state"), RuntimeSourceProtection.Protect);
        if (phase == "seed") { Seed(archive, root, states, expected[0]); return; }
        var host = new WindowsSingBoxArchiveHost(root);
        var state = states.Read() ?? throw new InvalidDataException("Missing managed state.");
        if (state.Installation.HostId != "expiry-acceptance") throw new InvalidDataException("Not the fixture.");
        if (phase == "cleanup")
        {
            if ((await host.ObserveAsync(default)).Exists)
            {
                await host.StopAsync(default);
                await host.RemoveOwnedRegistrationAsync(default);
            }
            return;
        }
        var index = phase switch { "start" => 1, "core" => 2, "verify" or "rejoin" => 3, _ => throw new ArgumentException() };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(130));
        var listener = File.ReadAllLines(Path.Combine(Fixture, "listener"));
        var bytes = File.ReadAllBytes(Path.Combine(Fixture, "initial.json"));
        if (Hash(bytes) != expected[0]) throw new InvalidDataException("Initial publication changed.");
        using var config = JsonDocument.Parse(bytes);
        var grants = config.RootElement.GetProperty("inbounds").EnumerateArray().Single().GetProperty("users")
            .EnumerateArray().Select(row => row.GetProperty("uuid").GetGuid().ToString("D")).ToArray();
        if (grants.Distinct().Count() != 4 || grants.Length != 4) throw new InvalidDataException("Unexpected fixture grants.");

        using var traffic = new ProxyFullServerTrafficProbe(int.Parse(listener[0]), listener[1]);
        if (phase is "core" or "verify")
        {
            var before = WindowsComponentService.ReadVerifiedProcess(ComponentKind.SingBox, root);
            if (state.Installation.StateRevision != index || state.ConfigurationIdentity != expected[index - 1] ||
                before == null || before.AppliedIdentity != expected[index - 1] || state.ProxyPublication == null ||
                File.ReadAllText(Path.Combine(Fixture, $"proof-{index - 1}")) !=
                    $"{state.ProxyPublication.OperationId:D} {before.ProcessId} {before.StartedAt:O}")
                throw new InvalidDataException("Expected the exact preceding process and publication.");
            var due = DateTimeOffset.ParseExact(File.ReadAllLines(Path.Combine(Fixture, "due"))[index - 2],
                "O", System.Globalization.CultureInfo.InvariantCulture);
            await traffic.VerifyEstablishedExpiryAsync(grants[index - 1], due, timeout.Token);
            Console.WriteLine($"PASS managed expiry {phase} established stream exchanged data before deadline, both ends closed after expiry pid={before.ProcessId}");
        }
        while (state.Installation.StateRevision < index + 1)
        {
            await Task.Delay(500, timeout.Token);
            state = states.Read() ?? throw new InvalidDataException("Lost managed state.");
        }
        if (state.Installation.StateRevision != index + 1 || state.ConfigurationIdentity != expected[index] ||
            Hash(File.ReadAllBytes(Path.Combine(root, "config.json"))) != expected[index] ||
            state.ProxyPublication is not { Outcome: ProxyServerPublicationOutcome.Committed } receipt ||
            receipt.OperationId == Guid.Empty || receipt.PreviousHash != expected[index - 1] || receipt.CandidateHash != expected[index])
            throw new InvalidDataException("Unexpected revision, digest or receipt.");
        if (phase == "start") await host.StartAsync(timeout.Token);
        var process = WindowsComponentService.ReadVerifiedProcess(ComponentKind.SingBox, root)
            ?? throw new InvalidDataException("Missing managed process.");
        if (process.AppliedIdentity != expected[index]) throw new InvalidDataException("Wrong running configuration.");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        // Bracket rejection checks with positive traffic on the same listener.
        using var control = await traffic.ForwardAsync(grants[^1], deadline.Token);
        foreach (var revoked in grants.Take(index))
            await traffic.DeniedAsync(revoked, deadline.Token);
        foreach (var valid in grants.Skip(index))
            using (await traffic.ForwardAsync(valid, deadline.Token)) { }
        var current = WindowsComponentService.ReadVerifiedProcess(ComponentKind.SingBox, root);
        if (current?.ProcessId != process.ProcessId || current.StartedAt != process.StartedAt)
            throw new InvalidDataException("Process replaced during forwarding checks.");
        var proof = $"{receipt.OperationId:D} {process.ProcessId} {process.StartedAt:O}";
        var file = Path.Combine(Fixture, $"proof-{index}");
        if (phase == "rejoin")
        {
            if (File.ReadAllText(file) != proof) throw new InvalidDataException("Core replaced the receipt or process.");
        }
        else
        {
            for (var earlier = 1; earlier < index; earlier++)
                if (File.ReadAllText(Path.Combine(Fixture, $"proof-{earlier}")).Split(' ')[0] == receipt.OperationId.ToString("D"))
                    throw new InvalidDataException("Receipt reused.");
            File.WriteAllText(file, proof);
        }
        Console.WriteLine($"PASS managed expiry TLS {phase} forwarded={grants.Length - index} rejected={index} revision={index + 1} operation={receipt.OperationId:D} pid={process.ProcessId}");
    }
}
