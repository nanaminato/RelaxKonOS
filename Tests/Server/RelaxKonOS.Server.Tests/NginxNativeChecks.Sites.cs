using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.WebServer.Native;

internal static partial class NginxNativeChecks
{
    internal static async Task SitesAsync()
    {
        var source = new Fixtures();
        source.Files["nginx.conf"] = """
            stream { server { listen 123; } }
            mail { server { listen 456; } }
            http {
                upstream backend { server 127.0.0.1:9090; }
                root /inherited;
                include sites.conf;
                server { listen 8080; root /own; location / { proxy_pass http://backend; } }
                server { listen 443 ssl; server_name ~^foo; location ~ abc { return 404; } }
            }
            """;
        source.Files["sites.conf"] = """
            server { server_name duplicate.example a.example; include tls.conf; }
            server { server_name duplicate.example; include tls.conf; }
            """;
        source.Files["tls.conf"] = "listen [::]:443 ssl; listen 443 ssl;";
        var reader = new NginxConfigurationReader(source, TimeProvider.System);
        async Task<NginxSiteProjection> Project() =>
            NginxSiteProjection.From(await reader.ReadGraphAsync("fixture", source.Resolve("nginx.conf"), default), default);
        var view = await Project();
        TestAssert.Assert(view.Outcome == ObservationOutcome.Complete && view.Sites.Count == 4,
            "Only server blocks directly under http are sites.");
        var first = view.Sites[0];
        TestAssert.Assert(first.Names.Single().Directive.Arguments.Count == 2 && first.Listeners.Count == 2
            && first.Listeners[0].Directive.Arguments[0].Value == "[::]:443" && first.ExplicitTls
            && first.InheritedRoots.Single().Origin.Identity == "nginx.conf"
            && first.Listeners[0].Origin.Identity == "tls.conf" && first.ReadOnlyReasons.Contains("nginx.included_fields"),
            "Listeners and names are independent, with TLS and inheritance provenance.");
        TestAssert.Assert(view.Sites[2] is { Names.Count: 0, Locations.Count: 1, InheritedRoots.Count: 0, ReadOnlyReasons.Count: 0 }
            && view.Sites[3].ReadOnlyReasons.Contains("nginx.complex_location")
            && view.Sites[3].ReadOnlyReasons.Contains("nginx.complex_name"),
            "Unnamed literal sites and complex read-only sites stay distinct.");
        source.Files["nginx.conf"] = "http { include a; include a; }";
        source.Files["a"] = "server { listen 8080; }";
        var shared = await Project();
        TestAssert.Assert(shared.Sites.Count == 2 && shared.Sites.All(s => s.ReadOnlyReasons.Contains("nginx.shared_source")),
            "Two occurrences of the same block cannot be edited separately.");
        source.Files["nginx.conf"] = "http { include missing; include a; }";
        var incomplete = await Project();
        TestAssert.Assert(incomplete.Outcome == ObservationOutcome.Partial
            && incomplete.Sites.Single().ReadOnlyReasons.Contains("nginx.incomplete"), "Incomplete graph forbids site writes.");
    }
}
