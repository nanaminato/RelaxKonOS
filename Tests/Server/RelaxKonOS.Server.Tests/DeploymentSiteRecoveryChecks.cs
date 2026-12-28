using System.Text.Json;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.WebServer;

internal static class DeploymentSiteRecoveryChecks
{
    public static void Run()
    {
        var root = new WebServerProxyRouteDto("/", "http://127.0.0.1:18081");
        var other = new WebServerProxyRouteDto("/health/", "http://127.0.0.1:18082");
        var site = new WebServerSiteDto("site", "server", "probe", [new("probe.test", 18080)], null, false,
            [other, root], null, false, false, false, DateTimeOffset.UtcNow);
        static bool Matches(WebServerSiteDto candidate) =>
            NginxWebServerManager.MatchesDeploymentSite(candidate, "server", "probe.test:18080", 18081);
        if (!Matches(site) || Matches(site with { ServerId = "other" }) || Matches(site with { RootPath = "/srv" })
            || Matches(site with { Bindings = [new("probe.test", 80)] })
            || Matches(site with { Routes = [other] }) || Matches(site with { Routes = [root, root] })
            || Matches(site with { Routes = [root with { Upstream = "http://127.0.0.1:18081/other" }] }))
            throw new InvalidOperationException("Deployment recovery must identify the exact root and instance.");

        var binding = DeploymentSiteBinding.Capture("server", site, 18081);
        var next = binding with { DetachVersion = site.UpdatedAt.AddTicks(1) };
        var released = site with { UpdatedAt = next.DetachVersion!.Value, Routes = [other] };
        if (!binding.Valid() || !binding.Matches(site) || binding.Matches(site with { UpdatedAt = released.UpdatedAt })
            || binding.Matches(site with { Routes = [root] }) || binding.Matches(site with { Id = "replacement" })
            || binding.Released(released) || !next.Released(released) || next.Released(site)
            || next.Released(released with { Routes = [] }) || next.Released(released with { UpdatedAt = site.UpdatedAt })
            || next.Released(released with { Bindings = [new("another.test", 18080)] })
            || next.Released(released with { Routes = [other with { DisableBuffering = true }] }))
            throw new InvalidOperationException("Only the exact published root and the recorded withdrawal version are authoritative.");
        var onlyRoot = site with { Routes = [root] };
        var final = DeploymentSiteBinding.Capture("server", onlyRoot, 18081) with { DetachVersion = released.UpdatedAt };
        if (!final.Released(released with { Routes = [] }))
            throw new InvalidOperationException("Detaching a sole root must retain site bindings with an empty route set.");
        Console.WriteLine("Deployment site deletion checked exact root, sibling routes, version and retained fallback.");

        static object Bind(string ip, string port) => new { HostIp = ip, HostPort = port };
        static Dictionary<string, object[]> Map(params object[] rows) => new() { ["8080/tcp"] = rows };
        static bool Published(object configured, object live) => DockerCliEngineService.MatchesDeploymentPort(
            JsonSerializer.SerializeToElement(new { HostConfig = new { PortBindings = configured },
                NetworkSettings = new { Ports = live } }), new(8080, 18081));
        var loopback = Bind("127.0.0.1", "18081");
        var actual = Map(loopback);
        if (!Published(actual, actual) || Published(actual, Map()) || Published(Map(), actual)
            || Published(actual, Map(loopback, loopback)) || Published(Map(Bind("0.0.0.0", "18081")), actual)
            || Published(actual, Map(Bind("127.0.0.1", "18082"))))
            throw new InvalidOperationException("An unverified TCP port cannot be attached to a site.");
    }
}
