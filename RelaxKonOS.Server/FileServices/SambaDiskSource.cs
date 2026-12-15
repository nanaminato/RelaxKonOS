using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace RelaxKonOS.Server.FileServices;

// The system Helper reads only its fixed configuration tree. No client-selected root.
internal sealed class SambaDiskSource : ISambaSource
{
    private readonly Dictionary<SambaInput, string> _paths = new(ReferenceEqualityComparer.Instance);
    private const int Directory = 0x10000, NoFollow = 0x20000, CloseOnExec = 0x80000, NonBlock = 0x800;

    internal static bool Allowed(string path) => path.Length <= 4096 &&
        path.StartsWith("/etc/samba/", StringComparison.Ordinal) && path.EndsWith(".conf", StringComparison.Ordinal)
        && !path.Any(c => char.IsControl(c) || c is '\\' or '%' or '*' or '?' or '$' or '"' or '\'')
        && path[1..].Split('/') is { Length: <= 32 } parts && parts.All(x => x is not ("" or "." or ".."));

    public SambaInput? Read(SambaInput? parent, string location, int remainingBytes, CancellationToken ct)
    {
        var file = Open(location, remainingBytes, ct);
        if (file != null) _paths.Add(file, location);
        return file;
    }

    public bool Unchanged(SambaInput file, CancellationToken ct) =>
        _paths.TryGetValue(file, out var path) && Open(path, file.Bytes.Length, ct) is { } current &&
        current.Identity == file.Identity && current.Revision == file.Revision;

    private static SambaInput? Open(string path, int remaining, CancellationToken ct)
    {
        if (!OperatingSystem.IsLinux() || !Allowed(path)) return null;
        var parts = path[1..].Split('/');
        var fd = -100;
        try
        {
            for (var i = 0; i < parts.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                var directory = i < parts.Length - 1;
                var next = openat(fd, i == 0 ? "/" + parts[i] : parts[i],
                    CloseOnExec | NoFollow | NonBlock | (directory ? Directory : 0));
                if (next < 0) return null;
                if (fd >= 0) close(fd);
                fd = next;
                var info = Inspect(fd);
                if (info.Owner != 0 || (info.Mode & 0x12) != 0 ||
                    (info.Mode & 0xf000) != (directory ? 0x4000 : 0x8000)) return null;
                if (directory) continue;
                if (info.Links != 1 || info.Size > (ulong)remaining) return null;
                using var handle = new SafeFileHandle((IntPtr)fd, ownsHandle: false);
                var data = new byte[(int)info.Size];
                var cursor = 0;
                while (cursor < data.Length)
                {
                    ct.ThrowIfCancellationRequested();
                    var read = RandomAccess.Read(handle, data.AsSpan(cursor, Math.Min(65536, data.Length - cursor)), cursor);
                    if (read <= 0) return null;
                    cursor += read;
                }
                if (!info.Equals(Inspect(fd))) return null;
                return new($"{info.Major:x}.{info.Minor:x}.{info.Inode:x}",
                    $"{info.ChangeSeconds:x}.{info.ChangeNanos:x}.{Convert.ToHexString(SHA256.HashData(data))}", data);
            }
            return null;
        }
        finally { if (fd >= 0) close(fd); }
    }

    private static Metadata Inspect(int fd)
    {
        const uint fields = 0x31f | 0x80;
        if (statx(fd, "", 0x1000, fields, out var info) != 0 || (info.Mask & fields) != fields)
            throw new IOException("Samba configuration metadata unavailable.");
        return info;
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Metadata
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(16)] public uint Links;
        [FieldOffset(20)] public uint Owner;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(40)] public ulong Size;
        [FieldOffset(96)] public long ChangeSeconds;
        [FieldOffset(104)] public uint ChangeNanos;
        [FieldOffset(136)] public uint Major;
        [FieldOffset(140)] public uint Minor;
    }

    [DllImport("libc")] private static extern int openat(int fd, string path, int flags);
    [DllImport("libc")] private static extern int close(int fd);
    [DllImport("libc")] private static extern int statx(int fd, string path, int flags, uint mask, out Metadata info);
}
