using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace RelaxKonOS.ServerModule.Git;

// One private listener per CLI invocation, including connections opened by
// Buildx. No client bytes reach an upstream connection before its own probe.
internal sealed class GitBuildRelay : IAsyncDisposable
{
    private readonly Socket _listener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
    private readonly CancellationTokenSource _stop = new();
    private readonly GitBuildSocket _pin;
    private readonly Task _serve;
    private readonly GitBuildResponder _peer;
    private readonly string _endpoint;

    internal string Host { get; }

    internal GitBuildRelay(string endpoint, GitBuildResponder peer)
    {
        _endpoint = endpoint;
        _peer = peer;
        GitBuildSocket? pin = null;
        try
        {
            var directory = Directory.CreateTempSubdirectory("rk-git-cli-");
            try
            {
                var path = Path.Combine(directory.FullName, "cli.sock");
                _listener.Bind(new UnixDomainSocketEndPoint(path));
                _listener.Listen(32);
                pin = GitBuildSocket.Open("unix://" + path);
                Host = pin.CheckedHost();
                File.Delete(path);
                _pin = pin;
            }
            finally
            {
                if (pin == null) _listener.Dispose();
                directory.Delete();
            }
            _serve = ServeAsync(_stop.Token);
        }
        catch
        {
            pin?.Dispose();
            _listener.Dispose();
            _stop.Dispose();
            throw;
        }
    }

    private async Task ServeAsync(CancellationToken ct)
    {
        var active = new List<Task>();
        try
        {
            while (!ct.IsCancellationRequested)
            {
                active.RemoveAll(task => task.IsCompletedSuccessfully);
                if (active.Count >= 32)
                {
                    var completed = await Task.WhenAny(active);
                    await completed;
                    continue;
                }
                var client = await _listener.AcceptAsync(ct);
                active.Add(HandleAsync(client, ct));
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception)
        {
            _peer.Reject();
            _stop.Cancel();
        }
        finally
        {
            _listener.Dispose();
            await Task.WhenAll(active);
        }
    }

    private async Task HandleAsync(Socket client, CancellationToken ct)
    {
        using (client)
        {
            bool verified = false;
            try
            {
                // The descriptor lives in procfs. Require a local child-side
                // connection from the same operating-system account as well.
                var credentials = new byte[12];
                if (client.GetRawSocketOption(1, 17, credentials) != credentials.Length ||
                    BitConverter.ToUInt32(credentials, 4) != GetEffectiveUserId()) return;
                using var upstream = await _peer.ConnectAsync(_endpoint, ct);
                verified = true;
                using var session = CancellationTokenSource.CreateLinkedTokenSource(ct);
                var upload = ForwardAsync(client, upstream, false, session.Token);
                var download = ForwardAsync(upstream, client, true, session.Token);
                var first = await Task.WhenAny(upload, download);
                // A successful client half-close can precede the last response.
                if (first == download || !first.IsCompletedSuccessfully) session.Cancel();
                await Task.WhenAll(upload, download);
            }
            catch (Exception error) when (error is SocketException or IOException or OperationCanceledException)
            {
                // A client can disconnect at any time. Sender violations are
                // latched by ReadAsync even during cancellation or a retry.
                if (!verified && !ct.IsCancellationRequested) _peer.Reject();
            }
            catch (Exception) { _peer.Reject(); }
            finally
            {
                // A single unverified connection invalidates the whole
                // invocation, including idle streams and concurrent retries.
                if (_peer.Rejected) _stop.Cancel();
            }
        }
    }

    private async Task ForwardAsync(Socket source, Socket target, bool response, CancellationToken ct)
    {
        var buffer = new byte[32768];
        while (true)
        {
            var count = response ? await _peer.ReadAsync(source, buffer, 0, ct)
                : await source.ReceiveAsync(buffer, SocketFlags.None, ct);
            if (count == 0) break;
            _peer.RequireLive();
            await GitBuildResponder.SendAsync(target, buffer.AsMemory(0, count), ct);
        }
        target.Shutdown(SocketShutdown.Send);
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        try { await _serve; }
        finally
        {
            _pin.Dispose();
            _stop.Dispose();
        }
    }

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint GetEffectiveUserId();
}
