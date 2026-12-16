using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.WebServer.Native;

// Process lifetime key only. Reissue from fresh authorized evidence for every request.
// Never resolve a submitted reference to a filesystem path supplied by the caller.
internal sealed class NginxSiteObservation(TimeProvider clock)
{
    private const string Source = "nginx.config";
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);

    private string Sign(byte[] key, params string?[] parts) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(key, JsonSerializer.SerializeToUtf8Bytes(parts)));

    private byte[] Session(ObservationScope scope)
    {
        if (scope.SessionId is null || scope.Execution?.RelaxKonOsUserId != scope.SubjectId || scope.SubjectId == Guid.Empty
            || scope.Policy != ObservationPolicy.Nginx || string.IsNullOrWhiteSpace(scope.HostId))
            throw new UnauthorizedAccessException();
        return HMACSHA256.HashData(_key, JsonSerializer.SerializeToUtf8Bytes(new
        {
            scope.HostId, scope.SubjectId, scope.WorkspaceId, scope.DeviceId, scope.SessionId, scope.AppId, scope.Execution
        }));
    }

    internal string InstanceRef(ObservationScope scope, NginxInstance instance) =>
        "ni_" + Sign(Session(scope), "instance", instance.Stamp);

    internal string Revision(ObservationScope scope, NginxInstance instance, string graphRevision) =>
        Sign(Session(scope), "revision", instance.Stamp, graphRevision);

    internal string CreateTarget(ObservationScope scope, NginxInstance instance, string graphRevision) =>
        "nc_" + Sign(Session(scope), "create", instance.Stamp, graphRevision);

    internal WebServerSiteObservation Project(ObservationScope scope, NginxInstance instance, NginxGraph graph,
        CancellationToken ct, bool mayReview = false)
    {
        var key = Session(scope);
        mayReview &= instance.ProcessState != WebServerProcessState.Unknown && instance.Prefix != null;
        var projection = NginxSiteProjection.From(graph, ct);
        var codes = projection.Issues.ToHashSet(StringComparer.Ordinal);
        if (instance.Diverged) codes.Add("nginx.launch_diverged");
        var status = projection.Outcome switch
        {
            ObservationOutcome.Unavailable => ObservationSourceStatus.Failed,
            ObservationOutcome.Unsupported => ObservationSourceStatus.Unsupported,
            _ => ObservationSourceStatus.Succeeded
        };
        if (projection.Outcome != ObservationOutcome.Complete && codes.Count == 0) codes.Add("nginx.incomplete");
        var summary = ObservationSummary.Create(clock.GetUtcNow(),
            [new(Source, status, codes.Select(c => new ObservationIssue(Source, c, true)).ToArray())]);
        var revision = summary.Outcome == ObservationOutcome.Complete && graph.Revision != null
            ? Revision(scope, instance, graph.Revision) : null;
        var sites = new List<WebServerSiteItem>();
        foreach (var site in projection.Sites)
        {
            ct.ThrowIfCancellationRequested();
            var owner = site.Block.Origin;
            var siteRef = "ns_" + Sign(key, "site", instance.Stamp, revision, owner.Identity,
                Number(owner.Expansion), Number(site.Block.Directive.Name.Start));
            WebServerSiteField Field(NginxNode node, NginxWord word, string? value, bool inherited = false)
            {
                var origin = node.Origin;
                var fieldRef = "nf_" + Sign(key, siteRef, origin.Identity, Number(origin.Expansion), Number(word.Start));
                return new(fieldRef, value, origin.Expansion != owner.Expansion, inherited);
            }
            var listeners = site.Listeners.Select(n => Field(n, n.Directive.Arguments.FirstOrDefault() ?? n.Directive.Name,
                Listener(n.Directive.Arguments.FirstOrDefault()))).ToArray();
            var names = site.Names.SelectMany(n => n.Directive.Arguments.Select(a => Field(n, a, Domain(a)))).ToArray();
            // No path, upstream, certificate, raw regex or arbitrary location content is disclosed.
            var roots = site.Roots.Concat(site.InheritedRoots).Select(n =>
                Field(n, n.Directive.Arguments.FirstOrDefault() ?? n.Directive.Name, null, site.Roots.Count == 0)).ToArray();
            var locations = site.Locations.Select(n => Field(n, n.Directive.Name,
                n.Directive.Arguments is [{ Value: "/" }] ? "/" : null)).ToArray();
            var reason = revision == null ? "nginx.incomplete" : site.ReadOnlyReasons.FirstOrDefault() ?? "nginx.review_required";
            sites.Add(new(siteRef, revision, listeners, names, roots, locations, site.ExplicitTls,
                [new("read", ActionAvailability.Allowed, null),
                    mayReview && revision != null && site.ReadOnlyReasons.Count == 0
                        ? new("preview", ActionAvailability.Allowed, null)
                        : new("preview", ActionAvailability.Denied, mayReview ? reason : "nginx.permission_required"),
                    new("update", ActionAvailability.Denied, reason),
                    new("delete", ActionAvailability.Denied, reason)]));
        }
        var create = mayReview && revision != null && instance.Prefix != null
            && graph.Nodes.Where(n => n.Directive.Name.Value == "http").ToArray() is [var http]
            && http.Origin.Path == instance.Entry && http.Directive.Block != null
            ? CreateTarget(scope, instance, graph.Revision!) : null;
        return new(summary, sites, revision, create);
    }

    private static string Number(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string? Domain(NginxWord value) => value is { IsLiteral: true, Value.Length: > 0 and <= 253 }
        && value.Value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or '*') ? value.Value : null;

    private static string? Listener(NginxWord? value)
    {
        if (value is not { IsLiteral: true, Value.Length: > 0 and <= 128 }) return null;
        var address = value.Value;
        var colon = address.LastIndexOf(':');
        var port = address[(colon + 1)..];
        if (!ushort.TryParse(port, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var number) || number == 0) return null;
        if (colon < 0) return address;
        var host = address[..colon];
        return host == "*" || !host.Contains('%') && IPAddress.TryParse(host, out _) ? address : null;
    }
}
