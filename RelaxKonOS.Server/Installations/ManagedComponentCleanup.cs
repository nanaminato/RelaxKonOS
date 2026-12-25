using System.Security.Principal;
using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Startup;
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
        var pinned = new PinnedDirectoryReader([directory.FullName]);
        var transaction = Path.Combine(directory.FullName, "pending-transaction.json");
        var operation = Guid.NewGuid();
        var results = new List<ComponentCleanupResult>();
        // The same exclusive marker guards concurrent calls, crashes and cleanup with a different selection.
        // A stale success receipt is never sufficient evidence that this transaction finished.
        var intent = JsonSerializer.SerializeToUtf8Bytes(new { OperationId = operation, Components = plan.Select(x => x.Name).ToArray() });
        WriteNew(transaction, intent);
        var intentStamp = pinned.Identify(transaction);
        if (OperatingSystem.IsLinux()) LinuxDirectorySync.Flush(directory.FullName);
        var receipt = new ComponentCleanupReceipt(operation, false, []);
        var checkpoint = await PublishAsync(receipt);
        foreach (var step in plan)
        {
            await VerifyAsync(checkpoint);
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
            await VerifyAsync(checkpoint);
            checkpoint = await PublishAsync(receipt, checkpoint);
            if (uncertain) return receipt;
            if (!succeeded) break;
        }
        await VerifyAsync(checkpoint);
        File.Delete(transaction);
        if (OperatingSystem.IsLinux()) LinuxDirectorySync.Flush(directory.FullName);
        return receipt;

        // The native operation might already have run. Never repair a changed checkpoint
        // by overwriting it, even if the next step would otherwise be safe to attempt.
        async Task VerifyAsync((string Stamp, byte[] Bytes) checkpoint)
        {
            await VerifyFileAsync(path, checkpoint.Stamp, checkpoint.Bytes);
            await VerifyFileAsync(transaction, intentStamp, intent);
        }

        async Task VerifyFileAsync(string file, string stamp, byte[] bytes)
        {
            var stored = await pinned.ReadPinnedAsync(file, bytes.Length, CancellationToken.None);
            if (stored.PathStamp != stamp || !stored.Bytes.Span.SequenceEqual(bytes) || pinned.Identify(file) != stamp)
                throw new IOException("Component cleanup evidence changed.");
        }

        async Task<(string Stamp, byte[] Bytes)> PublishAsync(ComponentCleanupReceipt current,
            (string Stamp, byte[] Bytes)? previous = null)
        {
            var temporary = Path.Combine(directory.FullName, $".cleanup-{Guid.NewGuid():N}.tmp");
            var bytes = JsonSerializer.SerializeToUtf8Bytes(current);
            await VerifyFileAsync(transaction, intentStamp, intent);
            WriteNew(temporary, bytes);
            var stamp = pinned.Identify(temporary);
            await VerifyFileAsync(temporary, stamp, bytes);
            if (previous is { } prior) await VerifyAsync(prior);
            else await VerifyFileAsync(transaction, intentStamp, intent);
            File.Move(temporary, path, overwrite: true);
            if (OperatingSystem.IsLinux()) LinuxDirectorySync.Flush(directory.FullName);
            return (stamp, bytes);
        }

        static void WriteNew(string file, byte[] bytes)
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using var stream = new FileStream(file, options);
            stream.Write(bytes);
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
                return result.Succeeded ? null : string.IsNullOrWhiteSpace(result.ProblemCode)
                    ? "deployment.component_cleanup_failed" : result.ProblemCode;
            }),
            ("mihomo", _ => Task.FromResult(CheckMihomo(dataRoot, services.GetRequiredService<IProxyPlatformPaths>())))
        ];
        return RunAsync(steps.Where(x => selected.Contains(x.Name, StringComparer.Ordinal)), receiptPath, ct);
    }

    /// <summary>
    /// Mihomo is now owned by the managed-runtime ledger, whose removal must run through the Host
    /// (original-record proof, service stop and kernel-side cleanup). This maintenance path can only
    /// report the remaining footprint; it never deletes ledger-owned bytes or claims a clean removal.
    /// </summary>
    internal static bool CanBegin(ComponentRemovalCommand command, IProxyPlatformPaths paths) =>
        !command.Components.Split(',').Contains("mihomo", StringComparer.Ordinal) ||
        CheckMihomo(command.DataRoot, paths) == null;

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

        // Exists() hides access errors and mismatched file types. Inspect each
        // parent without traversing links, and reject any occupied leaf.
        static bool VerifiedAbsent(string path)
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
