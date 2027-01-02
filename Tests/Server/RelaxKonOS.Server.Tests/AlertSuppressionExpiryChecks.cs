using System.Collections.Concurrent;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using RelaxKonOS.Protocol.EventAlerts;
using RelaxKonOS.Protocol.Hubs;
using RelaxKonOS.Server.EventAlerts;
using RelaxKonOS.Server.Hubs;
using RelaxKonOS.Server.Observability;
using RelaxKonOS.Server.Startup;

internal static class AlertSuppressionExpiryChecks
{
    internal static async Task RunAsync(string root, bool waitForTick = false)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct = deadline.Token;
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = root, Args = [] });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ProgressTestAuthentication>("test", _ => { });
        var revoked = 0;
        builder.Services.AddAuthorization(options => AuthenticationServiceRegistration.AddWorkspacePolicies(options,
            (user, _) => !user.IsInRole("observer") || Volatile.Read(ref revoked) == 0));
        builder.Services.AddSignalR();
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        var sanitizer = new ObservabilitySanitizer(new ObservabilityOptions());
        var settings = new EventAlertsOptions { DatabasePath = "suppression-expiry.db" };
        EventAlertStore Open() => new(builder.Environment, settings, sanitizer);
        var initial = Open();
        var publisher = new OperationalEventPublisher(initial, sanitizer);
        var now = DateTimeOffset.UtcNow;
        async Task<OperationalAlertDto> Suppress(DateTimeOffset until, bool recover = false)
        {
            var id = Guid.NewGuid();
            var correlation = Guid.NewGuid();
            await publisher.PublishAsync(new($"fail-{id}", "deployment.operation_failed", id, correlation, "deployment.build_failed"), ct);
            var row = (await initial.ListAlertsAsync(10, null, OperationalAlertStatus.Open, null, ct)).Items
                .Single(x => x.RemediationTarget.ResourceId == id);
            var suppressed = await initial.SuppressAsync(row.AlertId, new("actor", row.Version, () => Task.FromResult(true)),
                "maintenance", until, ct) ?? throw new Exception("Suppression missing");
            if (recover) await publisher.PublishAsync(new($"ok-{id}", "deployment.operation_failed", id, correlation,
                "deployment.recovered", IsRecovery: true), ct);
            return suppressed;
        }

        var expired = await Suppress(now.AddMinutes(-1));
        var future = await Suppress(now.AddHours(1));
        var recovered = await Suppress(now.AddMinutes(-1), recover: true);
        var store = Open();
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton<EventAlertSubscriptions>();
        builder.Services.AddSingleton<EventAlertNotificationHub>();
        await using var app = builder.Build();
        app.MapHub<EventAlertsHub>(EventAlertApiRoutes.Hub);
        app.Services.GetRequiredService<EventAlertNotificationHub>().Attach();
        await app.StartAsync(ct);
        HubConnection Connect(string role, ConcurrentQueue<AlertChangedDto> messages)
        {
            var client = new HubConnectionBuilder().WithUrl(app.Urls.Single() + EventAlertApiRoutes.Hub,
                options => options.Headers.Add("X-Test-Role", role)).Build();
            client.On<AlertChangedDto>(nameof(IEventAlertsHubClient.OnAlertChanged), messages.Enqueue);
            return client;
        }
        var a = new ConcurrentQueue<AlertChangedDto>();
        var b = new ConcurrentQueue<AlertChangedDto>();
        await using var viewer = Connect("observer", a);
        await using var controller = Connect("controller", b);
        await Task.WhenAll(viewer.StartAsync(ct), controller.StartAsync(ct));
        await Task.WhenAll(viewer.InvokeAsync(nameof(EventAlertsHub.Subscribe), ct), controller.InvokeAsync(nameof(EventAlertsHub.Subscribe), ct));
        var committed = new ConcurrentQueue<Guid>();
        store.AlertChanged += async change =>
        {
            var current = await initial.GetDetailAsync(change.AlertId, ct);
            TestAssert.Assert(current?.Alert.Version == change.Version && current.Alert.Status == OperationalAlertStatus.Open &&
                current.Alert.ResolutionReason is null && current.Actions.Count == 1, "Change escaped before commit or fabricated an operator action.");
            committed.Enqueue(change.AlertId);
        };
        using var worker = new EventAlertSuppressionExpiryService(store, NullLogger<EventAlertSuppressionExpiryService>.Instance);
        await worker.StartAsync(ct);
        while (a.IsEmpty || b.IsEmpty || committed.IsEmpty) await Task.Delay(20, ct);
        var expected = new AlertChangedDto(expired.AlertId, expired.Version + 1, OperationalAlertStatus.Open, expired.Severity, expired.OccurrenceCount);
        TestAssert.Assert(a.Single() == expected && b.Single() == expected && committed.Single() == expired.AlertId &&
            (await initial.GetAlertAsync(future.AlertId, ct))?.Status == OperationalAlertStatus.Suppressed &&
            (await initial.GetAlertAsync(recovered.AlertId, ct))?.Status == OperationalAlertStatus.Resolved,
            "Wrong expiry audience, version or recovery.");
        if (waitForTick)
        {
            // A second process inserts an already due suppression after the startup pass.
            var late = await Suppress(DateTimeOffset.UtcNow.AddSeconds(-1));
            while (a.Count < 2 || b.Count < 2 || committed.Count < 2) await Task.Delay(50, ct);
            TestAssert.Assert(a.Last().AlertId == late.AlertId && b.Last() == a.Last() &&
                a.Last().Version == late.Version + 1 && committed.Last() == late.AlertId,
                "Periodic expiry did not observe the independent writer.");
            Console.WriteLine("PASS real 30-second expiry timer picked up a second writer after startup without a manual sweep.");
        }
        await worker.StopAsync(ct);
        Console.WriteLine("PASS startup suppression expiry persisted before two SignalR viewers saw one exact change; future and recovered alerts preserved.");

        Interlocked.Exchange(ref revoked, 1);
        TestAssert.Assert(await store.ExpireSuppressionsAsync(now.AddHours(1).AddTicks(-1), ct) == 0, "Suppression expired early.");
        TestAssert.Assert(await store.ExpireSuppressionsAsync(now.AddHours(1), ct) == 1, "Inclusive expiry missed.");
        while (b.Count < (waitForTick ? 3 : 2)) await Task.Delay(20, ct);
        try
        {
            await viewer.InvokeAsync(nameof(EventAlertsHub.Subscribe), ct);
            throw new Exception("Revoked viewer resubscribed.");
        }
        catch (Microsoft.AspNetCore.SignalR.HubException) { }
        TestAssert.Assert(a.Count == (waitForTick ? 2 : 1) && b.Last().AlertId == future.AlertId && b.Last().Version == future.Version + 1,
            "Revoked viewer got an expiry or retained viewer missed it.");
        await viewer.StopAsync(ct);
        await controller.StopAsync(ct);
        await app.StopAsync(ct);
        Console.WriteLine("PASS exact suppression deadline, revoked observer excluded, active controller received the new version.");

        var left = Open();
        var right = Open();
        var observed = new ConcurrentBag<Guid>();
        Task Record(AlertChangedDto change) { observed.Add(change.AlertId); return Task.CompletedTask; }
        left.AlertChanged += Record;
        right.AlertChanged += Record;
        var batch = new HashSet<Guid>();
        for (var i = 0; i < EventAlertStore.ExpiryBatchSize + 1; i++)
            batch.Add((await Suppress(now)).AlertId);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        try { await left.ExpireSuppressionsAsync(now, cancelled.Token); throw new Exception("Cancelled scan ran."); }
        catch (OperationCanceledException) { }
        var counts = await Task.WhenAll(Task.Run(() => left.ExpireSuppressionsAsync(now, ct), ct),
            Task.Run(() => right.ExpireSuppressionsAsync(now, ct), ct));
        TestAssert.Assert(counts.Min() == 1 && counts.Max() == EventAlertStore.ExpiryBatchSize && batch.SetEquals(observed) &&
            observed.Count == batch.Count && await Open().ExpireSuppressionsAsync(now, ct) == 0, "Concurrent expiry duplicated or dropped changes.");
        Console.WriteLine("PASS two independent SQLite writers drained 128 + 1 due suppressions once, cancellation and restart produced no duplicate.");
    }
}
