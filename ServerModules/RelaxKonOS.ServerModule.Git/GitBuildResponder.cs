using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace RelaxKonOS.ServerModule.Git;

// SO_PEERCRED can describe the parent that opened the listener (e.g. systemd).
// SCM_CREDENTIALS instead identifies the sender of the response bytes. This
// samples the local responder, not a remote daemon behind a proxy.
internal sealed class GitBuildResponder : IDisposable
{
    private readonly record struct Sender(int Pid, uint Uid, uint Gid);
    private Sender? _sender;
    private SafeFileHandle? _process;
    private bool _changed;

    internal async Task VerifyAsync(string endpoint, CancellationToken ct)
    {
        if (_changed || RuntimeInformation.ProcessArchitecture is not (Architecture.Arm64 or Architecture.X64))
            throw new IOException();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        socket.SetRawSocketOption(1, 16, BitConverter.GetBytes(1)); // SOL_SOCKET / SO_PASSCRED
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(endpoint), timeout.Token);
        ReadOnlyMemory<byte> request = "HEAD /_ping HTTP/1.1\r\nHost: docker\r\nConnection: close\r\n\r\n"u8.ToArray();
        while (!request.IsEmpty)
        {
            int sent = await socket.SendAsync(request, SocketFlags.None, timeout.Token);
            if (sent == 0) throw new IOException();
            request = request[sent..];
        }

        // Bound both the response and the wait, including split status lines.
        var status = new byte[13];
        var count = 0;
        while (count < status.Length)
        {
            if (await socket.ReceiveAsync(status.AsMemory(count, 1), SocketFlags.Peek, timeout.Token) == 0)
                throw new IOException();
            var sender = Receive(socket, status, ref count);
            if (_sender == null)
            {
                var fd = PidfdOpen(434, sender.Pid, 0);
                if (fd < 0) throw new IOException();
                _process = new SafeFileHandle((nint)fd, ownsHandle: true);
                _sender = sender;
            }
            var poll = new PollFd { Descriptor = _process!.DangerousGetHandle().ToInt32(), Events = 1 };
            if (sender != _sender || Poll(ref poll, 1, 0) != 0)
            {
                _changed = true;
                throw new IOException();
            }
        }
        if (!status.AsSpan().SequenceEqual("HTTP/1.1 200 "u8) && !status.AsSpan().SequenceEqual("HTTP/1.0 200 "u8))
            throw new IOException();
    }

    public void Dispose() => _process?.Dispose();

    // Linux LP64: iovec followed by a cmsghdr with space for one ucred.
    private static Sender Receive(Socket socket, byte[] buffer, ref int count)
    {
        var memory = Marshal.AllocHGlobal(64);
        try
        {
            var control = memory + 16;
            var data = memory + 48;
            Marshal.WriteIntPtr(memory, data);
            Marshal.WriteIntPtr(memory, 8, buffer.Length - count);
            var message = new Message { Vectors = memory, Count = 1, Control = control, ControlLength = 32 };
            const int dontWait = 0x40, closeOnExec = 0x40000000, truncated = 0x28;
            var received = ReceiveMessage(socket.SafeHandle, ref message, dontWait | closeOnExec);
            if (received <= 0 || received > buffer.Length - count || (message.Flags & truncated) != 0 ||
                message.ControlLength != 32 || Marshal.ReadInt64(control) != 28 ||
                Marshal.ReadInt32(control, 8) != 1 || Marshal.ReadInt32(control, 12) != 2)
                throw new IOException();
            var sender = new Sender(Marshal.ReadInt32(control, 16), (uint)Marshal.ReadInt32(control, 20),
                (uint)Marshal.ReadInt32(control, 24));
            if (sender.Pid <= 0) throw new IOException();
            Marshal.Copy(data, buffer, count, (int)received);
            count += (int)received;
            return sender;
        }
        finally { Marshal.FreeHGlobal(memory); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Name;
        public uint NameLength;
        public nint Vectors;
        public nuint Count;
        public nint Control;
        public nuint ControlLength;
        public int Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd
    {
        public int Descriptor;
        public short Events;
        public short ReturnedEvents;
    }

    [DllImport("libc", EntryPoint = "recvmsg")]
    private static extern nint ReceiveMessage(SafeSocketHandle socket, ref Message message, int flags);

    [DllImport("libc", EntryPoint = "syscall")]
    private static extern long PidfdOpen(long number, int pid, uint flags);

    [DllImport("libc", EntryPoint = "poll")]
    private static extern int Poll(ref PollFd descriptor, nuint count, int timeout);
}
