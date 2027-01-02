using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.ProxyServer;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Protocol.ProxyServer;

internal static class QueueBoundaryChecks
{
    internal static async Task RunAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "proxy-server-queue-" + Guid.NewGuid().ToString("N"));
        var state = new State(); var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders(); builder.WebHost.UseUrls("http://127.0.0.1:0");
        var revokeAfter = 0;
        builder.Services.AddAuthentication("Fixture").AddScheme<AuthenticationSchemeOptions, QueueRecoveryChecks.FixtureAuthentication>("Fixture", _ => { });
        builder.Services.AddAuthorization(options =>
        { foreach (var name in new[] { "ProxyRead", "ProxyManage", "ProxyServerExport" }) options.AddPolicy(name, policy => policy.RequireAuthenticatedUser().RequireAssertion(_ => revokeAfter == 0 || --revokeAfter > 0)); });
        builder.Services.AddSingleton<IProxyPlatformPaths>(new Paths(root)); builder.Services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
        builder.Services.AddSingleton<IPrivilegedOperationTransport>(new Helper()); builder.Services.AddSingleton<IServerModeResolver>(new TestMode());
        builder.Configuration["Observability:InstanceId"] = "9d6220ed-c3b4-46ec-bfa4-975a391c595e";
        builder.Services.AddSingleton(ProxyServerStore.ForHost); builder.Services.AddSingleton<IProxyWorkLeaseSource, TestProxyWorkLeases>(); builder.Services.AddSingleton<ProxyOperationStore>(); builder.Services.AddSingleton<ProxyAuditStore>();
        var responseLeases = new TestProxyWorkLeases();
        builder.Services.AddSingleton<RelaxKonOS.Server.Residency.IResidentModuleWorkLeaseSource>(responseLeases);
        RegisterProxyGeneration(builder);
        builder.Services.AddHostedService(services => services.GetRequiredService<ProxyOperationStore>());
        builder.Services.AddScoped<ProxyServerOperationQueue>(); builder.Services.AddTransient<ProxyServerService>();
        builder.Services.AddScoped<IProxyEngineRegistry>(_ => new Engines(state));
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var aborted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseResponse = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var responseExited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await using var app = builder.Build();
        app.Use(async (context, next) =>
        {
            if (context.Request.Headers.ContainsKey("X-Hold-Read"))
                context.Response.OnStarting(async () =>
                {
                    reading.TrySetResult();
                    await releaseRead.Task.WaitAsync(budget.Token);
                });
            if (!context.Request.Headers.ContainsKey("X-Hold-Receipt"))
            {
                await next(context);
                return;
            }
            using var registration = context.RequestAborted.Register(() => aborted.TrySetResult());
            context.Response.OnStarting(async () =>
            {
                writing.TrySetResult();
                await releaseResponse.Task.WaitAsync(budget.Token);
            });
            try { await next(context); }
            finally { responseExited.TrySetResult(); }
        });
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapProxyServerEndpoints();
        try
        {
            await app.StartAsync();
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            using var client = new HttpClient { BaseAddress = new Uri(address) }; client.DefaultRequestHeaders.Add("Idempotency-Key", "queued-config");
            client.DefaultRequestHeaders.Add("Authorization", "Fixture admin");
            var store = app.Services.GetRequiredService<ProxyServerStore>();
            foreach (var at in new[] { 2, 3, 4 })
            {
                revokeAfter = at;
                using var refused = await client.PutAsJsonAsync(ProxyServerRoutes.Configuration, new SaveProxyServerConfiguration(0, []));
                var before = await store.ReadAsync(default);
                Require(refused.StatusCode == HttpStatusCode.Forbidden && revokeAfter == 0 && state.Created == 0 &&
                    refused.Headers.CacheControl?.NoStore == true && refused.Headers.Location is null &&
                    (await refused.Content.ReadAsByteArrayAsync()).Length == 0 && before.Receipts.Count == 0 && before.Configuration.Revision == 0,
                    $"Revoked configuration at {at} left work, reservation or disclosed a receipt ({refused.StatusCode}).");
            }
            revokeAfter = 5;
            using var withheld = await client.PutAsJsonAsync(ProxyServerRoutes.Configuration, new SaveProxyServerConfiguration(0, []));
            Require(withheld.StatusCode == HttpStatusCode.Forbidden && revokeAfter == 0 && withheld.Headers.Location is null &&
                (await withheld.Content.ReadAsByteArrayAsync()).Length == 0, "Post-acceptance denial leaked receipt.");
            await state.Disposing.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var acceptedId = (await store.ReadAsync(default)).Receipts.Values.Single().OperationId;
            Require(acceptedId != Guid.Empty && state.Created == 1, "Accepted operation was lost after session revocation.");
            Console.WriteLine("PASS inbound denied before reservation, at protected head and operation commit. Accepted task retained after response denial.");
            using var response = await client.PutAsJsonAsync(ProxyServerRoutes.Configuration, new SaveProxyServerConfiguration(0, []));
            Require(response.StatusCode == HttpStatusCode.Accepted, "The current configuration route must retain 202 acceptance.");
            await state.Disposing.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Require(state.Created == 1 && state.Disposed == 0, "Only the execution scope may construct the engine registry; the request does not construct a management facade.");
            using var replay = await client.PutAsJsonAsync(ProxyServerRoutes.Configuration, new SaveProxyServerConfiguration(0, []));
            Require(replay.StatusCode == HttpStatusCode.Accepted && state.Created == 1, "Replay returns the protected receipt without another execution graph.");
            Require(responseLeases.Acquired == 3, "Original and replay responses each acquire their own lease.");
            var original = await response.Content.ReadFromJsonAsync<ProxyOperationAcceptedDto>();
            Require(original?.OperationId == acceptedId, "Reauthorization returned another task.");
            revokeAfter = 3;
            using var deniedRead = await client.GetAsync(ProxyServerRoutes.Root + "/operations/" + acceptedId);
            Require(deniedRead.StatusCode == HttpStatusCode.Forbidden && revokeAfter == 0 &&
                deniedRead.Headers.CacheControl?.NoStore == true && (await deniedRead.Content.ReadAsByteArrayAsync()).Length == 0,
                "Revoked read leaked an inbound receipt.");
            Console.WriteLine("PASS inbound reauthorization recovered one operation and late denial withheld its receipt.");
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
            using var held = new HttpRequestMessage(HttpMethod.Put, ProxyServerRoutes.Configuration)
                { Content = JsonContent.Create(new SaveProxyServerConfiguration(0, [])) };
            held.Headers.Add("X-Hold-Receipt", "1");
            var send = client.SendAsync(held, cancellation.Token);
            try
            {
                await writing.Task.WaitAsync(budget.Token);
                cancellation.Cancel();
                await aborted.Task.WaitAsync(budget.Token);
                try { using var unexpected = await send; throw new InvalidOperationException("Expected receipt client disconnect."); }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
                Require(responseLeases.Active == 1 && !responseExited.Task.IsCompleted,
                    "The disconnected replay keeps its response lease until execution exits.");
            }
            finally { releaseResponse.TrySetResult(); }
            await responseExited.Task.WaitAsync(budget.Token);
            Require(responseLeases.Active == 0 && state.Created == 1, "Response drain must not create another operation.");
            using var retry = await client.PutAsJsonAsync(ProxyServerRoutes.Configuration, new SaveProxyServerConfiguration(0, []), budget.Token);
            var retried = await retry.Content.ReadFromJsonAsync<ProxyOperationAcceptedDto>(budget.Token);
            Require(original is not null && retried?.OperationId == original.OperationId && state.Created == 1,
                "The retry after disconnect must return the original operation ID.");
            Console.WriteLine($"PASS PROXY HTTP RECEIPT DRAIN: operation={original!.OperationId}");
            using var readRequest = new HttpRequestMessage(HttpMethod.Get, ProxyServerRoutes.Root + "/operations/" + original.OperationId);
            readRequest.Headers.Add("X-Hold-Read", "1");
            var readingReceipt = client.SendAsync(readRequest, budget.Token);
            var coordinator = app.Services.GetRequiredService<ModuleResidencyCoordinator>();
            try
            {
                await reading.Task.WaitAsync(budget.Token);
                Require(!readingReceipt.IsCompleted && coordinator.Describe(RelaxKonOS.Server.Startup.ServerModules.ProxyId) is { ActiveLeases: 1 },
                    "An inbound operation read retains its original generation while writing the response.");
            }
            finally { releaseRead.TrySetResult(); }
            using var readReceipt = await readingReceipt;
            Require(readReceipt.IsSuccessStatusCode && state.Created == 1, "Reading the original operation does not start another executor.");
            while (coordinator.Describe(RelaxKonOS.Server.Startup.ServerModules.ProxyId)?.ActiveLeases != 0) await Task.Delay(20, budget.Token);
            var removal = ProxyServerRoutes.Credentials + "/" + Guid.NewGuid();
            using var missing = await client.DeleteAsync(removal, budget.Token);
            Require(missing.StatusCode == HttpStatusCode.BadRequest, "A bare credential DELETE must be rejected before queueing.");
            foreach (var payload in new object[]
            {
                new { }, new { confirmed = true, expectedRevision = "short" },
                new { confirmed = false, expectedRevision = new string('B', 64) },
                new { confirmed = true, expectedRevision = new string('A', 64), all = true }
            })
            {
                using var invalid = new HttpRequestMessage(HttpMethod.Delete, removal) { Content = JsonContent.Create(payload) };
                using var rejected = await client.SendAsync(invalid, budget.Token);
                Require(rejected.StatusCode == HttpStatusCode.BadRequest && state.Created == 1,
                    "Unconfirmed, malformed or extended credential reviews must not enqueue work.");
            }
            var export = ProxyServerRoutes.Credentials + "/" + Guid.NewGuid() + "/export";
            using var invalidExport = await client.PostAsJsonAsync(export, new ProxyServerExportRequest(Guid.Empty, "sing-box"), budget.Token);
            using var invalidIssue = await client.PostAsJsonAsync<IssueProxyServerSubscription?>(ProxyServerRoutes.Subscriptions, null, budget.Token);
            Require(invalidExport.StatusCode == HttpStatusCode.BadRequest && invalidExport.Headers.CacheControl?.NoStore == true
                && invalidIssue.StatusCode == HttpStatusCode.BadRequest && invalidIssue.Headers.CacheControl?.NoStore == true,
                "Credential export and token issuance must keep no-store on their scoped responses.");
            var stop = app.StopAsync(); Require(!stop.IsCompleted, "Shutdown must wait for the inbound operation's async cleanup.");
            state.Release.TrySetResult(); await stop.WaitAsync(TimeSpan.FromSeconds(5));
            Require(state.Disposed == 1 && (await app.Services.GetRequiredService<ProxyServerStore>().ReadAsync(default)).Configuration.Revision == 1,
                "The operation must commit once and finish its independent scope.");
            Console.WriteLine("Proxy Server queue boundary: production HTTP acceptance, no request management graph, receipt replay, async cleanup and host drain passed.");
        }
        finally
        {
            state.Release.TrySetResult(); await app.StopAsync(); if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    internal static async Task VerifySecretResponsesAsync(string root, ProxyServerState snapshot, Helper helper, Guid credential)
    {
        var paths = new Paths(Path.Combine(root, "http-secrets"));
        var store = new ProxyServerStore(paths, new EphemeralDataProtectionProvider(), Guid.NewGuid());
        await store.WriteAsync(snapshot, default);
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var revokeAfter = 0;
        string? change = null;
        builder.Services.AddAuthentication("Fixture").AddScheme<AuthenticationSchemeOptions, QueueRecoveryChecks.FixtureAuthentication>("Fixture", _ => { });
        builder.Services.AddAuthorization(options =>
        {
            foreach (var name in new[] { "ProxyRead", "ProxyManage", "ProxyServerExport" })
                options.AddPolicy(name, p => p.RequireAuthenticatedUser().RequireAssertion(auth =>
                {
                    if (revokeAfter == 0 || --revokeAfter > 0) return true;
                    if (change == null) return false;
                    var identity = (System.Security.Claims.ClaimsIdentity)auth.User.Identity!;
                    identity.RemoveClaim(identity.FindFirst(change)!);
                    identity.AddClaim(new(change, Guid.NewGuid().ToString("D")));
                    return true;
                }));
        });
        RegisterProxyGeneration(builder);
        builder.Services.AddSingleton<IProxyPlatformPaths>(paths);
        builder.Services.AddSingleton(store);
        builder.Services.AddSingleton(new ProxyServerService(store, helper, new TestMode(), new global::Engines()));
        builder.Services.AddSingleton<ProxyAuditStore>();
        builder.Services.AddSingleton<ProxyOperationStore>();
        builder.Services.AddSingleton<IProxyWorkLeaseSource, TestProxyWorkLeases>();
        builder.Services.AddScoped<ProxyServerOperationQueue>();
        await using var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapProxyServerEndpoints();
        await app.StartAsync();
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>()
                .Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
            http.DefaultRequestHeaders.Add("Authorization", "Fixture admin");
            http.DefaultRequestHeaders.Add("Idempotency-Key", "secret-test");
            var resource = $"{ProxyServerRoutes.Credentials}/{credential:D}";
            var export = new ProxyServerExportRequest(credential, "uri");
            var issue = new IssueProxyServerSubscription(credential, ["uri"]);
            static async Task Denied(HttpResponseMessage response)
            {
                using (response)
                    Require(response.StatusCode == HttpStatusCode.Forbidden && response.Headers.CacheControl?.NoStore == true &&
                        response.Headers.Location == null && (await response.Content.ReadAsByteArrayAsync()).Length == 0,
                        $"Sensitive response was not withheld ({response.StatusCode}).");
            }
            using var allowed = await http.PostAsJsonAsync(resource + "/export", export);
            Require(allowed.IsSuccessStatusCode && (await allowed.Content.ReadFromJsonAsync<ProxyServerExport>())?.Content.Length > 0,
                $"Valid authenticated export failed: {allowed.StatusCode}.");
            foreach (var path in new[] { ProxyServerRoutes.Configuration, ProxyServerRoutes.Principals,
                ProxyServerRoutes.Credentials, ProxyServerRoutes.Subscriptions, resource + "/export-formats" })
            {
                revokeAfter = 3;
                await Denied(await http.GetAsync(path));
            }
            change = "device_id";
            revokeAfter = 3;
            await Denied(await http.PostAsJsonAsync(resource + "/export", export));
            change = "workspace_id";
            revokeAfter = 3;
            await Denied(await http.PostAsJsonAsync(ProxyServerRoutes.Subscriptions, issue));
            Require(await store.MatchesAsync(snapshot, default), "Changed workspace published a subscription.");
            change = "sid";
            revokeAfter = 4;
            await Denied(await http.PostAsJsonAsync(ProxyServerRoutes.Subscriptions, issue));
            change = null;
            using var replay = await http.PostAsJsonAsync(ProxyServerRoutes.Subscriptions, issue);
            var result = await replay.Content.ReadFromJsonAsync<ProxyServerSubscriptionIssued>();
            var after = await store.ReadAsync(default);
            Require(replay.StatusCode == HttpStatusCode.Created && result is { Token.Length: 0, Urls.Count: 0 } &&
                after.Subscriptions.Length == snapshot.Subscriptions.Length + 1 && after.Subscriptions.Last().Id == result.Subscription.Id,
                "Post-commit session replacement replayed a token or issued twice.");
            Console.WriteLine("PASS inbound list and export denial, workspace rollback, session replacement and token-free single-issue replay.");
        }
        finally { await app.StopAsync(); }
    }

    internal static void RegisterProxyGeneration(WebApplicationBuilder builder)
    {
        var ids = new HashSet<string> { RelaxKonOS.Server.Startup.ServerModules.ProxyId };
        var module = ServerModuleContext.Create(builder.Configuration, builder.Environment, "memory");
        builder.Services.AddSingleton(services => new ModuleResidencyCoordinator([new ProxyWorkRuntimeFactory()],
            ModuleResidencyOptions.Parse(builder.Configuration, ids, ids), services, module,
            NullLogger<ModuleResidencyCoordinator>.Instance, residentWorkModuleIds: ids));
    }
    private static void Require(bool ok, string label) { if (!ok) throw new Exception(label); }
    private sealed class State
    {
        internal int Created, Disposed;
        internal TaskCompletionSource Disposing = new(TaskCreationOptions.RunContinuationsAsynchronously), Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private sealed class Engines(State state) : IProxyEngineRegistry, IAsyncDisposable
    {
        private readonly int created = Interlocked.Increment(ref state.Created);
        public IProxyEngine? Find(string id) => null;
        public IReadOnlyList<IProxyEngine> List() => [];
        public async ValueTask DisposeAsync() { _ = created; state.Disposing.TrySetResult(); await state.Release.Task; Interlocked.Increment(ref state.Disposed); }
    }
}
