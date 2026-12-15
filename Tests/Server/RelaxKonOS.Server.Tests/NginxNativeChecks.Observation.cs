using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.WebServer.Native;

internal static partial class NginxNativeChecks
{
    internal static async Task ObservationAsync()
    {
        var source = new Fixtures();
        source.Files["nginx.conf"] = """
            http { root /private/topsecret; server { listen [::]:443 ssl; server_name demo.example;
                location / { proxy_pass https://user:topsecret@backend; }
                ssl_certificate_key /private/key; }
                server { listen unix:/private/socket; server_name ~^topsecret; } }
            """;
        var entry = source.Resolve("nginx.conf");
        var graph = await new NginxConfigurationReader(source, TimeProvider.System).ReadGraphAsync("instance", entry, default);
        var instance = new NginxInstance("instance", "hidden prefix", entry, [], false);
        var observer = new NginxSiteObservation(TimeProvider.System);
        var user = Guid.NewGuid();
        var scope = new ObservationScope("host", user, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "web",
            ObservationPolicy.Nginx, new(user, new(default, "os-id", "account", "home")));
        var observed = observer.Project(scope, instance, graph, default);
        var json = JsonSerializer.Serialize(observed, RelaxKonOsJsonOptions.Default);
        var sites = JsonSerializer.Deserialize<Observation<WebServerSiteItem>>(json, RelaxKonOsJsonOptions.Default)!.Items;
        TestAssert.Assert(sites.Count == 2 && sites[0].Listeners.Single().Value == "[::]:443"
            && sites[0].Names.Single().Value == "demo.example" && sites[0].Roots.Single() is { IsInherited: true, Value: null }
            && sites[1].Listeners.Single().Value == null && sites[1].Names.Single().Value == null
            && !json.Contains("topsecret") && !json.Contains("private") && !json.Contains("isolated-nginx") && !json.Contains("nginx.conf\"")
            && !json.Contains("backend"), "Only approved HTTP fields reach the wire.");
        foreach (var other in new[] { scope with { SessionId = Guid.NewGuid() }, scope with { WorkspaceId = Guid.NewGuid() },
                     scope with { DeviceId = Guid.NewGuid() }, scope with { AppId = "other" } })
        {
            var foreign = observer.Project(other, instance, graph, default).Items[0];
            TestAssert.Assert(foreign.SiteRef != sites[0].SiteRef && foreign.Revision != sites[0].Revision
                && foreign.Names[0].FieldRef != sites[0].Names[0].FieldRef
                && observer.InstanceRef(scope, instance) != observer.InstanceRef(other, instance),
                "Instance, site, field and revision cannot transfer between scopes.");
        }
        var divergent = observer.Project(scope, instance with { Diverged = true }, graph, default);
        TestAssert.Assert(divergent.Summary.Outcome == ObservationOutcome.Partial && divergent.Items.All(item =>
            item.Revision == null && item.Actions.Where(a => a.Action != "read").All(a => a.Availability == ActionAvailability.Denied)),
            "Diverging launch evidence disables every write.");
        try { observer.Project(scope with { SessionId = null }, instance, graph, default); throw new Exception("No session"); }
        catch (UnauthorizedAccessException) { }
    }
}
