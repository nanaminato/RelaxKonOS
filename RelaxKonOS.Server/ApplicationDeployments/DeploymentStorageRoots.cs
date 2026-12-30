using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Storage;
using RelaxKonOS.Server.Storage.Sqlite;
using RelaxKonOS.Server.BackupRecovery;
using RelaxKonOS.Server.Files;

namespace RelaxKonOS.Server.ApplicationDeployments;

// Only the part of business storage inside the installer's data tree belongs
// in this inventory. A recorded path is never authority to remove a directory.
internal static class DeploymentStorageRoots
{
    // Definition backups outlive their source catalogs. Inspect both defaults
    // even on hosts that have never recorded custom storage locations.
    internal static IReadOnlyList<string> Defaults { get; } =
        [ApplicationDeploymentOptions.DefaultDirectoryName, BackupRecoveryOptions.DefaultDirectoryName];

    internal const int Limit = 128;
    internal sealed record Snapshot(string RelativePath, string LastDirectory, string Stamp, bool Populated);

    // Resolve from the host inventory in the transaction checking the grant. Only the
    // selected path may be opened. Sibling stores and external paths are never candidates.
    internal static string? ResolveForUninstall(string server, RelaxKonOsDbContext db, string? defaultName, string rootDigest)
    {
        if (defaultName != null)
        {
            var standard = Path.Combine(server, defaultName);
            if (ApplicationDeploymentValidation.Reference(standard) == rootDigest) return standard;
        }
        var tx = (SqliteTransaction)db.Database.CurrentTransaction!.GetDbTransaction();
        var prefix = Path.GetFileName(server) + Path.DirectorySeparatorChar;
        foreach (var relative in PurgeSafety.ReadDeploymentRoots(tx))
        {
            if (!relative.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var path = Path.Combine(server, relative[prefix.Length..]);
            if (ApplicationDeploymentValidation.Reference(path) == rootDigest) return path;
        }
        return null;
    }

    internal static string? Capture(string contentRoot, string configured) =>
        Capture(contentRoot, configured, Defaults);

    internal static string? CaptureCompose(string contentRoot, string configured)
    {
        var relative = Capture(contentRoot, configured, []);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(relative, "compose", comparison) || string.Equals(relative, "docker-compose", comparison)
            ? null : relative;
    }

    internal static string? CaptureNginx(string contentRoot, string configured)
    {
        var relative = Capture(contentRoot, configured, []);
        // The fixed storage boundary is checked even on hosts with no registrations.
        var standard = Path.Combine("webserver", "nginx");
        return string.Equals(relative, standard, OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ? null : relative;
    }

    internal static string? CaptureGitBuilds(string contentRoot, string configured) =>
        Capture(contentRoot, configured, [RelaxKonOS.ServerModule.Git.Contracts.GitBuildOptions.DefaultDirectoryName]);

    internal static string? CaptureCertificate(string contentRoot, string configured) =>
        Capture(contentRoot, configured, ["managed-certificates"]);

    private static string? Capture(string contentRoot, string configured, IReadOnlyList<string> defaults)
    {
        var data = new DirectoryInfo(Path.Combine(contentRoot, "data"));
        var physical = ResolveDirectory(data);
        var platform = Path.GetDirectoryName(physical) ?? throw new InvalidDataException();
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(configured, contentRoot));
        // Installed hosts use a junction/symlink from the versioned server to the
        // persistent server data directory. Resolve it even before the leaf exists.
        var belowData = Path.GetRelativePath(data.FullName, path);
        if (Inside(belowData)) path = Path.GetFullPath(belowData, physical);
        var relative = Path.GetRelativePath(platform, path);
        if (!Inside(relative))
        {
            // A configured external alias can point back into the disposable tree.
            // Resolve it here under the host identity, never during elevated purge.
            path = ResolveAliases(path);
            relative = Path.GetRelativePath(platform, path);
            if (!Inside(relative)) return null;
        }
        if (relative == ".") throw new InvalidDataException("Business storage cannot be the entire platform data root.");
        if (defaults.Any(name => path == Path.Combine(physical, name))) return null;
        Validate(relative);
        return relative;
    }

    private static string ResolveAliases(string path)
    {
        for (var hops = 0; hops < 40; hops++)
        {
            var cursor = Path.GetPathRoot(path)!;
            var redirected = false;
            foreach (var part in path[cursor.Length..].Split(Path.DirectorySeparatorChar))
            {
                cursor = Path.Combine(cursor, part);
                var target = ResolveDirectory(new DirectoryInfo(cursor));
                if (target == cursor) continue;
                path = Path.TrimEndingDirectorySeparator(Path.GetFullPath("." + path[cursor.Length..], target));
                redirected = true;
                break;
            }
            if (!redirected) return path;
        }
        throw new IOException("Ambiguous storage directory links.");
    }

    private static string ResolveDirectory(DirectoryInfo directory) =>
        directory.LinkTarget is null ? directory.FullName :
            directory.ResolveLinkTarget(true)?.FullName ?? throw new IOException("Directory link unavailable.");

    private static bool Inside(string relative) =>
        !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    internal static void Validate(string relative)
    {
        if (relative.Length > 4096 || relative.Any(char.IsControl) || relative.Contains('\ufffd') ||
            Path.IsPathRooted(relative) || relative.Split(Path.DirectorySeparatorChar).Any(s => s is "" or "." or "..") ||
            OperatingSystem.IsWindows() && (relative.Contains('/') || relative.Contains(':') ||
                relative.Split('\\').Any(s => s.EndsWith('.') || s.EndsWith(' '))))
            throw new InvalidDataException("Invalid storage directory evidence.");
    }

    internal static Snapshot Inspect(PinnedDirectoryReader reader, string platform, string relative)
    {
        Validate(relative);
        var current = platform;
        var stamp = reader.IdentifyDirectory(current);
        foreach (var part in relative.Split(Path.DirectorySeparatorChar))
        {
            var next = Path.Combine(current, part);
            try { _ = File.GetAttributes(next); }
            catch (FileNotFoundException)
            {
                if (reader.IdentifyDirectory(current) != stamp) throw new IOException();
                return new(relative, current, stamp, false);
            }
            stamp = reader.IdentifyDirectory(next);
            current = next;
        }
        var populated = Directory.EnumerateFileSystemEntries(current).Any();
        if (reader.IdentifyDirectory(current) != stamp) throw new IOException();
        return new(relative, current, stamp, populated);
    }
}
