using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.AspNetCore.Builder;
using System.Collections.Concurrent;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using RelaxKonOS.Server.WebServer.Native;
using RelaxKonOS.PrivilegedHelper;

internal static partial class NginxNativeChecks
{
    internal static async Task RoutesAsync()
    {
        const string host = "site.invalid";
        const string control = "control.invalid";
        static RSA CreateKey()
        {
            if (!OperatingSystem.IsWindows()) return RSA.Create(2048);
            // Schannel requires a named server key. Remove this temporary user key on disposal.
            return new RSACryptoServiceProvider(2048, new CspParameters
            {
                KeyContainerName = "rk-nginx-test-" + Guid.NewGuid().ToString("N")
            }) { PersistKeyInCsp = false };
        }
        using var key = CreateKey();
        var request = new CertificateRequest("CN=" + host, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(host);
        san.AddDnsName(control);
        request.CertificateExtensions.Add(san.Build());
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(1));
        var fingerprint = Convert.ToHexStringLower(certificate.GetCertHash(HashAlgorithmName.SHA256));
        var chain = Encoding.ASCII.GetBytes(certificate.ExportCertificatePem());
        var privateKey = Encoding.ASCII.GetBytes(key.ExportPkcs8PrivateKeyPem());
        try
        {
            NginxTlsMaterial.Verify(chain, privateKey, fingerprint, [host, control]);
            void Denied(byte[] pem, string pin, params string[] hosts)
            {
                try { NginxTlsMaterial.Verify(pem, privateKey, pin, hosts); }
                catch (UnauthorizedAccessException) { return; }
                throw new Exception("Unverified Nginx certificate pair accepted.");
            }
            Denied(chain, fingerprint, host, "other.invalid");
            Denied(chain, new string('0', 64), host);
            Denied([.. chain, (byte)'!'], fingerprint, host);
            using var expired = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-2), DateTimeOffset.UtcNow.AddDays(-1));
            Denied(Encoding.ASCII.GetBytes(expired.ExportCertificatePem()),
                Convert.ToHexStringLower(expired.GetCertHash(HashAlgorithmName.SHA256)), host);
            Console.WriteLine("PASS native Nginx PEM, key, SAN, validity and leaf digest checks.");
        }
        finally { CryptographicOperations.ZeroMemory(privateKey); }
        var names = new ConcurrentDictionary<string, string>();
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(server =>
        {
            server.Listen(IPAddress.Loopback, 0);
            server.Listen(IPAddress.Loopback, 0, listener => listener.UseHttps(options =>
                options.ServerCertificateSelector = (connection, name) =>
                {
                    if (connection == null || name == null) return null;
                    names[connection.ConnectionId] = name;
                    return certificate;
                }));
        });
        await using var app = builder.Build();
        var body = "original";
        var unrelated = "control";
        var attempts = 0;
        app.Run(async context =>
        {
            Interlocked.Increment(ref attempts);
            var name = context.Request.Host.Host;
            if (context.Request.IsHttps && names.GetValueOrDefault(context.Connection.Id) != name
                || name is not (host or control))
            {
                context.Response.StatusCode = 400;
                return;
            }
            if (context.Request.Path == "/redirect")
            {
                context.Response.Redirect("/marker");
                return;
            }
            if (context.Request.Path != "/marker") { context.Response.StatusCode = 404; return; }
            await context.Response.WriteAsync(name == control ? unrelated : body);
        });
        await app.StartAsync();
        foreach (var url in app.Urls)
        {
            var endpoint = new Uri(url);
            var pin = endpoint.Scheme == "https" ? fingerprint : null;
            NginxRouteMarker Marker(string response) =>
                new(200, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(response))), pin);
            var target = new NginxRouteCheck(host, endpoint.Port, "/marker", "127.0.0.1", false, Marker("original"), Marker("fallback"));
            var other = new NginxRouteCheck(control, endpoint.Port, "/marker", "127.0.0.1", true, Marker("control"), Marker("control"));
            TestAssert.Assert(!NginxRouteChecks.Valid([target, other with { Address = "10.87.3.2" }])
                && !NginxRouteChecks.Valid([target with { Address = "203.0.113.10" }])
                && !NginxRouteChecks.Valid([target with { Address = "0.0.0.0" }]), "Invalid probe destination.");
            if (OperatingSystem.IsWindows())
            {
                using var owner = System.Diagnostics.Process.GetCurrentProcess();
                var started = owner.StartTime.ToUniversalTime();
                var image = owner.MainModule!.FileName;
                TestAssert.Assert(NginxWindowsListeners.Owns([(owner, started)], image, [target, other], default)
                    && !NginxWindowsListeners.Owns([(owner, started.AddTicks(1))], image, [target], default)
                    && !NginxWindowsListeners.Owns([(owner, started)], image + ".other", [target], default)
                    && !NginxWindowsListeners.Owns([], image, [target], default)
                    && !NginxWindowsListeners.Owns([(owner, started), (owner, started)], image, [target], default),
                    "Only the current process generation and image may claim a loopback listener.");
                if (System.Net.Sockets.Socket.OSSupportsIPv6)
                {
                    using var exclusive = new System.Net.Sockets.TcpListener(IPAddress.IPv6Loopback, 0);
                    exclusive.Start();
                    var port6 = ((IPEndPoint)exclusive.LocalEndpoint).Port;
                    var route6 = target with { Address = "::1", Port = port6 };
                    TestAssert.Assert(NginxWindowsListeners.Owns([(owner, started)], image, [route6], default)
                        && !NginxWindowsListeners.Owns([(owner, started)], image, [route6 with { Address = "127.0.0.1" }], default)
                        && !NginxWindowsListeners.Owns([(owner, started)], image, [route6, target], default),
                        "An explicit family is required for every port in a single grant.");
                    using var competing = new System.Net.Sockets.TcpListener(IPAddress.IPv6Loopback, endpoint.Port);
                    competing.Start();
                    TestAssert.Assert(!NginxWindowsListeners.Owns([(owner, started)], image, [target, other], default)
                        && !NginxWindowsListeners.Owns([(owner, started)], image, [target with { Address = "::1" }], default),
                        "A competing family must prevent a grant even with the same process.");
                    Console.WriteLine("PASS Windows Nginx cross-family listener conflict denied for both grants.");
                }
            }
            Task<bool> Verify(NginxRouteCheck route, bool original = false) =>
                NginxRouteChecks.VerifyAsync([route, other], original, default);
            body = "original";
            unrelated = "control";
            TestAssert.Assert(await Verify(target, true) && !await Verify(target), $"Check original markers before dispatch. {endpoint.Scheme}, requests={attempts}, valid={NginxRouteChecks.Valid([target, other])}");
            var swapped = target with { CertificateOnly = true, Before = target.Before with { CertificateHash = new string('0', 64) },
                After = target.Before };
            TestAssert.Assert(!NginxRouteChecks.Valid([swapped with { CertificateOnly = false }, other]) &&
                !NginxRouteChecks.Valid([swapped with { Control = true }, other]) &&
                !NginxRouteChecks.Valid([swapped with { Before = swapped.After }, other]) &&
                !NginxRouteChecks.Valid([swapped with { After = target.After }, other]),
                "An unchanged body only proves an explicit leaf change on the same TLS route.");
            TestAssert.Assert(await Verify(swapped) == (pin != null) && !await Verify(swapped, true),
                "An actual handshake with the reviewed replacement is required.");
            body = "generic 200";
            TestAssert.Assert(!await Verify(target), "A generic default site cannot prove deletion.");
            body = "fallback";
            TestAssert.Assert(await Verify(target), "The exact reviewed fallback and control responses are required.");
            unrelated = "changed";
            TestAssert.Assert(!await Verify(target), "A control-site regression must fail the change.");
            unrelated = "control";
            var before = attempts;
            TestAssert.Assert(!await Verify(target with { Path = "/redirect" }) && attempts == before + 1,
                "Redirects cannot leave the reviewed target.");
            body = new string('a', 65537);
            TestAssert.Assert(!await Verify(target with { After = Marker(body) }), "Response evidence is bounded.");
            body = "fallback";
            before = attempts;
            TestAssert.Assert(!await Verify(target with { Path = "//unreviewed" })
                && !await Verify(target with { After = target.Before }) && attempts == before,
                "Ambiguous checks cannot trigger network requests.");
            if (pin != null)
                TestAssert.Assert(!await Verify(target with { After = target.After with { CertificateHash = new string('0', 64) } })
                    && !await Verify(target with { Host = "wrong.invalid" }),
                    "HTTPS requires the reviewed TLS leaf, SNI and host.");
        }
        TestAssert.Assert(app.Urls.Count == 2, "Both HTTP and HTTPS must be exercised.");
    }
}
