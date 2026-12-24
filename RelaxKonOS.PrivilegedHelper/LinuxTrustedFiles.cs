using System.Diagnostics;
using System.Text;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RelaxKonOS.PrivilegedHelper;

// Host-selected canonical paths only. Reject aliases before opening data.
internal abstract partial class LinuxTrustedFiles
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
    private protected struct Metadata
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

    private protected static Metadata Inspect(SafeFileHandle handle, bool directory)
    {
        if (statx(handle, "", EmptyPath, BasicStats, out var value) != 0 || (value.Mask & BasicStats) != BasicStats ||
            !Trusted(value.Owner, value.Mode, value.Links, directory))
            throw new UnauthorizedAccessException();
        return value;
    }

    private protected static SafeFileHandle? OpenProcessImage(int pid)
    {
        if (pid <= 0 || !OperatingSystem.IsLinux()) return null;
        var fd = openat(-100, FormattableString.Invariant($"/proc/{pid}/exe"), PathOnly | CloseOnExec);
        return fd < 0 ? null : new SafeFileHandle((IntPtr)fd, true);
    }

    // Compare only metadata through the kernel-owned root of a verified process.
    // systemd may give a service a private mount namespace with a different file at the same name.
    private protected static bool ProcessSeesFile(int pid, string path, string stamp)
    {
        if (pid <= 1 || !OperatingSystem.IsLinux() || !path.StartsWith('/') || path != Path.GetFullPath(path)) return false;
        var fd = openat(-100, FormattableString.Invariant($"/proc/{pid}/root{path}"),
            PathOnly | CloseOnExec | NoFollow(RuntimeInformation.ProcessArchitecture));
        if (fd < 0) return false;
        using var handle = new SafeFileHandle((IntPtr)fd, true);
        return Inspect(handle, false).Stamp == stamp;
    }

    private protected static SafeFileHandle Open(string path, bool directory, CancellationToken ct)
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException();
        if (!path.StartsWith('/') || path.Length > 4096 || path.IndexOf('\0') >= 0 ||
            path.Split('/').Skip(1).Any(part => part is "" or "." or "..")) throw new UnauthorizedAccessException();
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

    private protected static string Pinned(SafeFileHandle handle) =>
        FormattableString.Invariant($"/proc/self/fd/{handle.DangerousGetHandle().ToInt32()}");

    private protected static void Recheck(string path, SafeFileHandle handle, bool directory, string stamp, CancellationToken ct)
    {
        using var latest = Open(path, directory, ct);
        if (Inspect(handle, directory).Stamp != stamp || Inspect(latest, directory).Stamp != stamp)
            throw new IOException();
    }

    private protected static async Task<string> ReadTextAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[65537];
        var used = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken: ct);
        if (used == buffer.Length) throw new IOException();
        return new UTF8Encoding(false, true).GetString(buffer, 0, used);
    }

    private protected static async Task<string> CommandAsync(string binary, string[] args, CancellationToken ct)
    {
        using var pinned = Open(binary, false, ct);
        var stamp = Inspect(pinned, false).Stamp;
        var start = new ProcessStartInfo(binary)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = "/"
        };
        start.Environment.Clear();
        start.Environment["LC_ALL"] = "C";
        foreach (var argument in args) start.ArgumentList.Add(argument);
        ct.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new IOException();
        try
        {
            var output = ReadTextAsync(process.StandardOutput.BaseStream, ct);
            var error = ReadTextAsync(process.StandardError.BaseStream, ct);
            await Task.WhenAll(output, error, process.WaitForExitAsync(ct)).WaitAsync(ct);
            if (process.ExitCode != 0 || !string.IsNullOrWhiteSpace(await error)) throw new IOException();
            Recheck(binary, pinned, false, stamp, ct);
            return await output;
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }
}
