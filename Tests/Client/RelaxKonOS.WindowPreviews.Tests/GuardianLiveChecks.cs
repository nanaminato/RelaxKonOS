using System.Net;
using System.Net.NetworkInformation;
using RelaxKonOS.AppSDK;
using RelaxKonOS.App.ProcessGuardian;
using RelaxKonOS.Client.Apps.ProcessGuardian;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ServerCenter;
using RelaxKonOS.Protocol.ProcessGuardian;

internal static class GuardianLiveChecks
{
    private const string Server = "http://10.87.7.1:5000";
    private const string Worker = "network-probe";

    public static async Task RunAsync()
    {
        if (!OperatingSystem.IsLinux() || Environment.UserName != "rktest" ||
            File.ReadAllText("/run/systemd/container").Trim() != "systemd-nspawn" ||
            !NetworkInterface.GetAllNetworkInterfaces().Select(x => x.Name).ToHashSet().SetEquals(["lo", "rkpeer"]))
            throw new InvalidOperationException("Requires the isolated Guardian peer.");

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(140));
        var ct = timeout.Token;
        var password = await Console.In.ReadLineAsync(ct);
        if (password?.Length != 64) throw new InvalidOperationException("Missing temporary account.");
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
        var transport = new RelaxKonOsClient(http);
        var memory = new UsageMemoryStore("/home/rktest/peer.json");
        var id = new AppId("relaxkonos.processguardian");
        var grants = new CertificateCapabilityChecks.Permission(id.Value);
        grants.Granted.Add(AppPermissions.ServerGuardianRead);

        async Task<AuthSession> Login(string device)
        {
            var session = new AuthSession(transport, null!, null!);
            await session.LoginAsync(ServerConnectionIdentityRules.Direct(Server),
                new("rktest", password, ClientPlatformKind.Linux, device, "1.0"), false, false, ct);
            return session;
        }

        IServerGuardian Open(AuthSession login) => new ServerGuardianCapability(id, grants,
            new ExternalServerConnection(memory.Capture(login)), new ProcessGuardianClient(http, login), ct);

        static async Task ExpectAsync(IAsyncEnumerator<IReadOnlyList<GuardianLogEntryDto>> stream, string marker)
        {
            while (await stream.MoveNextAsync())
                if (stream.Current.Any(line => line.Message == marker)) return;
            throw new InvalidOperationException("Stream ended before " + marker);
        }

        var session = await Login("Guardian primary");
        var guardian = Open(session);
        await using var first = guardian.WatchLogsAsync(Worker, ct).GetAsyncEnumerator();
        await ExpectAsync(first, "before-link-down");
        Console.WriteLine("READY subscribed");
        await ExpectAsync(first, "during-outage");
        Console.WriteLine("READY reconnected");
        await ExpectAsync(first, "after-reconnect");
        Console.WriteLine("PASS desktop Guardian received outage logs and subsequent push with original PAM session");

        var other = await Login("Guardian observer");
        if (other.CurrentSession?.Id == session.CurrentSession?.Id) throw new InvalidOperationException("Same session.");
        await using var second = Open(other).WatchLogsAsync(Worker, ct).GetAsyncEnumerator();
        await ExpectAsync(second, "after-reconnect");
        await using var window = new GuardianLogWindowViewModel(guardian,
            new(Worker, "Network probe", "Running", "Running", 1, 0), key => key);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        window.PropertyChanged += (_, _) =>
        {
            if (window.StatusText == "guardian.logs.live") ready.TrySetResult();
        };
        var reading = window.StartAsync();
        await ready.Task.WaitAsync(ct);
        window.TogglePause();
        if (!window.Paused || !window.Lines.Any(line => line.Contains("after-reconnect", StringComparison.Ordinal)))
            throw new InvalidOperationException("Missing logs before revocation.");

        // Revoke on the server without notifying the first client's local scope.
        // An established socket must no longer be a broadcast recipient.
        var tokens = session.Tokens!;
        await transport.LogoutAsync(Server, tokens.AccessToken, tokens.RefreshToken, ct);
        try
        {
            await guardian.ListLogsAsync(Worker, ct);
            throw new InvalidOperationException("Revoked session could still read logs.");
        }
        catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            Console.WriteLine($"PASS Guardian REST rejected revoked session with HTTP {(int)e.StatusCode}");
        }
        if (session.State != AuthSessionState.Authenticated) throw new InvalidOperationException("Local session closed.");
        Console.WriteLine("READY revoked");
        await ExpectAsync(second, "after-revocation");
        Console.WriteLine("PASS second PAM session received the next push for the same workload");
        // ExpireSession aborts the original Hub connection. Drain any already
        // buffered snapshots and require actual stream completion without cancelling.
        while (await first.MoveNextAsync())
        {
            if (first.Current.Any(line => line.Message == "after-revocation"))
                throw new InvalidOperationException("Revoked stream received new logs.");
        }
        if (ct.IsCancellationRequested || session.State != AuthSessionState.Authenticated)
            throw new InvalidOperationException("Client invalidated the scope.");
        Console.WriteLine("PASS server terminated first stream without client cancellation or delivery of the new marker");
        await using var expired = guardian.WatchLogsAsync(Worker, ct).GetAsyncEnumerator();
        try
        {
            await expired.MoveNextAsync();
            throw new InvalidOperationException("Revoked session negotiated a new stream.");
        }
        catch (UnauthorizedAccessException e) when (e.InnerException is HttpRequestException
               { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } response)
        {
            Console.WriteLine($"PASS Guardian SignalR refused revoked login with HTTP {(int)response.StatusCode.Value}");
        }
        await reading.WaitAsync(ct);
        await window.StartAsync().WaitAsync(ct);
        window.Filter("");
        if (window.StatusText != "guardian.logs.denied" || window.Paused || window.CanTogglePause || window.Lines.Count != 0)
            throw new InvalidOperationException("Stale Guardian logs after denial.");
        Console.WriteLine("PASS Guardian log window cleared paused history on refused resubscription");
        await other.LogoutAsync(ct);
    }
}
