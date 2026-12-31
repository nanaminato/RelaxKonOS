using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.WebServer.Native;

namespace RelaxKonOS.PrivilegedHelper;

[System.Runtime.Versioning.SupportedOSPlatform("linux")]
internal sealed partial class NginxNativePublication : LinuxTrustedFiles
{
    private const string Root = "/etc/nginx";
    private const string PolicyFile = Root + "/relaxkonos-publish.json";
    private const string Binary = "/usr/sbin/nginx";
    private const string Entry = Root + "/nginx.conf";
    private const string Unit = "nginx.service";
    private const string Systemctl = "/usr/bin/systemctl";
    private const string Recovery = "/var/lib/relaxkonos-nginx-recovery";
    private static readonly JsonSerializerOptions Json = new()
    {
        RespectRequiredConstructorParameters = true, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private sealed record Policy(string Target, string Control, string ListenAddress, int Port, int? AlternatePort, string First, string Second,
        string DefaultHost, string Path, string SiteSha256, string ControlSha256, TlsPolicy? Tls, bool AllowNamePort);
    private sealed record Binding(string Host, int Port, string? Slot)
    {
        internal bool Matches(string host, int port) => Host == host && Port == port;
        internal TlsPair? Pair(Policy policy) => Slot == "alternate" ? policy.Tls!.Alternate : policy.Tls?.Site;
    }
    private sealed record Grant(Policy Policy, string PolicyStamp, string Stamp, NginxStaticEdit Kind, Binding Current, Binding Next, NginxRouteCheck[] Checks,
        Dictionary<string, string> Inputs);

    private static string Hash(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));
    private static string Digest<T>(T value) => Hash(JsonSerializer.SerializeToUtf8Bytes(value));
    private static bool IsDigest(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitLower);
    private static void Require([System.Diagnostics.CodeAnalysis.DoesNotReturnIf(false)] bool predicate)
    {
        if (!predicate) throw new UnauthorizedAccessException();
    }

    private static string Stamp(string path, CancellationToken ct)
    {
        using var file = Open(path, false, ct);
        return Inspect(file, false).Stamp;
    }

