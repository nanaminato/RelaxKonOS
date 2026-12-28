using System.Management;
using System.Globalization;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.WebServer.Native;

namespace RelaxKonOS.PrivilegedHelper;

internal static partial class NginxNativeInventory
{
    internal sealed record WindowsCandidate(NginxInstance Instance, NginxDirectorySource Configs)
    {
        internal uint? IndependentMaster { get; init; }
    }

    [SupportedOSPlatform("windows")]
    private static async Task<NginxNativeSample> ObserveWindowsAsync(byte[] key, WindowsManagedRuntimePolicy? policy, CancellationToken ct)
    {
        if (policy == null) return Result(ObservationSourceStatus.Failed, ["nginx.inventory_unavailable"]);
        var issues = new HashSet<string>(StringComparer.Ordinal);
        var before = await WindowsCandidatesAsync(policy, issues, ct);
        if (before.Count == 0)
            return Result(issues.Count > 0 ? ObservationSourceStatus.Failed : ObservationSourceStatus.Succeeded, issues);

        // Each installation owns a separate conf tree. Never combine roots for includes.
        var graphs = new Dictionary<string, NginxGraph>();
        foreach (var (instance, configs) in before)
        {
            var reader = new NginxConfigurationReader(configs, TimeProvider.System);
            graphs.Add(instance.Stamp, await reader.ReadGraphAsync(instance.Stamp, instance.Entry, ct));
        }
        var after = await WindowsCandidatesAsync(policy, issues, ct);
        if (!before.Select(x => x.Instance.Stamp).SequenceEqual(after.Select(x => x.Instance.Stamp)))
            return Result(ObservationSourceStatus.Failed, ["nginx.changed"]);
        var sample = Project(key, issues, before.Select(x => x.Instance).ToArray(), graphs, ct);
        if (!policy.NativeNginxPublication || before.Count != 1 || issues.Count != 0) return sample;
        var id = sample.Instances.Items.Single().InstanceRef;
        var projection = await NginxWindowsPublication.OfferAsync(before[0], graphs[before[0].Instance.Stamp],
            policy, sample.Sites[id], new NginxSiteWriter(key, TimeProvider.System), ct);
        return sample with { Sites = new Dictionary<string, WebServerSiteObservation> { [id] = projection } };
    }

