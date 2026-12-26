using System.Net;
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
using RelaxKonOS.ServerModule.Certificates.Contracts;

// Seed one short-lived Pebble certificate. The second issuance belongs to the installed SCM worker.
internal static class WindowsAcmeFixture
{
    internal static async Task RunAsync(string installation, Guid certificate, string anchor)
    {
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "RelaxKonOS");
        var state = JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(Path.Combine(data, "install-state.json")));
        var version = state.GetProperty("version").GetString()!;
        if (!Regex.IsMatch(installation, "^rki-[0-9a-f]{32}$") || state.GetProperty("installationId").GetString() != installation ||
            !Regex.IsMatch(version, @"^[a-zA-Z0-9][a-zA-Z0-9.-]{0,63}$") ||
            !state.GetProperty("listenUrl").GetString()!.StartsWith("http://127.0.0.1:", StringComparison.Ordinal) ||
            state.GetProperty("guardianEnabled").GetBoolean() || state.GetProperty("mode").GetString() != "windowsSystem")
            throw new InvalidDataException("Wrong installation.");
        var server = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "RelaxKonOS", "versions", version, "server");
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
            Interlocked.Increment(ref hits);
            return Results.Text(File.ReadAllText(file.FullName));
        });
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(6));
        var ct = timeout.Token;
        await app.StartAsync(ct);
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
        Console.WriteLine("READY " + first.Version);
        while ((await store.GetAsync(certificate, ct))?.Version == first.Version) await Task.Delay(500, ct);
        var next = await store.GetAsync(certificate, ct) ?? throw new InvalidDataException();
        using var leaf = await store.LoadRenewalMaterialAsync(next, ct);
        if (leaf == null || next.FingerprintSha256 == first.FingerprintSha256 || next.NotAfter <= first.NotAfter ||
            next.CreatedAt != first.CreatedAt || next.LastRenewalAt == null || Volatile.Read(ref hits) <= baseline ||
            !await store.MatchesMaterialIndexAsync(next, ct)) throw new InvalidDataException("Unverified replacement.");
        Console.WriteLine("RENEWED " + next.Version);
        await app.StopAsync(ct);
    }
}
