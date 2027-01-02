using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.ApplicationDeployments;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Hubs;
using RelaxKonOS.Protocol.Workspace;

internal static class DeploymentReconnectChecks
{
    public static async Task RunAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSignalR();
        var probe = new Probe();
        builder.Services.AddSingleton(probe);
        await using var app = builder.Build();
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.Value?.EndsWith("/negotiate", StringComparison.Ordinal) == true)
            {
                Interlocked.Increment(ref probe.Negotiations);
                if (probe.Reject is 401 or 403)
                {
                    context.Response.StatusCode = probe.Reject;
                    return;
                }
            }
            await next();
        });
        app.MapHub<LogHub>(RelaxKonOsEndpoints.ApplicationDeploymentLogsHubPath);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var token = deadline.Token;
        await app.StartAsync(token);
        var auth = DispatchProxy.Create<IAuthSession, DeploymentRefreshFixture>();
        var session = (DeploymentRefreshFixture)(object)auth;
        session.ServiceId = app.Urls.Single();
        session.Login = new(Guid.NewGuid(), auth.CurrentWorkspace!.Id, Guid.NewGuid(), DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow, SessionStatus.Active, auth.CurrentUser!.Id, "fixture", DateTimeOffset.UtcNow);
        session.Device = new(session.Login.DeviceId, "test", "windows", "1", null);
        session.Refresh.SetResult("synthetic");
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "deployment-loopback.json"));
        var id = new AppId("relaxkonos.application-deployments");
        var grants = new CertificateCapabilityChecks.Permission(id.Value);
        grants.Granted.Add(AppPermissions.ServerApplicationDeploymentsRead);
        using var http = new HttpClient();
        IServerApplicationDeployments sdk = new ServerApplicationDeploymentsCapability(id, grants,
            new ExternalServerConnection(memory.Capture(auth)), new RemoteApplicationDeploymentClient(http, auth), token);
        var hub = app.Services.GetRequiredService<IHubContext<LogHub, IApplicationDeploymentLogsClient>>();
        var operation = Guid.NewGuid();
        var received = 0;
        var live = 0;
        var ended = 0;
        IAsyncDisposable Watch() => sdk.WatchLogs(operation, _ => Interlocked.Increment(ref received), state =>
        {
            if (state == DeploymentLogConnectionState.Live) Interlocked.Increment(ref live);
            if (state == DeploymentLogConnectionState.AccessEnded) Interlocked.Increment(ref ended);
        }, token);
        async Task Until(Func<bool> condition)
        {
            while (!condition()) await Task.Delay(25, token);
        }

        await using (Watch())
        {
            await Until(() => Volatile.Read(ref live) == 1);
            var first = probe.Connection!;
            probe.Drop!();
            await Until(() => Volatile.Read(ref live) == 2);
            if (first == probe.Connection || probe.Subscriptions != 2 || received != 2 || ended != 0)
                throw new InvalidOperationException("Deployment transport did not restore the original tail.");
            var target = hub.Clients.Client(probe.Connection!);
            await target.OnDeploymentLogAccessEnded(Guid.NewGuid());
            await target.OnDeploymentLogs(new(operation, 3, [], false));
            await Until(() => Volatile.Read(ref received) == 3);
            await target.OnDeploymentLogAccessEnded(operation);
            await Until(() => Volatile.Read(ref ended) == 1);
            await target.OnDeploymentLogs(new(operation, 4, [], false));
            await Task.Delay(2300, token);
        }
        if (probe.Subscriptions != 2 || received != 3 || ended != 1 || probe.Negotiations != 2)
            throw new InvalidOperationException("Withdrawal allowed delivery, a retry or a final subscription.");
        Console.WriteLine("PASS deployment loopback reconnect, foreign withdrawal ignored, matching withdrawal stops delivery and final fetch.");

        foreach (var code in new[] { 401, 403, 0 })
        {
            probe.Reject = code;
            probe.DenySubscription = code == 0;
            var attempts = probe.Negotiations;
            var previous = ended;
            await using (Watch())
            {
                await Until(() => Volatile.Read(ref ended) == previous + 1);
                await Task.Delay(2300, token);
            }
            if (probe.Negotiations != attempts + 1 || received != 3 || live != 2 || ended != previous + 1)
                throw new InvalidOperationException("A denied deployment stream retried or published data.");
            Console.WriteLine($"PASS deployment log terminal denial {(code == 0 ? "HubException" : code.ToString())} without retry.");
        }
        probe.DenySubscription = false;
        await using (Watch())
        {
            await Until(() => Volatile.Read(ref live) == 3);
            if (received != 4) throw new InvalidOperationException("New observation was not delivered.");
        }
        if (received != 5 || probe.Subscriptions != 5)
            throw new InvalidOperationException("A live authorized subscription lost its final tail.");
        Console.WriteLine("PASS fresh deployment observer receives both the initial and final authorized tail.");
        await using (Watch())
        {
            await Until(() => Volatile.Read(ref live) == 4);
            grants.Revision++;
            await Until(() => Volatile.Read(ref ended) == 5);
            await Task.Delay(700, token);
        }
        if (probe.Subscriptions != 6 || ended != 5 || received != 6)
            throw new InvalidOperationException("An idle stream survived local permission replacement.");
        Console.WriteLine("PASS idle local deployment grant replacement withdraws the tail once without any incoming message.");
        await app.StopAsync(token);
    }

    public sealed class Probe
    {
        public volatile int Reject;
        public volatile bool DenySubscription;
        public int Negotiations;
        public int Subscriptions;
        public volatile string? Connection;
        public volatile Action? Drop;
    }

    public sealed class LogHub(Probe probe) : Hub<IApplicationDeploymentLogsClient>
    {
        public DeploymentLiveLogSnapshot Subscribe(Guid operationId)
        {
            var version = Interlocked.Increment(ref probe.Subscriptions);
            if (probe.DenySubscription) throw new HubException("Workspace session expired.");
            probe.Connection = Context.ConnectionId;
            probe.Drop = Context.Abort;
            return new(operationId, version, [], false);
        }
    }
}
