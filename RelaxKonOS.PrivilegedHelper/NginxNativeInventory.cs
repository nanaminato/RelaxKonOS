using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.WebServer.Native;

namespace RelaxKonOS.PrivilegedHelper;

// One fixed service and config tree. No caller-supplied path, executable or account.
internal static partial class NginxNativeInventory
{
    private const string Unit = "nginx.service";
    private const string Binary = "/usr/sbin/nginx";
    private const string Entry = "/etc/nginx/nginx.conf";
    private const string Source = "nginx.instances";

    private static NginxNativeSample Result(ObservationSourceStatus status, IReadOnlyCollection<string> issues,
        IReadOnlyList<WebServerInstanceItem>? instances = null, Dictionary<string, WebServerSiteObservation>? sites = null)
    {
        var summary = ObservationSummary.Create(DateTimeOffset.UtcNow, [new(Source, status,
            issues.Select(code => new ObservationIssue(Source, code, true)).ToArray())]);
        return new(new(summary, instances ?? []), sites ?? []);
    }

    internal static async Task<NginxInstance[]> DiscoverAsync(NginxDirectorySource configs, HashSet<string> issues,
        CancellationToken ct)
    {
        var definition = await NginxSystemdUnit.ReadAsync(Unit,
            ["/etc/systemd/system", "/run/systemd/system", "/usr/local/lib/systemd/system", "/usr/lib/systemd/system"],
            "/usr/share/nginx", Entry, ct);
        if (definition == null)
        {
            if (File.Exists(Binary)) issues.Add("nginx.launch_unresolved");
            return [];
        }
        if (definition.Executable != Binary) throw new InvalidDataException();
        var binaries = new NginxDirectorySource(["/usr/sbin"]);
        var stamp = binaries.Identify(Binary);
        var launches = new List<NginxLaunch> { definition };
        try { launches.Add(await NginxLinuxMaster.ObserveAsync(Unit, definition, ct)); }
        catch (Exception e) when (!ct.IsCancellationRequested && Unavailable(e))
        {
            issues.Add("nginx.process_unverified");
        }
        if (binaries.Identify(Binary) != stamp) throw new InvalidDataException();
        return NginxLaunchResolver.Resolve(Environment.MachineName, launches, binaries.Identify,
            configs.Identify, issues, ct).ToArray();
    }

    internal static bool Unavailable(Exception e) => e is IOException or InvalidDataException or
        UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException or
        OperationCanceledException or System.ComponentModel.Win32Exception or EntryPointNotFoundException;

    private static async Task<NginxNativeSample> ObserveAsync(byte[] key, WindowsManagedRuntimePolicy? windows, CancellationToken ct)
    {
        if (OperatingSystem.IsWindows())
            return await ObserveWindowsAsync(key, windows, ct);
        if (!OperatingSystem.IsLinux())
            return Result(ObservationSourceStatus.Unsupported, ["nginx.platform_unsupported"]);
        var issues = new HashSet<string>(StringComparer.Ordinal);
        var configs = new NginxDirectorySource(["/etc/nginx"]);
        var before = await DiscoverAsync(configs, issues, ct);
        if (before.Length == 0)
            return Result(issues.Count > 0 ? ObservationSourceStatus.Failed : ObservationSourceStatus.Succeeded, issues);
        var reader = new NginxConfigurationReader(new NginxPackageSource(configs), TimeProvider.System);
        var graphs = new Dictionary<string, NginxGraph>();
        foreach (var target in before)
            graphs.Add(target.Stamp, await reader.ReadGraphAsync(target.Stamp, target.Entry, ct));
        var after = await DiscoverAsync(configs, issues, ct);
        if (!before.Select(i => (i.Stamp, i.Diverged)).SequenceEqual(after.Select(i => (i.Stamp, i.Diverged))))
            return Result(ObservationSourceStatus.Failed, ["nginx.changed"]);
        return Project(key, issues, before, graphs, ct);
    }

    private static NginxNativeSample Project(byte[] key, HashSet<string> issues, NginxInstance[] before,
        Dictionary<string, NginxGraph> graphs, CancellationToken ct)
    {
        var writer = new NginxSiteWriter(key, TimeProvider.System);
        var sites = new Dictionary<string, WebServerSiteObservation>();
        var items = new List<WebServerInstanceItem>();
        foreach (var instance in before)
        {
            var id = writer.InstanceRef(instance);
            var graph = graphs[instance.Stamp];
            if (issues.Count != 0)
                graph = graph with
                {
                    Issues = [.. graph.Issues, "nginx.instance_incomplete"], Revision = null,
                    Outcome = graph.Outcome == ObservationOutcome.Complete ? ObservationOutcome.Partial : graph.Outcome
                };
            var projection = writer.Project(instance, graph, ct);
            if (OperatingSystem.IsLinux() && before.Length == 1 && projection.Revision != null)
                projection = NginxNativePublication.Offer(instance, graph, projection, writer, ct);
            sites.Add(id, projection);
            items.Add(new(id, instance.Evidence.Select(e => e.Kind.ToString()).Distinct().ToArray(),
                instance.Diverged, instance.ProcessState,
                [new("read", ActionAvailability.Allowed, null),
                    new("configure", ActionAvailability.Denied, "nginx.review_required"),
                    new("reload", ActionAvailability.Denied, "nginx.control_unverified")]));
        }
        return Result(ObservationSourceStatus.Succeeded, issues, items, sites);
    }

    internal static async Task<PrivilegedOperationResult> ReadAsync(PrivilegedOperationRequest request, WindowsManagedRuntimePolicy? windows)
    {
        if (request != new PrivilegedOperationRequest(PrivilegedOperationKind.NginxObserveSites,
                OperationId: request.OperationId, Correlation: request.Correlation, NginxScope: request.NginxScope)
            || request.OperationId is not Guid id || id == Guid.Empty || request.Correlation?.IsValid() != true
            || request.Correlation.OperationId != id || request.Correlation.Action != "privileged.operation"
            || request.NginxScope is not { Length: 64 } scope || !scope.All(char.IsAsciiHexDigitLower))
            return new(false, 64, ProblemCode: PrivilegedProblemCode.InvalidRequest);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        try
        {
            var sample = await ObserveAsync(Convert.FromHexString(scope), windows, timeout.Token);
            sample.OnDeserialized();
            return new(true, NginxInventory: sample);
        }
        catch (Exception e) when (Unavailable(e) || e is System.Text.Json.JsonException)
        {
            return new(true, NginxInventory: Result(ObservationSourceStatus.Failed, ["nginx.inventory_unavailable"]));
        }
    }
}
