using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using RelaxKonOS.ServerModule.Git.Contracts;

namespace RelaxKonOS.ServerModule.Git;

// Hold the original inode for the operation. The relay connects through
// this descriptor even if the selected pathname is unlinked and rebound.
internal sealed class GitBuildSocket : IDisposable
{
    private readonly string _path;
    private SafeFileHandle? _handle;
    private GitBuildResponder? _responder;

    private GitBuildSocket(string path, SafeFileHandle handle) => (_path, _handle) = (path, handle);

    internal static GitBuildSocket Open(string host)
    {
        const int pathOnly = 0x200000, closeOnExec = 0x80000;
        var path = host["unix://".Length..];
        var descriptor = OpenFile(path, pathOnly | closeOnExec);
        if (descriptor < 0) throw Unavailable();
        var socket = new GitBuildSocket(path, new SafeFileHandle(descriptor, ownsHandle: true));
        try
        {
            socket.CheckedHost();
            return socket;
        }
        catch { socket.Dispose(); throw; }
    }

    internal GitBuildSocket Transfer()
    {
        var handle = _handle ?? throw Unavailable();
        var transferred = new GitBuildSocket(_path, handle) { _responder = _responder };
        _handle = null;
        _responder = null;
        return transferred;
    }

    internal async Task<string> VerifyAsync(CancellationToken ct)
    {
        var host = CheckedHost();
        try
        {
            _responder ??= new GitBuildResponder();
            using var verified = await _responder.ConnectAsync(host["unix://".Length..], ct);
            return CheckedHost();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or OperationCanceledException)
        {
            throw Unavailable();
        }
    }

    internal async Task<GitBuildRelay> BeginCommandAsync(CancellationToken ct)
    {
        var host = await VerifyAsync(ct);
        try { return new GitBuildRelay(host["unix://".Length..], _responder!); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Net.Sockets.SocketException)
        {
            throw Unavailable();
        }
    }

    internal string CheckedHost()
    {
        var handle = _handle ?? throw Unavailable();
        var pinned = $"/proc/{Environment.ProcessId}/fd/{handle.DangerousGetHandle()}";
        try
        {
            var original = Identity(pinned);
            if (Identity(_path) != original) throw Unavailable();
            return "unix://" + pinned;
        }
        finally { GC.KeepAlive(handle); }
    }

    private static (uint Major, uint Minor, ulong Inode) Identity(string path)
    {
        const uint required = 0x101; // STATX_TYPE | STATX_INO
        if (Statx(-100, path, 0, required, out var value) != 0 || (value.Mask & required) != required
            || (value.Mode & 0xf000) != 0xc000 || value.Inode == 0)
            throw Unavailable();
        return (value.DeviceMajor, value.DeviceMinor, value.Inode);
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _responder, null)?.Dispose();
        Interlocked.Exchange(ref _handle, null)?.Dispose();
    }

    private static GitBuildProblem Unavailable() => new("git-build.builder-unavailable", 503);

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Stat
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(136)] public uint DeviceMajor;
        [FieldOffset(140)] public uint DeviceMinor;
    }

    [DllImport("libc", EntryPoint = "open")]
    private static extern int OpenFile([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", EntryPoint = "statx")]
    private static extern int Statx(int directory, [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags,
        uint mask, out Stat value);
}
