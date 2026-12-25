using System.Security.Principal;
using System.Security.Cryptography;
using RelaxKonOS.Protocol.Privileged;
using System.Text.Json;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.Proxy.Platform;
using RelaxKonOS.Server.Runtimes;
using RelaxKonOS.Server.WebServer;

namespace RelaxKonOS.Server.Installations;

public sealed record ComponentCleanupResult(string Component, bool Succeeded, string? ProblemCode);
public sealed record ComponentCleanupReceipt(Guid OperationId, bool Succeeded, IReadOnlyList<ComponentCleanupResult> Components)
{
    // The uninstaller compares this process output with the exact bytes it archives.
    internal string Confirmation() => Succeeded && OperationId != Guid.Empty
        ? "cleanup-ok " + Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this)))
        : throw new InvalidOperationException("No completed cleanup receipt.");
}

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
        ct.ThrowIfCancellationRequested();
        var plan = steps.ToArray();
        if (plan.Length == 0 || plan.Select(x => x.Name).Distinct(StringComparer.Ordinal).Count() != plan.Length)
            throw new ArgumentException("Missing or duplicate cleanup steps.", nameof(steps));
        var path = Path.GetFullPath(receiptPath);
        var directory = new DirectoryInfo(Path.GetDirectoryName(path)!);
        for (var item = directory; item != null; item = item.Parent)
            if (item.LinkTarget != null || item.Exists && (item.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Unsafe cleanup receipt directory.");
        if (OperatingSystem.IsWindows()) directory.Create();
        else Directory.CreateDirectory(directory.FullName, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        if (OperatingSystem.IsLinux()) LinuxDirectorySync.Flush(directory.Parent!.FullName);
        var transaction = Path.Combine(directory.FullName, "pending-transaction.json");
        var operation = Guid.NewGuid();
        var results = new List<ComponentCleanupResult>();
        // The same exclusive marker guards concurrent calls, crashes and cleanup with a different selection.
        // A stale success receipt is never sufficient evidence that this transaction finished.
        WriteNew(transaction, new { OperationId = operation, Components = plan.Select(x => x.Name).ToArray() });
        if (OperatingSystem.IsLinux()) LinuxDirectorySync.Flush(directory.FullName);
        var receipt = new ComponentCleanupReceipt(operation, false, []);
        Publish(receipt);
        foreach (var step in plan)
        {
            ct.ThrowIfCancellationRequested();
            string? problem;
            var uncertain = false;
            try { problem = await step.Execute(ct); }
            catch (Exception)
            {
                uncertain = true;
                problem = "deployment.component_cleanup_failed";
            }
            var succeeded = string.IsNullOrEmpty(problem);
            results.Add(new ComponentCleanupResult(step.Name, succeeded, problem));
            receipt = new ComponentCleanupReceipt(operation, succeeded && results.Count == plan.Length, results.ToArray());
            // Complete the checkpoint even when cancellation races the native operation.
            Publish(receipt);
            if (uncertain) return receipt;
            if (!succeeded) break;
        }
        File.Delete(transaction);
        if (OperatingSystem.IsLinux()) LinuxDirectorySync.Flush(directory.FullName);
        return receipt;

        void Publish(ComponentCleanupReceipt current)
        {
            var temporary = Path.Combine(directory.FullName, $".cleanup-{Guid.NewGuid():N}.tmp");
            WriteNew(temporary, current);
            File.Move(temporary, path, overwrite: true);
            if (OperatingSystem.IsLinux()) LinuxDirectorySync.Flush(directory.FullName);
        }

        static void WriteNew<T>(string file, T value)
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using var stream = new FileStream(file, options);
            JsonSerializer.Serialize(stream, value);
            stream.Flush(flushToDisk: true);
        }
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
