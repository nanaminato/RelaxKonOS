using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;
using RelaxKonOS.ManagedRuntimes.ComponentPackages;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

public static partial class PrivilegedOperationExecutor
{
    // A proxy-only override can be valid for package verification without belonging to
    // us. Only our private inode, with its original contents, may be replaced or retired.
    [SupportedOSPlatform("linux")]
    private sealed class DockerProxyDropIn : LinuxTrustedFiles
    {
        private const string Name = ManagedServiceOverride.DockerDropInFile;
        private const string Attribute = "user.relaxkonos.docker-proxy";
        private const UnixFileMode Private = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        private const uint NoReplace = 1, Exchange = 2;

        [DllImport("libc", SetLastError = true)]
        private static extern int renameat2(SafeFileHandle source, string name, SafeFileHandle target, string destination, uint flags);
        [DllImport("libc", SetLastError = true)]
        private static extern int fsetxattr(SafeFileHandle file, string key, byte[] value, nuint size, int flags);
        [DllImport("libc", SetLastError = true)]
        private static extern nint fgetxattr(SafeFileHandle file, string key, [Out] byte[] value, nuint size);

        internal sealed record Image(string Identity, string Digest);

        private static byte[] Proof(string identity, byte[] bytes)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData(Encoding.ASCII.GetBytes(Attribute + "/" + identity + "/"));
            hash.AppendData(bytes);
            return hash.GetHashAndReset();
        }

        private static Image? Read(string path)
        {
            SafeFileHandle file;
            try { file = Open(path, false, default); }
            catch (FileNotFoundException) { return null; }
            using (file)
            {
                var facts = Inspect(file, false);
                if (facts.Size is 0 or > 8192 || (facts.Mode & 0xfff) != (int)Private)
                    throw new UnauthorizedAccessException();
                using var input = File.OpenRead(Pinned(file));
                var bytes = new byte[facts.Size];
                input.ReadExactly(bytes);
                var proof = new byte[32];
                if (fgetxattr(input.SafeFileHandle, Attribute, proof, 32) != 32 ||
                    !CryptographicOperations.FixedTimeEquals(proof, Proof(facts.Identity, bytes)) ||
                    !bytes.AsSpan().StartsWith(Encoding.ASCII.GetBytes(ManagedServiceOverride.DockerProxyMarker + "\n")) ||
                    !ManagedServiceOverride.IsProxyOnlyUnitOverride(Encoding.UTF8.GetString(bytes)))
                    throw new UnauthorizedAccessException();
                Recheck(path, file, false, facts.Stamp, default);
                return new(facts.Identity, Convert.ToHexString(proof));
            }
        }

        internal static bool Matches(Image? expected) => Read(DockerProxyDropInPath) == expected;

        internal static DockerProxyObservation Observe(DockerInvocation service)
        {
            const string parent = DockerProxyDropInDirectory;
            var loaded = service.Units.ServiceDropIns;
            if (service.Pid == 0 || loaded is not ("" or DockerProxyDropInPath)) throw new UnauthorizedAccessException();
            using var system = Open(Path.GetDirectoryName(parent)!, true, default);
            SafeFileHandle? directory;
            try { directory = Open(parent, true, default); }
            catch (FileNotFoundException) when (loaded == "") { directory = null; }
            using (directory)
            {
                var file = directory == null ? null : Read(DockerProxyDropInPath);
                if ((file == null) != (loaded == "") || directory != null &&
                    Directory.EnumerateFileSystemEntries(Pinned(directory)).Any(path => Path.GetFileName(path) != Name))
                    throw new UnauthorizedAccessException();
                var evidence = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
                {
                    service.Observation().Revision, Parent = directory == null ? null : Inspect(directory, true).Stamp, file
                });
                return new(Convert.ToHexString(SHA256.HashData(evidence)), file != null);
            }
        }

        internal static Image? Publish(string? content, DockerInvocation service, string expected)
        {
            const string parent = DockerProxyDropInDirectory;
            var loaded = service.Units.ServiceDropIns;
            if (loaded == "" && content == null) throw new UnauthorizedAccessException();
            if (Observe(service).Revision != expected) throw new UnauthorizedAccessException();
            if (loaded == "" && !Path.Exists(parent))
                Directory.CreateDirectory(parent, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            using var directory = Open(parent, true, default);
            var original = Read(DockerProxyDropInPath);
            if ((original == null) != (loaded == "") ||
                Directory.EnumerateFileSystemEntries(Pinned(directory)).Any(path => Path.GetFileName(path) != Name))
                throw new UnauthorizedAccessException();

            var stage = ".rk-" + Guid.NewGuid().ToString("N");
            var temporary = parent + "/" + stage;
            var pinned = Pinned(directory) + "/" + stage;
            var moved = false;
            string? stagedIdentity = null;
            Image? replacement = null;
            try
            {
                if (content != null)
                {
                    var bytes = Encoding.UTF8.GetBytes(content);
                    using (var output = new FileStream(pinned, new FileStreamOptions
                    {
                        Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, UnixCreateMode = Private
                    }))
                    {
                        stagedIdentity = Inspect(output.SafeFileHandle, false).Identity;
                        output.Write(bytes);
                        var proof = Proof(stagedIdentity, bytes);
                        if (fsetxattr(output.SafeFileHandle, Attribute, proof, 32, 1) != 0)
                            throw new IOException();
                        output.Flush(true);
                        replacement = new(stagedIdentity, Convert.ToHexString(proof));
                    }
                    if (Read(temporary) != replacement) throw new IOException();
                }

                Recheck(parent, directory, true, Inspect(directory, true).Stamp, default);
                if (!Matches(original)) throw new IOException();
                var result = replacement == null
                    ? renameat2(directory, Name, directory, stage, NoReplace)
                    : renameat2(directory, stage, directory, Name, original == null ? NoReplace : Exchange);
                if (result != 0) throw new IOException();
                moved = true;
                LinuxDirectorySync.Flush(parent);
                // Preserve unexpected displaced material for explicit reconciliation.
                if (!Matches(replacement) || Read(temporary) != original) throw new IOException();
                if (original != null)
                {
                    File.Delete(pinned);
                    LinuxDirectorySync.Flush(parent);
                }
                return replacement;
            }
            finally
            {
                if (!moved && stagedIdentity != null)
                {
                    using var staged = Open(temporary, false, default);
                    if (Inspect(staged, false).Identity == stagedIdentity) File.Delete(pinned);
                }
            }
        }
    }
}
