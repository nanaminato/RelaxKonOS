using Microsoft.Win32.SafeHandles;
using RelaxKonOS.Protocol.FileServices;
using RelaxKonOS.Protocol.UserExecution;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Text.Json;

namespace RelaxKonOS.PrivilegedHelper;

// Only the impersonated user (or dropped Unix process) may read ACLs. Native publication pins metadata only.
internal static class ShareDirectorySecurity
{
    internal static DirectorySecurityEvidence Read(string path)
    {
        if (OperatingSystem.IsWindows()) return Windows(path);
        ValidatePath(path);
        if (OperatingSystem.IsLinux()) return Linux(path);
        throw new PlatformNotSupportedException();
    }

    private static void ValidatePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 4096 || path.Any(char.IsControl)
            || !Path.IsPathFullyQualified(path) || Path.GetFullPath(path) != path)
            throw new UnauthorizedAccessException();
    }

    private static string Digest(params object?[] fields) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(fields)));

    [SupportedOSPlatform("windows")]
    private static DirectorySecurityEvidence Windows(string path)
    {
        using var pinned = PinWindows(path, forPublication: false);
        var handle = pinned.Leaf;
        var identity = pinned.Identity;
        var result = GetSecurityInfo(handle, 1, 7, out _, out _, out _, IntPtr.Zero, out var descriptor);
        try
        {
            if (result != 0 || descriptor == IntPtr.Zero) throw new UnauthorizedAccessException();
            var length = GetSecurityDescriptorLength(descriptor);
            if (length is < 20 or > 131072) throw new IOException();
            var data = new byte[length];
            Marshal.Copy(descriptor, data, 0, data.Length);
            var raw = new RawSecurityDescriptor(data, 0);
            var acl = raw.DiscretionaryAcl;
            var kind = acl == null ? ShareAclKind.Absent : acl.Count == 0 ? ShareAclKind.Empty : ShareAclKind.Present;
            var entries = acl?.Cast<GenericAce>().ToArray() ?? [];
            return new(identity, Digest(identity, data), new(kind,
                entries.Any(x => x is QualifiedAce { AceQualifier: AceQualifier.AccessDenied }),
                entries.Any(x => x.IsInherited)), null);
        }
        finally { if (descriptor != IntPtr.Zero) LocalFree(descriptor); }
    }

    internal sealed class WindowsDirectory(List<SafeFileHandle> handles, string identity) : IDisposable
    {
        internal string Identity => identity;
        internal SafeFileHandle Leaf => handles[^1];
        public void Dispose()
        {
            foreach (var handle in handles) handle.Dispose();
        }
    }

    [SupportedOSPlatform("windows")]
    internal static WindowsDirectory PinForPublication(string path) => PinWindows(path, forPublication: true);

    [SupportedOSPlatform("windows")]
    private static WindowsDirectory PinWindows(string path, bool forPublication)
    {
        ValidatePath(path);
        if (Path.GetPathRoot(path) is not { Length: 3 } root || !char.IsAsciiLetter(path[0])
            || path.AsSpan(3).Contains(':') || GetDriveTypeW(root) != 3)
            throw new UnauthorizedAccessException();
        var parts = Path.TrimEndingDirectorySeparator(path)[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 128 || parts.Any(p => p.EndsWith(' ') || p.EndsWith('.')))
            throw new UnauthorizedAccessException();
        var handles = new List<SafeFileHandle>();
        try
        {
            // Pin every ancestor without FILE_SHARE_DELETE and open reparse points themselves.
            var current = root;
            for (var index = 0; index <= parts.Length; index++)
            {
                if (index > 0) current = Path.Combine(current, parts[index - 1]);
                // READ_ATTRIBUTES plus TRAVERSE for publication, READ_CONTROL only for user ACL evidence.
                var leafAccess = forPublication ? 0xA0u : 0x20080u;
                var handle = CreateFileW(@"\\?\" + current, index == parts.Length ? leafAccess : 0x80u,
                    3, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
                handles.Add(handle);
                if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info) ||
                    (info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                    throw new UnauthorizedAccessException();
                if (index != parts.Length) continue;
                var identity = Digest(info.Volume, info.FileIdHigh, info.FileIdLow, info.CreatedHigh, info.CreatedLow);
                return new WindowsDirectory(handles, identity);
            }
            throw new IOException();
        }
        catch
        {
            foreach (var handle in handles) handle.Dispose();
            throw;
        }
    }

    [SupportedOSPlatform("linux")]
    private static DirectorySecurityEvidence Linux(string path)
    {
        const int flags = 0x10000 | 0x20000 | 0x80000 | 0x800; // DIRECTORY, NOFOLLOW, CLOEXEC, NONBLOCK
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 128) throw new UnauthorizedAccessException();
        var fd = openat(-100, "/", flags);
        if (fd < 0) throw new UnauthorizedAccessException();
        try
        {
            foreach (var part in parts)
            {
                var next = openat(fd, part, flags);
                if (next < 0) throw new UnauthorizedAccessException();
                close(fd);
                fd = next;
            }
            var before = Inspect(fd);
            var access = Acl(fd, "system.posix_acl_access");
            var defaults = Acl(fd, "system.posix_acl_default");
            if (!before.Equals(Inspect(fd))) throw new IOException();
            var identity = Digest(before.Major, before.Minor, before.Inode);
            var mode = before.Mode & 0xfff;
            return new(identity, Digest(identity, before.Owner, before.Group, mode, before.Seconds, before.Nanos, access, defaults),
                null, new(mode, access.Length > 0, defaults.Length > 0));
        }
        finally { close(fd); }
    }

    private static byte[] Acl(int fd, string key)
    {
        var data = new byte[65536];
        var length = fgetxattr(fd, key, data, (nuint)data.Length);
        if (length < 0 && Marshal.GetLastPInvokeError() == 61) return []; // ENODATA
        if (length <= 0 || length > data.Length) throw new IOException();
        return data[..(int)length];
    }

    private static Metadata Inspect(int fd)
    {
        const uint mask = 0x19b;
        if (statx(fd, "", 0x1000, mask, out var data) != 0 || (data.Mask & mask) != mask)
            throw new IOException();
        return data;
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Metadata
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(20)] public uint Owner;
        [FieldOffset(24)] public uint Group;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(96)] public long Seconds;
        [FieldOffset(104)] public uint Nanos;
        [FieldOffset(136)] public uint Major;
        [FieldOffset(140)] public uint Minor;
    }

    [StructLayout(LayoutKind.Explicit, Size = 52)]
    private struct Information
    {
        [FieldOffset(0)] public FileAttributes Attributes;
        [FieldOffset(4)] public uint CreatedLow;
        [FieldOffset(8)] public uint CreatedHigh;
        [FieldOffset(28)] public uint Volume;
        [FieldOffset(44)] public uint FileIdHigh;
        [FieldOffset(48)] public uint FileIdLow;
    }

    [DllImport("libc")] private static extern int statx(int fd, string path, int flags, uint mask, out Metadata data);
    [DllImport("libc")] private static extern int openat(int fd, string path, int flags);
    [DllImport("libc")] private static extern int close(int fd);
    [DllImport("libc", SetLastError = true)] private static extern nint fgetxattr(int fd, string key, [Out] byte[] data, nuint size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetDriveTypeW(string root);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll")] private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out Information data);
    [DllImport("advapi32.dll")] private static extern uint GetSecurityDescriptorLength(IntPtr descriptor);
    [DllImport("advapi32.dll")] private static extern uint GetSecurityInfo(SafeFileHandle handle, uint type, uint fields,
        out IntPtr owner, out IntPtr group, out IntPtr dacl, IntPtr sacl, out IntPtr descriptor);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr pointer);
}
