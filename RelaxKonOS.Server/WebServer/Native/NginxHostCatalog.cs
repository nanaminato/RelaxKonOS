using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.UserExecution;

namespace RelaxKonOS.Server.WebServer.Native;

// This list is produced by host policy. An executable hint alone is not permission to read
// a sibling configuration, and a service argument cannot add an authorized directory.
internal sealed record NginxInstallGrant(string Executable, string ConfigDirectory, string? Prefix, string? Entry,
    string? Service, IReadOnlyList<string> UnitRoots, bool ManagedLayout);

internal sealed class NginxHostCatalog(IReadOnlyList<NginxInstallGrant> grants) : INginxLaunchCatalog
{
    internal static NginxHostCatalog ForHost(NginxManagedOptions options)
    {
        var root = NginxManagedPaths.Root(options);
        if (OperatingSystem.IsWindows())
        {
            var windows = new[] { root, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nginx"),
                @"C:\nginx" }.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            return new(windows.Select((location, index) => new NginxInstallGrant(
                Path.Combine(location, "nginx.exe"), Path.Combine(location, "conf"),
                index == 0 ? location : null, index == 0 ? Path.Combine(location, "conf", "nginx.conf") : null,
                "nginx", [], index == 0)).ToArray());
        }
        if (!OperatingSystem.IsLinux()) return new([]);
        return new([new("/usr/sbin/nginx", "/etc/nginx", null, "/etc/nginx/nginx.conf", "nginx.service",
            ["/etc/systemd/system", "/run/systemd/system", "/usr/local/lib/systemd/system", "/usr/lib/systemd/system"], false)]);
    }

    public async Task<NginxProbePlan> ReadAsync(ObservationScope scope, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (scope.Policy != ObservationPolicy.Nginx || scope.SessionId == null || scope.Execution == null
            || scope.Execution.RelaxKonOsUserId != scope.SubjectId || !ServerProcessIdentity.Matches(scope.Execution.Identity))
            throw new UnauthorizedAccessException();
        var binaries = new HashSet<string>(StringComparer.Ordinal);
        var configs = new HashSet<string>(StringComparer.Ordinal);
        var launches = new List<NginxLaunch>();
        var issues = new HashSet<string>(StringComparer.Ordinal);
        if (grants.Count == 0) issues.Add("nginx.no_inventory");
        foreach (var grant in grants)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                try { _ = File.GetAttributes(grant.Executable); }
                catch (FileNotFoundException) { continue; }
                catch (DirectoryNotFoundException) { continue; }
                var bin = Path.GetDirectoryName(grant.Executable) ?? throw new InvalidDataException();
                var executable = new NginxDirectorySource([bin]).Identify(grant.Executable);
                var configsSource = new NginxDirectorySource([grant.ConfigDirectory]);
                NginxLaunch? launch = null;
                if (grant.Service != null)
                {
                    if (OperatingSystem.IsWindows())
                        launch = NginxWindowsService.Read(grant.Service, grant.Prefix, grant.Entry, ct);
                    else if (OperatingSystem.IsLinux())
                        launch = await NginxSystemdUnit.ReadAsync(grant.Service, grant.UnitRoots, grant.Prefix, grant.Entry, ct);
                }
                if (launch != null && !string.Equals(launch.Executable, grant.Executable,
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                {
                    issues.Add("nginx.unverified_program");
                    launch = null;
                }
                if (launch == null && grant.ManagedLayout && grant.Entry != null && grant.Prefix != null)
                {
                    var installation = new NginxDirectorySource([bin]);
                    var marker = await installation.ReadAsync(Path.Combine(bin, NginxManagedPaths.MarkerName), 1024, ct);
                    if (!marker.Bytes.Span.SequenceEqual(System.Text.Encoding.UTF8.GetBytes(NginxManagedPaths.MarkerContent)))
                        throw new InvalidDataException();
                    launch = new(NginxEvidenceKind.ManagedLayout, "layout:" + executable, marker.PathStamp,
                        grant.Executable, grant.Prefix, grant.Prefix, grant.Entry, []);
                }
                if (launch == null)
                {
                    issues.Add("nginx.launch_unresolved");
                    continue;
                }
                var verified = NginxLaunchResolver.Resolve(scope.HostId, [launch],
                    new NginxDirectorySource([bin]).Identify, configsSource.Identify, issues, ct);
                if (verified.Count == 0) continue;
                binaries.Add(bin);
                configs.Add(grant.ConfigDirectory);
                launches.Add(launch);
                if (launch.Kind == NginxEvidenceKind.Service && grant.Service != null)
                {
                    try
                    {
                        var runtime = OperatingSystem.IsWindows()
                            ? NginxWindowsMaster.Observe(grant.Service, launch, ct).Launch
                            : await NginxLinuxMaster.ObserveAsync(grant.Service, launch, ct);
                        if (new NginxDirectorySource([bin]).Identify(grant.Executable) != executable)
                            throw new InvalidDataException();
                        launches.Add(runtime);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        issues.Add("nginx.process_timeout");
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException
                        or InvalidDataException or ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception)
                    {
                        ct.ThrowIfCancellationRequested();
                        issues.Add(error is UnauthorizedAccessException ? "nginx.process_denied" : "nginx.process_unverified");
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException
                or ArgumentException or NotSupportedException or System.Security.SecurityException)
            {
                ct.ThrowIfCancellationRequested();
                issues.Add(e is UnauthorizedAccessException ? "nginx.launch_denied" : "nginx.launch_unresolved");
            }
        }
        return new(binaries.ToArray(), configs.ToArray(), launches, issues.ToArray());
    }
}
