using System.Text.Json;
using RelaxKonOS.Protocol.WebServers;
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
