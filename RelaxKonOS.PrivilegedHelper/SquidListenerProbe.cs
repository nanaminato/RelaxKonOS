using Microsoft.Win32.SafeHandles;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace RelaxKonOS.PrivilegedHelper;

internal abstract partial class LinuxTrustedFiles
{
    // Ubuntu /var/log may be group-writable by syslog. Pin each component and accept
    // only the distribution proxy account's regular, single-link access log.
    private protected static (SafeFileHandle Handle, string Identity) OpenSquidLog(CancellationToken ct)
    {
        using var parent = Open("/var", true, ct);
        static uint Account(string file, string name)
        {
            using var handle = Open(file, false, default);
            var ids = File.ReadLines(Pinned(handle)).Where(x => x.StartsWith(name + ":", StringComparison.Ordinal))
                .Select(x => x.Split(':')).Take(2).ToArray();
            if (ids is not [[_, _, var id, ..]] || !uint.TryParse(id, out var uid) || uid == 0)
                throw new IOException();
            return uid;
        }

        static SafeFileHandle Child(SafeFileHandle directory, string name, uint owner, bool folder, out Metadata info)
        {
            var fd = openat(directory.DangerousGetHandle().ToInt32(), name,
                PathOnly | CloseOnExec | NoFollow(RuntimeInformation.ProcessArchitecture));
            GC.KeepAlive(directory);
            if (fd < 0) throw new IOException();
            var file = new SafeFileHandle((IntPtr)fd, true);
            try
            {
                if (statx(file, "", EmptyPath, BasicStats, out info) != 0 || (info.Mask & BasicStats) != BasicStats ||
                    info.Owner != owner || (info.Mode & 0xF002) != (folder ? 0x4000 : 0x8000) ||
                    !folder && info.Links != 1 || (info.Mode & 0x10) != 0 &&
                    (name != "log" || info.Group != Account("/etc/group", "syslog"))) throw new IOException();
                return file;
            }
            catch { file.Dispose(); throw; }
        }

        uint proxy = Account("/etc/passwd", "proxy");
        using var logs = Child(parent, "log", 0, true, out _);
        using var squid = Child(logs, "squid", proxy, true, out _);
        using var pinned = Child(squid, "access.log", proxy, false, out var metadata);
        return (File.OpenHandle(Pinned(pinned), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete),
            metadata.Identity);
    }
}

internal sealed partial class SquidLinuxSource
{
    internal static async Task<SquidTrialEvidence?> ProbeListenerAsync(SquidInstance instance, SquidTrialRequest trial,
        CancellationToken ct)
    {
        try
        {
            if (instance.Identity != trial.Instance || trial.Port is < 1024 or > 65535 or 18081 or 18082 or 18083)
                return null;
            var consent = await new SquidLinuxSource().ReadAsync("/etc/squid/relaxkonos-probe.enabled", 64, ct);
            if (!consent.Bytes.AsSpan().SequenceEqual("loopback 18081 18082 18083\n"u8)) return null;
            var observation = await ObserveInstanceAsync(ct);
            if (observation.Instance != instance || observation.Graph is not { Revision: not null } graph ||
                !graph.Declarations.Any(x => x.Name == "http_port" && x.Arguments is [var value] &&
                    value == $"127.0.0.1:{trial.Port}")) return null;
            var evidence = await WitnessAsync(trial, ct);
            return await InspectInstanceAsync(ct) == instance ? evidence : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SocketException or OperationCanceledException)
        { return null; }
    }

    internal static async Task<SquidTrialEvidence?> WitnessAsync(SquidTrialRequest trial, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(6));
        var token = timeout.Token;
        var port = trial.Trial switch { SquidTrial.Allow => 18081, SquidTrial.Deny => 18082, _ => 18083 };
        var path = $"/relaxkonos-probe/{trial.Nonce:N}";
        var url = $"http://127.0.0.1:{port}{path}";
        using var origin = new TcpListener(IPAddress.Loopback, port);
        origin.Start(1);
        using var proxy = new TcpClient(AddressFamily.InterNetwork);
        for (;;)
        {
            try { await proxy.ConnectAsync(IPAddress.Loopback, trial.Port, token); break; }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.ConnectionRefused)
            { await Task.Delay(80, token); }
        }

        var (file, identity) = OpenSquidLog(token);
        using var log = file;
        var start = RandomAccess.GetLength(log);
        var stream = proxy.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes(
            $"GET {url} HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nConnection: close\r\n\r\n"), token);
        bool reached = false;
        if (trial.Trial == SquidTrial.Allow)
        {
            using var forwarded = await origin.AcceptTcpClientAsync(token);
            var sink = forwarded.GetStream();
            var request = await HeadersAsync(sink, token);
            if (!request[0].StartsWith($"GET {path} HTTP/1.", StringComparison.Ordinal)) return null;
            reached = true;
            await sink.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), token);
        }
        var headers = await HeadersAsync(stream, token);
        if (headers[0].Split(' ') is not ["HTTP/1.0" or "HTTP/1.1", var code, ..] ||
            code is not ("200" or "403" or "407")) return null;
        bool challenge = headers.Skip(1).Any(x => x.StartsWith("Proxy-Authenticate: Basic ", StringComparison.OrdinalIgnoreCase));
        var bytes = new byte[65536];
        int used = 0;
        while (used < bytes.Length)
        {
            var count = await RandomAccess.ReadAsync(log, bytes.AsMemory(used), start + used, token);
            if (count == 0) { await Task.Delay(50, token); continue; }
            used += count;
            foreach (var line in Encoding.ASCII.GetString(bytes, 0, used).Split('\n').SkipLast(1))
            {
                var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length < 9 || fields[2] != "127.0.0.1" || fields[5] != "GET" || fields[6] != url ||
                    !fields[3].EndsWith("/" + code, StringComparison.Ordinal)) continue;
                var (current, currentId) = OpenSquidLog(token);
                using (current)
                    return identity != currentId ? null : new(trial, int.Parse(code), true, reached || origin.Pending(), challenge);
            }
        }
        return null;
    }

    private static async Task<string[]> HeadersAsync(NetworkStream stream, CancellationToken ct)
    {
        var bytes = new byte[16384];
        for (int used = 0; used < bytes.Length;)
        {
            int count = await stream.ReadAsync(bytes.AsMemory(used), ct);
            if (count == 0) break;
            used += count;
            int end = bytes.AsSpan(0, used).IndexOf("\r\n\r\n"u8);
            if (end >= 0) return Encoding.ASCII.GetString(bytes, 0, end).Split("\r\n");
        }
        throw new IOException();
    }
}
