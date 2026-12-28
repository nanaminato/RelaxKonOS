using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RelaxKonOS.PrivilegedHelper;

public static partial class LinuxUserFileOperations
{
    private static void RenameAt(SafeFileHandle oldDirectory, string oldName,
        SafeFileHandle newDirectory, string newName)
    {
        if (renameat(Descriptor(oldDirectory), oldName, Descriptor(newDirectory), newName) != 0)
            throw NativeIoException("Could not atomically rename a user-execution path");
    }

    private static void RenameAtNoReplace(SafeFileHandle oldDirectory, string oldName,
        SafeFileHandle newDirectory, string newName)
    {
        if (renameat2(Descriptor(oldDirectory), oldName, Descriptor(newDirectory), newName,
                RenameNoReplace) != 0)
            throw NativeIoException("Could not atomically rename a user-execution path");
    }

    private static void UnlinkAt(SafeFileHandle parent, string name, bool removeDirectory)
    {
        if (unlinkat(Descriptor(parent), name, removeDirectory ? RemoveDirectory : 0) != 0)
            throw NativeIoException("Could not delete a user-execution path");
    }

    private static void RemoveDirectoryAt(SafeFileHandle parent, string name)
    {
        if (unlinkat(Descriptor(parent), name, RemoveDirectory) != 0)
            throw NativeIoException("Could not remove the user-execution transaction directory");
    }

    private static void TryRemoveDirectoryAt(SafeFileHandle parent, string name)
    {
        try { RemoveDirectoryAt(parent, name); }
        catch { }
    }

    private static int Descriptor(SafeFileHandle handle) => handle.DangerousGetHandle().ToInt32();
    private static string DescriptorPath(SafeFileHandle handle) => $"/proc/self/fd/{Descriptor(handle)}";
    private static StatxBuffer StatAt(SafeFileHandle parent, string name)
        => TryStatAt(parent, name, out var stat)
            ? stat
            : throw NativeIoException("Could not inspect a user-execution path");

    private static bool TryStatAt(SafeFileHandle parent, string name, out StatxBuffer stat)
    {
        if (statx(Descriptor(parent), name, AtSymlinkNoFollow,
                StatxBasicStats | StatxBirthTime, out stat) == 0)
            return true;
        var error = Marshal.GetLastPInvokeError();
        if (error is 2 or 20) return false;
        throw NativeException("Could not inspect a user-execution path", error);
    }

    private static bool TryStatAtFollowing(SafeFileHandle parent, string name,
        out StatxBuffer stat)
    {
        if (statx(Descriptor(parent), name, 0, StatxBasicStats | StatxBirthTime, out stat) == 0)
            return true;
        var error = Marshal.GetLastPInvokeError();
        if (error is 2 or 20 or 40) return false;
        throw NativeException("Could not inspect a user-execution path", error);
    }

    private static StatxBuffer StatHandle(SafeFileHandle handle)
    {
        if (statx(Descriptor(handle), string.Empty, AtEmptyPath,
                StatxBasicStats | StatxBirthTime, out var stat) != 0)
            throw NativeIoException("Could not inspect an opened user-execution path");
        return stat;
    }

    private static bool IsDirectory(StatxBuffer stat)
        => (stat.Mode & FileTypeMask) == DirectoryType;
    private static bool IsSymbolicLink(StatxBuffer stat)
        => (stat.Mode & FileTypeMask) == SymbolicLinkType;
    private static NodeIdentity Identity(StatxBuffer stat)
        => new(stat.DeviceMajor, stat.DeviceMinor, stat.Inode);

    private static LinuxPathMetadata Metadata(string path, StatxBuffer stat,
        bool reparsePoint)
    {
        var attributes = IsDirectory(stat) ? FileAttributes.Directory : 0;
        if (reparsePoint) attributes |= FileAttributes.ReparsePoint;
        if ((stat.Mode & FileTypeMask) is not (0x4000 or 0x8000 or 0xa000)) attributes |= FileAttributes.Device;
        if (Path.GetFileName(path).StartsWith(".", StringComparison.Ordinal))
            attributes |= FileAttributes.Hidden;
        if (attributes == 0) attributes = FileAttributes.Normal;
        var created = (stat.Mask & StatxBirthTime) != 0
            ? ToDateTimeUtc(stat.BirthTime)
            : ToDateTimeUtc(stat.ChangeTime);
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        if (string.IsNullOrEmpty(name)) name = path;
        return new LinuxPathMetadata(path, name,
            IsDirectory(stat), stat.Size, created, ToDateTimeUtc(stat.ModificationTime),
            ToDateTimeUtc(stat.AccessTime), attributes,
            (UnixFileMode)(stat.Mode & PermissionMask), stat.Owner, stat.Group);
    }

