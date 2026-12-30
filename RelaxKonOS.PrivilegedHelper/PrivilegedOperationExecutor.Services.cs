using RelaxKonOS.Server.WebServer;
using System.Text;
using System.Text.Json;
using SambaServiceEntry = RelaxKonOS.Server.FileServices.SambaServiceEntry;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

public static partial class PrivilegedOperationExecutor
{
    static async Task<PrivilegedOperationResult> ApplyNativeServiceActionAsync(string? serviceId, PrivilegedServiceAction? action, IReadOnlyList<string> allowedServiceIds)
    {
        var iisStop = OperatingSystem.IsWindows() && action == PrivilegedServiceAction.Stop
                                                  && string.Equals(serviceId, RelaxKonOS.Protocol.ProcessGuardian.NativeServiceTargets.IisWebPublishing, StringComparison.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(serviceId) || action is null || !IsServiceId(serviceId)
            || (!allowedServiceIds.Contains(serviceId, StringComparer.OrdinalIgnoreCase) && !iisStop))
            return Fail(64, PrivilegedProblemCode.ResourceNotAllowed, "service action is not allowed");
        if (OperatingSystem.IsWindows()) return await WindowsNativeServiceActions.ApplyAsync(serviceId, action.Value);
        if (serviceId.Equals(LinuxMihomoArchiveHost.Unit, StringComparison.OrdinalIgnoreCase)
            || serviceId.Equals("relaxkonos-mihomo", StringComparison.OrdinalIgnoreCase))
            return Fail(64, PrivilegedProblemCode.ResourceNotAllowed, "Mihomo requires its runtime service operation");
        var command = action.Value switch
        {
            PrivilegedServiceAction.Start => "start",
            PrivilegedServiceAction.Stop => "stop",
            PrivilegedServiceAction.Restart => "restart",
            _ => throw new ArgumentOutOfRangeException(nameof(action)),
        };
        const string fileName = "/usr/bin/systemctl";
        var arguments = new[] { command, serviceId };
        using var process = new System.Diagnostics.Process
        {
            StartInfo = new System.Diagnostics.ProcessStartInfo(fileName)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            },
        };
        TrustedProcessEnvironment.Apply(process.StartInfo);
        foreach (var argument in arguments) process.StartInfo.ArgumentList.Add(argument);
        if (!process.Start()) return Fail(69, PrivilegedProblemCode.HelperUnavailable, "service manager could not start");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await process.WaitForExitAsync(timeout.Token);
        return process.ExitCode == 0 ? new PrivilegedOperationResult(true) : Fail(1, PrivilegedProblemCode.InternalError, "service action failed");
    }

    static bool IsServiceId(string serviceId) => serviceId.Length is > 0 and <= 256
                                                 && serviceId.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-' or '@');

    static async Task<PrivilegedOperationResult> ApplyNginxSystemServiceActionAsync(NginxSystemServiceAction? action)
    {
        if (!OperatingSystem.IsLinux() || action is null) return Fail(64, PrivilegedProblemCode.UnsupportedOperation, "nginx system service operation is unavailable");
        var arguments = action.Value switch
        {
            NginxSystemServiceAction.Reload => new[] { "reload", "nginx.service" },
            NginxSystemServiceAction.Enable => new[] { "enable", "nginx.service" },
            NginxSystemServiceAction.Disable => new[] { "disable", "nginx.service" },
            NginxSystemServiceAction.EnableAndStart => new[] { "enable", "--now", "nginx.service" },
            NginxSystemServiceAction.DisableAndStop => new[] { "disable", "--now", "nginx.service" },
            _ => null,
        };
        if (arguments is null) return Fail(65, PrivilegedProblemCode.InvalidRequest, "This Nginx action requires a tracked lifecycle operation");
        await NginxServiceGate.WaitAsync();
        try { return await RunFixedCommandAsync("/usr/bin/systemctl", arguments, TimeSpan.FromSeconds(30), "nginx service operation failed"); }
        finally { NginxServiceGate.Release(); }
    }

    static async Task<PrivilegedOperationResult> ApplyProxyMihomoServiceActionAsync(ProxyMihomoServiceAction? action)
    {
        if (OperatingSystem.IsWindows()) return await WindowsMihomoServiceManager.ApplyAsync(action);
        if (!OperatingSystem.IsLinux() || action is null) return Fail(64, PrivilegedProblemCode.UnsupportedOperation, "proxy system service operation is unavailable");
        var arguments = action.Value switch
        {
            ProxyMihomoServiceAction.DaemonReload => new[] { "daemon-reload" },
            ProxyMihomoServiceAction.Enable => new[] { "enable", "relaxkonos-mihomo.service" },
            ProxyMihomoServiceAction.Disable => new[] { "disable", "relaxkonos-mihomo.service" },
            ProxyMihomoServiceAction.Start => new[] { "start", "relaxkonos-mihomo.service" },
            ProxyMihomoServiceAction.Stop => new[] { "stop", "relaxkonos-mihomo.service" },
            ProxyMihomoServiceAction.Restart => new[] { "restart", "relaxkonos-mihomo.service" },
            ProxyMihomoServiceAction.TryRestart => new[] { "try-restart", "relaxkonos-mihomo.service" },
            _ => throw new ArgumentOutOfRangeException(nameof(action)),
        };
        return await MihomoRuntimeLifecycle.Create().RunDirectServiceAsync(() =>
            RunFixedCommandAsync("/usr/bin/systemctl", arguments, Timeout.InfiniteTimeSpan, "proxy service operation failed"));
    }

    static async Task<PrivilegedOperationResult> InstallProxyMihomoSystemServiceAsync()
    {
        if (OperatingSystem.IsWindows()) return await WindowsMihomoServiceManager.InstallAsync();
        if (!OperatingSystem.IsLinux()) return Fail(64, PrivilegedProblemCode.UnsupportedOperation, "proxy system service operation is unavailable");
        return await MihomoRuntimeLifecycle.Create().RunDirectServiceAsync(async () =>
        {
            var staging = LinuxMihomoArchiveHost.UnitPath + ".new";
            await File.WriteAllTextAsync(staging, LinuxMihomoArchiveHost.DirectUnit);
            File.Move(staging, LinuxMihomoArchiveHost.UnitPath, overwrite: true);
            return new PrivilegedOperationResult(true);
        });
    }

    static async Task<PrivilegedOperationResult> RemoveProxyMihomoSystemServiceAsync()
    {
        if (OperatingSystem.IsWindows()) return await WindowsMihomoServiceManager.RemoveAsync();
        if (!OperatingSystem.IsLinux()) return Fail(64, PrivilegedProblemCode.UnsupportedOperation, "proxy system service operation is unavailable");
        return await MihomoRuntimeLifecycle.Create().RunDirectServiceAsync(() =>
        {
            File.Delete(LinuxMihomoArchiveHost.UnitPath);
            return Task.FromResult(new PrivilegedOperationResult(true));
        });
    }

    static async Task<PrivilegedOperationResult> InstallNginxPackageAsync(string? version)
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/apt-get")) return Fail(64, PrivilegedProblemCode.UnsupportedOperation, "nginx package operation is unavailable");
        if (!string.IsNullOrWhiteSpace(version) && !System.Text.RegularExpressions.Regex.IsMatch(version, "^[0-9][0-9A-Za-z.+:~\\-]{0,127}$"))
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "invalid nginx package version");
        var update = await RunAptAsync( ["update"], TimeSpan.FromMinutes(10), "nginx package update failed");
        if (!update.Success) return update;
        var package = string.IsNullOrWhiteSpace(version) ? "nginx" : "nginx=" + version.Trim();
        return await RunAptAsync( ["install", "--yes", "--no-install-recommends", package, "acl"], TimeSpan.FromMinutes(10), "nginx package install failed");
    }

    static async Task<PrivilegedOperationResult> UninstallNginxPackageAsync(bool managedStorage)
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/apt-get"))
            return Fail(64, PrivilegedProblemCode.UnsupportedOperation, "nginx package operation is unavailable");
        Task<PrivilegedOperationResult> Remove() => RunFixedCommandAsync("/usr/bin/dpkg", ["--remove", "nginx"],
            TimeSpan.FromMinutes(10), "nginx package uninstall failed");
        return await WithNginxInventoryAsync(managedStorage, Remove);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    private static async Task<PrivilegedOperationResult> WithNginxInventoryAsync(bool managedStorage,
        Func<Task<PrivilegedOperationResult>> remove)
    {
        if (!managedStorage || !LinuxNginxRetention.HasProof(LinuxNginxRetention.Platform)) return await remove();
        try
        {
            var storage = new LinuxNginxRetention(LinuxNginxRetention.Platform);
            return await storage.RemovePackageAsync(remove, LinuxNginxRetention.BinaryPresent);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return Fail(65, PrivilegedProblemCode.Conflict, "Nginx retention inventory unverified");
        }
    }

    /// <summary>
    /// Read-only. Asks the host package manager which Nginx package it would install and which exact
    /// artifacts that transaction would fetch, so a caller can freeze that identity. No index update,
    /// no download, no install, and no source is added or changed.
    /// </summary>
    static Task<PrivilegedOperationResult> TestNginxConfigurationAsync() => !OperatingSystem.IsLinux() || !File.Exists("/usr/sbin/nginx")
        ? Task.FromResult(Fail(64, PrivilegedProblemCode.UnsupportedOperation, "nginx configuration test is unavailable"))
        : RunFixedCommandWithOutputAsync("/usr/sbin/nginx", ["-t"], "nginx configuration test failed");

    static async Task<PrivilegedOperationResult> GetNginxRuntimeStatusAsync()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/systemctl"))
            return Fail(64, PrivilegedProblemCode.UnsupportedOperation, "nginx runtime status is unavailable");

        // A manually started system Nginx may not be known to systemd, while the default PID file
        // still identifies the running master process. Check both fixed, system-owned sources.
        var service = await RunFixedCommandAsync("/usr/bin/systemctl", ["is-active", "--quiet", "nginx.service"],
            TimeSpan.FromSeconds(10), "nginx service is inactive");
        if (service.Success) return new PrivilegedOperationResult(true, NginxRunning: true);

        try
        {
            const string pidPath = "/run/nginx.pid";
            if (!File.Exists(pidPath) || !int.TryParse(File.ReadAllText(pidPath).Trim(), out var pid) || pid <= 0)
                return new PrivilegedOperationResult(true, NginxRunning: false);
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            return new PrivilegedOperationResult(true, NginxRunning: !process.HasExited
                                                                     && (string.Equals(process.ProcessName, "nginx", StringComparison.OrdinalIgnoreCase)
                                                                         || process.ProcessName.StartsWith("nginx:", StringComparison.OrdinalIgnoreCase)));
        }
        catch (ArgumentException) { return new PrivilegedOperationResult(true, NginxRunning: false); }
        catch (InvalidOperationException) { return new PrivilegedOperationResult(true, NginxRunning: false); }
        catch (System.ComponentModel.Win32Exception) { return new PrivilegedOperationResult(true, NginxRunning: false); }
        catch (IOException) { return new PrivilegedOperationResult(true, NginxRunning: false); }
        catch (UnauthorizedAccessException) { return new PrivilegedOperationResult(true, NginxRunning: false); }
    }

    static async Task<PrivilegedOperationResult> WriteNginxManagedFileAsync(string? path, string? contentBase64)
    {
        var destination = ValidateNginxManagedFile(path);
        var content = DecodeContent(contentBase64);
        var directory = Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(directory);
        EnsureNginxCanTraverseStaticSiteRoot(destination);
        var temporary = Path.Combine(directory, ".relaxkonos-write-" + Guid.NewGuid().ToString("N"));
        try
        {
            await File.WriteAllBytesAsync(temporary, content);
            File.Move(temporary, destination, overwrite: true);
            return new PrivilegedOperationResult(true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    static void EnsureNginxCanTraverseStaticSiteRoot(string destination)
    {
        const string staticSitesRoot = "/var/lib/relaxkonos/webserver/nginx/sites";
        if (!OperatingSystem.IsLinux() || !IsWithin(destination, staticSitesRoot)) return;

        // Keep the RelaxKonOS data root non-listable, but allow the unprivileged Nginx worker to
        // traverse it to the public static-site subtree.  Without this bit Nginx reports its
        // otherwise readable index.html as a 404/permission failure.
        const string dataRoot = "/var/lib/relaxkonos";
        var current = File.GetUnixFileMode(dataRoot);
        File.SetUnixFileMode(dataRoot, current | UnixFileMode.OtherExecute);
    }

    static PrivilegedOperationResult MoveNginxManagedFile(string? sourcePath, string? destinationPath, bool overwrite)
    {
        var source = ValidateNginxManagedFile(sourcePath);
        var destination = ValidateNginxManagedFile(destinationPath);
        if (!File.Exists(source)) throw new FileNotFoundException();
        File.Move(source, destination, overwrite);
        return new PrivilegedOperationResult(true);
    }

    static PrivilegedOperationResult DeleteNginxManagedFile(string? path)
    {
        var canonical = ValidateNginxManagedFile(path);
        if (!File.Exists(canonical)) throw new FileNotFoundException();
        File.Delete(canonical);
        return new PrivilegedOperationResult(true);
    }

    /// <summary>Grants the configured Nginx worker read access and the Server ancestor traversal
    /// for an explicitly selected public directory. It never changes ownership or grants write access.</summary>
    static async Task<PrivilegedOperationResult> GrantNginxStaticSiteReadAccessAsync(string? path)
    {
        if (!OperatingSystem.IsLinux())
            return Fail(64, PrivilegedProblemCode.UnsupportedOperation, "Nginx static-site ACL support is unavailable");
        if (!File.Exists("/usr/bin/setfacl"))
            return Fail(64, PrivilegedProblemCode.DependencyMissing, "Nginx static-site ACL support requires the acl package");
        var directory = ValidateNginxStaticSiteDirectory(path);
        var worker = ResolveNginxWorkerUser();
        if (worker is null) return Fail(64, PrivilegedProblemCode.InvalidRequest, "Nginx worker account could not be determined");
        var service = await RunFixedCommandWithOutputAsync("/usr/bin/systemctl",
            ["show", "relaxkonos-server.service", "--property=User", "--value"], "Server account could not be determined");
        if (!service.Success) return service;
        var serverUser = DecodeUtf8(service.OutputBase64)?.Trim();
        if (string.IsNullOrEmpty(serverUser)) serverUser = "root";
        if (!System.Text.RegularExpressions.Regex.IsMatch(serverUser, @"\A[a-z_][a-z0-9_-]{0,31}\z")
            || !File.ReadLines("/etc/passwd").Any(line => line.StartsWith(serverUser + ":", StringComparison.Ordinal)))
            return Fail(64, PrivilegedProblemCode.InvalidRequest, "Server account could not be determined");

        // An execute-only ACL on ancestors permits traversal without making their contents listable.
        var ancestor = Directory.GetParent(directory)?.FullName;
        while (!string.IsNullOrEmpty(ancestor) && ancestor != "/")
        {
            var traversalAcl = serverUser == "root" || serverUser == worker
                ? $"u:{worker}:--x" : $"u:{worker}:--x,u:{serverUser}:--x";
            var traversable = await RunFixedCommandAsync("/usr/bin/setfacl", ["-m", traversalAcl, ancestor],
                TimeSpan.FromSeconds(30), "could not grant Nginx directory traversal");
            if (!traversable.Success) return traversable;
            ancestor = Directory.GetParent(ancestor)?.FullName;
        }

        // X grants execute to directories, and only to regular files that were already executable.
        // Default ACLs keep new content readable without widening it to all local accounts.
        var readable = await RunFixedCommandAsync("/usr/bin/setfacl", ["-P", "-R", "-m", $"u:{worker}:rX", directory],
            TimeSpan.FromMinutes(2), "could not grant Nginx read access");
        if (!readable.Success) return readable;
        var directories = new[] { directory }.Concat(Directory.EnumerateDirectories(directory, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        })).Take(10_001).ToArray();
        if (directories.Length > 10_000) return Fail(64, PrivilegedProblemCode.ResourceNotAllowed, "static-site directory tree is too large for ACL grant");
        foreach (var childDirectory in directories)
        {
            var defaults = await RunFixedCommandAsync("/usr/bin/setfacl", ["-m", $"d:u:{worker}:rx", childDirectory],
                TimeSpan.FromSeconds(30), "could not set default Nginx read access");
            if (!defaults.Success) return defaults;
        }
        return new PrivilegedOperationResult(true);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    static PrivilegedOperationResult GrantWindowsNginxStaticSiteReadAccess(string? path, WindowsManagedRuntimePolicy? policy)
    {
        if (policy is null) return Fail(64, PrivilegedProblemCode.ResourceNotAllowed, "Windows Nginx runtime policy is unavailable");
        WindowsNginxStaticSiteAccess.Grant(path, policy);
        return new PrivilegedOperationResult(true);
    }

    static string ValidateNginxStaticSiteDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) throw new UnauthorizedAccessException();
        var canonical = Path.GetFullPath(path);
        if (canonical == "/" || IsWithin(canonical, "/etc") || IsWithin(canonical, "/proc") || IsWithin(canonical, "/sys")
            || IsWithin(canonical, "/dev") || IsWithin(canonical, "/run") || IsWithin(canonical, "/root")
            || !Directory.Exists(canonical)) throw new UnauthorizedAccessException();
        EnsureNoReparsePoints("/", canonical);
        return canonical;
    }

    static string? ResolveNginxWorkerUser()
    {
        const string configuration = "/etc/nginx/nginx.conf";
        if (!File.Exists(configuration)) return null;
        var match = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(configuration),
            @"^\s*user\s+(?<user>[a-z_][a-z0-9_-]{0,31})(?:\s+[a-z_][a-z0-9_-]{0,31})?\s*;",
            System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        if (!match.Success) return null;
        var user = match.Groups["user"].Value;
        return File.ReadLines("/etc/passwd").Any(line => line.StartsWith(user + ":", StringComparison.Ordinal)) ? user : null;
    }

    static string ValidateNginxManagedFile(string? path)
    {
        if (!OperatingSystem.IsLinux() || string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new UnauthorizedAccessException();
        var canonical = Path.GetFullPath(path);
        const string includeRoot = "/etc/nginx/conf.d";
        var relaxkonosDirectory = Path.Combine(includeRoot, "relaxkonos.d");
        const string staticSitesRoot = "/var/lib/relaxkonos/webserver/nginx/sites";
        var allowed = string.Equals(canonical, Path.Combine(includeRoot, "relaxkonos.conf"), StringComparison.Ordinal)
                      || IsWithin(canonical, relaxkonosDirectory)
                      || Path.GetFileName(canonical).StartsWith("relaxkonos.", StringComparison.Ordinal) && IsWithin(canonical, includeRoot)
                      || IsWithin(canonical, staticSitesRoot);
        var extensionAllowed = IsWithin(canonical, staticSitesRoot)
            ? Path.GetExtension(canonical) is ".html" or ".stage" or ".rollback"
            : Path.GetExtension(canonical) is ".conf" or ".json" or ".stage" or ".rollback"
              || string.Equals(canonical, Path.Combine(relaxkonosDirectory, "acme-http01.enabled"), StringComparison.Ordinal);
        if (!allowed || !extensionAllowed)
            throw new UnauthorizedAccessException();
        EnsureNoReparsePoints(IsWithin(canonical, staticSitesRoot) ? staticSitesRoot : includeRoot, canonical);
        return canonical;
    }

    static async Task<PrivilegedOperationResult> InstallGitPackageAsync()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/apt-get")) return Fail(64, PrivilegedProblemCode.UnsupportedOperation, "git package operation is unavailable");
        var update = await RunAptAsync( ["update"], TimeSpan.FromMinutes(10), "git package update failed");
        return update.Success
            ? await RunAptAsync( ["install", "--yes", "--no-install-recommends", "git"], TimeSpan.FromMinutes(10), "git package install failed")
            : update;
    }

    static Task<PrivilegedOperationResult> ReadFirewallStatusAsync(bool numbered)
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/sbin/ufw"))
            return Task.FromResult(Fail(64, PrivilegedProblemCode.UnsupportedOperation, "ufw is unavailable"));
        return RunFixedCommandWithOutputAsync("/usr/sbin/ufw", numbered ? ["status", "numbered"] : ["status", "verbose"], "firewall status failed");
    }

