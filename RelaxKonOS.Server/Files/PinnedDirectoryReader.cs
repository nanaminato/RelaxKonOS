using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.Server.Files;

internal sealed record PinnedFile(string Identity, string PathStamp, ReadOnlyMemory<byte> Bytes);

// Construct only for server-authorized roots under the current execution identity.
// No privilege fallback. Unsupported link layouts, file aliases fail closed.
internal class PinnedDirectoryReader
{
    private readonly Dictionary<string, string> _roots = new(StringComparer.Ordinal);
    private protected IReadOnlyCollection<string> AuthorizedRoots => _roots.Keys;

    internal PinnedDirectoryReader(IEnumerable<string> authorizedDirectories)
    {
        foreach (var directory in authorizedDirectories)
        {
            var path = Validate(Path.TrimEndingDirectorySeparator(directory));
            using var handle = Open(path, true);
            _roots.Add(path, handle.Stamp);
        }
    }

    private protected static string Validate(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.Length > 4096 || path.Any(char.IsControl)
            || path != Path.GetFullPath(path) || Path.GetDirectoryName(path) == null || path.Contains('\ufffd'))
            throw new UnauthorizedAccessException();
        if (OperatingSystem.IsWindows() && (Path.GetPathRoot(path) is not { Length: 3 }
            || path.AsSpan(3).Contains(':') || path.Split('\\').Any(p => p.EndsWith('.') || p.EndsWith(' '))))
            throw new UnauthorizedAccessException();
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        return path;
    }

    private protected Opened Authorized(string path, bool directory, Func<string, SafeFileHandle>? openLeaf = null)
    {
        Validate(path);
        var parent = directory ? path : Path.GetDirectoryName(path);
        while (parent != null)
        {
            if (_roots.TryGetValue(parent, out var expected))
                return Open(path, directory, parent, expected, openLeaf);
            parent = Path.GetDirectoryName(parent);
        }
        throw new UnauthorizedAccessException();
    }

    internal string IdentifyDirectory(string path)
    {
        using var opened = Authorized(path, true);
        return opened.Stamp;
    }

    internal string Identify(string path)
    {
        using var opened = Authorized(path, false);
        return opened.Stamp;
    }

    // Hash the verified handle, never reopen a plain path after checking its identity.
    internal string Digest(string path, string expectedStamp, long maximumBytes = long.MaxValue, bool allowWriters = false)
    {
        // Active SQLite writers keep the WAL open. Permit their handles while
        // hashing both sides of a read-only snapshot, still denying deletion.
        using var opened = Authorized(path, false, allowWriters
            ? leaf => CreateFileW(leaf, 0x80000000, 3, 0, 3, 0x00200000, 0)
            : null);
        if (opened.Stamp != expectedStamp) throw new IOException("Ledger identity changed.");
        using var input = new FileStream(opened.Handle, FileAccess.Read);
        var length = input.Length;
        if (length > maximumBytes) throw new IOException("Ledger exceeds capacity.");
        var digest = SHA256.HashData(input);
        if (input.Position != length || input.Length != length) throw new IOException("Ledger size changed.");
        return Convert.ToHexString(digest);
    }

    internal bool RemoveEmptyChild(string path, string expectedStamp)
    {
        if (AuthorizedRoots.Contains(path)) throw new UnauthorizedAccessException();
        using var opened = Authorized(path, true, leaf =>
            CreateFileW(leaf, 0x10080, 3, 0, 3, 0x02200000, 0));
        if (opened.Stamp != expectedStamp) return false;
        if (OperatingSystem.IsWindows())
        {
            byte delete = 1;
            return SetFileInformationByHandle(opened.Handle, 4, ref delete, 1);
        }
        const int RemoveDirectory = 0x200;
        if (IdentifyDirectory(path) != expectedStamp ||
            unlinkat(opened.Handles[^2], Path.GetFileName(path), RemoveDirectory) != 0) return false;
        LinuxDirectorySync.Flush(Path.GetDirectoryName(path)!);
        return true;
    }

    // Only the exact single-link file observed under this authorized root may be retired.
    internal bool UnlinkVerified(string path, string expectedStamp, string digest, long maximumBytes)
    {
        using var opened = Authorized(path, false, leaf =>
            CreateFileW(leaf, 0x80010000, 1, 0, 3, 0x00200000, 0));
        if (opened.Stamp != expectedStamp) return false;
        using var input = new FileStream(opened.Handle, FileAccess.Read);
        var length = input.Length;
        if (length > maximumBytes || Convert.ToHexString(SHA256.HashData(input)) != digest
            || input.Position != length || input.Length != length) return false;

        if (OperatingSystem.IsWindows())
        {
            byte delete = 1;
            return SetFileInformationByHandle(opened.Handle, 4, ref delete, 1);
        }

        // Keep the verified parent descriptor even if the directory tree is renamed.
        var parent = opened.Handles[^2];
        if (Identify(path) != opened.Stamp || unlinkat(parent, Path.GetFileName(path), 0) != 0) return false;
        LinuxDirectorySync.Flush(Path.GetDirectoryName(path)!);
        return true;
    }

    [DllImport("kernel32.dll")]
    private protected static extern bool SetFileInformationByHandle(SafeFileHandle handle, int kind, ref byte value, uint size);
    [DllImport("libc")]
    private static extern int unlinkat(SafeFileHandle parent, string name, int flags);

    // A maintenance probe runs alongside Core and must not prevent SQLite from
    // writing. This only observes file identity and does not lock its contents.
    internal string IdentifySharedFile(string path)
    {
        using var opened = OpenShared(path);
        return opened.Stamp;
    }

    // Retain only the leaf. An open descriptor prevents reuse of its file ID
    // after a rename, without retaining directory handles or denying replacement.
    internal SafeFileHandle PinLinuxFile(string path, out string stamp)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        using var opened = OpenShared(path);
        stamp = opened.Stamp;
        var leaf = opened.Handle;
        opened.Handles.RemoveAt(opened.Handles.Count - 1);
        return leaf;
    }

    private Opened OpenShared(string path) => Authorized(path, false,
        leaf => CreateFileW(leaf, 0x80, 7, 0, 3, 0x00200000, 0));

    // A path comparison alone cannot prove that the exclusive handle locked this file.
    internal void VerifySharedFile(string path, SafeFileHandle held, string expectedStamp)
    {
        using var opened = OpenShared(path);
        if (opened.Stamp != expectedStamp) throw new IOException("Lock path changed.");
        if (OperatingSystem.IsWindows())
        {
            if (!GetFileInformationByHandle(held, out var info) || info.Links != 1 ||
                opened.Identity != WindowsIdentity(info)) throw new IOException("Lock identity changed.");
        }
        else if (statx(held, "", 0x1000, 0x1105, out var stat) != 0 || (stat.Mask & 0x1105) != 0x1105 ||
            stat.Links != 1 || opened.Identity != LinuxIdentity(stat)) throw new IOException("Lock identity changed.");
    }

    private static string WindowsIdentity(WinInfo info) => $"win:{info.Volume:x8}:{info.High:x8}{info.Low:x8}";
    private static string LinuxIdentity(Stat info) => $"linux:{info.Major:x8}:{info.Minor:x8}:{info.Inode:x16}:{info.Mount:x16}";

    internal PinnedFile ReadPinned(string path, int remainingBytes)
    {
        using var opened = Authorized(path, false);
        using var file = new FileStream(opened.Handle, FileAccess.Read);
        if (file.Length > remainingBytes) throw new IOException("Configuration budget exceeded.");
        var content = new byte[(int)file.Length];
        file.ReadExactly(content);
        if (file.Length != content.Length) throw new IOException("Configuration changed.");
        return new(opened.Identity, opened.Stamp, content);
    }

    internal async ValueTask<PinnedFile> ReadPinnedAsync(string path, int remainingBytes, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var opened = Authorized(path, false);
        using var file = new FileStream(opened.Handle, FileAccess.Read);
        if (file.Length > remainingBytes) throw new IOException("Configuration budget exceeded.");
        var content = new byte[(int)file.Length];
        await file.ReadExactlyAsync(content, ct);
        if (file.Length != content.Length) throw new IOException("Configuration changed.");
        return new(opened.Identity, opened.Stamp, content);
    }

    private protected sealed class Opened : IDisposable
    {
        internal readonly List<SafeFileHandle> Handles = [];
        internal SafeFileHandle Handle => Handles[^1];
        internal string Identity = "";
        internal string Stamp = "";
        public void Dispose()
        {
            for (int i = Handles.Count - 1; i >= 0; i--) Handles[i].Dispose();
        }
    }

    private protected static Opened Open(string path, bool directory, string? root = null, string? expected = null,
        Func<string, SafeFileHandle>? openLeaf = null)
    {
        var result = new Opened();
        try
        {
            var cursor = Path.GetPathRoot(path)!;
            var components = path[cursor.Length..].Split(Path.DirectorySeparatorChar);
            if (components.Length > 128) throw new UnauthorizedAccessException();
            if (OperatingSystem.IsLinux()) result.Handles.Add(LinuxHandle(-100, "/", true));
            var validated = root == null;
            ulong? mount = null;
            foreach (var part in components)
            {
                cursor = Path.Combine(cursor, part);
                var folder = directory || cursor != path;
                if (OperatingSystem.IsWindows())
                {
                    // Pin every ancestor against deletion while descending. Open reparse points themselves.
                    var handle = cursor == path && openLeaf != null
                        ? openLeaf(cursor)
                        : CreateFileW(cursor, folder ? 0x80u : 0x80000000u, folder ? 3u : 1u, 0, 3,
                            0x00200000u | (folder ? 0x02000000u : 0u), 0);
                    result.Handles.Add(handle);
                    if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info)
                        || (info.Attributes & FileAttributes.ReparsePoint) != 0
                        || ((info.Attributes & FileAttributes.Directory) != 0) != folder
                        || !folder && info.Links != 1 || (info.High | info.Low) == 0)
                        throw new IOException("Unverified configuration entry.");
                    var actual = new StringBuilder(32768);
                    var length = GetFinalPathNameByHandleW(handle, actual, (uint)actual.Capacity, 0);
                    if (length == 0 || length >= actual.Capacity ||
                        !string.Equals(actual.ToString(), @"\\?\" + cursor, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Unexpected configuration alias.");
                    result.Identity = WindowsIdentity(info);
                }
                else
                {
                    var handle = LinuxHandle(result.Handle.DangerousGetHandle().ToInt32(), part, folder);
                    result.Handles.Add(handle);
                    const uint mask = 0x1105;
                    if (statx(handle, "", 0x1000, mask, out var info) != 0 || (info.Mask & mask) != mask
                        || (info.Mode & 0xf000) != (folder ? 0x4000 : 0x8000) || info.Inode == 0
                        || !folder && info.Links != 1 || mount != null && mount != info.Mount)
                        throw new IOException("Unverified configuration entry.");
                    if (cursor == root) mount = info.Mount;
                    result.Identity = LinuxIdentity(info);
                }
                result.Stamp = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(result.Stamp + result.Identity)));
                if (cursor == root)
                {
                    if (result.Stamp != expected) throw new UnauthorizedAccessException();
                    validated = true;
                }
            }
            if (!validated) throw new UnauthorizedAccessException();
            return result;
        }
        catch { result.Dispose(); throw; }
    }

    private static SafeFileHandle LinuxHandle(int parent, string path, bool directory)
    {
        // O_CLOEXEC | O_NOFOLLOW plus O_PATH | O_DIRECTORY or O_RDONLY | O_NONBLOCK.
        // ARM64 uses the ARM UAPI bit assignments for O_DIRECTORY and O_NOFOLLOW.
        var (noFollow, folder) = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => (0x20000, 0x10000),
            Architecture.Arm64 => (0x8000, 0x4000),
            _ => throw new PlatformNotSupportedException()
        };
        var fd = openat(parent, path, 0x80000 | noFollow | (directory ? 0x200000 | folder : 0x800));
        if (fd < 0) throw new IOException("Unable to open configuration.");
        return new SafeFileHandle(fd, ownsHandle: true);
    }

    [StructLayout(LayoutKind.Explicit, Size = 52)]
    private protected struct WinInfo
    {
        [FieldOffset(0)] public FileAttributes Attributes;
        [FieldOffset(28)] public uint Volume;
        [FieldOffset(40)] public uint Links;
        [FieldOffset(44)] public uint High;
        [FieldOffset(48)] public uint Low;
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private protected struct Stat
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(16)] public uint Links;
        [FieldOffset(20)] public uint Uid;
        [FieldOffset(24)] public uint Gid;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(40)] public ulong Size;
        [FieldOffset(80)] public long BirthSeconds;
        [FieldOffset(88)] public uint BirthNanos;
        [FieldOffset(96)] public long ChangeSeconds;
        [FieldOffset(104)] public uint ChangeNanos;
        [FieldOffset(136)] public uint Major;
        [FieldOffset(140)] public uint Minor;
        [FieldOffset(144)] public ulong Mount;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private protected static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint security,
        uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll")]
    private protected static extern bool GetFileInformationByHandle(SafeFileHandle handle, out WinInfo info);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder path, uint size, uint flags);
    [DllImport("libc")] private static extern int openat(int parent, string part, int flags);
    [DllImport("libc")] private protected static extern int statx(SafeFileHandle fd, string path, int flags, uint mask, out Stat info);
}
