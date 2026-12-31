using System.Diagnostics;
using System.Net;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using RelaxKonOS.Protocol.WebServers;

namespace RelaxKonOS.PrivilegedHelper;

[System.Runtime.Versioning.SupportedOSPlatform("linux")]
internal static class NginxValidatorNetwork
{
    // nginx -t actually binds each socket. A blank bwrap network has no private
    // address, so provide the exact /32 or /128 on lo in a fresh, disconnected network.
    // The launcher thread must never be reused for other Helper work.
    internal static Process Start(ProcessStartInfo start, string address)
    {
        if (address is "127.0.0.1" or "::1")
        {
            start.ArgumentList.Insert(0, "--unshare-net");
            return Process.Start(start) ?? throw new IOException();
        }
        if (!NativeNginxAddress.IsPrivateIPv4(address) && !NativeNginxAddress.IsLocalUla(address))
            throw new UnauthorizedAccessException();
        var bytes = IPAddress.Parse(address).GetAddressBytes();
        Process? process = null;
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var parent = Network();
                if (unshare(CloneNewNet) != 0 || Network() == parent)
                    throw new IOException("Cannot isolate Nginx validation.");
                ConfigureLoopback(bytes);
                process = Process.Start(start);
            }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
        }) { IsBackground = true };
        thread.Start();
        thread.Join();
        failure?.Throw();
        return process ?? throw new IOException();
    }

    private static string Network() =>
        new FileInfo("/proc/thread-self/ns/net").LinkTarget is { } target && target.StartsWith("net:[", StringComparison.Ordinal)
            ? target : throw new IOException("Missing validator network identity.");

    private const int CloneNewNet = 0x40000000;
    private const ushort Inet = 2, Datagram = 2, Up = 1;
    private const int CloseOnExec = 0x80000;
    private const uint SetAddress = 0x8916, SetNetmask = 0x891c, SetFlags = 0x8914;

    private static void ConfigureLoopback(byte[] address)
    {
        var fd = socket(Inet, Datagram | CloseOnExec, 0);
        if (fd < 0) throw new IOException();
        try
        {
            // Linux ifreq starts with IFNAMSIZ bytes followed by a flags or sockaddr_in union.
            void Set(uint request, ushort value, byte[]? ip = null)
            {
                var data = new byte[40];
                "lo"u8.CopyTo(data);
                BitConverter.TryWriteBytes(data.AsSpan(16), value);
                ip?.CopyTo(data, 20);
                if (ioctl(fd, request, data) != 0) throw new IOException("Cannot configure the private validator network.");
            }
            if (address.Length == 4)
            {
                Set(SetAddress, Inet, address);
                Set(SetNetmask, Inet, [255, 255, 255, 255]);
            }
            else
            {
                // Linux SIOCSIFADDR on AF_INET6 uses in6_ifreq, not ifreq.
                var index = if_nametoindex("lo");
                if (index == 0 || address.Length != 16) throw new IOException();
                var request = new byte[24];
                address.CopyTo(request, 0);
                BitConverter.TryWriteBytes(request.AsSpan(16), 128u);
                BitConverter.TryWriteBytes(request.AsSpan(20), index);
                const int Inet6 = 10;
                var six = socket(Inet6, Datagram | CloseOnExec, 0);
                if (six < 0) throw new IOException();
                try
                {
                    if (ioctl(six, SetAddress, request) != 0) throw new IOException("Cannot bind validator ULA.");
                }
                finally { close(six); }
            }
            Set(SetFlags, Up);
        }
        finally { close(fd); }
    }

    [DllImport("libc")] private static extern uint if_nametoindex([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport("libc")] private static extern int unshare(int flags);
    [DllImport("libc")] private static extern int socket(int domain, int type, int protocol);
    [DllImport("libc")] private static extern int ioctl(int fd, nuint request, byte[] data);
    [DllImport("libc")] private static extern int close(int fd);
}
