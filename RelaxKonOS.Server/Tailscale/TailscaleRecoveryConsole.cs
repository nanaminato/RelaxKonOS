using System.Net;
using System.Net.Sockets;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

namespace RelaxKonOS.Server.Tailscale;

/// <summary>Short-lived recovery witness on the physical console. No TCP listener, no
/// caller-supplied proof, and no command input. A witness never confers a network grant.</summary>
internal static class TailscaleRecoveryConsole
{
    private const string Pipe = "RelaxKonOS-Tailscale-Recovery";
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
    private static UnixDomainSocketEndPoint Endpoint => new("\0" + Pipe);
    internal sealed record Witness(Guid Generation, string Peer, DateTimeOffset Expires);

    internal static async Task<int> RunAsync(string peer)
    {
        if (!IPAddress.TryParse(peer, out var ip) || !ConsoleActive()) return 77;
        Console.WriteLine($"Confirm independent local recovery access for Tailscale changes from {Normalize(ip)}.");
        Console.WriteLine("Type CONFIRM to stay on duty for up to five minutes. Press Ctrl+C to revoke.");
        if (Console.ReadLine() != "CONFIRM" || !ConsoleActive()) return 77;
        var witness = new Witness(Guid.NewGuid(), Normalize(ip), DateTimeOffset.UtcNow + Lifetime);
        var frame = JsonSerializer.SerializeToUtf8Bytes(witness);
        using var stop = new CancellationTokenSource(Lifetime);
        ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += cancel;
        try
        {
            if (OperatingSystem.IsLinux())
            {
                using var server = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                server.Bind(Endpoint);
                server.Listen(4);
                while (!stop.IsCancellationRequested)
                {
                    using var connection = await server.AcceptAsync(stop.Token);
                    if (!ConsoleActive()) return 77;
                    using var stream = new NetworkStream(connection);
                    await WriteAsync(stream, frame, stop.Token);
                }
            }
            else if (OperatingSystem.IsWindows())
            {
                var acl = new PipeSecurity();
                var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
                acl.SetOwner(admins);
                acl.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
                    PipeAccessRights.FullControl, AccessControlType.Deny));
                acl.AddAccessRule(new(admins, PipeAccessRights.FullControl, AccessControlType.Allow));
                acl.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
                    PipeAccessRights.Read, AccessControlType.Allow));
                while (!stop.IsCancellationRequested)
                {
                    using var server = NamedPipeServerStreamAcl.Create(Pipe, PipeDirection.Out, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 0, 512, acl);
                    await server.WaitForConnectionAsync(stop.Token);
                    if (!ConsoleActive()) return 77;
                    await WriteAsync(server, frame, stop.Token);
                }
            }
            else return 64;
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is SocketException or IOException or UnauthorizedAccessException) { return 75; }
        finally { Console.CancelKeyPress -= cancel; }
        return 0;
    }

    private static async Task WriteAsync(Stream stream, byte[] frame, CancellationToken ct)
    {
        try
        {
            await stream.WriteAsync(new[] { checked((byte)frame.Length) }, ct);
            await stream.WriteAsync(frame, ct);
        }
        catch (IOException) { }
    }

    private static string Normalize(IPAddress address) =>
        (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();

    private static bool ConsoleActive()
    {
        if (Console.IsInputRedirected || Console.IsOutputRedirected) return false;
        if (OperatingSystem.IsLinux())
        {
            try
            {
                var tty = File.ReadAllText("/sys/class/tty/tty0/active").Trim();
                return geteuid() == 0 && tty.StartsWith("tty", StringComparison.Ordinal) &&
                    int.TryParse(tty.AsSpan(3), out var n) && n > 0 &&
                    new FileInfo("/proc/self/fd/0").LinkTarget == "/dev/" + tty && tcgetpgrp(0) == getpgrp();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
        if (OperatingSystem.IsWindows())
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator) &&
                ProcessIdToSessionId((uint)Environment.ProcessId, out var session) && session != 0 &&
                session == WTSGetActiveConsoleSessionId();
        }
        return false;
    }

    internal static async Task<TailscaleAccessEvidence?> InspectAsync(HttpContext http, TailscaleReadGrant grant,
        string instance, CancellationToken ct)
    {
        if (!grant.Manage || http.Request.Headers.ContainsKey("Forwarded") ||
            http.Request.Headers.ContainsKey("X-Forwarded-For") || http.Request.Headers.ContainsKey("X-Original-For") ||
            http.Connection.RemoteIpAddress is not { } remote ||
            http.Connection.LocalIpAddress is not { } local || http.Connection.LocalPort <= 0) return null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMilliseconds(650));
        try
        {
            var proof = await ReadAsync(timeout.Token);
            ct.ThrowIfCancellationRequested();
            return Bind(proof, instance, local, http.Connection.LocalPort, remote, DateTimeOffset.UtcNow);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (Exception e) when (e is IOException or SocketException or UnauthorizedAccessException
            or JsonException or System.Security.SecurityException or TimeoutException) { return null; }
    }

    internal static TailscaleAccessEvidence? Bind(Witness? proof, string instance, IPAddress local,
        int port, IPAddress remote, DateTimeOffset now)
    {
        if (proof == null || proof.Generation == Guid.Empty || proof.Peer != Normalize(remote) ||
            proof.Expires <= now || proof.Expires > now + Lifetime || string.IsNullOrWhiteSpace(instance)) return null;
        return new(instance, $"{Normalize(remote)}>{Normalize(local)}:{port}", "physical-console",
            proof.Generation.ToString("N"), proof.Expires);
    }

    private static async Task<Witness?> ReadAsync(CancellationToken ct)
    {
        if (OperatingSystem.IsLinux())
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await socket.ConnectAsync(Endpoint, ct);
            var credentials = new byte[12];
            var length = credentials.Length;
            if (getsockopt(socket.Handle, 1, 17, credentials, ref length) != 0 ||
                length != credentials.Length || BitConverter.ToUInt32(credentials, 4) != 0) return null;
            using var stream = new NetworkStream(socket);
            return await ReadFrameAsync(stream, ct);
        }
        if (OperatingSystem.IsWindows())
        {
            using var stream = new NamedPipeClientStream(".", Pipe, PipeAccessRights.Read,
                PipeOptions.Asynchronous, TokenImpersonationLevel.Identification, HandleInheritability.None);
            await stream.ConnectAsync(400, ct);
            if (stream.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner ||
                !owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)) return null;
            return await ReadFrameAsync(stream, ct);
        }
        return null;
    }

    private static async Task<Witness?> ReadFrameAsync(Stream stream, CancellationToken ct)
    {
        var length = new byte[1];
        await stream.ReadExactlyAsync(length, ct);
        var bytes = new byte[length[0]];
        await stream.ReadExactlyAsync(bytes, ct);
        return JsonSerializer.Deserialize<Witness>(bytes);
    }

    [DllImport("libc")] private static extern uint geteuid();
    [DllImport("libc")] private static extern int tcgetpgrp(int fd);
    [DllImport("libc")] private static extern int getpgrp();
    [DllImport("libc")] private static extern int getsockopt(IntPtr fd, int level, int name, byte[] buffer, ref int size);
    [DllImport("kernel32.dll")] private static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("kernel32.dll")] private static extern bool ProcessIdToSessionId(uint id, out uint session);
}
