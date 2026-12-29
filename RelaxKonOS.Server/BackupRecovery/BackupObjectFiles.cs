using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Files;

namespace RelaxKonOS.Server.BackupRecovery;

internal sealed record BackupRetirement(Guid BackupId, string PathStamp, string CiphertextSha256);

// Retention may unlink exactly one recorded file. It never owns other entries in the directory.
internal sealed class BackupObjectFiles(string root) : PinnedDirectoryReader([root])
{
    internal bool Retire(BackupRetirement receipt, long maximumBytes)
    {
        var objects = Path.Combine(root, "objects");
        var folder = Path.Combine(objects, receipt.BackupId.ToString("N"));
        var path = Path.Combine(folder, "definition.rkbr");
        try
        {
            try
            {
                _ = File.GetAttributes(objects);
                IdentifyDirectory(objects);
                _ = File.GetAttributes(folder);
                IdentifyDirectory(folder);
                _ = File.GetAttributes(path);
            }
            catch (FileNotFoundException) { return true; } // Previous unlink completed.
            using var opened = Authorized(path, false, leaf =>
                CreateFileW(leaf, 0x80010000, 1, 0, 3, 0x00200000, 0));
            if (opened.Stamp != receipt.PathStamp) return false;
            using var input = new FileStream(opened.Handle, FileAccess.Read);
            var length = input.Length;
            if (length > maximumBytes || Convert.ToHexString(SHA256.HashData(input)) != receipt.CiphertextSha256
                || input.Position != length || input.Length != length) return false;

            if (OperatingSystem.IsWindows())
            {
                byte delete = 1;
                return SetFileInformationByHandle(opened.Handle, 4, ref delete, 1);
            }

            // Keep the verified parent descriptor even if the directory tree is renamed.
            var parent = opened.Handles[^2];
            if (Identify(path) != opened.Stamp || unlinkat(parent, Path.GetFileName(path), 0) != 0) return false;
            LinuxDirectorySync.Flush(folder);
            return true;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException) { return false; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint security,
        uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll")]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int kind, ref byte value, uint size);
    [DllImport("libc")]
    private static extern int unlinkat(SafeFileHandle parent, string name, int flags);
}
