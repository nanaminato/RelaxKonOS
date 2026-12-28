using System.Security.Principal;
using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Protocol.Stateless;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Storage.Sqlite;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Runtimes;
using RelaxKonOS.Server.WebServer;

namespace RelaxKonOS.Server.Installations;

public sealed record ComponentCleanupResult(string Component, bool Succeeded, string? ProblemCode);
public sealed record ComponentCleanupReceipt(Guid OperationId, bool Succeeded, IReadOnlyList<ComponentCleanupResult> Components, UninstallExecutionReceipt? Execution)
{
    // The uninstaller compares this process output with the exact bytes it archives.
    internal string Confirmation() => Succeeded && OperationId != Guid.Empty && Execution is { Succeeded: true } && Execution.PlanId == OperationId.ToString("D")
        ? "cleanup-ok " + Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this)))
        : throw new InvalidOperationException("No completed cleanup receipt.");
}

/// <summary>Sequential, local maintenance. A failed step prevents deletion of ownership data.</summary>
public static class ManagedComponentCleanup
{
    public static bool IsAuthorized() => OperatingSystem.IsLinux()
        ? UserExecution.ServerProcessIdentity.IsPrivileged()
        : OperatingSystem.IsWindows() && new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    internal static Task<ComponentCleanupReceipt> RunAsync(
        IEnumerable<(string Name, Func<CancellationToken, Task<string?>> Execute)> steps,
        string receiptPath, CancellationToken ct, Func<bool>? recheck = null)
    {
        ct.ThrowIfCancellationRequested();
        return new ComponentCleanupDriver(steps.ToArray(), receiptPath, recheck).ExecuteAsync(ct);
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
                if (!FrpcSettled(dataRoot)) return "deployment.component_cleanup_failed";
                var runtime = services.GetRequiredService<IRuntimeManager>();
                // A service can outlive the Server release pointer. Use one lifecycle
                // lock and do not probe by executing Server-owned binaries as root.
                var result = await runtime.UninstallManagedFrpcAsync(true, token);
                return result.Succeeded ? null : string.IsNullOrWhiteSpace(result.ProblemCode)
                    ? "deployment.component_cleanup_failed" : result.ProblemCode;
            }),
            ("mihomo", _ => Task.FromResult(CheckMihomo(dataRoot, services.GetRequiredService<IProxyPlatformPaths>())))
        ];
        return RunAsync(steps.Where(x => selected.Contains(x.Name, StringComparer.Ordinal)), receiptPath, ct,
            () => (personal || !selected.Contains("smb", StringComparer.Ordinal) ||
                    EmptySmbCleanupInspection.LedgersEmpty(dataRoot)) &&
                (!selected.Contains("frp", StringComparer.Ordinal) || FrpcSettled(dataRoot)) &&
                (!selected.Contains("mihomo", StringComparer.Ordinal) ||
                    CheckMihomo(dataRoot, services.GetRequiredService<IProxyPlatformPaths>()) == null));
    }

    /// <summary>
    /// Mihomo is now owned by the managed-runtime ledger, whose removal must run through the Host
    /// (original-record proof, service stop and kernel-side cleanup). This maintenance path can only
    /// report the remaining footprint; it never deletes ledger-owned bytes or claims a clean removal.
    /// </summary>
    internal static bool CanBegin(ComponentRemovalCommand command, IProxyPlatformPaths paths, bool personal = false) =>
        (personal || !command.Components.Split(',').Contains("smb", StringComparer.Ordinal) ||
            EmptySmbCleanupInspection.LedgersEmpty(command.DataRoot)) &&
        (!command.Components.Split(',').Contains("frp", StringComparer.Ordinal) || FrpcSettled(command.DataRoot)) &&
        (!command.Components.Split(',').Contains("mihomo", StringComparer.Ordinal) || CheckMihomo(command.DataRoot, paths) == null);

    private static bool FrpcSettled(string dataRoot)
    {
        try
        {
            var path = Path.Combine(dataRoot, "server", "relaxkonos.db");
            // Installed hosts cannot claim a clean ledger by losing their database.
            // An uninitialized standalone root has neither a manifest nor a ledger.
            if (VerifiedAbsent(path) && VerifiedAbsent(Path.Combine(dataRoot, "install-state.json")))
                return PurgeSafety.FrpcSettled(path, allowMissing: true);
            var reader = new PinnedDirectoryReader([dataRoot]);
            var before = reader.IdentifySharedFile(path);
            return PurgeSafety.FrpcSettled(path, allowMissing: false) && before == reader.IdentifySharedFile(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException
            or NotSupportedException or Microsoft.Data.Sqlite.SqliteException)
        {
            return false;
        }
    }

    private static string? CheckMihomo(string dataRoot, IProxyPlatformPaths paths)
    {
        const string conflict = "deployment.component_ownership_missing";
        try
        {
            var proxy = OperatingSystem.IsWindows() ? "Proxy" : "proxy";
            var state = paths.GetStateDirectory();
            var fixedRoot = Path.GetDirectoryName(Path.GetDirectoryName(state));
            var engine = Path.GetDirectoryName(paths.GetEngineVersionsDirectory("mihomo"));
            if (string.IsNullOrEmpty(fixedRoot) || string.IsNullOrEmpty(engine) ||
                !VerifiedAbsent(Path.Combine(fixedRoot, "managed-mihomo")) ||
                !VerifiedAbsent(Path.Combine(state, "mihomo-runtime.json")) ||
                !VerifiedAbsent(engine)) return conflict;

            foreach (var root in new[] { dataRoot, Path.Combine(dataRoot, "server") })
            {
                if (!VerifiedAbsent(Path.Combine(root, "managed-mihomo")) ||
                    !VerifiedAbsent(Path.Combine(root, proxy, "state", "mihomo-runtime.json")) ||
                    !VerifiedAbsent(Path.Combine(root, proxy, "engines", "mihomo"))) return conflict;
            }
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return conflict;
        }
    }

    // Exists() hides access errors and mismatched file types. Inspect each
    // parent without traversing links, and reject any occupied leaf.
    private static bool VerifiedAbsent(string path)
    {
        if (!Path.IsPathFullyQualified(path)) return false;
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full)!;
        if (OperatingSystem.IsWindows() && (root.StartsWith(@"\\", StringComparison.Ordinal) ||
            new DriveInfo(root).DriveType != DriveType.Fixed)) return false;
        var cursor = root;
        foreach (var part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            cursor = Path.Combine(cursor, part);
            FileAttributes attributes;
            try { attributes = File.GetAttributes(cursor); }
            catch (FileNotFoundException) { return true; }
            catch (DirectoryNotFoundException) { return true; }
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                return false;
        }
        return false;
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
