using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.FileServices;

namespace RelaxKonOS.PrivilegedHelper;

// Existing files bound to the verified Samba graph only. No arbitrary destination,
// file creation on first use, symlinks, hard links or loss of extended attributes.
[SupportedOSPlatform("linux")]
internal sealed record SambaManagedFile(string Path, ulong Device, ulong Inode, UnixFileMode Mode, byte[] Bytes, string Revision)
{
    internal static readonly SemaphoreSlim Gate = new(1, 1);
    private const string Include = "/etc/samba/relaxkonos.conf";

    internal static Task<SambaManagedFile> ReadAsync(string path)
    {
        if (path is not (Include or "/etc/samba/smb.conf")) throw new UnauthorizedAccessException();
        var file = ReadExisting(path, default);
        if (file.Bytes.Length > 1024 * 1024) throw new InvalidDataException();
        return Task.FromResult(file);
    }

    private string Identity => $"{Device >> 32:x}.{(uint)Device:x}.{Inode:x}";

    private static SambaManagedFile ReadExisting(string path, CancellationToken ct)
    {
        // SambaDiskSource opens the directory chain and file without following links.
        var input = new SambaDiskSource().Read(null, path, 16 * 1024 * 1024, ct) ?? throw new UnauthorizedAccessException();
        var info = Info(path);
        if ((info.Mode & 0xf000) != 0x8000 || info.Owner != 0 || info.Group != 0 || info.Links != 1 ||
            (info.Mode & 0xe12) != 0 || info.Size != (ulong)input.Bytes.Length || listxattr(path, 0, 0) != 0 ||
            !info.Equals(Info(path))) throw new UnauthorizedAccessException();
        var file = new SambaManagedFile(path, ((ulong)info.Major << 32) | info.Minor, info.Inode,
            (UnixFileMode)(info.Mode & 0x1ff), input.Bytes.ToArray(), input.Revision);
        if (file.Identity != input.Identity ||
            !input.Revision.StartsWith($"{info.ChangeSeconds:x}.{info.ChangeNanos:x}.", StringComparison.Ordinal))
            throw new IOException("Samba file changed.");
        return file;
    }

    internal static async Task<SambaInput?> ReplaceExternalAsync(SambaExpansion target, ReadOnlyMemory<byte> candidate,
        Func<Task<bool>> current, CancellationToken ct)
    {
        if (target.Dedicated || target.Location == Include || !SambaDiskSource.Allowed(target.Location) ||
            candidate.Length > 16 * 1024 * 1024) return null;
        var file = ReadExisting(target.Location, ct);
        if (file.Identity != target.Input.Identity || file.Revision != target.Input.Revision ||
            !file.Bytes.AsSpan().SequenceEqual(target.Input.Bytes.Span)) return null;
        var result = await file.SwitchAsync(candidate.ToArray(), current, ct);
        return result == null ? null : new(result.Identity, result.Revision, result.Bytes);
    }

    internal Task<bool> MatchesAsync()
    {
        var current = ReadExisting(Path, default);
        return Task.FromResult(current.Device == Device && current.Inode == Inode && current.Mode == Mode
            && current.Revision == Revision && current.Bytes.AsSpan().SequenceEqual(Bytes));
    }

    internal async Task<SambaManagedFile> ReplaceAsync(SambaManagedFile main, byte[] candidate,
        Func<Task<bool>> validate)
    {
        if (Path != Include || main.Path != "/etc/samba/smb.conf" || candidate.Length > 1024 * 1024)
            throw new InvalidDataException();
        return await SwitchAsync(candidate, async () => await validate() && await main.MatchesAsync(), default)
            ?? throw new InvalidDataException();
    }

    private async Task<SambaManagedFile?> SwitchAsync(byte[] candidate, Func<Task<bool>> current, CancellationToken ct)
    {
        var staging = Path + "." + Guid.NewGuid().ToString("N") + ".new";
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
                await output.WriteAsync(candidate, ct);
                output.Flush(true);
            }
            if (!await current()) return null;
            File.SetUnixFileMode(staging, Mode);
            var staged = Info(staging);
            if (staged.Owner != 0 || staged.Group != 0 || staged.Links != 1 || (staged.Mode & 0xfff) != (int)Mode
                || (staged.Mode & 0xf000) != 0x8000 || (((ulong)staged.Major << 32) | staged.Minor) != Device
                || listxattr(staging, 0, 0) != 0 || !(await File.ReadAllBytesAsync(staging, ct)).AsSpan().SequenceEqual(candidate)
                || !staged.Equals(Info(staging)) || !await MatchesAsync()) return null;
            ct.ThrowIfCancellationRequested();
            File.Move(staging, Path, true);
            created = false;
            LinuxDirectorySync.Flush(System.IO.Path.GetDirectoryName(Path)!);
            var written = ReadExisting(Path, CancellationToken.None);
            if (written.Device != Device || written.Inode != staged.Inode || written.Mode != Mode ||
                !written.Bytes.AsSpan().SequenceEqual(candidate)) throw new IOException("Samba post-write verification failed.");
            return written;
        }
        finally { if (created) File.Delete(staging); }
    }

    internal static bool TrustedTempParent()
    {
        var parent = Info("/tmp");
        return parent.Owner == 0 && (parent.Mode & 0xf000) == 0x4000 &&
            ((parent.Mode & 0x12) == 0 || (parent.Mode & 0x200) != 0);
    }

    internal static bool PrivateDirectory(string path)
    {
        var info = Info(path);
        return info.Owner == geteuid() && info.Mode == 0x41c0;
    }

    internal static bool TrustedTestparm()
    {
        foreach (var path in new[] { "/usr", "/usr/bin", "/usr/bin/testparm" })
        {
            var metadata = Info(path);
            var binary = path == "/usr/bin/testparm";
            if (metadata.Owner != 0 || (metadata.Mode & 0x12) != 0 ||
                (metadata.Mode & 0xf000) != (binary ? 0x8000 : 0x4000) ||
                binary && ((metadata.Mode & 0xd00) != 0x100 || metadata.Links != 1)) return false;
        }
        return true;
    }

    private static Metadata Info(string path)
    {
        const uint fields = 0x39f;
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
        [FieldOffset(96)] public long ChangeSeconds;
        [FieldOffset(104)] public uint ChangeNanos;
        [FieldOffset(136)] public uint Major;
        [FieldOffset(140)] public uint Minor;
    }
    [DllImport("libc")] private static extern uint geteuid();
    [DllImport("libc")] private static extern int statx(int fd, string path, int flags, uint mask, out Metadata metadata);
    [DllImport("libc")] private static extern nint listxattr(string path, nint names, nuint length);
}
