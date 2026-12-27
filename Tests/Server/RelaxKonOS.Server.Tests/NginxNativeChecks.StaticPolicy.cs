using System.Text;
using System.Text.Json;
using RelaxKonOS.PrivilegedHelper;

internal static partial class NginxNativeChecks
{
    internal static void StaticPolicy()
    {
        var policy = new NginxStaticSitePolicy("one.test", "two.test", "fallback.test", 8123, 8124, new string('a', 64));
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
        var selected = parsed.Inspect(Encoding.UTF8.GetBytes(config), default);
        TestAssert.Assert(selected.NextName == "two.test" && selected.NextPort == 8124, "Unexpected static site authorization.");
        foreach (var invalid in new[]
        {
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
            policy with { First = "TWO.TEST" }, policy with { Port = 80 }, policy with { AlternatePort = 8123 },
            policy with { ExecutableSha256 = "" }, policy with { DefaultHost = "fallback.test." }
        })
        {
            try { NginxStaticSitePolicy.Read(JsonSerializer.SerializeToUtf8Bytes(invalid)); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Ambiguous administrator policy accepted.");
        }
        var probes = new NginxStaticSitePolicy.Probes(new string('a', 64), new string('b', 64));
        var grant = NginxStaticSitePolicy.ReadProbes(JsonSerializer.SerializeToUtf8Bytes(probes));
        foreach (var movePort in new[] { true, false })
        {
            var checks = grant.Checks(parsed, selected, movePort);
            var next = checks.Single(c => c.After.BodyHash == probes.SiteSha256);
            TestAssert.Assert(checks.Length == 6 && checks.Count(c => c.Control) == 4 &&
                checks.All(c => !c.IPv6 && c.Path == "/relaxkonos-probe" && c.Before.Status == 200 && c.After.Status == 200) &&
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
        Console.WriteLine("PASS static Nginx site policy and isolated validation input boundary.");
    }
}
