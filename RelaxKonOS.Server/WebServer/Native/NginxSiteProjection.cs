using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Server.WebServer.Native;

// Internal evidence only. Nodes retain raw source, so none of these types is an HTTP DTO.
// A structural candidate still requires independent authorization and cross-instance checks.
internal sealed record NginxHttpSite(NginxNode Block, IReadOnlyList<NginxNode> Listeners,
    IReadOnlyList<NginxNode> Names, IReadOnlyList<NginxNode> Locations, IReadOnlyList<NginxNode> Roots,
    IReadOnlyList<NginxNode> InheritedRoots, bool ExplicitTls, IReadOnlyList<string> ReadOnlyReasons);

internal sealed record NginxSiteProjection(ObservationOutcome Outcome, IReadOnlyList<NginxHttpSite> Sites,
    IReadOnlyList<string> Issues)
{
    internal static NginxSiteProjection From(NginxGraph graph, CancellationToken ct, bool allowStaticTls = false, string? authorizedAddress = null)
    {
        ct.ThrowIfCancellationRequested();
        var issues = graph.Issues.ToHashSet(StringComparer.Ordinal);
        var http = graph.Nodes.Where(n => n.Directive.Name.Value == "http").ToArray();
        if (http.Length > 1) issues.Add("nginx.multiple_http");
        var blocks = new List<(NginxNode Server, NginxNode[] Roots)>();
        foreach (var context in http)
        {
            if (context.Children == null || context.Directive.Arguments.Count != 0)
            {
                issues.Add("nginx.invalid_http");
                continue;
            }
            var roots = context.Children.Where(n => n.Directive.Name.Value == "root").ToArray();
            foreach (var node in context.Children)
            {
                ct.ThrowIfCancellationRequested();
                if (node.Directive.Name.Value != "server") continue;
                if (node.Children == null || node.Directive.Arguments.Count != 0)
                    issues.Add("nginx.invalid_server");
                else blocks.Add((node, roots));
            }
        }
        var outcome = graph.Outcome == ObservationOutcome.Complete && issues.Count != 0
            ? ObservationOutcome.Partial : graph.Outcome;
        var sites = new List<NginxHttpSite>();
        var shared = graph.Edges.SelectMany(e => e.Matches).GroupBy(path => path, StringComparer.Ordinal)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        var identities = new Dictionary<string, int>(StringComparer.Ordinal);
        var repeated = new HashSet<string>(StringComparer.Ordinal);
        void Visit(IReadOnlyList<NginxNode> nodes)
        {
            foreach (var node in nodes)
            {
                ct.ThrowIfCancellationRequested();
                if (!identities.TryAdd(node.Origin.Identity, node.Origin.Expansion)
                    && identities[node.Origin.Identity] != node.Origin.Expansion) repeated.Add(node.Origin.Identity);
                if (node.Children != null) Visit(node.Children);
            }
        }
        Visit(graph.Nodes);
        var includes = graph.Edges.ToLookup(e => e.Parent, e => e.Offset);
        foreach (var (server, inherited) in blocks)
        {
            ct.ThrowIfCancellationRequested();
            var fields = server.Children!;
            var reasons = new HashSet<string>(StringComparer.Ordinal);
            if (outcome != ObservationOutcome.Complete || graph.Revision == null) reasons.Add("nginx.incomplete");
            if (repeated.Contains(server.Origin.Identity) || shared.Contains(server.Origin.Path))
                reasons.Add("nginx.shared_source");
            if (includes[server.Origin.Expansion].Any(at => at > server.Directive.Delimiter && at < server.Directive.End))
                reasons.Add("nginx.included_fields");
            NginxNode[] All(string key) => fields.Where(n => n.Directive.Name.Value == key).ToArray();
            var listeners = All("listen");
            var names = All("server_name");
            var roots = All("root");
            var locations = All("location");
            // Ordinary observations and unprivileged planners must keep TLS read-only.
            // The Helper separately pins both pairs and the authorized SNI names.
            var staticTls = allowStaticTls && listeners.Length > 0 &&
                listeners.All(n => n.Directive.Arguments is [_, { Value: "ssl", Quoted: false, Escaped: false }]) &&
                All("ssl_certificate") is [{ Children: null, Directive.Arguments: [{ IsLiteral: true }] }] &&
                All("ssl_certificate_key") is [{ Children: null, Directive.Arguments: [{ IsLiteral: true }] }];
            if (roots.Length == 0 && inherited.Length != 0) reasons.Add("nginx.inherited_root");
            if (roots.Length > 1 || names.Length > 1) reasons.Add("nginx.ambiguous_field");
            foreach (var field in fields)
            {
                var d = field.Directive;
                if (d.Arguments.Any(a => !a.IsLiteral)) reasons.Add("nginx.dynamic_value");
                if (d.Name.Quoted || d.Name.Escaped || d.Arguments.Count == 0) reasons.Add("nginx.complex_directive");
                switch (d.Name.Value)
                {
                    case "server_name" when field.Children == null:
                        if (d.Arguments.Any(a => a.Value.StartsWith('~') || a.Value.Contains('*')))
                            reasons.Add("nginx.complex_name");
                        break;
                    case "root" when field.Children == null && d.Arguments.Count == 1:
                        break;
                    case "ssl_certificate" or "ssl_certificate_key" when staticTls:
                        break;
                    case "listen" when field.Children == null && (d.Arguments.Count == 1 || staticTls):
                        var listener = d.Arguments[0].Value;
                        var colon = listener.LastIndexOf(':');
                        if (!NginxListener.TryListenPort(listener, out _) ||
                            colon >= 0 && listener[..colon] is not ("127.0.0.1" or "[::1]") &&
                            (authorizedAddress == null || listener[..colon] != NginxListener.Host(authorizedAddress)))
                            reasons.Add("nginx.complex_listen");
                        break;
                    case "location" when field.Children != null:
                        if (d.Arguments is not [{ Value: ['/', ..] }]
                            || field.Children is not [{ Directive.Name.Value: "proxy_pass",
                                Directive.Arguments: [{ IsLiteral: true }], Children: null }])
                            reasons.Add("nginx.complex_location");
                        break;
                    default:
                        reasons.Add("nginx.complex_directive");
                        break;
                }
            }
            var tls = listeners.Any(n => n.Directive.Arguments.Skip(1).Any(a => a.Value == "ssl"))
                || All("ssl").Any(n => n.Directive.Arguments is [{ Value: "on" }]);
            sites.Add(new(server, listeners, names, locations, roots, roots.Length == 0 ? inherited : [],
                tls, reasons.Order(StringComparer.Ordinal).ToArray()));
        }
        return new(outcome, sites, issues.Order(StringComparer.Ordinal).ToArray());
    }
}