    // A local administrator selects a dedicated pair of static virtual hosts at one exact local address.
    // Neither an HTTP field nor an include can introduce a file, network destination or probe.
    private static Grant Authorize(NginxInstance instance, NginxGraph graph, NginxStaticEdit kind, CancellationToken ct)
    {
        Require(instance.Entry == Entry && instance.Prefix == "/usr/share/nginx"
            && !instance.Diverged && instance.ProcessState != WebServerProcessState.Unknown
            && graph.Outcome == ObservationOutcome.Complete && graph.Revision != null);
        using var file = Open(PolicyFile, false, ct);
        var info = Inspect(file, false);
        Require(info.Size is > 0 and <= 8192 && (info.Mode & 0xfff) == 0x180);
        var bytes = File.ReadAllBytes(Pinned(file));
        Recheck(PolicyFile, file, false, info.Stamp, ct);
        var policy = JsonSerializer.Deserialize<Policy>(bytes, Json) ?? throw new InvalidDataException();
        static bool FileName(string? name) => name is { Length: > 5 and <= 128 }
            && name.EndsWith(".conf", StringComparison.Ordinal)
            && name[..^5].All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
        Require(FileName(policy.Target) && FileName(policy.Control) && policy.Target != policy.Control
            && string.CompareOrdinal(policy.Control, policy.Target) < 0
            && NginxListener.IsLocal(policy.ListenAddress)
            && policy.Port is >= 1024 and <= 65535 && policy.Path != null
            && (!policy.AllowNamePort || policy.AlternatePort != null)
            && (policy.AlternatePort == null || policy.AlternatePort is >= 1024 and <= 65535 && policy.AlternatePort != policy.Port)
            && policy.First != null && policy.Second != null && policy.DefaultHost != null
            && new[] { policy.First, policy.Second, policy.DefaultHost }.Distinct().Count() == 3
            && IsDigest(policy.SiteSha256) && IsDigest(policy.ControlSha256));
        var target = Root + "/conf.d/" + policy.Target;
        var control = Root + "/conf.d/" + policy.Control;
        Require(graph.Edges is [{ Pattern: Root + "/conf.d/*.conf", InHttp: true } edge]
            && edge.Matches.SequenceEqual([control, target]) && graph.FileIdentities.Count == 3);
        var projection = NginxSiteProjection.From(graph, ct, allowStaticTls: policy.Tls != null, authorizedAddress: policy.ListenAddress);
        Require(projection.Sites.Count == 2 && projection.Outcome == ObservationOutcome.Complete);
        int[] ports = policy.AlternatePort is int alternate ? [policy.Port, alternate] : [policy.Port];
        string Name(NginxHttpSite site, string expected)
        {
            Require(site.Block.Origin.Path == expected && site.Block.Origin.Syntax.Directives.Count == 1
                && site.ReadOnlyReasons.Count == 0 && site.Locations.Count == 0 && site.Roots.Count == 1
                && site.Names is [{ Directive.Arguments.Count: 1 }]);
            return site.Names[0].Directive.Arguments[0].Value;
        }
        // A fixed first vhost owns the fallback on every approved socket, even while
        // the target moves. A change cannot create a listener or displace another app.
        var listenerHost = policy.ListenAddress == "::1" ? "[::1]" : policy.ListenAddress;
        var reference = projection.Sites[0];
        var selected = projection.Sites[1];
        Require(Name(reference, control) == policy.DefaultHost && reference.Listeners.Count == ports.Length
            && reference.Listeners.Select(l => l.Directive.Arguments[0].Value).Order(StringComparer.Ordinal)
                .SequenceEqual(ports.Select(p => $"{listenerHost}:{p}").Order(StringComparer.Ordinal)));
        var host = Name(selected, target);
        Require((host == policy.First || host == policy.Second) && selected.Listeners.Count == 1);
        var address = selected.Listeners[0].Directive.Arguments[0].Value;
        var port = ports.SingleOrDefault(p => address == $"{listenerHost}:{p}");
        Require(port != 0);
        var inputs = new[] { Entry, control, target, Binary }.ToDictionary(p => p, p => Stamp(p, ct));
        string? slot = null;
        if (policy.Tls is { } tls)
        {
            var http = graph.Nodes.Single(n => n.Directive.Name.Value == "http");
            Require(!http.Children!.Any(n => n.Directive.Name.Value.StartsWith("ssl", StringComparison.Ordinal)));
            Require(selected.ExplicitTls && reference.ExplicitTls && tls.Site != null && tls.Control != null &&
                UsesPair(reference, tls.Control));
            BindTls(tls.Site, [policy.First, policy.Second], inputs, ct);
            BindTls(tls.Control, [policy.First, policy.Second, policy.DefaultHost], inputs, ct);
            if (tls.Alternate is { } alternatePair)
            {
                Require(alternatePair.LeafSha256 != tls.Site.LeafSha256 && alternatePair.LeafSha256 != tls.Control.LeafSha256 &&
                    tls.Site.LeafSha256 != tls.Control.LeafSha256 &&
                    new[] { tls.Site.Chain, tls.Site.Key, alternatePair.Chain, alternatePair.Key, tls.Control.Chain, tls.Control.Key }
                        .Distinct(StringComparer.Ordinal).Count() == 6);
                BindTls(alternatePair, [policy.First, policy.Second], inputs, ct);
                if (UsesPair(selected, alternatePair)) slot = "alternate";
            }
            if (slot == null)
            {
                Require(UsesPair(selected, tls.Site));
                slot = "primary";
            }
        }
        var current = new Binding(host, port, slot);
        var next = kind switch
        {
            NginxStaticEdit.NameAndPort when policy.AllowNamePort && ports.Length == 2 => current with
                { Host = host == policy.First ? policy.Second : policy.First, Port = ports.Single(p => p != port) },
            NginxStaticEdit.ServerName => current with { Host = host == policy.First ? policy.Second : policy.First },
            NginxStaticEdit.ListenPort when ports.Length == 2 => current with { Port = ports.Single(p => p != port) },
            NginxStaticEdit.Certificate when policy.Tls?.Alternate != null =>
                current with { Slot = slot == "primary" ? "alternate" : "primary" },
            _ => throw new UnauthorizedAccessException()
        };
        var before = new NginxRouteMarker(200, policy.SiteSha256, current.Pair(policy)?.LeafSha256);
        var after = before with { CertificateHash = next.Pair(policy)?.LeafSha256 };
        var fallback = new NginxRouteMarker(200, policy.ControlSha256, policy.Tls?.Control?.LeafSha256);
        var checks = (from p in ports
                      from h in new[] { policy.First, policy.Second, policy.DefaultHost }
                      let was = current.Matches(h, p)
                      let will = next.Matches(h, p)
                      select new NginxRouteCheck(h, p, policy.Path, policy.ListenAddress, !was && !will,
                          was ? before : fallback, will ? after : fallback, CertificateOnly: was && will)).ToArray();
        Require(NginxRouteChecks.Valid(checks));
        return new(policy, info.Stamp, Digest(new { info.Stamp, Policy = Hash(bytes), inputs }), kind, current, next, checks, inputs);
    }

