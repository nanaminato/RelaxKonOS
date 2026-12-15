using Microsoft.Win32.SafeHandles;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.Protocol.Git;
using System.Runtime.InteropServices;

namespace RelaxKonOS.Protocol.UserExecution;

public static partial class GitDirectoryIdentity
{
    public static bool ValidTextPath(string? relative) => GitConflictFileAccess.IsRelativePath(relative)
        && relative!.Length <= 4096 && !relative.Any(char.IsControl)
        && (!OperatingSystem.IsWindows() || relative.Split('/').All(part =>
            !part.EndsWith('.') && !part.EndsWith(' ')));

    public static byte[] ReadText(string root, string expectedRoot, string relative)
    {
        using var file = OpenText(root, expectedRoot, relative, false);
        return TextFileCodec.ReadBytesAsync(file).GetAwaiter().GetResult();
    }

    public static bool WriteText(string root, string expectedRoot, string relative, byte[] content, string version)
    {
        using var file = OpenText(root, expectedRoot, relative, true);
        return ConditionalFileWrite.ReplaceOpened(file, content, version, TextFileCodec.MaximumBytes);
    }

    private static FileStream OpenText(string root, string expectedRoot, string relative, bool write)
    {
        if (!ValidTextPath(relative)) throw new ArgumentException("Invalid worktree text path.");
        if (Read(root) != expectedRoot) throw new IOException("Worktree changed.");
        var parts = relative.Split('/');
        if (OperatingSystem.IsLinux()) return OpenLinuxText(root, expectedRoot, parts, write);
        if (!OperatingSystem.IsWindows()) throw new NotSupportedException();
        // Open every component without following reparse points. Deny delete sharing while descending.
        var held = new List<SafeFileHandle>();
        try
        {
            var full = Path.Combine(root, Path.Combine(parts));
            var current = Path.GetPathRoot(full)!;
            foreach (var part in full[current.Length..].Split('\\'))
            {
                current = Path.Combine(current, part);
                if (current == full) break;
                var parent = CreateFileW(current, 0x80, 3, 0, 3, 0x02200000, 0);
                held.Add(parent);
                if (parent.IsInvalid || !GetFileInformationByHandleEx(parent, 9, out AttributeTag tag, 8)
                    || (tag.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                    throw new IOException("Invalid parent directory.");
            }
            if (Read(root) != expectedRoot) throw new IOException("Worktree changed.");
            var handle = CreateFileW(full, write ? 0xc0000000u : 0x80000000u, write ? 0u : 1u, 0, 3, 0x00200000, 0);
            var error = Marshal.GetLastWin32Error();
            try
            {
                if (handle.IsInvalid && error is 2 or 3) throw new FileNotFoundException();
                if (handle.IsInvalid && error == 5) throw new UnauthorizedAccessException();
                if (handle.IsInvalid || !GetFileInformationByHandleEx(handle, 9, out AttributeTag tag, 8)
                    || (tag.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0
                    || !GetFileInformationByHandleEx(handle, 1, out StandardInfo info, 24) || info.Links != 1)
                    throw new IOException("Not a single-link ordinary file.");
                // A DOS short-name alias must not disguise .git or a different normalized target.
                var canonical = new System.Text.StringBuilder(32768);
                var length = GetFinalPathNameByHandleW(handle, canonical, (uint)canonical.Capacity, 0);
                if (length == 0 || length >= canonical.Capacity ||
                    !string.Equals(canonical.ToString(), @"\\?\" + full, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Unexpected resolved file path.");
                return new FileStream(handle, write ? FileAccess.ReadWrite : FileAccess.Read);
            }
            catch { handle.Dispose(); throw; }
        }
        finally { foreach (var parent in held) parent.Dispose(); }
    }

    private static FileStream OpenLinuxText(string root, string expectedRoot, string[] parts, bool write)
    {
        const int directory = 0x200000 | 0x10000 | 0x20000;
        var fd = openat(-100, "/", directory);
        if (fd < 0) throw new IOException("Cannot open root.");
        try
        {
            void Descend(string part)
            {
                var child = openat(fd, part, directory);
                if (child < 0) throw new IOException("Invalid parent directory.");
                close(fd);
                fd = child;
            }
            foreach (var part in root.Split('/', StringSplitOptions.RemoveEmptyEntries)) Descend(part);
            if (LinuxIdentity(fd) != expectedRoot) throw new IOException("Worktree changed.");
            for (var i = 0; i < parts.Length - 1; i++) Descend(parts[i]);
            // O_NOFOLLOW | O_NONBLOCK, no O_CREAT or O_TRUNC. flock matches FileShare.None on Linux.
            var target = openat(fd, parts[^1], 0x20000 | 0x800 | 0x80000 | (write ? 2 : 0));
            if (target < 0)
            {
                if (Marshal.GetLastWin32Error() == 2) throw new FileNotFoundException();
                if (Marshal.GetLastWin32Error() == 13) throw new UnauthorizedAccessException();
                throw new IOException("Cannot open worktree file.");
            }
            var handle = new SafeFileHandle(target, ownsHandle: true);
            try
            {
                if (statx(target, "", 0x1000, 5, out var info) != 0 || (info.Mask & 5) != 5
                    || (info.Mode & 0xf000) != 0x8000 || info.Links != 1 || flock(target, (write ? 2 : 1) | 4) != 0)
                    throw new IOException("Not an available single-link ordinary file.");
                return new FileStream(handle, write ? FileAccess.ReadWrite : FileAccess.Read);
            }
            catch { handle.Dispose(); throw; }
        }
        finally { close(fd); }
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct StandardInfo { [FieldOffset(16)] public uint Links; }
    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int kind, out StandardInfo info, uint size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, System.Text.StringBuilder name, uint size, uint flags);
    [DllImport("libc")] private static extern int flock(int fd, int operation);
}