// SMB is a deliberately self-contained, fixed-resource Helper surface. None of these methods
// accepts executable names, service names, package names, config paths, or Samba directives.

    static async Task<PrivilegedOperationResult> DetectSmbAsync()
    {
        if (!OperatingSystem.IsLinux()) return Fail(64, PrivilegedProblemCode.UnsupportedOperation, "SMB detection is unavailable on this platform");
        if (!IsSupportedDebianFamily()) return Fail(64, PrivilegedProblemCode.UnsupportedOperation, "Linux distribution is unsupported");
        if (!File.Exists("/usr/sbin/smbd")) return SmbOutput(new FileServiceStatusDto(FileServiceProtocol.Smb, FileServiceRuntimeState.NotInstalled, null, false, false, "file-services.smb.not_installed"));
        var version = await RunFixedCommandWithOutputAsync("/usr/sbin/smbd", ["--version"], "Samba version check failed");
        var active = await RunFixedCommandAsync("/usr/bin/systemctl", ["is-active", "--quiet", "smbd.service"], TimeSpan.FromSeconds(10), "Samba service is inactive");
        var port = IsTcpPortListening(445);
        var state = active.Success ? (port ? FileServiceRuntimeState.Running : FileServiceRuntimeState.Failed) : FileServiceRuntimeState.Stopped;
        return SmbOutput(new FileServiceStatusDto(FileServiceProtocol.Smb, state, DecodeUtf8(version.OutputBase64)?.Trim(), active.Success, port,
            state == FileServiceRuntimeState.Running ? null : port ? "file-services.smb.service_stopped" : "file-services.smb.port_unavailable"));
    }

    static async Task<PrivilegedOperationResult> InstallSambaPackageAsync()
    {
        if (!OperatingSystem.IsLinux() || !IsSupportedDebianFamily() || !File.Exists("/usr/bin/apt-get"))
            return Fail(64, PrivilegedProblemCode.UnsupportedOperation, "Samba installation is unavailable on this platform");
        var update = await RunAptAsync( ["update"], TimeSpan.FromMinutes(10), "Samba package update failed");
        return update.Success ? await RunAptAsync( ["install", "--yes", "--no-install-recommends", "samba"], TimeSpan.FromMinutes(10), "Samba package install failed") : update;
    }

    static async Task<PrivilegedOperationResult> ApplySmbServiceActionAsync(SmbServiceAction? action)
    {
        if (!OperatingSystem.IsLinux() || action is null || !File.Exists("/usr/bin/systemctl")) return Fail(64, PrivilegedProblemCode.UnsupportedOperation, "Samba service operation is unavailable");
        var verb = action.Value switch { SmbServiceAction.Start => "start", SmbServiceAction.Stop => "stop", SmbServiceAction.Restart => "restart", SmbServiceAction.Reload => "reload", _ => throw new ArgumentOutOfRangeException(nameof(action)) };
        var result = await RunFixedCommandAsync("/usr/bin/systemctl", [verb, "smbd.service"], TimeSpan.FromSeconds(30), "Samba service operation failed");
        if (!result.Success || action == SmbServiceAction.Stop) return result;
        if (!await IsSmbHealthyAsync())
            return Fail(1, PrivilegedProblemCode.InternalError, IsTcpPortListening(445) ? "Samba service health check failed" : "Samba port unavailable after service action");
        return result;
    }

    static async Task<PrivilegedOperationResult> ReadSambaUsersAsync()
    {
        if (!OperatingSystem.IsLinux() || !File.Exists("/etc/passwd")) return Fail(64, PrivilegedProblemCode.UnsupportedOperation, "Samba users are unavailable");
        var enabled = new HashSet<string>(StringComparer.Ordinal);
        if (File.Exists("/usr/bin/pdbedit"))
        {
            var result = await RunFixedCommandWithOutputAsync("/usr/bin/pdbedit", ["-L", "-v"], "Samba user enumeration failed");
            if (result.Success && DecodeUtf8(result.OutputBase64) is { } output)
                enabled.UnionWith(SambaUserStatus.ParseEnabledUsers(output).Where(IsValidSmbUsername));
        }
        var users = File.ReadLines("/etc/passwd").Select(line => line.Split(':')).Where(parts => parts.Length >= 7 && IsValidSmbUsername(parts[0]) && int.TryParse(parts[2], out var uid) && uid >= 1000 && !parts[6].Contains("nologin", StringComparison.OrdinalIgnoreCase))
            .Select(parts => new FileServiceUserDto(parts[0], enabled.Contains(parts[0]), true)).OrderBy(x => x.Username, StringComparer.Ordinal).ToArray();
        return SmbOutput<IReadOnlyList<FileServiceUserDto>>(users);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    static async Task<SambaServiceEntry> ReadSambaEntryAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try { return await SambaServiceEntry.ReadAsync(deadline.Token); }
        catch (Exception e) when (e is OperationCanceledException or System.ComponentModel.Win32Exception
            or DecoderFallbackException) { throw new InvalidDataException("Samba entry unavailable.", e); }
    }

    static async Task<PrivilegedOperationResult> SetSambaUserEnabledAsync(string? username, bool? enabled)
    {
        if (!OperatingSystem.IsLinux() || !IsValidSmbUsername(username) || enabled is null || !UserExists(username!)) return Fail(64, PrivilegedProblemCode.InvalidRequest, "Samba system account is invalid");
        if (!File.Exists("/usr/bin/smbpasswd")) return Fail(2, PrivilegedProblemCode.NotFound, "Samba is not installed");
        return await RunFixedCommandAsync("/usr/bin/smbpasswd", [enabled.Value ? "-e" : "-d", username!], TimeSpan.FromSeconds(30), "Samba credential update failed", "smbpasswd-account-state");
    }

    static async Task<PrivilegedOperationResult> SetSambaUserPasswordAsync(string? username, string? password)
    {
        if (!OperatingSystem.IsLinux() || !IsValidSmbUsername(username) || !UserExists(username!) || password is not { Length: >= 12 and <= 1024 } || password.Any(char.IsControl)) return Fail(64, PrivilegedProblemCode.InvalidRequest, "Samba credential request is invalid");
        if (!File.Exists("/usr/bin/smbpasswd")) return Fail(2, PrivilegedProblemCode.NotFound, "Samba is not installed");
        // smbpasswd's documented noninteractive stdin protocol is fixed here; the secret is not logged or returned.
        using var process = new System.Diagnostics.Process { StartInfo = new System.Diagnostics.ProcessStartInfo("/usr/bin/smbpasswd") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardError = true, CreateNoWindow = true } };
        foreach (var argument in SambaCredentialCommand.SetPassword(username!)) process.StartInfo.ArgumentList.Add(argument);
        if (!process.Start()) return Fail(69, PrivilegedProblemCode.HelperUnavailable, "Samba credential helper could not start");
        await process.StandardInput.WriteLineAsync(password); await process.StandardInput.WriteLineAsync(password); await process.StandardInput.DisposeAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(timeout.Token); } catch (OperationCanceledException) { return Fail(124, PrivilegedProblemCode.TimedOut, "Samba credential operation timed out"); }
        await error;
        if (process.ExitCode == 0) return new PrivilegedOperationResult(true);
        WriteHelperDiagnostic("smbpasswd-password", process.ExitCode);
        return Fail(1, PrivilegedProblemCode.InternalError, "Samba credential update failed");
    }

    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    static async Task<bool> IsSmbHealthyAsync()
    {
        try
        {
            var service = await ReadSambaEntryAsync();
            return service.Pid > 1 && await SambaTestparm.LiveAsync(service.Configuration, CancellationToken.None)
                && service == await ReadSambaEntryAsync() && IsTcpPortListening(445);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    static bool IsValidSmbUsername(string? username) => username is not null && System.Text.RegularExpressions.Regex.IsMatch(username, "^[a-z_][a-z0-9_-]{0,63}$");
    static bool UserExists(string username) => File.ReadLines("/etc/passwd").Any(line => line.StartsWith(username + ":", StringComparison.Ordinal));
    static bool IsSupportedDebianFamily() => LinuxDistributionSupport.IsSambaSupported();
    static PrivilegedOperationResult SmbOutput<T>(T value) => new(true, OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(value)));
}
