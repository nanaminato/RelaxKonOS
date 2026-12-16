using RelaxKonOS.Server.WebServer.Native;

internal static partial class NginxNativeChecks
{
    internal static async Task CertificateAsync()
    {
        var root = Directory.CreateTempSubdirectory("nginx-certificate-");
        try
        {
            var exe = Path.Combine(root.FullName, "nginx");
            var entry = Path.Combine(root.FullName, "nginx.conf");
            var site = Path.Combine(root.FullName, "a.conf");
            await File.WriteAllTextAsync(exe, "identity only");
            const string config = "http { include a.conf; }";
            await File.WriteAllTextAsync(entry, config);
            var chain = Path.Combine(root.FullName, "test.pem").Replace('\\', '/');
            var key = Path.Combine(root.FullName, "test.key").Replace('\\', '/');
            var tls = "server { listen 443 ssl; server_name a.test; ssl_certificate \"" + chain
                + "\"; ssl_certificate_key \"" + key + "\"; }";
            await File.WriteAllTextAsync(site, tls);
            var evidence = new NginxCertificateEvidence(exe, entry);
            var stamp = await evidence.CaptureAsync(site, tls, default);
            var bindings = new Dictionary<string, string>();
            Task<string?> Verify(string domain = "a.test") => evidence.VerifyAsync(bindings, chain, key, name => name == domain, default);
            TestAssert.Assert(stamp != null && await Verify() == null, "Matching certificate paths cannot authorize a renewal.");
            bindings.Add(site, stamp!);
            TestAssert.Assert(await Verify() != null && await Verify("other.test") == null, "Every bound name requires certificate coverage.");
            await File.WriteAllTextAsync(entry, "http { include a.conf; " + tls + " }");
            TestAssert.Assert(await Verify() == null, "A second unbound TLS consumer prevents automatic deployment.");
            await File.WriteAllTextAsync(entry, config);
            await File.WriteAllTextAsync(site, tls + " # drift");
            TestAssert.Assert(await Verify() == null, "Edits to the deployed configuration invalidate its binding.");
            File.Move(site, site + ".old");
            await File.WriteAllTextAsync(site, tls);
            TestAssert.Assert(await Verify() == null, "Recreated sites cannot inherit deployment authorization.");
        }
        finally { root.Delete(true); }
    }
}
