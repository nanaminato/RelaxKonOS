using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.PrivilegedHelper;

// Temporary boundary for the existing dedicated include. No arbitrary destination,
// file creation on first use, symlinks, hard links or loss of extended attributes.
[SupportedOSPlatform("linux")]
internal sealed record SambaManagedFile(string Path, ulong Device, ulong Inode, UnixFileMode Mode, byte[] Bytes)
{
    internal static readonly SemaphoreSlim Gate = new(1, 1);
    private const string Include = "/etc/samba/relaxkonos.conf";

    internal static async Task<SambaManagedFile> ReadAsync(string path)
    {
        if (path is not (Include or "/etc/samba/smb.conf")) throw new UnauthorizedAccessException();
        foreach (var directory in new[] { "/etc", "/etc/samba" })
        {
            var parent = Info(directory);
            if ((parent.Mode & 0xf000) != 0x4000 || parent.Owner != 0 || (parent.Mode & 0x12) != 0)
                throw new UnauthorizedAccessException();
        }
        var info = Info(path);
        if ((info.Mode & 0xf000) != 0x8000 || info.Owner != 0 || info.Group != 0 || info.Links != 1
            || (info.Mode & 0xe12) != 0 || info.Size > 1024 * 1024 || listxattr(path, 0, 0) != 0)
            throw new UnauthorizedAccessException();
        using var stream = File.OpenRead(path);
        var bytes = new byte[checked((int)info.Size)];
        await stream.ReadExactlyAsync(bytes);
        if (stream.Length != bytes.Length || !info.Equals(Info(path))) throw new IOException("Samba file changed.");
        return new(path, ((ulong)info.Major << 32) | info.Minor, info.Inode, (UnixFileMode)(info.Mode & 0x1ff), bytes);
    }

    internal async Task<bool> MatchesAsync()
    {
        var current = await ReadAsync(Path);
        return current.Device == Device && current.Inode == Inode && current.Mode == Mode
            && current.Bytes.AsSpan().SequenceEqual(Bytes);
    }

    internal async Task<SambaManagedFile> ReplaceAsync(SambaManagedFile main, byte[] candidate,
        Func<string, Task<bool>> validate)
    {
        if (Path != Include || main.Path != "/etc/samba/smb.conf" || candidate.Length > 1024 * 1024)
            throw new InvalidDataException();
        var staging = Include + "." + Guid.NewGuid().ToString("N") + ".new";
        var created = false;
        try
        {
            await using (var output = new FileStream(staging, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
            }))
            {
                created = true;
                await output.WriteAsync(candidate);
                output.Flush(true);
            }
            if (!await validate(staging) || !(await File.ReadAllBytesAsync(staging)).AsSpan().SequenceEqual(candidate))
                throw new InvalidDataException();
            File.SetUnixFileMode(staging, Mode);
            var staged = Info(staging);
            if (staged.Owner != 0 || staged.Group != 0 || staged.Links != 1 || (staged.Mode & 0xfff) != (int)Mode
                || listxattr(staging, 0, 0) != 0 || !await main.MatchesAsync() || !await MatchesAsync())
                throw new InvalidDataException();
            File.Move(staging, Include, true);
            created = false;
            LinuxDirectorySync.Flush("/etc/samba");
            var written = new SambaManagedFile(Include, Device, staged.Inode, Mode, candidate);
            if (!await written.MatchesAsync()) throw new IOException("Samba post-write verification failed.");
            return written;
        }
        finally { if (created) File.Delete(staging); }
    }

    internal async Task<bool> ValidateAsync(string staging, Func<string, Task<bool>> test)
    {
        if (Path != "/etc/samba/smb.conf" || !staging.StartsWith(Include + ".", StringComparison.Ordinal)
            || !staging.EndsWith(".new", StringComparison.Ordinal)
            || !Guid.TryParseExact(staging[(Include.Length + 1)..^4], "N", out _)) return false;
        var main = new System.Text.UTF8Encoding(false, true).GetString(Bytes);
        var candidate = SambaMainConfiguration.ValidationView(main, Include, staging);
        var view = Path + "." + Guid.NewGuid().ToString("N") + ".new";
        var created = false;
        try
        {
            await using (var output = new FileStream(view, new FileStreamOptions
            {
                Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
            }))
            {
                created = true;
                await output.WriteAsync(System.Text.Encoding.UTF8.GetBytes(candidate));
                output.Flush(true);
            }
            return await test(view);
        }
        finally { if (created) File.Delete(view); }
    }

    private static Metadata Info(string path)
    {
        const uint fields = 0x31f;
        if (statx(-100, path, 0x100, fields, out var info) != 0 || (info.Mask & fields) != fields)
            throw new IOException("Samba metadata unavailable.");
        return info;
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Metadata
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(16)] public uint Links;
        [FieldOffset(20)] public uint Owner;
        [FieldOffset(24)] public uint Group;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(40)] public ulong Size;
        [FieldOffset(136)] public uint Major;
        [FieldOffset(140)] public uint Minor;
    }
    [DllImport("libc")] private static extern int statx(int fd, string path, int flags, uint mask, out Metadata metadata);
    [DllImport("libc")] private static extern nint listxattr(string path, nint names, nuint length);
}
