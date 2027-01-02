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
        var binding = DeploymentSiteBinding.Capture("server", site, 18081);
        bool Matches(WebServerSiteDto candidate) => binding.MatchesRecovery(candidate, "probe.test:18080");
        if (!binding.MatchesRecovery(site, null) || binding.MatchesRecovery(site, "another.test:18080")
            || binding.MatchesRecovery(site with { UpdatedAt = site.UpdatedAt.AddTicks(1) }, null)
            || !Matches(site) || Matches(site with { ServerId = "other" }) || Matches(site with { RootPath = "/srv" })
            || Matches(site with { Bindings = [new("probe.test", 80)] })
            || Matches(site with { Routes = [other] }) || Matches(site with { Routes = [root, root] })
            || Matches(site with { Routes = [root with { Upstream = "http://127.0.0.1:18081/other" }] }))
            throw new InvalidOperationException("Deployment recovery must identify the exact root and instance.");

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

        var destination = site with { Id = "target", Name = "target", Bindings = [new("target.test", 18083)], Routes = [other] };
        var switchTime = site.UpdatedAt.AddSeconds(3);
        var moved = NginxWebServerManager.ChangeDeploymentRoutes([site, destination], binding, destination.Id, 18084, switchTime);
        var rebound = DeploymentSiteBinding.Capture("server", moved[1], 18084);
        var rolled = NginxWebServerManager.ChangeDeploymentRoutes(moved, rebound, site.Id, binding.Port, switchTime);
        if (moved[0].Routes is not [var retained] || retained != other || moved[1].Routes.Count != 2
            || moved[1].Routes[1] != other || !rebound.Matches(moved[1])
            || rolled[0].Routes is not [var kept] || kept != other || rolled[1].Routes[0] != root
            || rolled.Any(s => s.UpdatedAt <= switchTime)
            || NginxWebServerManager.ChangeDeploymentRoutes([site], binding, null, null, switchTime)[0].Routes.Count != 1)
            throw new InvalidOperationException("Moving and withdrawing the published root must preserve siblings and advance both versions.");
        foreach (var conflict in new[] { destination with { RootPath = "/srv" }, destination with { Routes = [root] },
                     destination with { ServerId = "other" }, destination with { Bindings = site.Bindings } })
        {
            try
            {
                NginxWebServerManager.ChangeDeploymentRoutes([site, conflict], binding, conflict.Id, 18084, switchTime);
                throw new InvalidOperationException("An occupied or unrelated site was accepted as a destination.");
            }
            catch (ApplicationDeploymentException error) when (error.ProblemCode == RelaxKonOS.Protocol.ApplicationDeployments.ApplicationDeploymentProblemCodes.DriftUnownedResource) { }
        }
        Console.WriteLine("Deployment site switching checked exact roots, versions, rollback, withdrawal and foreign targets.");

        static object Bind(string ip, string port) => new { HostIp = ip, HostPort = port };
        static Dictionary<string, object[]> Map(params object[] rows) => new() { ["8080/tcp"] = rows };
        static bool Published(object? configured, object? live, string state = "running", int? host = 18081,
            string address = "127.0.0.1", bool publishAll = false, string mode = "bridge", string? observed = null) =>
            DockerCliEngineService.MatchesDeploymentPort(JsonSerializer.SerializeToElement(new
            {
                State = new { Status = observed ?? state },
                HostConfig = new { PortBindings = configured, PublishAllPorts = publishAll, NetworkMode = mode },
                NetworkSettings = new { Ports = live }
            }), new(8080, host, address, state));
        var loopback = Bind("127.0.0.1", "18081");
        var actual = Map(loopback);
        var extra = Map(loopback);
        extra["9999/udp"] = [Bind("0.0.0.0", "19191")];
        var exposed = Map(loopback);
        exposed["9999/tcp"] = null!;
        var wildcard = Map(Bind("0.0.0.0", "18081"));
        if (!Published(actual, actual) || !Published(actual, exposed) || Published(extra, actual) ||
            Published(actual, extra) || Published(actual, actual, publishAll: true) || Published(actual, actual, mode: "host") ||
            !Published(actual, null, "created") || !Published(actual, new { }, "exited") ||
            Published(actual, actual, "exited") || Published(actual, actual, observed: "exited") ||
            !Published(null, new { }, host: null) || Published(null, actual, host: null) ||
            Published(actual, null, host: null) || !Published(wildcard, wildcard, address: "0.0.0.0") ||
            Published(wildcard, wildcard) || Published(actual, Map()) || Published(Map(), actual)
            || Published(actual, Map(loopback, loopback)) || Published(Map(Bind("0.0.0.0", "18081")), actual)
            || Published(actual, Map(Bind("127.0.0.1", "18082"))))
            throw new InvalidOperationException("Unverified deployment port mapping during descriptor recovery.");
        Console.WriteLine("PASS deployment descriptor checks configured and live ports, stopped state, extra bindings and implicit publishing.");
    }
}
