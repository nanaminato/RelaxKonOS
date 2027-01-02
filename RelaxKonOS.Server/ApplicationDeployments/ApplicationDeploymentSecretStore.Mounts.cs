using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Server.Files;

namespace RelaxKonOS.Server.ApplicationDeployments;

internal sealed partial class ApplicationDeploymentSecretStore
{
    internal string MountDirectory(Guid applicationId, Guid revisionId) =>
        Path.Combine(_root, "mounts", applicationId.ToString("N"), revisionId.ToString("N"));

    // An interrupted activation may already have produced the complete, correct input set.
    // Never repair a partial or conflicting set by writing through its existing paths.
    public string Materialize(Guid applicationId, Guid revisionId, IReadOnlyList<ApplicationConfigRecord> configuration)
    {
        var entries = configuration.Where(x => x.IsSecret).ToArray();
        if (entries.Length == 0 || entries.Any(x => !ApplicationDeploymentValidation.IsValidEnvironmentName(x.Name))
            || entries.Select(x => x.Name).Distinct(OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).Count() != entries.Length)
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.InvalidRequest, 400);

        lock (_gate)
        {
            EnsureAvailable();
            try
            {
                var files = new MountFiles(_root);
                if (Digest(files, _path) != Hash(JsonSerializer.SerializeToUtf8Bytes(_ledger, Json)))
                    throw new InvalidDataException();
                foreach (var entry in entries) _ = Reveal(applicationId, entry.Name, entry.SecretVersion);

                var directory = MountDirectory(applicationId, revisionId);
                if (!Exists(directory))
                {
                    var stamp = files.CreateRevision(directory);
                    foreach (var entry in entries)
                    {
                        var bytes = Encoding.UTF8.GetBytes(Reveal(applicationId, entry.Name, entry.SecretVersion));
                        try { files.CreateInput(directory, stamp, entry.Name, bytes); }
                        finally { CryptographicOperations.ZeroMemory(bytes); }
                    }
                }
                if (CheckRecovery(applicationId, revisionId, entries, entries)?.Source != directory)
                    throw new InvalidDataException();
                return directory;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
                or ApplicationDeploymentException { ProblemCode: ApplicationDeploymentProblemCodes.DriftUnownedResource })
            {
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ResourceConflict);
            }
        }
    }

    private sealed class MountFiles(string root) : PinnedDirectoryReader([root])
    {
        internal string CreateRevision(string directory)
        {
            var application = Path.GetDirectoryName(directory)!;
            var mounts = Path.GetDirectoryName(application)!;
            foreach (var path in new[] { mounts, application, directory })
            {
                using var parent = Authorized(Path.GetDirectoryName(path)!, true);
                if (path != directory && Exists(path)) continue;
                if (OperatingSystem.IsWindows())
                {
                    if (!CreateDirectoryW(path, 0)) throw new IOException("Cannot reserve mount directory.");
                }
                else if (mkdirat(parent.Handle, Path.GetFileName(path), 0x1c0) != 0) // 0700
                    throw new IOException("Cannot reserve mount directory.");
            }
            var stamp = IdentifyDirectory(directory);
            RequirePrivate(directory, directory: true);
            return stamp;
        }

        internal void CreateInput(string directory, string stamp, string name, byte[] bytes)
        {
            using var parent = Authorized(directory, true);
            if (parent.Stamp != stamp) throw new IOException("Mount directory changed.");
            using var file = OperatingSystem.IsWindows()
                ? File.OpenHandle(Path.Combine(directory, name), FileMode.CreateNew, FileAccess.Write, FileShare.None)
                : CreateLinuxInput(parent.Handle, name);
            RandomAccess.Write(file, bytes, 0);
            RandomAccess.FlushToDisk(file);
        }

        private static SafeFileHandle CreateLinuxInput(SafeFileHandle parent, string name)
        {
            // O_CLOEXEC | O_NOFOLLOW | O_CREAT | O_EXCL | O_WRONLY, 0600
            var fd = openat(parent, name, 0x80000 | 0x20000 | 0x40 | 0x80 | 1, 0x180);
            if (fd < 0) throw new IOException("Cannot reserve mount input.");
            return new SafeFileHandle(fd, ownsHandle: true);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern bool CreateDirectoryW(string path, nint security);
        [DllImport("libc")] private static extern int mkdirat(SafeFileHandle parent, string name, uint mode);
        [DllImport("libc")] private static extern int openat(SafeFileHandle parent, string name, int flags, uint mode);
    }
}
