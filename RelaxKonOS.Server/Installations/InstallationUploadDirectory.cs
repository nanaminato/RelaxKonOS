using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using RelaxKonOS.Server.Files;

namespace RelaxKonOS.Server.Installations;

// Uploads belong to the open handle from the first byte. Never enumerate or
// delete package paths on startup: another installation can own those files.
internal sealed class InstallationUploadDirectory(string root) : PinnedDirectoryReader([root])
{
    internal FileStream Create()
    {
        using var directory = Authorized(root, true);
        const int bufferSize = 81920;
        if (OperatingSystem.IsWindows())
        {
            return new FileStream(Path.Combine(root, Guid.NewGuid().ToString("N") + ".package"),
                FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, bufferSize,
                FileOptions.DeleteOnClose | FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();

        // O_TMPFILE includes the architecture-specific O_DIRECTORY flag.
        // O_EXCL forbids subsequently linking this anonymous file into a directory.
        var folder = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => 0x10000,
            Architecture.Arm64 => 0x4000,
            _ => throw new PlatformNotSupportedException()
        };
        const int temporary = 0x400000, closeOnExec = 0x80000, exclusive = 0x80, readWrite = 2;
        var fd = OpenTemporary(directory.Handle, ".", temporary | folder | closeOnExec | exclusive | readWrite, 0x180);
        if (fd < 0) throw new IOException("Anonymous installation staging unavailable.");
        var handle = new SafeFileHandle(fd, ownsHandle: true);
        try { return new FileStream(handle, FileAccess.ReadWrite, bufferSize, isAsync: false); }
        catch { handle.Dispose(); throw; }
    }

    [DllImport("libc", EntryPoint = "openat", SetLastError = true)]
    private static extern int OpenTemporary(SafeFileHandle directory, string path, int flags, uint mode);
}
