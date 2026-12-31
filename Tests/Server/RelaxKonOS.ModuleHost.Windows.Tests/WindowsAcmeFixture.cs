using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Server.Certificate;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.WebServer;
using RelaxKonOS.ServerModule.Certificates.Contracts;

// Seed one short-lived Pebble certificate. The second issuance belongs to the installed SCM worker.
internal static class WindowsAcmeFixture
{
    internal static async Task VerifyHandshakesAsync(int port, string fingerprint)
    {
        if (!Regex.IsMatch(fingerprint, @"\A[0-9A-F]{64}\z")) throw new ArgumentException(nameof(fingerprint));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        foreach (var target in new[] { "renewal.mb05.test", "127.0.0.1" })
        {
            using var socket = new TcpClient();
            await socket.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
            using var stream = new SslStream(socket.GetStream(), false, (_, presented, _, errors) =>
                presented is X509Certificate2 peer &&
                peer.GetCertHashString(HashAlgorithmName.SHA256) == fingerprint &&
                peer.NotBefore.ToUniversalTime() <= DateTime.UtcNow && peer.NotAfter.ToUniversalTime() > DateTime.UtcNow &&
                (target == "127.0.0.1" || !errors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch)));
            await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = target }, timeout.Token);
            await stream.WriteAsync("GET /healthz HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n"u8.ToArray(), timeout.Token);
            using var reader = new StreamReader(stream);
            if (await reader.ReadLineAsync(timeout.Token) is not "HTTP/1.1 200 OK")
                throw new InvalidOperationException("Unexpected HTTPS health response.");
        }
    }

    // Only the disposable HTTPS fixture supplies a binding. Import itself must not select it.
    internal static async Task UseImportedAsync(string installation, Guid id, string leaf, bool remove)
    {
        var (server, data, https) = Locate(installation);
        if (!https || !Regex.IsMatch(leaf, @"\A[0-9A-F]{64}\z")) throw new InvalidDataException();
        using var owner = ModuleManagementStore.AcquireOfflineOwnership(server) ?? throw new InvalidDataException();
        var config = new ConfigurationBuilder().SetBasePath(server).AddJsonFile("appsettings.renewal.json").Build();
        if (!WindowsRenewalService.ValidConfiguration(server, config) ||
            config["Certificate:StorageRoot"] != Path.Combine(data, "server", "managed-certificates"))
            throw new InvalidDataException();
        var environment = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = server }).Environment;
        var store = new FileCertificateStore(environment, config.GetSection("Certificate").Get<CertificateOptions>()!,
            new CertificateMetadataRepository(environment, config));
        var deployment = new CertificateDeploymentRepository(environment, config);
        var metadata = (await store.ListAsync(default)).Single();
        if (metadata.Id != id || metadata.Kind != CertificateKind.Imported || metadata.ContactEmail != null ||
            metadata.FingerprintSha256?.Replace(":", "") != leaf ||
            !(metadata.Domains.SequenceEqual(["localhost", "127.0.0.1"]) || metadata.Domains.SequenceEqual(["baseline.mb05.test"])) ||
            !await store.MatchesMaterialIndexAsync(metadata, default) ||
            await store.LoadRenewalMaterialAsync(metadata, default) != null) throw new InvalidDataException();
        using var material = await store.LoadCurrentAsync(id, default);
        if (material?.HasPrivateKey != true || material.GetCertHashString(HashAlgorithmName.SHA256) != leaf)
            throw new InvalidDataException();
        var bindings = await deployment.ListKestrelAsync(default);
        if (remove)
        {
            if (bindings is not [{ IsDefault: true } binding] || binding.CertificateId != id ||
                binding.CurrentVersion != metadata.Version) throw new InvalidDataException();
            await deployment.RemoveKestrelAsync(id, default);
            // Offline ownership excludes an active selector. Review only after
            // removing this fixture's binding, then recheck inside the delete.
            if ((await deployment.ListKestrelAsync(default)).Count != 0) throw new InvalidDataException();
            using var registry = new KestrelCertificateRegistry();
            KestrelCertificateSelectorSnapshot Selector() => registry.Snapshot(id);
            var review = await store.ReviewDeletionAsync(metadata, Selector(), default)
                ?? throw new InvalidDataException("Imported fixture material cannot be reviewed.");
            await store.DeleteAsync(metadata, review.Revision, Selector, default);
            if (await store.GetAsync(id, default) != null || (await deployment.ListKestrelAsync(default)).Count != 0)
                throw new InvalidDataException();
            Console.WriteLine("PASS test binding and imported material removed");
            return;
        }
        if (bindings.Count != 0) throw new InvalidDataException();
        await deployment.RecordKestrelAsync(metadata, true, null, default, makeDefault: true);
        Console.WriteLine("PASS imported metadata, private key, no renewal authority or prior selection, fixture bound");
    }

    private static (string Server, string Data, bool Https) Locate(string installation)
    {
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "RelaxKonOS");
        var state = JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Path.Combine(data, "install-state.json")));
        var version = state.GetProperty("version").GetString()!;
        var https = state.GetProperty("listenUrl").GetString()!.StartsWith("https://127.0.0.1:", StringComparison.Ordinal);
        if (!Regex.IsMatch(installation, "^rki-[0-9a-f]{32}$") || state.GetProperty("installationId").GetString() != installation ||
            !Regex.IsMatch(version, @"^[a-zA-Z0-9][a-zA-Z0-9.-]{0,63}$") ||
            !https && !state.GetProperty("listenUrl").GetString()!.StartsWith("http://127.0.0.1:", StringComparison.Ordinal) ||
            state.GetProperty("guardianEnabled").GetBoolean() || state.GetProperty("mode").GetString() != "windowsSystem")
            throw new InvalidDataException("Wrong installation.");
        var server = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "RelaxKonOS", "versions", version, "server");
        return (server, data, https);
    }

    internal static async Task RunAsync(string installation, Guid certificate, string anchor, int nginxPort)
    {
        var (server, data, https) = Locate(installation);
        var config = new ConfigurationBuilder().SetBasePath(server).AddJsonFile("appsettings.renewal.json").Build();
        var options = config.GetSection("Certificate").Get<CertificateOptions>()!;
        if (!WindowsRenewalService.ValidConfiguration(server, config) ||
            options.DirectoryUrl != "https://127.0.0.1:14000/dir" || options.DirectoryRootDer != anchor ||
            options.ChallengeRoot != Path.Combine(data, "acme-challenge") ||
            options.StorageRoot != Path.Combine(data, "server", "managed-certificates") ||
            Directory.EnumerateFileSystemEntries(options.StorageRoot).Any() ||
            Directory.EnumerateFileSystemEntries(options.ChallengeRoot).Any())
            throw new InvalidDataException("Expected empty isolated certificate roots and loopback CA.");

        var builder = WebApplication.CreateBuilder(Array.Empty<string>());
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 5002));
        await using var app = builder.Build();
        var hits = 0;
        app.MapGet("/.well-known/acme-challenge/{token}", (string token) =>
        {
            if (!Regex.IsMatch(token, @"\A[A-Za-z0-9_-]{1,256}\z")) return Results.NotFound();
            var file = new FileInfo(Path.Combine(options.ChallengeRoot, token));
            if (!file.Exists || file.LinkTarget != null || file.Length > 4096) return Results.NotFound();
            if (File.Exists("reject-renewal"))
            {
                File.WriteAllText("rejected-http01", "rejected");
                return Results.NotFound();
            }
            Interlocked.Increment(ref hits);
            return Results.Text(File.ReadAllText(file.FullName));
        });
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        var ct = timeout.Token;
        await using var relay = File.Exists("expiry-without-ari")
            ? await WindowsAcmeExpiryRelay.StartAsync(ct) : null;
        await app.StartAsync(ct);
        if (relay != null)
        {
            using var probe = new HttpClient(new AcmeDirectoryTransport(options)) { Timeout = TimeSpan.FromSeconds(10) };
            probe.DefaultRequestHeaders.UserAgent.ParseAdd("RelaxKonOS/1.0");
            using var response = await probe.GetAsync(options.DirectoryUrl, ct);
            response.EnsureSuccessStatusCode();
            using var directory = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(ct));
            if (directory.RootElement.TryGetProperty("renewalInfo", out _) ||
                new Uri(directory.RootElement.GetProperty("newOrder").GetString()!).Authority != "127.0.0.1:14000")
                throw new InvalidDataException("Unexpected expiry test directory.");
            Console.WriteLine("DIRECTORY no ARI");
        }
        var metadata = new CertificateMetadataRepository(app.Environment, config);
        var store = new FileCertificateStore(app.Environment, options, metadata);
        var execution = new AcmeExecution(TimeSpan.FromSeconds(1),
            () => Path.Combine(server, "Modules", "Certificates", AcmeExecution.AssemblyFile));
        using var service = new AnvilAcmeService(new FileHttp01ChallengeStore(options), null!, options, metadata,
            NullLogger<AnvilAcmeService>.Instance, execution);
        var material = await service.IssueAsync(AcmeAccountAccess.AllowRegistration, certificate, ["renewal.mb05.test"],
            CertificateChallengeType.WebRootHttp01, CertificateKeyAlgorithm.EcdsaP256, "fixture@example.test", ct);
        await store.SaveAsync(material, ct);
        var first = await store.GetAsync(certificate, ct) ?? throw new InvalidDataException();
        var baseline = Volatile.Read(ref hits);
        if (baseline < 1 || first.NotAfter <= DateTimeOffset.UtcNow) throw new InvalidDataException("No initial challenge.");
        if (https)
            await new CertificateDeploymentRepository(app.Environment, config).RecordKestrelAsync(first, true, null, ct, makeDefault: true);
        await using var nginx = nginxPort == 0 ? null : await WindowsNginxFixture.StartAsync(
            new WebServerMetadataRepository(app.Environment, config), certificate,
            await store.GetNginxPathsAsync(certificate, ct) ?? throw new InvalidDataException(), nginxPort, ct);
        Console.WriteLine("READY " + first.Version);
        while ((await store.GetAsync(certificate, ct))?.Version == first.Version) await Task.Delay(500, ct);
        var next = await store.GetAsync(certificate, ct) ?? throw new InvalidDataException();
        using var leaf = await store.LoadRenewalMaterialAsync(next, ct);
        if (leaf == null || next.FingerprintSha256 == first.FingerprintSha256 || next.NotAfter <= first.NotAfter ||
            next.CreatedAt != first.CreatedAt || next.LastRenewalAt == null || Volatile.Read(ref hits) <= baseline ||
            !await store.MatchesMaterialIndexAsync(next, ct)) throw new InvalidDataException("Unverified replacement.");
        Console.WriteLine("RENEWED " + next.Version);
        await app.StopAsync(ct);
        if (nginx != null)
            while (!File.Exists("finish-nginx")) await Task.Delay(250, ct);
    }
}