    internal static WebServerSiteObservation Offer(NginxInstance instance, NginxGraph graph,
        WebServerSiteObservation observation, NginxSiteWriter writer, CancellationToken ct)
    {
        try
        {
            var grant = Authorize(instance, graph, NginxStaticEdit.ServerName, ct);
            var rows = observation.Items.ToArray();
            if (rows.Length != 2) return observation;
            rows[1] = rows[1] with { Actions = [.. rows[1].Actions, new("previewName", ActionAvailability.Allowed, null)] };
            if (grant.Policy.AlternatePort != null)
                rows[1] = rows[1] with { Actions = [.. rows[1].Actions, new("previewPort", ActionAvailability.Allowed, null)] };
            if (grant.Policy.AllowNamePort)
                rows[1] = rows[1] with { Actions = [.. rows[1].Actions, new("previewNamePort", ActionAvailability.Allowed, null)] };
            if (grant.Policy.Tls?.Alternate != null)
                rows[1] = rows[1] with
                {
                    Certificate = new(writer.CertificateRef(rows[1].SiteRef, grant.Stamp), grant.Current.Slot, false, false),
                    Actions = [.. rows[1].Actions, new("previewCertificate", ActionAvailability.Allowed, null)]
                };
            return observation with { Items = rows };
        }
        catch (Exception e) when (NginxNativeInventory.Unavailable(e) || e is JsonException)
        { return observation; }
    }

    private record Inspection(Grant Grant, NginxInstance Instance, NginxDirectorySource Configs);
    private sealed record Plan(NginxPlannedChange Change, Grant Grant, NginxInstance Instance,
        NginxDirectorySource Configs, NginxFileImage Original) : Inspection(Grant, Instance, Configs);

    private static async Task<Plan> EvaluateAsync(NginxNativeCommand command, string scope, CancellationToken ct)
    {
        var configs = new NginxDirectorySource([Root]);
        var issues = new HashSet<string>();
        var instances = await NginxNativeInventory.DiscoverAsync(configs, issues, ct);
        if (instances.Length != 1 || issues.Count != 0) throw new InvalidOperationException();
        var instance = instances[0];
        var key = Convert.FromHexString(scope);
        var writer = new NginxSiteWriter(key, TimeProvider.System);
        if (writer.InstanceRef(instance) != command.InstanceRef) throw new InvalidOperationException();
        var graph = await new NginxConfigurationReader(configs, TimeProvider.System)
            .ReadGraphAsync(instance.Stamp, Entry, ct);
        var intent = command.Intent!;
        if (graph.Revision == null || writer.Revision(instance, graph.Revision) != intent.ExpectedRevision)
            throw new InvalidOperationException();
        var kind = NginxStaticSitePolicy.EditFor(intent);
        var grant = Authorize(instance, graph, kind, ct);
        var row = writer.Project(instance, graph, ct).Items[1];
        Require(intent.SiteRef == row.SiteRef && intent.Changes!.All(patch => patch.Kind switch
        {
            SiteFieldKind.ServerName => patch.FieldRef == row.Names.Single().FieldRef && patch.Name == grant.Next.Host,
            SiteFieldKind.Certificate => patch.FieldRef == writer.CertificateRef(row.SiteRef, grant.Stamp)
                && patch.CertificateSlot == grant.Next.Slot,
            SiteFieldKind.ListenPort => patch.FieldRef == row.Listeners.Single().FieldRef && patch.Port == grant.Next.Port,
            _ => false
        }));
        var summary = ObservationSummary.Create(DateTimeOffset.UtcNow, [new("nginx.instances", ObservationSourceStatus.Succeeded, [])]);
        var coverage = NginxFileCoverage.Build(new(summary, instances), new Dictionary<string, NginxGraph>
            { [instance.Stamp] = graph }, instance, ct) ?? throw new InvalidOperationException();
        var running = instance.ProcessState == WebServerProcessState.Running;
        var edit = new NginxEditGrant(grant.Stamp, coverage, running, running ? grant.Checks : [],
            new Dictionary<string, NginxDirectoryBinding>(), _ => false, _ => false)
        {
            AuthorizedAddress = grant.Policy.ListenAddress,
            VerifiedTlsRevision = grant.Policy.Tls != null ? graph.Revision : null,
            Certificate = kind == NginxStaticEdit.Certificate &&
                grant.Current.Pair(grant.Policy) is { } before && grant.Next.Pair(grant.Policy) is { } after
                ? new(row.SiteRef, grant.Current.Slot!, grant.Next.Slot!, TlsDirectory + before.Chain,
                    TlsDirectory + before.Key, TlsDirectory + after.Chain, TlsDirectory + after.Key) : null
        };
        var plan = await new NginxPlanBuilder(writer, TimeProvider.System,
            HMACSHA256.HashData(key, "nginx.site.review.v1"u8))
            .PlanAsync(instance, configs, edit, intent, command.ReviewId, ct);
        var original = await configs.CaptureAsync(plan.Patch.Origin.Path, ct);
        Require(original.Security is { Owner: "0", Group: "0", Access: "", Attributes: 0x1a4 or 0x1a0 }
            && original.Identity == plan.Patch.Origin.Identity && original.Bytes.Length <= 1024 * 1024
            && original.Bytes.AsSpan().SequenceEqual(plan.Patch.Origin.Syntax.Source.Span));
        return new(plan, grant, instance, configs, original);
    }
}
