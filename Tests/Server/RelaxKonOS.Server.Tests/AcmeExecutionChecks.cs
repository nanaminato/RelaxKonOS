using RelaxKonOS.ServerModule.Certificates.Contracts;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Builder;
using System.Net;
using System.Net.Security;

internal static class AcmeExecutionChecks
{
    internal static async Task RunAsync()
    {
        await CheckPrivateDirectoryAsync();
        using (var accountKey = ECDsa.Create(ECCurve.NamedCurves.nistP256))
        {
            var fingerprint = Convert.ToHexString(SHA256.HashData(accountKey.ExportSubjectPublicKeyInfo()));
            var pem = accountKey.ExportPkcs8PrivateKeyPem();
            TestAssert.Assert(AcmeAccountPublicKey.FromPem(pem).Sha256 == fingerprint &&
                AcmeAccountPublicKey.FromPem(accountKey.ExportECPrivateKeyPem()).Sha256 == fingerprint,
                "ACME account identity must follow the public key, independent of PEM encoding.");
            foreach (var invalid in new[] { accountKey.ExportSubjectPublicKeyInfoPem(), pem + "\n" + pem })
            {
                try
                {
                    _ = AcmeAccountPublicKey.FromPem(invalid);
                    throw new InvalidOperationException("Public-only or ambiguous account material accepted.");
                }
                catch (InvalidDataException) { }
            }
        }
        var gate = new AcmeExecution(TimeSpan.FromMilliseconds(30));
        var directory = new Uri("https://fixture.invalid/dir");
        var identity = new AcmeOrderIdentity(directory, new(directory, "/account"), "fixture", new(directory, "/order"));
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var ct = budget.Token;
        var isolated = Directory.CreateTempSubdirectory("rk-acme-existing-");
        try
        {
            var missing = new CertificateOptions { DirectoryUrl = directory.AbsoluteUri, StorageRoot = isolated.FullName };
            var renewal = new AnvilAcmeService(new FileHttp01ChallengeStore(missing), null!, missing,
                new CertificateMetadataRepository(new TestHostEnvironment(isolated.FullName), new ConfigurationBuilder().Build()),
                NullLogger<AnvilAcmeService>.Instance, new AcmeExecution(TimeSpan.FromMilliseconds(30)),
                _ => throw new InvalidOperationException("No CA connection allowed without the original account."));
            try
            {
                await renewal.IssueAsync(AcmeAccountAccess.ExistingOnly, Guid.NewGuid(), ["fixture.invalid"],
                    CertificateChallengeType.DirectHttp01, CertificateKeyAlgorithm.EcdsaP256, "fixture@example.test", ct);
                throw new InvalidOperationException("Missing account accepted.");
            }
            catch (CertificateOperationException e) when (e.ProblemCode == "certificate.material_unavailable") { }
            TestAssert.Assert(!isolated.EnumerateFileSystemInfos().Any(), "Renewal created replacement account state.");
            Console.WriteLine("PASS missing ACME account denied before CA contact, no replacement key.");
        }
        finally { isolated.Delete(true); }
        var retained = new List<Task>();
        var options = new CertificateOptions { DirectoryUrl = "invalid-directory" };
        var facade = new AnvilAcmeService(new FileHttp01ChallengeStore(options), null!, options,
            new CertificateMetadataRepository(new TestHostEnvironment(Path.GetTempPath()), new ConfigurationBuilder().Build()),
            NullLogger<AnvilAcmeService>.Instance, gate);
        for (var index = 0; index < 5; index++)
        {
            var result = facade.ObserveOrderAsync(identity, ct);
            var code = gate.CurrentCode ?? throw new InvalidOperationException("ACME execution did not load.");
            TestAssert.Assert(await result == "unavailable", "Invalid CA directory must stay unavailable.");
            retained.Add(result);
            var failure = facade.IssueAsync(AcmeAccountAccess.AllowRegistration, Guid.NewGuid(), ["fixture.invalid"], CertificateChallengeType.Dns01,
                CertificateKeyAlgorithm.EcdsaP256, "fixture@example.test", ct);
            try { await failure; throw new InvalidOperationException("Expected unsupported challenge rejection."); }
            catch (CertificateOperationException error) when (error.ProblemCode == "certificate.challenge_mode_not_available")
            { TestAssert.Assert(error.InnerException is null, "The Host failure must not retain a private exception."); }
            retained.Add(failure);
            await WaitForCollectionAsync(gate, code, ct);
        }
        GC.KeepAlive(retained);
        TestAssert.Assert(!AssemblyLoadContext.Default.Assemblies.Any(assembly => assembly.GetName().Name is "Certify.ACME.Anvil" or "RelaxKonOS.ServerModule.Certificates"),
            "The SDK and its executor must never load into the default context.");
        Console.WriteLine("PASS ACME COLLECTIBLE: five generations collected with retained observations and failures");
    }

