using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace RelaxKonOS.Server.Docker;

// The standalone Windows CLI reopens its inputs without FILE_SHARE_DELETE.
// Keep the frozen bytes in Core and expose only process-bound local pipes.
internal sealed class WindowsComposeInputs : IAsyncDisposable
{
    private readonly Lock gate = new();
    private readonly CancellationTokenSource stop = new();
    private readonly List<Task> servers = [];
    private readonly byte[] descriptor;
    private Process? reader;

    [SupportedOSPlatform("windows")]
    internal WindowsComposeInputs()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var owner = identity.User ?? throw new DockerReadException("docker.render_unverified");
        var acl = new PipeSecurity();
        acl.SetOwner(owner);
        acl.SetAccessRuleProtection(true, false);
        acl.AddAccessRule(new(owner, PipeAccessRights.FullControl, AccessControlType.Allow));
        descriptor = acl.GetSecurityDescriptorBinaryForm();
    }

    [SupportedOSPlatform("windows")]
    internal string Stage(ComposeSourceInput input)
    {
        var name = $"rk-compose-{Environment.ProcessId}-{Guid.NewGuid():N}";
        // Compose opens env files for metadata as well as for the actual
        // contents. A second open can precede completion of the first.
        var count = input.Environment ? 8 : 3;
        var path = @"\\.\pipe\" + name;
        NamedPipeServerStream Open(bool first) => CreateLocal(path, first, count * 2, Math.Max(4096, input.Bytes.Length));
        for (var i = 0; i < count; ++i)
            servers.Add(ServeAsync(Open(i == 0), () => Open(false), input.Bytes, stop.Token));
        return path;
    }

    // Reject remote pipe clients at the transport. Denying the NETWORK SID
    // also rejects local children of a host running in an SSH logon session.
    [SupportedOSPlatform("windows")]
    private NamedPipeServerStream CreateLocal(string path, bool first, int instances, int size)
    {
        const int outbound = 2, rejectRemote = 8;
        var mode = outbound | (int)PipeOptions.Asynchronous | (first ? (int)PipeOptions.FirstPipeInstance : 0);
        var pinned = GCHandle.Alloc(descriptor, GCHandleType.Pinned);
        try
        {
            var attributes = new SecurityAttributes
            {
                Length = Marshal.SizeOf<SecurityAttributes>(), Descriptor = pinned.AddrOfPinnedObject()
            };
            var handle = CreateNamedPipeW(path, mode, rejectRemote, instances, size, 0, 0, ref attributes);
            try
            {
                if (handle.IsInvalid) throw new DockerReadException("docker.render_unverified");
                return new NamedPipeServerStream(PipeDirection.Out, isAsync: true, isConnected: false, handle);
            }
            catch { handle.Dispose(); throw; }
        }
        finally { pinned.Free(); }
    }

    // Serialize launch and PID checks, including the transition from up to ps.
    internal bool Start(Process process)
    {
        lock (gate)
        {
            if (reader != null || !process.Start()) return false;
            reader = process;
            return true;
        }
    }

    internal void Detach()
    {
        lock (gate) reader = null;
    }

    private bool Authorized(NamedPipeServerStream pipe)
    {
        lock (gate)
            return reader != null && GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var pid)
                && pid == reader.Id && !reader.HasExited;
    }

    private async Task ServeAsync(NamedPipeServerStream current, Func<NamedPipeServerStream> open,
        ReadOnlyMemory<byte> bytes, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await current.WaitForConnectionAsync(ct);
                    if (Authorized(current)) await current.WriteAsync(bytes, ct);
                }
                catch (IOException ex) when ((ex.HResult & 0xffff) is 109 or 232 or 233)
                {
                    // A metadata probe closed without reading. Never reuse its connection.
                }
                if (ct.IsCancellationRequested) break;
                var previous = current;
                current = open();
                previous.Dispose();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally { current.Dispose(); }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            stop.Cancel();
            await Task.WhenAll(servers);
        }
        finally { stop.Dispose(); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public IntPtr Descriptor;
        public int Inherit;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafePipeHandle CreateNamedPipeW(string name, int mode, int pipeMode, int instances,
        int outBufferSize, int inBufferSize, int timeout, ref SecurityAttributes attributes);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint client);
}
