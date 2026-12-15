using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RelaxKonOS.Protocol.UserExecution;

/// <summary>Host-local lock identity only. Call under the effective OS identity. Never an access grant.</summary>
public static partial class GitDirectoryIdentity
{
    public static string Read(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.IndexOfAny(['\0', '\r', '\n']) >= 0)
            throw new ArgumentException("Expected an absolute directory path.");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!string.Equals(full, Path.TrimEndingDirectorySeparator(path), StringComparison.Ordinal))
            throw new ArgumentException("Expected a canonical directory path.");
        if (OperatingSystem.IsLinux()) return Linux(full);
        if (OperatingSystem.IsWindows() && Path.GetPathRoot(full) is { Length: 3 } drive
            && char.IsAsciiLetter(drive[0]) && drive[1] == ':' && !full.AsSpan(3).Contains(':'))
            return Windows(full, drive);
        throw new NotSupportedException("Unsupported Git directory identity.");
    }

    private static string Windows(string path, string drive)
    {
        var cursor = drive;
        var parts = path[drive.Length..].Split('\\');
        foreach (var part in parts)
        {
            if (part.EndsWith('.') || part.EndsWith(' ')) throw new IOException("Ambiguous directory.");
            cursor = Path.Combine(cursor, part);
            // FILE_READ_ATTRIBUTES, share read/write/delete, OPEN_EXISTING, backup semantics + open reparse point.
            using var handle = CreateFileW(cursor, 0x80, 7, 0, 3, 0x02200000, 0);
            if (handle.IsInvalid || !GetFileInformationByHandleEx(handle, 9, out AttributeTag tag, 8)
                || (tag.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                throw new IOException("Cannot verify Git directory.");
            if (cursor.Length != path.Length) continue;
            if (!GetFileInformationByHandleEx(handle, 18, out FileId id, 24) || (id.Low | id.High) == 0)
                throw new IOException("Missing Git directory ID.");
            return $"win:{id.Volume:x16}:{id.High:x16}{id.Low:x16}";
        }
        throw new IOException("Incomplete Git directory path.");
    }

    private static string Linux(string path)
    {
        // Open each child relative to its pinned parent. O_PATH | O_DIRECTORY | O_NOFOLLOW.
        const int flags = 0x200000 | 0x10000 | 0x20000;
        var fd = openat(-100, "/", flags);
        if (fd < 0) throw new IOException("Cannot open root.");
        try
        {
            foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                var child = openat(fd, part, flags);
                if (child < 0) throw new IOException("Cannot verify Git directory.");
                close(fd);
                fd = child;
            }
            return LinuxIdentity(fd);
        }
        finally { close(fd); }
    }

    private static string LinuxIdentity(int fd)
    {
        if (statx(fd, "", 0x1000, 0x100, out var info) != 0 || (info.Mask & 0x100) == 0 || info.Inode == 0)
            throw new IOException("Missing Git directory ID.");
        return $"linux:{info.Major:x8}:{info.Minor:x8}:{info.Inode:x16}";
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Stat
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(16)] public uint Links;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(136)] public uint Major;
        [FieldOffset(140)] public uint Minor;
        [FieldOffset(144)] public ulong MountId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AttributeTag { public FileAttributes Attributes; public uint Tag; }
    [StructLayout(LayoutKind.Sequential)]
    private struct FileId { public ulong Volume, Low, High; }

    [DllImport("libc", SetLastError = true)] private static extern int openat(int parent, string path, int flags);
    [DllImport("libc")] private static extern int close(int fd);
    [DllImport("libc")] private static extern int statx(int fd, string path, int flags, uint mask, out Stat info);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint security,
        uint creation, uint flags, nint template);
    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out AttributeTag tag, uint size);
    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out FileId id, uint size);
}
