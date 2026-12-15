using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace RelaxKonOS.Server.WebServer.Native;

// Construct only for server-authorized roots under the current execution identity.
// No privilege fallback. Unsupported link layouts, file aliases and glob forms fail closed.
internal sealed partial class NginxDirectorySource : INginxSource
{
    private readonly Dictionary<string, string> _roots = new(StringComparer.Ordinal);
    internal NginxDirectorySource(IEnumerable<string> authorizedDirectories)
    {
        foreach (var directory in authorizedDirectories)
        {
            var path = Validate(Path.TrimEndingDirectorySeparator(directory));
            using var handle = Open(path, true);
            _roots.Add(path, handle.Stamp);
        }
    }

    private static string Validate(string path)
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

    private Opened Authorized(string path, bool directory, SafeFileHandle? transaction = null)
    {
        Validate(path);
        var parent = directory ? path : Path.GetDirectoryName(path);
        while (parent != null)
        {
            if (_roots.TryGetValue(parent, out var expected))
                return Open(path, directory, parent, expected, transaction);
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

    public async ValueTask<NginxFile> ReadAsync(string path, int remainingBytes, CancellationToken ct)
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

    public ValueTask<NginxMatches> MatchAsync(string pattern, int remainingEntries, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var directory = Path.GetDirectoryName(pattern) ?? throw new UnauthorizedAccessException();
        var mask = Path.GetFileName(pattern);
        if (directory.IndexOfAny(['*', '?', '[']) >= 0 || mask.Contains('[') || !mask.All(char.IsAscii))
            throw new NotSupportedException("Unsupported wildcard.");
        using var opened = Authorized(directory, true);
        var pinned = OperatingSystem.IsLinux()
            ? "/proc/self/fd/" + opened.Handle.DangerousGetHandle().ToInt64().ToString(System.Globalization.CultureInfo.InvariantCulture)
            : directory;
        var matches = new List<string>();
        var examined = 0;
        foreach (var item in Directory.EnumerateFileSystemEntries(pinned))
        {
            ct.ThrowIfCancellationRequested();
            if (++examined > remainingEntries) throw new IOException("Directory budget exceeded.");
            var name = Path.GetFileName(item);
            if (OperatingSystem.IsLinux() && name.StartsWith('.') && !mask.StartsWith('.')) continue;
            if (name.Contains('\ufffd') || mask.Contains('?') && !name.All(char.IsAscii)) throw new NotSupportedException();
            if (FileSystemName.MatchesSimpleExpression(mask, name, OperatingSystem.IsWindows()))
                matches.Add(Path.Combine(directory, name));
        }
        // Linux glob in the C locale follows byte order. Keep native enumeration order on Windows.
        if (OperatingSystem.IsLinux())
            matches.Sort((a, b) => Encoding.UTF8.GetBytes(a).AsSpan().SequenceCompareTo(Encoding.UTF8.GetBytes(b)));
        return ValueTask.FromResult(new NginxMatches(opened.Stamp, matches, examined));
    }

    private sealed class Opened : IDisposable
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

    private static Opened Open(string path, bool directory, string? root = null, string? expected = null,
        SafeFileHandle? transaction = null)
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
                    var handle = !folder && transaction != null
                        ? OpenTransactionalTarget(cursor, transaction)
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
                    result.Identity = $"win:{info.Volume:x8}:{info.High:x8}{info.Low:x8}";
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
                    result.Identity = $"linux:{info.Major:x8}:{info.Minor:x8}:{info.Inode:x16}:{info.Mount:x16}";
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
        var fd = openat(parent, path, 0x80000 | 0x20000 | (directory ? 0x210000 : 0x800));
        if (fd < 0) throw new IOException("Unable to open configuration.");
        return new SafeFileHandle(fd, ownsHandle: true);
    }

    [StructLayout(LayoutKind.Explicit, Size = 52)]
    private struct WinInfo
    {
        [FieldOffset(0)] public FileAttributes Attributes;
        [FieldOffset(28)] public uint Volume;
        [FieldOffset(40)] public uint Links;
        [FieldOffset(44)] public uint High;
        [FieldOffset(48)] public uint Low;
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Stat
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(16)] public uint Links;
        [FieldOffset(20)] public uint Uid;
        [FieldOffset(24)] public uint Gid;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(136)] public uint Major;
        [FieldOffset(140)] public uint Minor;
        [FieldOffset(144)] public ulong Mount;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint security,
        uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll")]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out WinInfo info);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder path, uint size, uint flags);
    [DllImport("libc")] private static extern int openat(int parent, string part, int flags);
    [DllImport("libc")] private static extern int statx(SafeFileHandle fd, string path, int flags, uint mask, out Stat info);
}
