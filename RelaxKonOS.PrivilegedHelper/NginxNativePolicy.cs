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

    private sealed record Policy(string Target, string Control, int Port, string First, string Second,
        string DefaultHost, string Path, string SiteSha256, string ControlSha256);
    private sealed record Grant(Policy Policy, string Stamp, string Current, string Next, NginxRouteCheck[] Checks,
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

    // A local administrator selects a dedicated pair of static, loopback-only virtual hosts.
    // Neither an HTTP field nor an include can introduce a file, network destination or probe.
    private static Grant Authorize(NginxInstance instance, NginxGraph graph, CancellationToken ct)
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
            && policy.Port is >= 1024 and <= 65535 && policy.Path != null
            && policy.First != null && policy.Second != null && policy.DefaultHost != null
            && new[] { policy.First, policy.Second, policy.DefaultHost }.Distinct().Count() == 3
            && IsDigest(policy.SiteSha256) && IsDigest(policy.ControlSha256));
        var target = Root + "/conf.d/" + policy.Target;
        var control = Root + "/conf.d/" + policy.Control;
        Require(graph.Edges is [{ Pattern: Root + "/conf.d/*.conf", InHttp: true } edge]
            && edge.Matches.SequenceEqual([control, target]) && graph.FileIdentities.Count == 3);
        var projection = NginxSiteProjection.From(graph, ct);
        Require(projection.Sites.Count == 2 && projection.Outcome == ObservationOutcome.Complete);
        string Name(NginxHttpSite site, string expected)
        {
            Require(site.Block.Origin.Path == expected && site.Block.Origin.Syntax.Directives.Count == 1
                && site.ReadOnlyReasons.Count == 0 && site.Locations.Count == 0 && site.Roots.Count == 1
                && site.Names is [{ Directive.Arguments.Count: 1 }] && site.Listeners.Count == 1
                && site.Listeners[0].Directive.Arguments.Single().Value == $"127.0.0.1:{policy.Port}");
            return site.Names[0].Directive.Arguments[0].Value;
        }
        Require(Name(projection.Sites[0], control) == policy.DefaultHost);
        var current = Name(projection.Sites[1], target);
        Require(current == policy.First || current == policy.Second);
        var next = current == policy.First ? policy.Second : policy.First;
        var served = new NginxRouteMarker(200, policy.SiteSha256, null);
        var fallback = new NginxRouteMarker(200, policy.ControlSha256, null);
        NginxRouteCheck[] checks = [
            new(current, policy.Port, policy.Path, false, false, served, fallback),
            new(next, policy.Port, policy.Path, false, false, fallback, served),
            new(policy.DefaultHost, policy.Port, policy.Path, false, true, fallback, fallback)
        ];
        Require(NginxRouteChecks.Valid(checks));
        var inputs = new[] { Entry, control, target, Binary }.ToDictionary(p => p, p => Stamp(p, ct));
        return new(policy, Digest(new { info.Stamp, Policy = Hash(bytes), inputs }), current, next, checks, inputs);
    }

    internal static WebServerSiteObservation Offer(NginxInstance instance, NginxGraph graph,
        WebServerSiteObservation observation, CancellationToken ct)
    {
        try
        {
            _ = Authorize(instance, graph, ct);
            var rows = observation.Items.ToArray();
            if (rows.Length != 2) return observation;
            rows[1] = rows[1] with { Actions = [.. rows[1].Actions, new("previewName", ActionAvailability.Allowed, null)] };
            return observation with { Items = rows };
        }
        catch (Exception e) when (NginxNativeInventory.Unavailable(e) || e is JsonException)
        { return observation; }
    }

    private sealed record Plan(NginxPlannedChange Change, Grant Grant, NginxInstance Instance,
        NginxDirectorySource Configs, NginxFileImage Original);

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
        var grant = Authorize(instance, graph, ct);
        var row = writer.Project(instance, graph, ct).Items[1];
        Require(intent.Kind == SiteChangeKind.Update && intent.SiteRef == row.SiteRef
            && intent.Changes is [{ Kind: SiteFieldKind.ServerName } patch]
            && patch.FieldRef == row.Names.Single().FieldRef && patch.Name == grant.Next);
        var summary = ObservationSummary.Create(DateTimeOffset.UtcNow, [new("nginx.instances", ObservationSourceStatus.Succeeded, [])]);
        var coverage = NginxFileCoverage.Build(new(summary, instances), new Dictionary<string, NginxGraph>
            { [instance.Stamp] = graph }, instance, ct) ?? throw new InvalidOperationException();
        var running = instance.ProcessState == WebServerProcessState.Running;
        var edit = new NginxEditGrant(grant.Stamp, coverage, running, running ? grant.Checks : [],
            new Dictionary<string, NginxDirectoryBinding>(), _ => false, _ => false);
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
