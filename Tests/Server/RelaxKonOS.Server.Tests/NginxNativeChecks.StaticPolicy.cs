using System.Text;
using System.Text.Json;
using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.Protocol.WebServers;

internal static partial class NginxNativeChecks
{
    internal static void StaticPolicy()
    {
        var policy = new NginxStaticSitePolicy("one.test", "two.test", "fallback.test", "127.0.0.1", 8123, 8124, new string('a', 64), false);
        try
        {
            NginxStaticSitePolicy.Read(JsonSerializer.SerializeToUtf8Bytes(new { policy.First, policy.Second,
                policy.DefaultHost, policy.ListenAddress, policy.Port, policy.AlternatePort, policy.ExecutableSha256 }));
            throw new Exception("Missing joint publication consent accepted.");
        }
        catch (JsonException) { }
        var bytes = JsonSerializer.SerializeToUtf8Bytes(policy);
        var parsed = NginxStaticSitePolicy.Read(bytes);
        const string config = """
            worker_processes 1;
            events {}
            http {
                server { listen 127.0.0.1:8123; listen 127.0.0.1:8124; server_name fallback.test; root fallback; }
                # do not edit this comment
                server { listen 127.0.0.1:8123; server_name one.test; root site; }
            }
            """;
        foreach (var address in new[] { "10.0.0.1", "172.16.1.1", "172.31.254.1", "192.168.1.1", "fd87:3::1", "fd00::", "fd00:0:1:2:3:4:5:6" })
        {
            var lan = NginxStaticSitePolicy.Read(JsonSerializer.SerializeToUtf8Bytes(policy with { ListenAddress = address }));
            var host = address.Contains(':') ? $"[{address}]" : address;
            var approved = config.Replace("127.0.0.1", host);
            var selectedLan = lan.Inspect(Encoding.UTF8.GetBytes(approved), default);
            var markers = new NginxStaticSitePolicy.Probes(new string('a', 64), new string('b', 64), null);
            var routes = markers.Checks(lan with { AllowNamePort = true }, selectedLan, NginxStaticEdit.NameAndPort);
            TestAssert.Assert(routes.Length == 6 && routes.All(route => route.Address == address), "Private probe escaped.");
            try { lan.Inspect(Encoding.UTF8.GetBytes(approved.Replace(host + ":8124", "10.0.0.2:8124")), default); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Private listener mixed across ports.");
        }
        foreach (var invalid in new[] { "172.15.0.1", "172.32.0.1", "192.169.1.1", "169.254.1.1", "203.0.113.1",
            "10.1", "10.00.0.1", "10.0.0.256", "10.0.0.1 ", "0x0a000001", "::ffff:10.0.0.1", "10.0.0.1%2",
            "fd87:3::1%0", "fd87:3::1%lo", "[fd87:3::1]", "fd87:03::1", "FD87:3::1", "fd87:3:0:0:0:0:0:1",
            "fd87:::1", "fc00::1", "fe80::1", "ff00::1", "2001:db8::1" })
        {
            try { NginxStaticSitePolicy.Read(JsonSerializer.SerializeToUtf8Bytes(policy with { ListenAddress = invalid })); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Private address syntax bypass.");
        }
        Console.WriteLine("PASS Windows policy and six probes preserve exact private IPv4 and ULA, mixed or noncanonical addresses rejected.");
        var v6 = NginxStaticSitePolicy.Read(JsonSerializer.SerializeToUtf8Bytes(policy with { ListenAddress = "::1" }));
        var config6 = config.Replace("127.0.0.1", "[::1]");
        var selected6 = v6.Inspect(Encoding.UTF8.GetBytes(config6), default);
        try
        {
            NginxStaticSitePolicy.Read(JsonSerializer.SerializeToUtf8Bytes(new { policy.First, policy.Second,
                policy.DefaultHost, policy.Port, policy.AlternatePort, policy.ExecutableSha256, policy.AllowNamePort }));
            throw new Exception("Missing listen address grant accepted.");
        }
        catch (JsonException) { }
        foreach (var invalid in new[] { config, config6.Replace("[::1]:8124", "127.0.0.1:8124"),
            config6.Replace("[::1]", "[::]"), config6.Replace("[::1]", "[::ffff:127.0.0.1]") })
        {
            try { v6.Inspect(Encoding.UTF8.GetBytes(invalid), default); }
            catch (InvalidDataException) { continue; }
            throw new Exception("A listener escaped the IPv6 grant.");
        }
        var selected = parsed.Inspect(Encoding.UTF8.GetBytes(config), default);
        TestAssert.Assert(selected.NextName == "two.test" && selected.NextPort == 8124, "Unexpected static site authorization.");
        foreach (var number in new[] { 1, 2, 8, 32 })
            TestAssert.Assert(parsed.Inspect(Encoding.UTF8.GetBytes(config.Replace("worker_processes 1", $"worker_processes {number}")),
                default).WorkerCount == number, "Lost the configured worker count.");
        foreach (var invalid in new[]
        {
            config6, config.Replace("worker_processes 1", "worker_processes 0"),
            config.Replace("worker_processes 1", "worker_processes 02"),
            config.Replace("worker_processes 1", "worker_processes auto"),
            config.Replace("worker_processes 1", "worker_processes 33"),
            config.Replace("worker_processes 1", "worker_processes +2"),
            "load_module foreign.dll;\n" + config,
            config.Replace("events {}", "events { include more; }"),
            config.Replace("one.test", "other.test"), config.Replace("one.test", "one.test two.test"),
            config.Replace("root site", "root $request_uri"), config.Replace("root site", "root ../other"),
            config.Replace("root site", "root site; include more"), config.Replace("127.0.0.1", "0.0.0.0"),
            config.Replace("listen 127.0.0.1:8124;", ""), config.Replace("8124", "8123"),
            config.Replace("root site", "root site; ssl_certificate secret")
        })
        {
            try { parsed.Inspect(Encoding.UTF8.GetBytes(invalid), default); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Unsafe validation input accepted.");
        }
        foreach (var invalid in new[]
        {
            policy with { ListenAddress = "[::1]" }, policy with { ListenAddress = "::" }, policy with { ListenAddress = "127.0.0.2" },
            policy with { First = "TWO.TEST" }, policy with { AllowNamePort = true, AlternatePort = null }, policy with { Port = 80 }, policy with { AlternatePort = 8123 },
            policy with { ExecutableSha256 = "" }, policy with { DefaultHost = "fallback.test." }
        })
        {
            try { NginxStaticSitePolicy.Read(JsonSerializer.SerializeToUtf8Bytes(invalid)); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Ambiguous administrator policy accepted.");
        }
        var probes = new NginxStaticSitePolicy.Probes(new string('a', 64), new string('b', 64), null);
        var grant = NginxStaticSitePolicy.ReadProbes(JsonSerializer.SerializeToUtf8Bytes(probes));
        foreach (var kind in new[] { NginxStaticEdit.ListenPort, NginxStaticEdit.ServerName })
            TestAssert.Assert(grant.Checks(v6, selected6, kind).All(c => c.Address == "::1"), "Unexpected IPv4 probe.");
        Console.WriteLine("PASS Windows Nginx explicit IPv6 policy, dual-port probes and mixed-family denial.");
        try { grant.Checks(parsed, selected, NginxStaticEdit.NameAndPort); throw new Exception("Joint change without consent."); }
        catch (InvalidDataException) { }
        foreach (var (rules, activeSite) in new[] { (parsed, selected), (v6, selected6) })
        {
            var matrix = grant.Checks(rules with { AllowNamePort = true }, activeSite, NginxStaticEdit.NameAndPort);
            TestAssert.Assert(matrix.Length == 6 && matrix.Count(c => c.Control) == 4
                && matrix.All(c => c.Address == rules.ListenAddress)
                && matrix.Single(c => c.Before.BodyHash == probes.SiteSha256) is { Host: "one.test", Port: 8123 }
                && matrix.Single(c => c.After.BodyHash == probes.SiteSha256) is { Host: "two.test", Port: 8124 }
                && matrix.Where(c => c.Control).All(c => c.Before.BodyHash == probes.ControlSha256 && c.After == c.Before),
                "A joint publication must not expose the intermediate host or port.");
        }
        Console.WriteLine("PASS explicit joint name and port consent, IPv4 and IPv6 probe matrices and four unchanged controls.");
        foreach (var movePort in new[] { true, false })
        {
            var checks = grant.Checks(parsed, selected, movePort ? NginxStaticEdit.ListenPort : NginxStaticEdit.ServerName);
            var next = checks.Single(c => c.After.BodyHash == probes.SiteSha256);
            TestAssert.Assert(checks.Length == 6 && checks.Count(c => c.Control) == 4 &&
                checks.All(c => c.Address == "127.0.0.1" && c.Path == "/relaxkonos-probe" && c.Before.Status == 200 && c.After.Status == 200) &&
                checks.Single(c => c.Before.BodyHash == probes.SiteSha256) is { Host: "one.test", Port: 8123 } &&
                next.Host == (movePort ? "one.test" : "two.test") && next.Port == (movePort ? 8124 : 8123),
                "Online checks must cover both listener ports and distinguish the two name bindings.");
        }
        foreach (var invalid in new[] { probes with { SiteSha256 = probes.ControlSha256 },
            probes with { SiteSha256 = "" }, probes with { ControlSha256 = new string('A', 64) } })
        {
            try { NginxStaticSitePolicy.ReadProbes(JsonSerializer.SerializeToUtf8Bytes(invalid)); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Invalid or indistinguishable route markers accepted.");
        }
        const string directory = "C:/nginx/conf/tls";
        var tls = config.Replace("8123;", "8123 ssl;").Replace("8124;", "8124 ssl;");
        foreach (var slot in new[] { "fallback", "site" })
            tls = tls.Replace($"root {slot};", $"root {slot}; ssl_certificate {directory}/{slot}.pem; " +
                $"ssl_certificate_key {directory}/{slot}.key;");
        var secured = policy.Inspect(Encoding.UTF8.GetBytes(tls), default, directory);
        var leaves = new NginxStaticSitePolicy.Leaves(new string('c', 64), new string('d', 64), null);
        var bound = NginxStaticSitePolicy.BindTls(probes.SiteSha256, leaves.SiteSha256);
        TestAssert.Assert(bound.Length == 64 && bound == NginxStaticSitePolicy.BindTls(probes.SiteSha256, leaves.SiteSha256) &&
            bound != NginxStaticSitePolicy.BindTls(probes.ControlSha256, leaves.SiteSha256) &&
            bound != NginxStaticSitePolicy.BindTls(probes.SiteSha256, leaves.ControlSha256),
            "The Windows reload grant must bind both the existing policy and the material stamp.");
        var consent = NginxStaticSitePolicy.ReadProbes(JsonSerializer.SerializeToUtf8Bytes(probes with { Tls = leaves }));
        foreach (var move in new[] { true, false })
        {
            var checks = consent.Checks(policy, secured, move ? NginxStaticEdit.ListenPort : NginxStaticEdit.ServerName);
            TestAssert.Assert(checks.Length == 6 && checks.All(c =>
                c.Before.CertificateHash == (c.Before.BodyHash == probes.SiteSha256 ? leaves.SiteSha256 : leaves.ControlSha256) &&
                c.After.CertificateHash == (c.After.BodyHash == probes.SiteSha256 ? leaves.SiteSha256 : leaves.ControlSha256)),
                "An SNI check lost the leaf for its route.");
        }
        var rotation = consent with { Tls = leaves with { AlternateSha256 = new string('e', 64) } };
        var alternate = tls.Replace("site.pem", "alternate.pem").Replace("site.key", "alternate.key");
        foreach (var source in new[] { tls, alternate })
        {
            var active = parsed.Inspect(Encoding.UTF8.GetBytes(source), default, directory, true);
            var pair = active.Switch("site", directory);
            var primary = source == tls;
            TestAssert.Assert(pair.Before == (primary ? "primary" : "alternate") &&
                pair.After == (primary ? "alternate" : "primary") &&
                source.Replace(pair.OriginalChain, pair.ReplacementChain).Replace(pair.OriginalKey, pair.ReplacementKey)
                    == (primary ? alternate : tls), "Wrong chain/key pair selected.");
            var matrix = rotation.Checks(policy, active, NginxStaticEdit.Certificate);
            var target = matrix.Single(c => c.CertificateOnly);
            TestAssert.Assert(matrix.Length == 6 && matrix.Count(c => c.Control && c.Before == c.After) == 5 &&
                target.Host == "one.test" && target.Port == 8123 && target.Before.BodyHash == target.After.BodyHash &&
                target.Before.CertificateHash == (primary ? leaves.SiteSha256 : rotation.Tls.AlternateSha256) &&
                target.After.CertificateHash == (primary ? rotation.Tls.AlternateSha256 : leaves.SiteSha256) &&
                rotation.Checks(policy, active, NginxStaticEdit.ListenPort).Single(c => c.After.BodyHash == probes.SiteSha256)
                    .After == target.Before, "Wrong leaf during switch or subsequent port move.");
        }
        try { consent.Checks(policy, secured, NginxStaticEdit.Certificate); throw new Exception("Missing alternate accepted."); }
        catch (InvalidDataException) { }
        foreach (var mixed in new[] { alternate.Replace("alternate.key", "site.key"), tls.Replace("site.key", "alternate.key"),
            alternate.Replace("fallback.", "alternate.") })
        {
            try { parsed.Inspect(Encoding.UTF8.GetBytes(mixed), default, directory, true); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Crossed TLS slots accepted.");
        }
        try
        {
            NginxStaticSitePolicy.ReadProbes(JsonSerializer.SerializeToUtf8Bytes(new { probes.SiteSha256, probes.ControlSha256,
                Tls = new { leaves.SiteSha256, leaves.ControlSha256 } }));
            throw new Exception("Implicit alternate permission accepted.");
        }
        catch (JsonException) { }
        Console.WriteLine("PASS Windows Nginx primary and alternate slot edits, pinned SNI and crossed pair denial.");
        foreach (var invalid in new[] { config, alternate, tls.Replace("8124 ssl", "8124"),
            tls.Replace("root site;", "root CoNf;"), tls.Replace("site.key", "fallback.key"), tls.Replace("site.pem", "../site.pem"),
            tls.Replace("ssl_certificate_key", "ssl_password_file"), tls.Replace("ssl;", "ssl http2;"),
            tls.Replace("root site;", $"root site; ssl_certificate {directory}/site.pem;") })
        {
            try { parsed.Inspect(Encoding.UTF8.GetBytes(invalid), default, directory); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Unbound TLS input accepted.");
        }
        foreach (var invalid in new[] { leaves with { AlternateSha256 = "" }, leaves with { AlternateSha256 = leaves.SiteSha256 },
            leaves with { AlternateSha256 = leaves.ControlSha256 }, leaves with { SiteSha256 = "" }, leaves with { ControlSha256 = new string('A', 64) } })
        {
            try { NginxStaticSitePolicy.ReadProbes(JsonSerializer.SerializeToUtf8Bytes(probes with { Tls = invalid })); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Invalid leaf pin accepted.");
        }
        TestAssert.Assert(RejectAbsentMode(), "Reload policy with no explicit protocol accepted.");
        bool RejectAbsentMode()
        {
            try { NginxStaticSitePolicy.ReadProbes(JsonSerializer.SerializeToUtf8Bytes(new { probes.SiteSha256, probes.ControlSha256 })); }
            catch (JsonException) { return true; }
            return false;
        }
        Console.WriteLine("PASS Windows Nginx TLS directive boundary and pinned six-route SNI matrix.");
        Console.WriteLine("PASS static Nginx site policy and isolated validation input boundary.");
    }
}