    private static DateTime ToDateTimeUtc(StatxTimestamp timestamp)
        => DateTimeOffset.FromUnixTimeSeconds(timestamp.Seconds).UtcDateTime
            .AddTicks(timestamp.Nanoseconds / 100);

    private static string ReadLinkAt(SafeFileHandle parent, string name)
    {
        var buffer = new byte[4096];
        var length = readlinkat(Descriptor(parent), name, buffer, (nuint)buffer.Length);
        if (length < 0) throw NativeIoException("Could not read a user-execution symbolic link");
        if (length == buffer.Length) throw new IOException("Symbolic link target is too long.");
        return System.Text.Encoding.UTF8.GetString(buffer, 0, checked((int)length));
    }

    private static void ChangeMode(string path, UnixFileMode mode)
    {
        if (chmod(path, (uint)mode) != 0)
            throw NativeIoException("Could not change user-execution path permissions");
    }

    private static Exception NativeIoException(string message)
        => NativeException(message, Marshal.GetLastPInvokeError());

    private static Exception NativeException(string message, int errno)
        => errno is 1 or 13 ? new UnauthorizedAccessException(message)
            : new NativeFileIoException(message, errno);

    private sealed class NativeFileIoException(string message, int errno)
        : IOException($"{message} (errno {errno}).")
    {
        public int Errno { get; } = errno;
    }

    private readonly record struct NodeIdentity(uint DeviceMajor, uint DeviceMinor, ulong Inode);

    public sealed record LinuxPathMetadata(string Path, string Name, bool IsDirectory, ulong Size,
        DateTime CreatedUtc, DateTime ModifiedUtc, DateTime AccessedUtc, FileAttributes Attributes,
        UnixFileMode UnixMode, uint Owner, uint Group);

    [StructLayout(LayoutKind.Sequential)]
    private struct StatxTimestamp
    {
        public long Seconds;
        public uint Nanoseconds;
        private int Reserved;
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct StatxBuffer
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(20)] public uint Owner;
        [FieldOffset(24)] public uint Group;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(40)] public ulong Size;
        [FieldOffset(64)] public StatxTimestamp AccessTime;
        [FieldOffset(80)] public StatxTimestamp BirthTime;
        [FieldOffset(96)] public StatxTimestamp ChangeTime;
        [FieldOffset(112)] public StatxTimestamp ModificationTime;
        [FieldOffset(136)] public uint DeviceMajor;
        [FieldOffset(140)] public uint DeviceMinor;
    }


    [DllImport("libc.so.6", SetLastError = true)] private static extern int open(string path, int flags);
    [DllImport("libc.so.6", SetLastError = true)] private static extern int dup(int descriptor);
    [DllImport("libc.so.6", SetLastError = true)] private static extern int chmod(string path, uint mode);
    [DllImport("libc.so.6", SetLastError = true)] private static extern int chown(string path, uint owner, uint group);
    [DllImport("libc.so.6", SetLastError = true)] private static extern int openat(int directory, string path, int flags);
    [DllImport("libc.so.6", SetLastError = true)] private static extern int openat(int directory, string path, int flags, uint mode);
    [DllImport("libc.so.6", SetLastError = true)] private static extern int mkdirat(int directory, string path, uint mode);
    [DllImport("libc.so.6", SetLastError = true)] private static extern int renameat(int oldDirectory, string oldPath, int newDirectory, string newPath);
    [DllImport("libc.so.6", SetLastError = true)] private static extern int renameat2(int oldDirectory, string oldPath, int newDirectory, string newPath, uint flags);
    [DllImport("libc.so.6", SetLastError = true)] private static extern int unlinkat(int directory, string path, int flags);
    [DllImport("libc.so.6", SetLastError = true)] private static extern long readlinkat(int directory, string path, byte[] buffer, nuint bufferSize);
    [DllImport("libc.so.6", SetLastError = true)] private static extern int statx(int directory, string path, int flags, uint mask, out StatxBuffer stat);
}
