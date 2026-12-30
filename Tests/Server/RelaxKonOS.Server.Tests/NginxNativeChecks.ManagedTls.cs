using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.Server.WebServer.Native;

internal static partial class NginxNativeChecks
{
    internal static async Task ManagedReloadInputsAsync()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("nginx-proof-");
        try
        {
            var nginx = root.CreateSubdirectory("web/nginx").FullName;
            var conf = Directory.CreateDirectory(Path.Combine(nginx, "conf")).FullName;
            var external = root.CreateSubdirectory("managed-certificates").FullName;
            var policy = WindowsManagedRuntimePolicy.Create(nginx, Path.Combine(root.FullName, "private"),
                [], [], null, nginxTlsRoots: [external]);
            policy.Validate();
            var entry = Path.Combine(conf, "nginx.conf");
            var nested = Path.Combine(Directory.CreateDirectory(Path.Combine(conf, "sites")).FullName, "one.conf");
            var chain = Path.Combine(external, "test.pem");
            var key = Path.Combine(conf, "test.key");
            File.WriteAllText(entry, "events {} http { include sites/one.conf; }");
            File.WriteAllText(chain, "test chain");
            File.WriteAllText(key, "test key");
            var reader = new NginxConfigurationReader(new NginxDirectorySource([conf]), TimeProvider.System);
            async Task<NginxGraph> Graph(string path)
            {
                File.WriteAllText(nested, "server { ssl_certificate \"" + path + "\"; ssl_certificate_key test.key; }");
                var graph = await reader.ReadGraphAsync("fixture", entry, default);
                TestAssert.Assert(graph.Revision != null, "Expected a complete configuration with a nested include.");
                return graph;
            }
            var graph = await Graph(chain.Replace('\\', '/'));
            string ReadStamp()
            {
                using var inputs = WindowsManagedRuntimeHost.ReloadInputs.Capture(policy, graph);
                return inputs?.Stamp ?? throw new Exception("No stamp for a granted TLS pair.");
            }
            var stamp = ReadStamp();
            using (var held = WindowsManagedRuntimeHost.ReloadInputs.Capture(policy, graph))
            {
                TestAssert.Assert(held?.Stamp == stamp, "Repeated reads must agree.");
                foreach (var path in new[] { key, chain })
                {
                    try { File.WriteAllText(path, "overwritten"); }
                    catch (IOException) { continue; }
                    throw new Exception("TLS material changed under a pinned reload.");
                }
            }
            File.WriteAllText(chain, "next chain");
            TestAssert.Assert(ReadStamp() != stamp, "Same-size in-place leaf mutation was lost.");
            File.WriteAllText(chain, "test chain");
            TestAssert.Assert(ReadStamp() == stamp, "Same authorized inputs should match.");
            File.WriteAllText(key + ".new", "test key");
            File.Move(key + ".new", key, true);
            TestAssert.Assert(ReadStamp() != stamp, "A different private key file identity was lost.");
            using (File.Open(key, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
                TestAssert.Assert(WindowsManagedRuntimeHost.ReloadInputs.Capture(policy, graph) == null, "Writer accepted.");
            File.WriteAllBytes(key, new byte[16385]);
            TestAssert.Assert(WindowsManagedRuntimeHost.ReloadInputs.Capture(policy, graph) == null, "Large key accepted.");
            File.WriteAllText(key, "test key");
            var outside = Path.Combine(root.FullName, "foreign.pem");
            File.WriteAllText(outside, "external");
            foreach (var path in new[] { outside.Replace('\\', '/'), "$server_name.pem", "missing.pem",
                "test.key:alternate", "../../managed-certificates/test.pem", "//invalid.example/share/file.pem" })
            {
                var invalid = await Graph(path);
                using var refused = WindowsManagedRuntimeHost.ReloadInputs.Capture(policy, invalid);
                TestAssert.Assert(refused == null, "Accepted an unresolved or unapproved TLS input.");
            }
            TestAssert.Assert(WindowsManagedRuntimeHost.ReloadInputs.Capture(policy with { NginxTlsRoots = [] }, graph) == null,
                "The certificate directory must be explicitly granted.");
            Console.WriteLine("PASS Windows Nginx TLS reload pins nested includes, content and identity, blocks writers and unapproved paths.");
        }
        finally { root.Delete(true); }
    }
}