    private static async Task CheckPrivateDirectoryAsync()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=ACME fixture CA", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        var now = DateTimeOffset.UtcNow;
        using var ca = request.CreateSelfSigned(now.AddHours(-1), now.AddHours(2));
        using var serverKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var tls = new CertificateRequest("CN=local", serverKey, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        tls.CertificateExtensions.Add(names.Build());
        using var leaf = tls.Create(ca, now.AddMinutes(-1), now.AddHours(1), RandomNumberGenerator.GetBytes(16));
        var root = Directory.CreateTempSubdirectory("rk-directory-tls-");
        SslStreamCertificateContext context;
        try
        {
            var environment = new TestHostEnvironment(root.FullName);
            var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["Storage:Provider"] = "memory" }).Build();
            var store = new FileCertificateStore(environment, new() { StorageRoot = root.FullName },
                new CertificateMetadataRepository(environment, settings));
            var id = Guid.NewGuid();
            await store.SaveAsync(new CertificateMaterial(id, ["local.example.test"], CertificateChallengeType.WebRootHttp01,
                CertificateKeyAlgorithm.EcdsaP256, "fixture@example.test", leaf.ExportCertificatePem(),
                serverKey.ExportPkcs8PrivateKeyPem(), now), default);
            var stored = await store.GetAsync(id, default) ?? throw new InvalidOperationException();
            context = await store.LoadKestrelVersionAsync(id, stored.Version, default) ?? throw new InvalidOperationException();
        }
        finally { root.Delete(true); }
        using var server = context.TargetCertificate;
        try
        {
            using var bad = AcmeDirectoryTransport.LoadRoot(Convert.ToBase64String(leaf.RawData));
            throw new InvalidOperationException("ACME leaf accepted as a CA.");
        }
        catch (InvalidDataException) { }
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(tls =>
        {
            tls.ServerCertificate = server;
            tls.OnAuthenticate = (_, auth) =>
            {
                auth.ServerCertificate = null;
                auth.ServerCertificateContext = context;
            };
        })));
        await using var app = builder.Build();
        app.MapGet("/dir", () => "directory");
        app.MapGet("/redirect", () => Microsoft.AspNetCore.Http.Results.Redirect("/dir"));
        await app.StartAsync();
        var origin = app.Urls.Single();
        var options = new CertificateOptions { DirectoryUrl = origin + "/dir", DirectoryRootDer = Convert.ToBase64String(ca.RawData) };
        using var trusted = new HttpClient(new AcmeDirectoryTransport(options));
        TestAssert.Assert(await trusted.GetStringAsync(options.DirectoryUrl) == "directory", "Private ACME CA unavailable.");
        using var redirect = await trusted.GetAsync(origin + "/redirect");
        TestAssert.Assert(redirect.StatusCode == HttpStatusCode.Found, "ACME redirected.");
        await Refused(trusted, options.DirectoryUrl.Replace("https:", "http:"), false);
        options.DirectoryUrl = options.DirectoryUrl.Replace("127.0.0.1", "localhost");
        await Refused(trusted, options.DirectoryUrl, false);
        using var wrongHost = new HttpClient(new AcmeDirectoryTransport(options));
        await Refused(wrongHost, options.DirectoryUrl, true);
        using var system = new HttpClient(new AcmeDirectoryTransport(new()));
        await Refused(system, origin + "/dir", true);
        await app.StopAsync();

        static async Task Refused(HttpClient client, string url, bool tls)
        {
            try { await client.GetStringAsync(url); throw new InvalidOperationException("Unsafe directory accepted."); }
            catch (HttpRequestException e) when (tls ? e.HttpRequestError == HttpRequestError.SecureConnectionError :
                e.Message.Contains("outside the private ACME directory origin")) { }
        }
    }

    internal static async Task WaitForCollectionAsync(AcmeExecution gate, WeakReference code, CancellationToken ct)
    {
        while (gate.CurrentCode is not null) await Task.Delay(20, ct);
        while (code.IsAlive)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            await Task.Delay(20, ct);
        }
    }
}
