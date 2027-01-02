using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using RelaxKonOS.Protocol.BackupRecovery;

// Only the descriptor for this run can cross the LAN. All Docker operations
// and negative recovery probes remain restricted to the loopback listener.
internal sealed class DeploymentDeviceReview
{
    private readonly IPAddress listen;
    private readonly IPAddress peer;
    private readonly string review = Guid.NewGuid().ToString("N");
    private string? export;
    private string? restore;
    private int exports, imports;
    private volatile bool active;

    // Android Emulator maps 10.0.2.2 to the development machine's loopback.
    // During picker handoff this listener admits only the two one-use requests.
    internal DeploymentDeviceReview()
    {
        listen = peer = IPAddress.Loopback;
    }

    public DeploymentDeviceReview(string host, string tablet)
    {
        listen = SubscriptionRecoveryChecks.PrivateAddress(host);
        peer = SubscriptionRecoveryChecks.PrivateAddress(tablet);
        if (listen.Equals(peer)) throw new ArgumentException("Expected a separate device.");
    }

    public void Configure(WebApplicationBuilder builder)
    {
        if (listen.Equals(IPAddress.Loopback)) builder.WebHost.UseUrls("http://127.0.0.1:0");
        else builder.WebHost.UseUrls("http://127.0.0.1:0", $"http://{listen}:0");
        builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 2 * 1024 * 1024);
    }

    public void Restrict(WebApplication app, bool source)
    {
        app.Use(async (context, next) =>
        {
            var connection = context.Connection;
            if ((!listen.Equals(IPAddress.Loopback) || !active) &&
                IPAddress.Loopback.Equals(connection.LocalIpAddress) && IPAddress.Loopback.Equals(connection.RemoteIpAddress))
            {
                await next();
                return;
            }
            var request = context.Request;
            if (!active || !listen.Equals(connection.LocalIpAddress) || !peer.Equals(connection.RemoteIpAddress) ||
                request.Headers.Authorization.ToString() != "Bearer review-" + review ||
                request.Method != "POST" || request.QueryString.HasValue || request.Headers.ContainsKey("X-Test-Role") ||
                request.Path.Value != (source ? export : restore) ||
                (source ? Interlocked.Increment(ref exports) != 1 : Interlocked.Increment(ref imports) != 1 || Volatile.Read(ref exports) != 1))
            {
                context.Response.StatusCode = 403;
                return;
            }
            request.Headers["X-Test-Role"] = "controller";
            await next();
        });
    }

    public async Task TransferAsync(Guid id, WebApplication source, WebApplication target, CancellationToken ct)
    {
        int Port(WebApplication host) => host.Urls.Select(url => new Uri(url)).Single(url => url.Host == listen.ToString()).Port;
        export = BackupRecoveryApiRoutes.ExportDeployment(id);
        restore = BackupRecoveryApiRoutes.RestoreDeployment(id);
        active = true;
        try
        {
            Console.WriteLine($"READY {id:D} {Port(source)} {Port(target)} {review}");
            var command = await Task.Run(Console.ReadLine).WaitAsync(TimeSpan.FromSeconds(100), ct);
            if (command != "DONE" || exports != 1 || imports != 1)
                throw new InvalidOperationException("Expected one device export and one restore.");
        }
        finally { active = false; }
    }
}
