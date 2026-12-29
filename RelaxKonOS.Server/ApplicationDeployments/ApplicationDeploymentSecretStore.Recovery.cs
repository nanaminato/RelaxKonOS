using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Server.Files;

namespace RelaxKonOS.Server.ApplicationDeployments;

internal sealed partial class ApplicationDeploymentSecretStore
{
    internal sealed record RecoveryEvidence(string? Source, string Reference);

    internal static string CatalogRoot(IHostEnvironment environment, ApplicationDeploymentOptions options)
    {
        // Only resolve the installer's data link. Further links below it remain forbidden.
        var root = Path.Combine(environment.ContentRootPath, options.RootDirectory);
        var relative = Path.GetRelativePath(Path.Combine(environment.ContentRootPath, "data"), root);
        return Path.IsPathFullyQualified(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? Path.GetFullPath(root)
            : Path.GetFullPath(relative, Storage.ServerDataDirectory.Resolve(environment));
    }

    private static string ConfiguredRoot(IHostEnvironment environment, ApplicationDeploymentOptions options)
    {
        var root = CatalogRoot(environment, options);
        if (options.SecretDirectory is null) return root;
        var external = Path.TrimEndingDirectorySeparator(options.SecretDirectory);
        if (!Path.IsPathFullyQualified(external) || external != Path.GetFullPath(external)
            || external.Contains(':') && !OperatingSystem.IsWindows() || PathSafety.IsWithin(root, external)
            || PathSafety.IsWithin(external, root))
            throw new InvalidDataException("The deployment secret directory must be an independent absolute directory.");
        _ = new PinnedDirectoryReader([external]);
        RequirePrivate(external, directory: true);
        return external;
    }

    private static void RequirePrivate(string path, bool directory)
    {
        if (OperatingSystem.IsWindows()) return;
        var allowed = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        if (directory) allowed |= UnixFileMode.UserExecute;
        if (File.GetUnixFileMode(path) != allowed) throw new UnauthorizedAccessException();
    }

    // Recovery never imports values. Check every retained version using the live protected store,
    // and match the current revision to the exact read-only files used by Docker.
    internal RecoveryEvidence? CheckRecovery(Guid id, Guid revisionId, ApplicationConfigRecord[] current,
        IEnumerable<ApplicationConfigRecord> definitions)
    {
        var required = definitions.Where(e => e.IsSecret).Select(e => (e.Name, e.SecretVersion)).Distinct().ToArray();
        if (required.Length == 0) return null;
        lock (_gate)
        {
            EnsureAvailable();
            try
            {
                var reader = new PinnedDirectoryReader([_root]);
                var live = JsonSerializer.Deserialize<Ledger>(reader.ReadPinned(_path, 32 * 1024 * 1024).Bytes.Span, Json);
                if (live?.Entries is null || !live.Entries.SequenceEqual(_ledger.Entries)) throw new InvalidDataException();
                var retained = live.Entries.Where(e => e.ApplicationId == id)
                    .OrderBy(e => e.Name, StringComparer.Ordinal).ThenBy(e => e.Version).ToArray();
                foreach (var (name, version) in required)
                    _ = Reveal(id, name, version);

                var mounted = current.Where(e => e.IsSecret).ToArray();
                string? source = null;
                string? identity = null;
                if (mounted.Length != 0)
                {
                    source = Path.Combine(_root, "mounts", id.ToString("N"), revisionId.ToString("N"));
                    identity = reader.IdentifyDirectory(source);
                    RequirePrivate(source, directory: true);
                    var names = Directory.EnumerateFileSystemEntries(source).Select(Path.GetFileName).Take(mounted.Length + 1);
                    if (!names.Order(StringComparer.Ordinal).SequenceEqual(mounted.Select(e => e.Name).Order(StringComparer.Ordinal)))
                        throw new InvalidDataException();
                    foreach (var entry in mounted)
                    {
                        var file = Path.Combine(source, entry.Name);
                        var stamp = reader.Identify(file);
                        RequirePrivate(file, directory: false);
                        var expected = Encoding.UTF8.GetBytes(Reveal(id, entry.Name, entry.SecretVersion));
                        try
                        {
                            if (reader.Digest(file, stamp, 16384) != Convert.ToHexString(SHA256.HashData(expected)))
                                throw new InvalidDataException();
                        }
                        finally { CryptographicOperations.ZeroMemory(expected); }
                    }
                    if (identity != reader.IdentifyDirectory(source)) throw new InvalidDataException();
                }

                // A rotation (including versions no longer selected by the current revision)
                // invalidates earlier descriptors without exporting any protected values.
                return new(source, ApplicationDeploymentValidation.Reference(JsonSerializer.Serialize(new { identity, retained })));
            }
            catch (Exception error) when (error is UnauthorizedAccessException or IOException or InvalidDataException
                or JsonException or NotSupportedException)
            {
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.DriftUnownedResource);
            }
        }
    }
}