    [SupportedOSPlatform("windows")]
    internal static async Task<List<WindowsCandidate>> WindowsCandidatesAsync(WindowsManagedRuntimePolicy policy,
        HashSet<string> issues, CancellationToken ct)
    {
        var roots = new[] { Path.TrimEndingDirectorySeparator(policy.NginxRoot),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nginx"), @"C:\nginx" };
        var result = new List<WindowsCandidate>();
        var scm = NginxWindowsService.Read("nginx", null, null, ct);
        var masters = new Dictionary<uint, string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                try { _ = File.GetAttributes(root); }
                catch (FileNotFoundException) { continue; }
                catch (DirectoryNotFoundException) { continue; }
                var binary = Path.Combine(root, "nginx.exe");
                var managed = root == roots[0];
                var installation = new NginxDirectorySource([root]);
                WindowsManagedRuntimeHost.RequireProtectedPath(root, directory: true);
                var stamp = installation.Identify(binary);
                WindowsManagedRuntimeHost.RequireProtectedPath(binary, directory: false);
                var conf = Path.Combine(root, "conf");
                var configs = new NginxDirectorySource([conf]);
                WindowsManagedRuntimeHost.RequireProtectedPath(conf, directory: true);
                var launches = new List<NginxLaunch>();
                uint? independent = null;
                if (scm != null && scm.Executable.Equals(binary, StringComparison.OrdinalIgnoreCase))
                {
                    launches.Add(scm);
                    var (runtime, process) = NginxWindowsMaster.Observe("nginx", scm, ct);
                    launches.Add(runtime);
                    if (process != 0) masters.Add(process, binary);
                }
                else
                {
                    var entry = Path.Combine(conf, "nginx.conf");
                    if (managed)
                    {
                        var marker = await installation.ReadAsync(Path.Combine(root, ".relaxkonos-managed"), 1024, ct);
                        if (!marker.Bytes.Span.SequenceEqual(Encoding.UTF8.GetBytes(WindowsManagedRuntimeHost.ManagedMarker)) ||
                            !await WindowsManagedRuntimeHost.VerifyIntegrityAsync(root, "nginx.exe"))
                            throw new UnauthorizedAccessException();
                        launches.Add(new(NginxEvidenceKind.ManagedLayout, "layout:" + stamp, marker.PathStamp,
                            binary, root, root, entry, []));
                    }
                    var pidPath = Path.Combine(root, "logs", "nginx.pid");
                    try
                    {
                        var pidFile = await installation.ReadAsync(pidPath, 32, ct);
                        WindowsManagedRuntimeHost.RequireProtectedPath(Path.GetDirectoryName(pidPath)!, directory: true);
                        WindowsManagedRuntimeHost.RequireProtectedPath(pidPath, directory: false);
                        var origin = managed ? "layout:" + stamp : "native:" + stamp;
                        launches.Add(ObserveMaster(binary, root, entry, origin, pidFile, ct, out var master));
                        masters.Add(master, binary);
                        if (!managed) independent = master;
                    }
                    catch (Exception e) when (Unavailable(e) && !ct.IsCancellationRequested)
                    {
                        if (!managed || File.Exists(pidPath)) issues.Add("nginx.process_unverified");
                    }
                }

                var resolved = NginxLaunchResolver.Resolve(Environment.MachineName, launches, installation.Identify,
                    configs.Identify, issues, ct);
                if (installation.Identify(binary) != stamp) throw new InvalidDataException();
                foreach (var instance in resolved) result.Add(new(instance, configs) { IndependentMaster = independent });
                if (resolved.Count > 0) seen.Add(binary);
            }
            catch (Exception e) when (!ct.IsCancellationRequested && Unavailable(e))
            {
                issues.Add(e is UnauthorizedAccessException ? "nginx.launch_denied" : "nginx.launch_unresolved");
            }
        }
        if (scm != null && !seen.Contains(scm.Executable)) issues.Add("nginx.launch_unresolved");
        CheckProcessCoverage(masters, issues, ct);
        return result;
    }

    // A second, unmatched master from the same executable is a gap too. Process
    // paths are comparison evidence only and never become new directory grants.
    [SupportedOSPlatform("windows")]
    private static void CheckProcessCoverage(Dictionary<uint, string> masters, HashSet<string> issues, CancellationToken ct)
    {
        try
        {
            using var search = new ManagementObjectSearcher(new ManagementScope(@"root\cimv2"),
                new ObjectQuery("SELECT ProcessId,ParentProcessId,ExecutablePath FROM Win32_Process WHERE Name='nginx.exe'"),
                new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(2), Rewindable = false });
            using var rows = search.Get();
            var found = new HashSet<uint>();
            foreach (ManagementBaseObject row in rows)
            {
                using (row)
                {
                    ct.ThrowIfCancellationRequested();
                    if (row["ProcessId"] is not uint id || row["ParentProcessId"] is not uint parent ||
                        row["ExecutablePath"] is not string path ||
                        !(masters.TryGetValue(id, out var expected) || masters.TryGetValue(parent, out expected)) ||
                        !path.Equals(expected, StringComparison.OrdinalIgnoreCase))
                        issues.Add("nginx.process_unverified");
                    else if (masters.ContainsKey(id)) found.Add(id);
                }
            }
            if (found.Count != masters.Count) issues.Add("nginx.process_unverified");
        }
        catch (Exception error) when (error is ManagementException or System.Runtime.InteropServices.COMException)
        {
            throw new IOException("nginx.process_unverified", error);
        }
    }

    [SupportedOSPlatform("windows")]
    private static NginxLaunch ObserveMaster(string binary, string root, string entry, string origin, NginxFile pidFile,
        CancellationToken ct, out uint pid)
    {
        if (!uint.TryParse(Encoding.ASCII.GetString(pidFile.Bytes.Span).TrimEnd('\r', '\n'), NumberStyles.None,
            CultureInfo.InvariantCulture, out pid)) throw new InvalidDataException();
        var image = NginxWindowsMaster.ReadImage(pid, binary, ct);
        var args = NginxServiceArguments.Windows(image.Command);
        if (!args.Executable.Equals(binary, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
        var generation = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { image, pidFile.PathStamp })));
        var launch = new NginxLaunch(NginxEvidenceKind.MasterProcess, origin, generation, binary, null, null, null, args.Arguments);
        var (prefix, config, _, _) = NginxLaunchResolver.ResolveOptions(launch, ct);
        if (prefix != root || config != entry) throw new InvalidDataException();
        return launch;
    }
}
