using System.IO.Enumeration;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RelaxKonOS.PrivilegedHelper;

// Only trusted service discovery supplies the entry. No caller-controlled physical root.
internal sealed partial class SquidLinuxSource : ISquidSource
{
    private const int PathOnly = 1 << 21, CloseOnExec = 1 << 19, EmptyPath = 0x1000;
    private const uint BasicStats = 0x7ff;
    // Linux UAPI arch/arm64/include/uapi/asm/fcntl.h overrides asm-generic/fcntl.h.
    internal static int NoFollow(Architecture architecture) => architecture switch
    {
        Architecture.X64 => 1 << 17,
        Architecture.Arm64 => 1 << 15,
        _ => throw new PlatformNotSupportedException()
    };

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Metadata
    {
        [FieldOffset(0)] internal uint Mask;
        [FieldOffset(16)] internal uint Links;
        [FieldOffset(20)] internal uint Owner;
        [FieldOffset(24)] internal uint Group;
        [FieldOffset(28)] internal ushort Mode;
        [FieldOffset(32)] internal ulong Inode;
        [FieldOffset(40)] internal ulong Size;
        [FieldOffset(96)] internal long ChangeSeconds;
        [FieldOffset(104)] internal uint ChangeNanoseconds;
        [FieldOffset(112)] internal long ModifiedSeconds;
        [FieldOffset(120)] internal uint ModifiedNanoseconds;
        [FieldOffset(136)] internal uint Major;
        [FieldOffset(140)] internal uint Minor;

        internal readonly string Identity => FormattableString.Invariant($"{Major}:{Minor}:{Inode}");
        internal readonly string Stamp => FormattableString.Invariant($"{Identity}:{Mode}:{Group}:{Size}:{ChangeSeconds}:{ChangeNanoseconds}:{ModifiedSeconds}:{ModifiedNanoseconds}");
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int openat(int dir, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, int flags);
    [DllImport("libc", SetLastError = true)]
    private static extern int statx(SafeFileHandle handle, [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        int flags, uint mask, out Metadata result);

    internal static bool Trusted(uint owner, ushort mode, uint links, bool directory) =>
        owner == 0 && (mode & 0x12) == 0 && (mode & 0xf000) == (directory ? 0x4000 : 0x8000) &&
        (directory || links == 1);

    private static Metadata Inspect(SafeFileHandle handle, bool directory)
    {
        if (statx(handle, "", EmptyPath, BasicStats, out var value) != 0 || (value.Mask & BasicStats) != BasicStats ||
            !Trusted(value.Owner, value.Mode, value.Links, directory))
            throw new UnauthorizedAccessException();
        return value;
    }

    private static SafeFileHandle Open(string path, bool directory, CancellationToken ct)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        var flags = PathOnly | CloseOnExec | NoFollow(RuntimeInformation.ProcessArchitecture);
        SafeFileHandle? parent = null;
        try
        {
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (int index = 0; index < parts.Length; index++)
            {
                ct.ThrowIfCancellationRequested();
                var fd = openat(parent == null ? -100 : parent.DangerousGetHandle().ToInt32(),
                    parent == null ? "/" + parts[index] : parts[index], flags);
                GC.KeepAlive(parent);
                if (fd < 0)
                {
                    var error = Marshal.GetLastPInvokeError();
                    if (error is 1 or 13 or 40) throw new UnauthorizedAccessException();
                    if (error == 2 && index == parts.Length - 1) throw new FileNotFoundException();
                    throw new IOException();
                }
                parent?.Dispose();
                parent = new SafeFileHandle((IntPtr)fd, true);
                Inspect(parent, directory || index < parts.Length - 1);
            }
            var result = parent ?? throw new UnauthorizedAccessException();
            parent = null;
            return result;
        }
        finally { parent?.Dispose(); }
    }

    private static string Pinned(SafeFileHandle handle) =>
        FormattableString.Invariant($"/proc/self/fd/{handle.DangerousGetHandle().ToInt32()}");

    private static void Recheck(string path, SafeFileHandle handle, bool directory, string stamp, CancellationToken ct)
    {
        using var latest = Open(path, directory, ct);
        if (Inspect(handle, directory).Stamp != stamp || Inspect(latest, directory).Stamp != stamp)
            throw new IOException();
    }

    public async Task<SquidSourceFile> ReadAsync(string path, int remainingBytes, CancellationToken ct)
    {
        if (!SquidNativeGraph.Safe(path)) throw new UnauthorizedAccessException();
        using var pinned = Open(path, false, ct);
        var before = Inspect(pinned, false);
        if (remainingBytes < 0 || before.Size > (ulong)Math.Min(remainingBytes, 4 * 1024 * 1024))
            throw new SquidSourceLimitException();
        // O_PATH lets us reject special files before opening anything for data.
        using var file = File.OpenHandle(Pinned(pinned), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (Inspect(file, false).Stamp != before.Stamp) throw new IOException();
        var bytes = new byte[(int)before.Size];
        for (var offset = 0; offset < bytes.Length;)
        {
            var count = await RandomAccess.ReadAsync(file, bytes.AsMemory(offset), offset, ct);
            if (count == 0) throw new IOException();
            offset += count;
        }
        Recheck(path, pinned, false, before.Stamp, ct);
        return new(before.Identity, bytes, before.Stamp);
    }

    public Task<IReadOnlyList<string>> MatchAsync(string pattern, int remainingFiles, CancellationToken ct)
    {
        if (!SquidNativeGraph.Safe(pattern, true) || !pattern.Contains('*')) throw new UnauthorizedAccessException();
        var slash = pattern.LastIndexOf('/');
        var path = pattern[..slash];
        var expression = pattern[(slash + 1)..];
        using var pinned = Open(path, true, ct);
        var before = Inspect(pinned, true);
        var names = Directory.EnumerateFileSystemEntries(Pinned(pinned)).Select(Path.GetFileName);
        var result = SelectMatches(names, expression, remainingFiles, ct);
        Recheck(path, pinned, true, before.Stamp, ct);
        return Task.FromResult<IReadOnlyList<string>>(result.Select(name => path + "/" + name).ToArray());
    }

    internal static List<string> SelectMatches(IEnumerable<string?> names, string expression, int limit, CancellationToken ct)
    {
        var result = new List<string>();
        var scanned = 0;
        foreach (var name in names)
        {
            ct.ThrowIfCancellationRequested();
            if (++scanned > 4096) throw new SquidSourceLimitException();
            if (string.IsNullOrEmpty(name) || name[0] == '.' && expression[0] != '.') continue;
            if (!FileSystemName.MatchesSimpleExpression(expression, name, ignoreCase: false)) continue;
            if (result.Count >= limit) throw new SquidSourceLimitException();
            result.Add(name);
        }
        result.Sort(StringComparer.Ordinal);
        return result;
    }
}

internal sealed class SquidSourceLimitException : IOException;
