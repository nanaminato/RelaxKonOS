using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RelaxKonOS.AppSDK;
using RelaxKonOS.App.ProcessGuardian;
using RelaxKonOS.Client.Apps.ProcessGuardian;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Hubs;
using RelaxKonOS.Protocol.ProcessGuardian;

internal static class GuardianReconnectChecks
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
            var status = probe.NegotiationError;
            if (status != 0 && context.Request.Path.Value?.EndsWith("/negotiate", StringComparison.Ordinal) == true)
                context.Response.StatusCode = status;
            else await next();
        });
        app.MapHub<LogHub>(RelaxKonOsEndpoints.GuardianLogsHubPath);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        await app.StartAsync(timeout.Token);
        var auth = DispatchProxy.Create<IAuthSession, LoopbackAuth>();
        var session = (LoopbackAuth)(object)auth;
        session.ServiceId = app.Urls.Single();
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "guardian-loopback.json"));
        var id = new AppId("relaxkonos.processguardian");
        var grants = new CertificateCapabilityChecks.Permission(id.Value);
        grants.Granted.Add(AppPermissions.ServerGuardianRead);
        using var http = new HttpClient();
        var client = new ProcessGuardianClient(http, auth);
        IServerGuardian Open() => new ServerGuardianCapability(id, grants, new ExternalServerConnection(memory.Capture(auth)),
            client, CancellationToken.None);
        await using var stream = Open().WatchLogsAsync("worker", timeout.Token).GetAsyncEnumerator();
        async Task ExpectAsync(string message)
        {
            if (!await stream.MoveNextAsync() || stream.Current.Single().Message != message)
                throw new InvalidOperationException("Missing Guardian snapshot " + message);
        }
        await ExpectAsync("snapshot-1");
        var first = probe.Connection;
        // Abort the underlying HTTP transport. A graceful Hub close does not exercise automatic reconnect.
        probe.Drop!();
        await ExpectAsync("snapshot-2");
        if (probe.Connection == first || probe.Subscriptions != 2) throw new InvalidOperationException("Unexpected resubscription.");
        var hub = app.Services.GetRequiredService<IHubContext<LogHub, IGuardianLogsHubClient>>();
        await hub.Clients.Client(probe.Connection!).OnLogSnapshot("worker", Snapshot("push"));
        await ExpectAsync("push");
        Console.WriteLine("PASS Guardian loopback transport aborted, new connection subscribed once and received a fresh push.");

        var next = stream.MoveNextAsync().AsTask();
        probe.Drop!();
        await probe.Entered.Task.WaitAsync(timeout.Token);
        session.UserId = Guid.NewGuid();
        session.NotifyStateChanged();
        probe.Release.TrySetResult();
        try
        {
            if (await next.WaitAsync(timeout.Token)) throw new InvalidOperationException("Old account received a reconnect snapshot.");
        }
        catch (OperationCanceledException) when (!timeout.IsCancellationRequested) { }
        await probe.Detached.Task.WaitAsync(timeout.Token);
        await using var replacement = Open().WatchLogsAsync("new-worker", timeout.Token).GetAsyncEnumerator();
        if (!await replacement.MoveNextAsync() || replacement.Current.Single().Message != "snapshot-4" || probe.Subscriptions != 4)
            throw new InvalidOperationException("Replacement Guardian subscription failed.");
        Console.WriteLine("PASS Guardian account switch during resubscription retired the old connection, new account received only its own snapshot.");

        await using (var racing = Open().WatchLogsAsync("race", timeout.Token).GetAsyncEnumerator())
        {
            if (!await racing.MoveNextAsync() || racing.Current.Single().Message != "new push")
                throw new InvalidOperationException("Late Guardian subscription reply replaced a newer push.");
            Console.WriteLine("PASS Guardian ignored unrelated workload snapshots and denial, late reply did not replace a push.");
        }

        var pendingToken = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.PendingToken = pendingToken.Task;
        await using var waiting = Open().WatchLogsAsync("waiting", timeout.Token).GetAsyncEnumerator();
        var firstRead = waiting.MoveNextAsync().AsTask();
        await session.Requested.Task.WaitAsync(timeout.Token);
        session.UserId = Guid.NewGuid();
        session.NotifyStateChanged();
        try
        {
            if (await firstRead.WaitAsync(TimeSpan.FromSeconds(3), timeout.Token))
                throw new InvalidOperationException("Old Guardian stream started after account change.");
        }
        catch (OperationCanceledException) when (!timeout.IsCancellationRequested) { }
        finally
        {
            pendingToken.TrySetResult(null);
            // Finish a pending MoveNext before DisposeAsync, preserving any
            // timeout from the check above instead of masking it on disposal.
            if (!firstRead.IsCompleted)
            {
                try { await firstRead.WaitAsync(timeout.Token); }
                catch (OperationCanceledException) when (!timeout.IsCancellationRequested) { }
            }
        }
        if (probe.Subscriptions != 5) throw new InvalidOperationException("Unexpected Guardian subscription.");
        Console.WriteLine("PASS Guardian switch during token acquisition stopped the old stream before token completion.");

        session.PendingToken = null;
        foreach (var (denial, automatic) in new[] { (0, true), (0, false), (401, false), (403, false), (401, true), (403, true) })
        {
            probe.NegotiationError = 0;
            await using var model = new GuardianLogWindowViewModel(Open(),
                new("history", "History", "Running", "Running", 1, 0), key => key);
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            model.PropertyChanged += (_, _) =>
            {
                if (model.StatusText == "guardian.logs.live") ready.TrySetResult();
            };
            var reading = model.StartAsync();
            await ready.Task.WaitAsync(timeout.Token);
            model.TogglePause();
            if (denial == 0 && automatic)
            {
                // No push or server-side denial. Only the host's local permission changed.
                var subscribed = probe.Subscriptions;
                grants.Revision++;
                await reading.WaitAsync(TimeSpan.FromSeconds(5), timeout.Token);
                await probe.IdleDetached.Task.WaitAsync(TimeSpan.FromSeconds(5), timeout.Token);
                if (probe.Subscriptions != subscribed) throw new InvalidOperationException("Revoked logs reconnected.");
            }
            else if (denial == 0)
            {
                await hub.Clients.Client(probe.Connection!).OnLogAccessEnded("history");
                await reading.WaitAsync(timeout.Token);
            }
            else if (automatic)
            {
                probe.NegotiationError = denial;
                probe.Drop!();
                await reading.WaitAsync(timeout.Token);
            }
            else
            {
                probe.Close!();
                await reading.WaitAsync(timeout.Token);
                probe.NegotiationError = 503;
                await model.StartAsync().WaitAsync(timeout.Token);
                if (!model.Paused || model.Lines.Count != 1 || model.StatusText != "guardian.logs.failed")
                    throw new InvalidOperationException("Transient failure discarded the paused log.");
                Console.WriteLine("PASS Guardian kept paused logs on HTTP 503.");
                probe.NegotiationError = denial;
                await model.StartAsync().WaitAsync(timeout.Token);
            }
            model.Filter("");
            if (model.Lines.Count != 0 || model.Paused || model.CanTogglePause || model.StatusText != "guardian.logs.denied")
                throw new InvalidOperationException($"Guardian HTTP {denial} left previously authorized logs in the window.");
            if (denial == 0 && automatic) Console.WriteLine("PASS idle SignalR detached and paused Guardian logs cleared on local grant revision without a server push.");
            else if (denial == 0) Console.WriteLine("PASS Guardian revoked open SignalR connection cleared paused logs.");
            else Console.WriteLine($"PASS Guardian cleared paused logs on HTTP {denial} negotiation denial, automatic={automatic}.");
        }
    }

    private static GuardianLogEntryDto[] Snapshot(string message) => [new(DateTimeOffset.UtcNow, "stdout", message)];

    public class LoopbackAuth : EventAlertsAuthFixture
    {
        internal Task<string?>? PendingToken;
        internal readonly TaskCompletionSource Requested = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name != nameof(IAuthSession.GetAccessTokenAsync)) return base.Invoke(method, args);
            if (PendingToken is null) return Task.FromResult<string?>(null);
            Requested.TrySetResult();
            return PendingToken;
        }
    }

    public sealed class Probe
    {
        public int Subscriptions;
        public volatile int NegotiationError;
        public volatile Action? Close;
        public volatile string? Connection;
        public volatile Action? Drop;
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource IdleDetached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Detached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public sealed class LogHub(Probe probe) : Hub<IGuardianLogsHubClient>
    {
        public async Task<IReadOnlyList<GuardianLogEntryDto>> Subscribe(string workloadId)
        {
            var number = Interlocked.Increment(ref probe.Subscriptions);
            if (number > 5 && workloadId == "history")
            {
                probe.Connection = Context.ConnectionId;
                if (number == 6) Context.ConnectionAborted.Register(() => probe.IdleDetached.TrySetResult());
                probe.Close = Context.Abort;
                probe.Drop = Context.GetHttpContext()!.Abort;
                return Snapshot("private history");
            }
            if (number == 5 && workloadId == "race")
            {
                await Clients.Caller.OnLogSnapshot(workloadId, Snapshot("new push"));
                await Clients.Caller.OnLogSnapshot("unrelated", Snapshot("wrong target"));
                await Clients.Caller.OnLogAccessEnded("unrelated");
                return Snapshot("old reply");
            }
            if (workloadId != (number == 4 ? "new-worker" : "worker")) throw new HubException("Wrong workload.");
            probe.Connection = Context.ConnectionId;
            probe.Drop = Context.GetHttpContext()!.Abort;
            if (number == 3)
            {
                Context.ConnectionAborted.Register(() => probe.Detached.TrySetResult());
                probe.Entered.TrySetResult();
                await probe.Release.Task.WaitAsync(TimeSpan.FromSeconds(10));
            }
            return Snapshot("snapshot-" + number);
        }
    }
}
