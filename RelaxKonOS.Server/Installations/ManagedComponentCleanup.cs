using System.Security.Principal;
using System.Text.Json;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.Proxy.Platform;
using RelaxKonOS.Server.Runtimes;
using RelaxKonOS.Server.WebServer;

namespace RelaxKonOS.Server.Installations;

public sealed record ComponentCleanupResult(string Component, bool Succeeded, string? ProblemCode);
public sealed record ComponentCleanupReceipt(bool Succeeded, IReadOnlyList<ComponentCleanupResult> Components);

/// <summary>Sequential, local maintenance. A failed step prevents deletion of ownership data.</summary>
public static class ManagedComponentCleanup
{
    public static bool IsAuthorized() => OperatingSystem.IsLinux()
        ? UserExecution.ServerProcessIdentity.IsPrivileged()
        : OperatingSystem.IsWindows() && new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    public static async Task<ComponentCleanupReceipt> RunAsync(
        IEnumerable<(string Name, Func<CancellationToken, Task<string?>> Execute)> steps,
        string receiptPath, CancellationToken ct)
    {
        var results = new List<ComponentCleanupResult>();
        foreach (var step in steps)
        {
            string? problem;
            try { problem = await step.Execute(ct); }
            catch (Exception) { problem = "deployment.component_cleanup_failed"; }
            results.Add(new ComponentCleanupResult(step.Name, string.IsNullOrEmpty(problem), problem));
            var receipt = new ComponentCleanupReceipt(results.All(x => x.Succeeded), results.ToArray());
            var directory = Path.GetDirectoryName(Path.GetFullPath(receiptPath))!;
            Directory.CreateDirectory(directory);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var temporary = receiptPath + ".new";
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(receipt), ct);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.Move(temporary, receiptPath, overwrite: true);
            if (!receipt.Succeeded) return receipt;
        }
        return new ComponentCleanupReceipt(true, results);
    }

    internal static bool ValidSelection(string? components)
    {
        if (string.IsNullOrEmpty(components) || components.Length > "smb,nginx,frp,mihomo".Length) return false;
        var selected = components.Split(',');
        return selected.Length == selected.Distinct(StringComparer.Ordinal).Count() &&
            selected.All(x => x is "smb" or "nginx" or "frp" or "mihomo");
    }

    public static Task<ComponentCleanupReceipt> RemoveAsync(IServiceProvider services, string receiptPath,
        string dataRoot, bool personal, CancellationToken ct, string components)
    {
        if (!ValidSelection(components)) throw new ArgumentException("Invalid component selection.", nameof(components));
        var selected = components.Split(',');
        IEnumerable<(string Name, Func<CancellationToken, Task<string?>> Execute)> steps = [
            ("smb", token => personal ? Task.FromResult<string?>(null) : RemoveSharesAsync(services, dataRoot, token)),
            ("nginx", token => services.GetRequiredService<NginxWebServerManager>().RemoveOwnedInstallationAsync(personal, token)),
            ("frp", async token => {
                var runtime = services.GetRequiredService<IRuntimeManager>();
                // A service can outlive the Server release pointer. Use one lifecycle
                // lock and do not probe by executing Server-owned binaries as root.
                var result = await runtime.UninstallManagedFrpcAsync(true, token);
                return result.Succeeded ? null : result.ProblemCode;
            }),
            ("mihomo", token => Task.FromResult(RemoveMihomoAsync(services)))
        ];
        return RunAsync(steps.Where(x => selected.Contains(x.Name, StringComparer.Ordinal)), receiptPath, ct);
    }

    /// <summary>
    /// Mihomo is now owned by the managed-runtime ledger, whose removal must run through the Host
    /// (original-record proof, service stop and kernel-side cleanup). This maintenance path can only
    /// report the remaining footprint; it never deletes ledger-owned bytes or claims a clean removal.
    /// </summary>
    private static string? RemoveMihomoAsync(IServiceProvider services)
    {
        var paths = services.GetRequiredService<IProxyPlatformPaths>();
        var leftovers = new List<string>();
        if (OperatingSystem.IsLinux() && Directory.Exists("/var/lib/relaxkonos/managed-mihomo"))
            leftovers.Add("managed runtime root");
        if (File.Exists(Path.Combine(paths.GetStateDirectory(), "mihomo-runtime.json")))
            leftovers.Add("legacy runtime state");
        var versions = paths.GetEngineVersionsDirectory("mihomo");
        if (Directory.Exists(versions) && Directory.EnumerateFileSystemEntries(versions).Any())
            leftovers.Add("legacy runtime versions");
        return leftovers.Count == 0 ? null : "deployment.component_ownership_missing";
    }

    private static void RequirePlainTree(string root)
    {
        if (!Directory.Exists(root)) return;
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) throw new IOException("Unsafe managed component directory.");
        foreach (var entry in Directory.EnumerateFileSystemEntries(root))
        {
            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Unsafe managed component entry.");
            if ((attributes & FileAttributes.Directory) != 0) RequirePlainTree(entry);
        }
    }

    private static Task<string?> RemoveSharesAsync(IServiceProvider services, string dataRoot, CancellationToken ct)
        => SmbCleanupInspection.CheckAsync(services.GetService<ISmbCleanupInspection>(), dataRoot, ct);

    internal static bool SharedPathOverlapsDataRoot(string sharePath, string dataRoot)
    {
        var root = Path.GetFullPath(dataRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var path = Path.GetFullPath(sharePath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return path.Equals(root, comparison) || path.StartsWith(root + Path.DirectorySeparatorChar, comparison)
            || root.StartsWith(path + Path.DirectorySeparatorChar, comparison);
    }
}
