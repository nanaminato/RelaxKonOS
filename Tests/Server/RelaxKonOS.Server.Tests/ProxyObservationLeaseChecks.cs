using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.Proxy.Mihomo;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Startup;

internal static class ProxyObservationLeaseChecks
{
    internal static async Task RunAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ProgressTestAuthentication>("test", options => options.ClaimsIssuer = Guid.NewGuid().ToString("D"));
        var revokeOn = 0;
        var revokeReader = false;
        builder.Services.AddAuthorization(options =>
        {
            options.AddPolicy("ProxyRead", policy => policy.RequireRole("reader")
                .RequireAssertion(auth => !(Volatile.Read(ref revokeReader) && auth.Resource is Microsoft.AspNetCore.Http.HttpContext request &&
                    request.Request.Headers.ContainsKey("X-Test-Revoke")) && (revokeOn == 0 || --revokeOn > 0)));
            options.AddPolicy("ProxyManage", policy => policy.RequireRole("manager")
                .RequireAssertion(_ => revokeOn == 0 || --revokeOn > 0));
        });
        var ids = new HashSet<string> { RelaxKonOS.Server.Startup.ServerModules.ProxyId };
        var module = ServerModuleContext.Create(builder.Configuration, builder.Environment, "memory");
        builder.Services.AddSingleton(services => new ModuleResidencyCoordinator([new ProxyWorkRuntimeFactory()],
            ModuleResidencyOptions.Parse(builder.Configuration, ids, ids), services, module,
            services.GetRequiredService<ILogger<ModuleResidencyCoordinator>>(), residentWorkModuleIds: ids));
        builder.Services.AddSingleton<IResidentModuleWorkLeaseSource, ResidentModuleWorkLeaseSource>();
        ProxyReadSampler<ProxyTrafficDto>.Register(builder.Services,
            static (services, _, ct) => services.GetRequiredService<IMihomoControllerClient>().GetTrafficAsync(ct));
        ProxyReadSampler<ControllerResult<IReadOnlyList<ProxyConnectionDto>>>.Register(builder.Services,
            static (services, _, ct) => services.GetRequiredService<IMihomoControllerClient>().GetConnectionsAsync(ct));
        ProxyReadSampler<MihomoRuntimeObservation>.Register(builder.Services, static async (services, _, ct) =>
        {
            var reachable = await services.GetRequiredService<IMihomoControllerClient>().IsReachableAsync(ct);
            var runtime = new ProxyRuntimeDto(MihomoEngine.Id, ProxyRuntimeMode.Managed, ProxyRuntimeState.Running,
                "1.19.10", null, true, false, reachable.ProblemCode);
            return new(runtime, reachable);
        });
        ProxyOverviewService.Register(builder.Services);
        var overviewCode = new ProxyConnectionExecutionGate(TimeSpan.FromMilliseconds(50));
        builder.Services.AddScoped(_ => overviewCode.AcquireOverview());
        var scenario = new Scenario(holdController: false);
        builder.Services.AddScoped<IProxyPlatformService>(_ =>
        {
            var platform = new FixturePlatform(scenario);
            scenario.PlatformResource = new WeakReference(platform);
            return platform;
        });
        builder.Services.AddSingleton<IProxySettingsReader, ProxySettingsReader>();
        builder.Services.AddSingleton<MihomoRuntimeManifest>();
        builder.Services.AddSingleton<IProxyRecoveryService, FixtureRecovery>();
        builder.Services.AddSingleton<IProxyTunSafetyService, FixtureRecovery>();
        builder.Services.AddScoped<IProxyEngineRegistry>(_ => throw new InvalidOperationException("Observation reads must not create the management engine graph."));
        builder.Services.AddSingleton<IProxyDiagnosticLogStore, FixtureDiagnostics>();
        var root = Path.Combine(Path.GetTempPath(), "relaxkonos-proxy-http-" + Guid.NewGuid().ToString("N"));
        var paths = new TestProxyPaths(root);
        builder.Services.AddSingleton<IProxyPlatformPaths>(paths);
        builder.Services.AddSingleton<ProxyAuditStore>();
        var profile = new ProxyProfileDto(Guid.NewGuid(), "fixture", MihomoEngine.Id, true, 2, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
        builder.Services.AddSingleton<IProxyProfileRepository>(new FixtureProfiles(profile));
        builder.Services.AddScoped<IProxySettingsWriter>(_ => new FixtureWrite(scenario));
        builder.Services.AddScoped<IProxyConfigurationTransactionService>(_ => new FixtureWrite(scenario));
        builder.Services.AddScoped(_ => new ControllerScope(scenario));
        builder.Services.AddScoped<IMihomoControllerClient>(services => services.GetRequiredService<ControllerScope>().CreateClient());
        await using var app = builder.Build();
        TestAssert.Assert(app.Services.GetService<ProxyOverviewService>() is null
            && app.Services.GetService<ProxyReadSampler<MihomoRuntimeObservation>>() is null
            && app.Services.GetService<ProxyReadSampler<ProxyOverviewDto>>() is null
            && app.Services.GetService<ProxyReadSampler<ProxyTrafficDto>>() is null
            && app.Services.GetService<ProxyReadSampler<ControllerResult<IReadOnlyList<ProxyConnectionDto>>>>() is null,
            "Live read samplers and the overview executor must belong to the Proxy generation.");
        var coordinator = app.Services.GetRequiredService<ModuleResidencyCoordinator>();
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = budget.Token;
        app.Use(async (context, next) =>
        {
            var current = scenario;
            if (!current.HoldController)
                context.Response.OnStarting(async () =>
                {
                    current.ResponseEntered.TrySetResult();
                    await current.ReleaseResponse.Task.WaitAsync(ct);
                });
            using var registration = context.RequestAborted.Register(() => current.Disconnected.TrySetResult());
            try { await next(context); }
            finally { current.RequestExited.TrySetResult(); }
        });
        app.UseServerProblemMapping();
        app.UseAuthentication();
        app.Use(async (context, next) =>
        {
            if (context.User.Identity is System.Security.Claims.ClaimsIdentity { IsAuthenticated: true } identity)
                foreach (var type in new[] { "sid", "device_id", "workspace_id" })
                    identity.AddClaim(new(type, Guid.NewGuid().ToString("D")));
            await next(context);
        });
        app.UseAuthorization();
        app.MapProxyObservationEndpoints();
        app.MapProxyControllerCommands();
        app.MapProxyTunStatus();
        app.MapProxyRuntimeReads();
        app.MapProxySettingsUpdateEndpoint();
        app.MapProxyProfilePublicationEndpoints();
        await app.StartAsync(ct);
        using var http = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
        scenario.ReleaseResponse.TrySetResult();
        string[] routes = [ProxyApiRoutes.Connections, ProxyApiRoutes.Traffic, ProxyApiRoutes.Logs + "?limit=1",
            ProxyApiRoutes.Runtime, ProxyApiRoutes.Groups, ProxyApiRoutes.ControllerConfiguration, ProxyApiRoutes.Overview];
        foreach (var route in routes)
        {
            using var anonymous = await http.GetAsync(route, ct);
            TestAssert.Assert(anonymous.StatusCode == HttpStatusCode.Unauthorized && !HasLease()
                && !scenario.ControllerEntered.Task.IsCompleted, "Anonymous reads must not start the Proxy graph or take a work lease.");
        }
        http.DefaultRequestHeaders.Add("X-Test-Role", "manager");
        foreach (var at in new[] { 2, 3 })
        {
            revokeOn = at;
            using var denied = await http.PostAsJsonAsync(ProxyApiRoutes.RuntimeExternalDetection,
                new ProxyRuntimeRequest(MihomoEngine.Id, ExternalPath: at == 2 ? "unreachable" : null), ct);
            TestAssert.Assert(denied.StatusCode == HttpStatusCode.Forbidden && revokeOn == 0 &&
                denied.Headers.CacheControl?.NoStore == true && (await denied.Content.ReadAsByteArrayAsync(ct)).Length == 0,
                "External detection dispatched after revocation or leaked validation details.");
        }
        http.DefaultRequestHeaders.Remove("X-Test-Role");
        http.DefaultRequestHeaders.Add("X-Test-Role", "reader");
        foreach (var route in new[] { ProxyApiRoutes.Settings, ProxyApiRoutes.RuntimeReleases, ProxyApiRoutes.Recovery, ProxyApiRoutes.Tun })
        {
            using var ok = await http.GetAsync(route, ct);
            TestAssert.Assert(ok.StatusCode == HttpStatusCode.OK && ok.Headers.CacheControl?.NoStore == true &&
                (await ok.Content.ReadAsByteArrayAsync(ct)).Length > 0,
                $"Authorized read failed at {route} with {ok.StatusCode}.");
            revokeOn = 3;
            using var denied = await http.GetAsync(route, ct);
            TestAssert.Assert(denied.StatusCode == HttpStatusCode.Forbidden && revokeOn == 0 &&
                denied.Headers.CacheControl?.NoStore == true && (await denied.Content.ReadAsByteArrayAsync(ct)).Length == 0,
                $"Revoked response at {route}.");
        }
        Console.WriteLine("PASS proxy settings, releases and recovery late denial. External detection refused before dispatch and after validation.");

        scenario = new Scenario(holdController: false) { Status = HttpStatusCode.Unauthorized };
        scenario.ReleaseResponse.TrySetResult();
        scenario.ReleaseCleanup.TrySetResult();
        using (var rejected = await http.GetAsync(ProxyApiRoutes.Connections, ct))
            TestAssert.Assert(rejected.StatusCode == HttpStatusCode.ServiceUnavailable
                && (await rejected.Content.ReadAsStringAsync(ct)).Contains(ProxyProblemCodes.ControllerAuthenticationFailed, StringComparison.Ordinal),
                "Controller authentication failure must remain an explicit HTTP 503.");
        await scenario.RequestExited.Task.WaitAsync(ct);
        TestAssert.Assert(!HasLease(), "The error response must drain its scope and lease.");

        scenario = new Scenario(holdController: false) { Status = HttpStatusCode.Unauthorized };
        scenario.ReleaseResponse.TrySetResult();
        scenario.ReleaseCleanup.TrySetResult();
        var groups = await http.GetFromJsonAsync<ProxyGroupDto[]>(ProxyApiRoutes.Groups, RelaxKonOsJsonOptions.Default, ct);
        await scenario.RequestExited.Task.WaitAsync(ct);
        TestAssert.Assert(groups is { Length: 0 } && !HasLease(), "An unauthorized controller must still return an empty group list.");

        foreach (var (status, mode) in new[] { (HttpStatusCode.OK, "direct"), (HttpStatusCode.OK, "invalid"), (HttpStatusCode.Unauthorized, "direct") })
        {
            scenario = new Scenario(holdController: false) { Status = status, RoutingMode = mode };
            scenario.ReleaseResponse.TrySetResult();
            scenario.ReleaseCleanup.TrySetResult();
            var reply = await http.GetFromJsonAsync<ProxyControllerConfigurationDto>(ProxyApiRoutes.ControllerConfiguration, RelaxKonOsJsonOptions.Default, ct);
            var expected = status == HttpStatusCode.OK
                ? new ProxyControllerConfigurationDto(mode == "direct" ? new(ProxyRoutingMode.Direct)
                    : new(ProxyRoutingMode.Rule, ProxyProblemCodes.ControllerResponseInvalid), new(true, false, "fake-ip"))
                : new ProxyControllerConfigurationDto(new(ProxyRoutingMode.Rule, ProxyProblemCodes.ControllerAuthenticationFailed),
                    new(false, false, null, ProxyProblemCodes.ControllerAuthenticationFailed));
            TestAssert.Assert(reply == expected && scenario.ControllerCalls == 1,
                "Routing and DNS must project the same single controller response, including authentication failure.");
            await scenario.RequestExited.Task.WaitAsync(ct);
            TestAssert.Assert(!HasLease(), "The failure response must drain its work lease.");
        }

        scenario = new Scenario(holdController: false) { Status = HttpStatusCode.Unauthorized };
        scenario.ReleaseResponse.TrySetResult();
        scenario.ReleaseCleanup.TrySetResult();
        using (var logs = await http.GetAsync(ProxyApiRoutes.Logs + "?limit=1", ct))
            TestAssert.Assert(logs.IsSuccessStatusCode
                && (await logs.Content.ReadAsStringAsync(ct)).Contains("fixture diagnostic", StringComparison.Ordinal),
                "A controller error must retain the bounded local diagnostics fallback.");
        await scenario.RequestExited.Task.WaitAsync(ct);

        foreach (var (route, holdController) in routes.SelectMany(route => new[] { (route, true), (route, false) }))
        {
            scenario = new Scenario(holdController);
            var cleanupBeforeResponse = (route == ProxyApiRoutes.Connections || route == ProxyApiRoutes.Traffic
                || route == ProxyApiRoutes.Overview || route == ProxyApiRoutes.Runtime)
                && !holdController;
            if (cleanupBeforeResponse) scenario.ReleaseCleanup.TrySetResult();
            using var caller = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var request = http.GetAsync(route, caller.Token);
            try
            {
                var barrier = holdController ? scenario.ControllerEntered : scenario.ResponseEntered;
                await barrier.Task.WaitAsync(ct);
                TestAssert.Assert(HasLease(), "Proxy must own the read and the actual response execution.");
                caller.Cancel();
                await scenario.Disconnected.Task.WaitAsync(ct);
                if (holdController) await scenario.ControllerCancelled.Task.WaitAsync(ct);
                try { using var unexpected = await request; throw new Exception("Expected client cancellation."); }
                catch (OperationCanceledException) when (caller.IsCancellationRequested) { }
                TestAssert.Assert(HasLease() && !scenario.RequestExited.Task.IsCompleted,
                    "Client cancellation must not return the lease while the real task is pending.");
                scenario.ReleaseController.TrySetResult();
                scenario.ReleaseResponse.TrySetResult();
                await scenario.CleanupEntered.Task.WaitAsync(ct);
                if (!cleanupBeforeResponse)
                    TestAssert.Assert(HasLease() && !scenario.RequestExited.Task.IsCompleted,
                        "A scope awaiting asynchronous disposal must retain the Proxy work lease.");
            }
            finally
            {
                scenario.ReleaseController.TrySetResult();
                scenario.ReleaseResponse.TrySetResult();
                scenario.ReleaseCleanup.TrySetResult();
            }
            await scenario.RequestExited.Task.WaitAsync(ct);
            TestAssert.Assert(!HasLease(), "A fully drained read must return its work lease.");
        }
        scenario = new Scenario(holdController: true);
        using (var firstCaller = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            var first = http.GetAsync(ProxyApiRoutes.Overview, firstCaller.Token);
            await scenario.ControllerEntered.Task.WaitAsync(ct);
            var remaining = http.GetFromJsonAsync<ProxyOverviewDto>(ProxyApiRoutes.Overview, RelaxKonOsJsonOptions.Default, ct);
            try
            {
                while (coordinator.Describe(RelaxKonOS.Server.Startup.ServerModules.ProxyId)?.ActiveLeases != 4) await Task.Delay(10, ct);
                await firstCaller.CancelAsync();
                try { using var unexpected = await first; throw new Exception("Expected overview client cancellation."); }
                catch (OperationCanceledException) when (firstCaller.IsCancellationRequested) { }
                scenario.ReleaseController.TrySetResult();
                await scenario.CleanupEntered.Task.WaitAsync(ct);
                TestAssert.Assert(!scenario.ControllerCancelled.Task.IsCompleted && scenario.ControllerCalls == 1 && !remaining.IsCompleted
                    && coordinator.Describe(RelaxKonOS.Server.Startup.ServerModules.ProxyId)?.ActiveLeases == 4,
                    "Overlapping overview reads must share execution and retain the response leases through async cleanup.");
            }
            finally
            {
                scenario.ReleaseController.TrySetResult();
                scenario.ReleaseCleanup.TrySetResult();
            }
            TestAssert.Assert(await remaining is { ActiveConnections: 1, Health.ControllerReachable: true, ActiveProfile.Id: var activeId }
                && activeId == profile.Id, "The other overview reader must receive the original sample and active profile.");
            while (HasLease()) await Task.Delay(10, ct);
        }
        scenario = new Scenario(holdController: true);
        using (var runtimeCaller = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            var runtime = http.GetAsync(ProxyApiRoutes.Runtime, runtimeCaller.Token);
            await scenario.ControllerEntered.Task.WaitAsync(ct);
            var overview = http.GetFromJsonAsync<ProxyOverviewDto>(ProxyApiRoutes.Overview, RelaxKonOsJsonOptions.Default, ct);
            try
            {
                while (coordinator.Describe(RelaxKonOS.Server.Startup.ServerModules.ProxyId)?.ActiveLeases != 4) await Task.Delay(10, ct);
                await runtimeCaller.CancelAsync();
                try { using var unexpected = await runtime; throw new Exception("Expected runtime client cancellation."); }
                catch (OperationCanceledException) when (runtimeCaller.IsCancellationRequested) { }
                scenario.ReleaseController.TrySetResult();
                await scenario.CleanupEntered.Task.WaitAsync(ct);
                TestAssert.Assert(scenario.ControllerCalls == 1 && !scenario.ControllerCancelled.Task.IsCompleted && !overview.IsCompleted
                    && coordinator.Describe(RelaxKonOS.Server.Startup.ServerModules.ProxyId)?.ActiveLeases == 4,
                    "Runtime and overview must retain the same in-flight observation through cleanup.");
            }
            finally
            {
                scenario.ReleaseController.TrySetResult();
                scenario.ReleaseCleanup.TrySetResult();
            }
            TestAssert.Assert(await overview is { ActiveConnections: 1, Runtime.State: ProxyRuntimeState.Running },
                "The overview must finish using the shared runtime observation.");
            while (HasLease()) await Task.Delay(10, ct);
        }
        scenario = new Scenario(holdController: true);
        using (var firstCaller = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            var first = http.GetAsync(ProxyApiRoutes.Traffic, firstCaller.Token);
            await scenario.ControllerEntered.Task.WaitAsync(ct);
            var second = http.GetFromJsonAsync<ProxyTrafficDto>(ProxyApiRoutes.Traffic, RelaxKonOsJsonOptions.Default, ct);
            try
            {
                while (coordinator.Describe(RelaxKonOS.Server.Startup.ServerModules.ProxyId)?.ActiveLeases != 3) await Task.Delay(10, ct);
                await firstCaller.CancelAsync();
                await scenario.Disconnected.Task.WaitAsync(ct);
                try { using var unexpected = await first; throw new Exception("Expected traffic client cancellation."); }
                catch (OperationCanceledException) when (firstCaller.IsCancellationRequested) { }
                scenario.ReleaseController.TrySetResult();
                await scenario.CleanupEntered.Task.WaitAsync(ct);
                TestAssert.Assert(!scenario.ControllerCancelled.Task.IsCompleted && scenario.ControllerCalls == 2
                    && !second.IsCompleted && coordinator.Describe(RelaxKonOS.Server.Startup.ServerModules.ProxyId)?.ActiveLeases == 3,
                    "The remaining traffic reader must share one native sample and keep its work through scope cleanup.");
            }
            finally
            {
                scenario.ReleaseController.TrySetResult();
                scenario.ReleaseCleanup.TrySetResult();
            }
            TestAssert.Assert(await second is { ProblemCode: "", UploadBytesPerSecond: 1, UploadTotalBytes: 3 },
                "The remaining traffic reader must receive the shared sample.");
            while (HasLease()) await Task.Delay(10, ct);
        }
        scenario = new Scenario(holdController: true);
        using (var firstRead = new HttpRequestMessage(HttpMethod.Get, ProxyApiRoutes.Traffic))
        {
            firstRead.Headers.Add("X-Test-Revoke", "1");
            var first = http.SendAsync(firstRead, ct);
            await scenario.ControllerEntered.Task.WaitAsync(ct);
            var second = http.GetFromJsonAsync<ProxyTrafficDto>(ProxyApiRoutes.Traffic, RelaxKonOsJsonOptions.Default, ct);
            try
            {
                while (coordinator.Describe(ServerModules.ProxyId)?.ActiveLeases != 3) await Task.Delay(10, ct);
                scenario.ReleaseController.TrySetResult();
                await scenario.CleanupEntered.Task.WaitAsync(ct);
                Volatile.Write(ref revokeReader, true);
                scenario.ReleaseCleanup.TrySetResult();
                using var denied = await first;
                TestAssert.Assert(denied.StatusCode == HttpStatusCode.Forbidden &&
                    (await denied.Content.ReadAsByteArrayAsync(ct)).Length == 0 &&
                    await second is { UploadBytesPerSecond: 1, UploadTotalBytes: 3 } && scenario.ControllerCalls == 2,
                    "Shared observation disclosed data after revocation or withheld another reader's sample.");
                while (HasLease()) await Task.Delay(10, ct);
                Console.WriteLine("PASS shared traffic sample withheld only from the revoked session during cleanup.");
            }
            finally
            {
                Volatile.Write(ref revokeReader, false);
                scenario.ReleaseController.TrySetResult();
                scenario.ReleaseCleanup.TrySetResult();
            }
        }
        scenario = new Scenario(holdController: true);
        using (var lastCaller = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            var last = http.GetAsync(ProxyApiRoutes.Traffic, lastCaller.Token);
            await scenario.ControllerEntered.Task.WaitAsync(ct);
            await lastCaller.CancelAsync();
            await scenario.ControllerCancelled.Task.WaitAsync(ct);
            try { using var unexpected = await last; throw new Exception("Expected last traffic client cancellation."); }
            catch (OperationCanceledException) when (lastCaller.IsCancellationRequested) { }
            scenario.ReleaseController.TrySetResult();
            await scenario.CleanupEntered.Task.WaitAsync(ct);
            var next = http.GetFromJsonAsync<ProxyTrafficDto>(ProxyApiRoutes.Traffic, RelaxKonOsJsonOptions.Default, ct);
            try
            {
                while (coordinator.Describe(RelaxKonOS.Server.Startup.ServerModules.ProxyId)?.ActiveLeases != 3) await Task.Delay(10, ct);
                TestAssert.Assert(scenario.ControllerCalls == 1 && !next.IsCompleted,
                    "A new reader must wait for the abandoned sample's controller scope to drain.");
            }
            finally { scenario.ReleaseCleanup.TrySetResult(); }
            TestAssert.Assert(await next is { ProblemCode: "", UploadTotalBytes: 3 } && scenario.ControllerCalls == 3,
                "The next reader must receive a fresh native sample after cancellation drains.");
            while (HasLease()) await Task.Delay(10, ct);
        }
        Console.WriteLine("PASS PROXY SHARED TRAFFIC: one sample for overlapping readers, last cancellation drains before a fresh read");
        foreach (var route in routes)
        {
            scenario = new Scenario(holdController: false);
            scenario.ReleaseResponse.TrySetResult();
            scenario.ReleaseCleanup.TrySetResult();
            revokeOn = 3;
            using var denied = await http.GetAsync(route, ct);
            await scenario.RequestExited.Task.WaitAsync(ct);
            TestAssert.Assert(denied.StatusCode == HttpStatusCode.Forbidden && revokeOn == 0 &&
                denied.Headers.CacheControl?.NoStore == true && (await denied.Content.ReadAsByteArrayAsync(ct)).Length == 0 &&
                !HasLease(), $"Late denial leaked observation or lease for {route}.");
        }
        Console.WriteLine("PASS all seven proxy observations and TUN status withheld after permission loss.");
        http.DefaultRequestHeaders.Remove("X-Test-Role");
        http.DefaultRequestHeaders.Add("X-Test-Role", "manager");
        var commandAudit = Path.Combine(paths.GetStateDirectory(), "proxy-audit.jsonl");
        (string Action, Func<Task<HttpResponseMessage>> Send)[] commands =
        [
            ("group.select", () => http.PutAsJsonAsync(ProxyApiRoutes.Groups + "/group/selection", new SelectProxyGroupRequest("node"), ct)),
            ("routing.mode.set", () => http.PutAsJsonAsync(ProxyApiRoutes.Routing, new ProxyRoutingModeDto(ProxyRoutingMode.Direct), ct)),
            ("connection.close", () => http.DeleteAsync(ProxyApiRoutes.Connections + "/fixture", ct)),
            ("group.proxy.delay", () => http.PostAsJsonAsync(ProxyApiRoutes.Groups + "/group/proxies/node/delay",
                new TestProxyDelayRequest("https://fixture.example.test/ping"), ct))
        ];
        foreach (var (action, send) in commands)
        {
            foreach (var at in new[] { 2, 3, 4, 0 })
            {
                scenario = new Scenario(holdController: false);
                scenario.ReleaseResponse.TrySetResult();
                scenario.ReleaseCleanup.TrySetResult();
                revokeOn = at;
                using var reply = await send();
                await scenario.RequestExited.Task.WaitAsync(ct);
                var expected = at != 0 ? HttpStatusCode.Forbidden :
                    action == "group.proxy.delay" ? HttpStatusCode.OK : HttpStatusCode.NoContent;
                TestAssert.Assert(reply.StatusCode == expected && revokeOn == 0 && !HasLease() &&
                    scenario.ControllerCalls == (at is 2 or 3 ? 0 : 1) && reply.Headers.CacheControl?.NoStore == true &&
                    (at == 0 || (await reply.Content.ReadAsByteArrayAsync(ct)).Length == 0),
                    $"{action} at {at} returned {reply.StatusCode} with {scenario.ControllerCalls} dispatches.");
                if (expected == HttpStatusCode.OK)
                    TestAssert.Assert((await reply.Content.ReadAsStringAsync(ct)).Contains("42"), "Delay response missing.");
            }
            var entries = await File.ReadAllLinesAsync(commandAudit, ct);
            TestAssert.Assert(entries.Length == 3 && entries.All(row => row.Contains(action) && !row.Contains("fixture.example.test")) &&
                entries[0].Contains(ProxyProblemCodes.PermissionDenied) && entries.Skip(1).All(row => row.Contains("succeeded")),
                $"Incorrect audit for {action}.");
            File.Delete(commandAudit);
            Console.WriteLine($"PASS {action} guarded before controller creation, at dispatch and after audit. One call per accepted command.");
        }
        http.DefaultRequestHeaders.Remove("X-Test-Role");
        http.DefaultRequestHeaders.Add("X-Test-Role", "reader");
        var settingsPayload = new UpdateProxySettingsRequest(false, false, false, true, false, "warning", 7890);
        var profileRoute = ProxyApiRoutes.Proxy + ProxyApiRoutes.ProfilePattern.Replace("{profileId:guid}", profile.Id.ToString("D"), StringComparison.Ordinal);
        await VerifyWriteAsync("settings", token => http.PutAsJsonAsync(ProxyApiRoutes.Settings, settingsPayload, token), HttpStatusCode.NoContent);
        await VerifyWriteAsync("profile apply", token => http.PostAsJsonAsync(profileRoute + "/configuration/apply",
            new ApplyProxyConfigurationRequest("mode: direct\n"), token), HttpStatusCode.NoContent);
        await VerifyWriteAsync("profile activation", token => http.PostAsync(profileRoute + "/activate", null, token), HttpStatusCode.OK);
        scenario = new Scenario(holdController: false) { FailCleanup = true };
        scenario.ReleaseResponse.TrySetResult();
        scenario.ReleaseCleanup.TrySetResult();
        var failed = http.GetAsync(ProxyApiRoutes.Overview, ct);
        try
        {
            await scenario.RequestExited.Task.WaitAsync(ct);
            using var reply = await failed;
            var code = overviewCode.CurrentCode;
            await Task.Delay(150, ct);
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            TestAssert.Assert(reply.StatusCode == HttpStatusCode.InternalServerError
                && coordinator.Describe(RelaxKonOS.Server.Startup.ServerModules.ProxyId)?.ActiveLeases == 1
                && coordinator.Describe(RelaxKonOS.Server.Startup.ServerModules.ProxyId)?.BlockedBy == "module-recovery-blocked"
                && scenario.PlatformResource is { IsAlive: true }
                && code is { IsAlive: true } && ReferenceEquals(code, overviewCode.CurrentCode),
                "Overview cleanup failure must retain the scope resource, work lease and original code beyond the idle window.");
            using var refused = await http.GetAsync(ProxyApiRoutes.Overview, ct);
            TestAssert.Assert(refused.StatusCode == HttpStatusCode.ServiceUnavailable,
                "A quarantined overview must refuse another read in the same owner.");
            Console.WriteLine("PASS PROXY OVERVIEW CLEANUP QUARANTINE: original code and work retained past the idle window");
        }
        finally
        {
            // The simulated cleanup fault intentionally leaves its lease counted. Unblock fixture shutdown.
            if (coordinator.Describe(RelaxKonOS.Server.Startup.ServerModules.ProxyId)?.BlockedBy == "module-recovery-blocked")
                coordinator.Release(RelaxKonOS.Server.Startup.ServerModules.ProxyId, backgroundWork: true);
        }
        Console.WriteLine("PASS PROXY OBSERVATION HTTP DRAIN: runtime, groups, controller configuration, connections, traffic and logs preserve authorization, cancellation, response and cleanup");
        await VerifyWriteCleanupAsync();

        bool HasLease() => coordinator.HasBackgroundWork(RelaxKonOS.Server.Startup.ServerModules.ProxyId);

        async Task VerifyWriteAsync(string workload, Func<CancellationToken, Task<HttpResponseMessage>> send, HttpStatusCode success)
        {
            scenario = new Scenario(holdController: true);
            using (var forbidden = await send(ct))
                TestAssert.Assert(forbidden.StatusCode == HttpStatusCode.Forbidden && !HasLease()
                    && !scenario.ControllerEntered.Task.IsCompleted, $"A reader cannot acquire {workload} execution.");
            http.DefaultRequestHeaders.Remove("X-Test-Role");
            http.DefaultRequestHeaders.Add("X-Test-Role", "manager");
            var audit = Path.Combine(paths.GetStateDirectory(), "proxy-audit.jsonl");
            try
            {
                var denials = workload == "profile activation" ? new[] { 2, 3, 4 } : new[] { 2, 3 };
                {
                    foreach (var at in denials)
                    {
                        scenario = new Scenario(holdController: true);
                        scenario.ReleaseController.TrySetResult();
                        scenario.ReleaseCleanup.TrySetResult();
                        revokeOn = at;
                        using var denied = await send(ct);
                        await scenario.RequestExited.Task.WaitAsync(ct);
                        TestAssert.Assert(denied.StatusCode == HttpStatusCode.Forbidden && !HasLease() &&
                            scenario.ControllerEntered.Task.IsCompleted == (at >= 3) && revokeOn == 0,
                            $"{workload} access changed without suppressing dispatch or response.");
                    }
                    var entries = await File.ReadAllLinesAsync(audit, ct);
                    TestAssert.Assert(entries.Length == denials.Length && entries[0].Contains(ProxyProblemCodes.PermissionDenied) &&
                        entries.Skip(1).All(row => row.Contains("succeeded")), "Audit confused refused and completed writes.");
                    Console.WriteLine($"PASS {workload} HTTP denied before dispatch and after audit, with module lease released.");
                }
                foreach (var holdWriter in new[] { true, false })
                {
                    scenario = new Scenario(holdWriter);
                    if (!holdWriter) scenario.ReleaseController.TrySetResult();
                    using var caller = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    var request = send(caller.Token);
                    try
                    {
                        await (holdWriter ? scenario.ControllerEntered : scenario.ResponseEntered).Task.WaitAsync(ct);
                        TestAssert.Assert(HasLease(), $"The {workload} task and response require a Proxy work lease.");
                        caller.Cancel();
                        await scenario.Disconnected.Task.WaitAsync(ct);
                        if (holdWriter) await scenario.ControllerCancelled.Task.WaitAsync(ct);
                        try { using var unexpected = await request; throw new Exception($"Expected {workload} client cancellation."); }
                        catch (OperationCanceledException) when (caller.IsCancellationRequested) { }
                        TestAssert.Assert(HasLease() && !scenario.RequestExited.Task.IsCompleted,
                            $"A disconnected {workload} caller must leave the accepted work owned.");
                        scenario.ReleaseController.TrySetResult();
                        scenario.ReleaseResponse.TrySetResult();
                        await scenario.CleanupEntered.Task.WaitAsync(ct);
                        TestAssert.Assert(coordinator.Describe(RelaxKonOS.Server.Startup.ServerModules.ProxyId)?.ActiveLeases == 1
                            && (await File.ReadAllLinesAsync(audit, ct)).Length == denials.Length + (holdWriter ? 1 : 2),
                            "The original audit must persist before returning the scope and work lease.");
                    }
                    finally
                    {
                        scenario.ReleaseController.TrySetResult();
                        scenario.ReleaseResponse.TrySetResult();
                        scenario.ReleaseCleanup.TrySetResult();
                    }
                    await scenario.RequestExited.Task.WaitAsync(ct);
                    TestAssert.Assert(!HasLease(), $"{workload} must return the work lease after asynchronous cleanup.");
                }
                foreach (var problem in new[] { null, ProxyProblemCodes.ConfigInvalid })
                {
                    scenario = new Scenario(holdController: false) { WriteProblem = problem };
                    scenario.ReleaseController.TrySetResult();
                    scenario.ReleaseResponse.TrySetResult();
                    scenario.ReleaseCleanup.TrySetResult();
                    using var reply = await send(ct);
                    await scenario.RequestExited.Task.WaitAsync(ct);
                    TestAssert.Assert(!HasLease() && reply.StatusCode == (problem is null ? success : HttpStatusCode.BadRequest)
                        && (problem is null || (await reply.Content.ReadAsStringAsync(ct)).Contains(problem, StringComparison.Ordinal)),
                        $"The scoped {workload} route must preserve the original success and validation responses.");
                    if (problem is null && success == HttpStatusCode.OK)
                        TestAssert.Assert(await reply.Content.ReadFromJsonAsync<ProxyProfileDto>(RelaxKonOsJsonOptions.Default, ct) == profile,
                            "Profile activation must return the original active profile response.");
                }
            }
            finally
            {
                http.DefaultRequestHeaders.Remove("X-Test-Role");
                http.DefaultRequestHeaders.Add("X-Test-Role", "reader");
                if (File.Exists(audit)) File.Delete(audit);
                if (Directory.Exists(paths.GetStateDirectory())) Directory.Delete(paths.GetStateDirectory());
                if (Directory.Exists(root)) Directory.Delete(root);
            }
            Console.WriteLine($"PASS PROXY WRITE HTTP DRAIN: {workload}, authorization, accepted task, audit, actual response and asynchronous cleanup");
        }
    }

    private static async Task VerifyWriteCleanupAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        var ids = new HashSet<string> { RelaxKonOS.Server.Startup.ServerModules.ProxyId };
        var module = ServerModuleContext.Create(builder.Configuration, builder.Environment, "memory");
        builder.Services.AddSingleton(services => new ModuleResidencyCoordinator([new ProxyWorkRuntimeFactory()],
            ModuleResidencyOptions.Parse(builder.Configuration, ids, ids), services, module,
            services.GetRequiredService<ILogger<ModuleResidencyCoordinator>>(), residentWorkModuleIds: ids));
        var scenario = new Scenario(holdController: false) { FailCleanup = true };
        builder.Services.AddScoped(_ =>
        {
            var writer = new FixtureWrite(scenario);
            scenario.PlatformResource = new WeakReference(writer);
            return writer;
        });
        await using var app = builder.Build();
        var coordinator = app.Services.GetRequiredService<ModuleResidencyCoordinator>();
        var request = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = app.Services };
        var count = 0;
        long? originalGeneration = null;
        try
        {
            var pending = ProxyRequestScopeOwner.ExecuteAsync(request, coordinator, (scope, _) =>
            {
                scope.GetRequiredService<FixtureWrite>();
                count++;
                return Task.FromResult(Microsoft.AspNetCore.Http.Results.NoContent());
            });
            try
            {
                await scenario.CleanupEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                var owner = coordinator.Describe(RelaxKonOS.Server.Startup.ServerModules.ProxyId);
                originalGeneration = owner?.Generation;
                TestAssert.Assert(!pending.IsCompleted && owner?.ActiveLeases == 1 && originalGeneration > 0,
                    "The completed write response must keep the original lease through scope cleanup.");
            }
            finally { scenario.ReleaseCleanup.TrySetResult(); }
            try { await pending; throw new InvalidOperationException("Expected the write cleanup failure."); }
            catch (IOException) { }
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            TestAssert.Assert(coordinator.Describe(RelaxKonOS.Server.Startup.ServerModules.ProxyId) is { BlockedBy: "module-recovery-blocked", ActiveLeases: 1 } blocked
                && blocked.Generation == originalGeneration
                && scenario.PlatformResource is { IsAlive: true }, "The faulted generation must retain the original write scope and lease.");
            try
            {
                await ProxyRequestScopeOwner.ExecuteAsync(request, coordinator, (_, _) =>
                {
                    count++;
                    throw new InvalidOperationException("A new write bypassed the original cleanup gate.");
                });
                throw new InvalidOperationException("Expected the write admission gate.");
            }
            catch (ModuleUnavailableException error) when (error.Code == "module-load-failed") { }
            TestAssert.Assert(count == 1, "The original write executor must be the only executor invoked.");
            Console.WriteLine("PASS PROXY WRITE CLEANUP QUARANTINE: original scope, completed response and single execution retained");
        }
        finally
        {
            if (coordinator.Describe(RelaxKonOS.Server.Startup.ServerModules.ProxyId)?.BlockedBy == "module-recovery-blocked")
                coordinator.Release(RelaxKonOS.Server.Startup.ServerModules.ProxyId, backgroundWork: true);
        }
    }

    private sealed class FixtureWrite(Scenario scenario) : IProxySettingsWriter, IProxyConfigurationTransactionService, IAsyncDisposable
    {
        public async Task<string?> UpdateAsync(UpdateProxySettingsRequest request, Func<Task<bool>> canPublish, CancellationToken ct) =>
            await canPublish() ? await RunAsync(ct) : ProxyProblemCodes.PermissionDenied;
        public async Task<string?> ApplyAsync(Guid profileId, string yaml, Func<Task<bool>> canPublish, CancellationToken ct) =>
            await canPublish() ? await RunAsync(ct) : ProxyProblemCodes.PermissionDenied;
        public async Task<string?> ActivateStoredAsync(Guid profileId, Func<Task<bool>>? canPublish, CancellationToken ct,
            ProxyQueuedSubscriptionRefresh? refresh = null, ProxyQueuedSubscriptionActivation? activation = null) =>
            canPublish != null && await canPublish() ? await RunAsync(ct) : ProxyProblemCodes.PermissionDenied;
        public Task<string?> StoreAsync(Guid profileId, string yaml, CancellationToken ct, ProxyQueuedDraftRefresh? draft = null, Func<Task<bool>>? canPublish = null) => throw new NotSupportedException();
        public Task<string?> ReadStoredAsync(Guid profileId, CancellationToken ct) => throw new NotSupportedException();

        private async Task<string?> RunAsync(CancellationToken ct)
        {
            using var cancellation = ct.Register(() => scenario.ControllerCancelled.TrySetResult());
            scenario.ControllerEntered.TrySetResult();
            await scenario.ReleaseController.Task;
            return scenario.WriteProblem;
        }

        public async ValueTask DisposeAsync()
        {
            scenario.CleanupEntered.TrySetResult();
            await scenario.ReleaseCleanup.Task;
            if (scenario.FailCleanup) throw new IOException("Unconfirmed fixture write cleanup.");
        }
    }

    private sealed class FixtureProfiles(ProxyProfileDto profile) : IProxyProfileRepository
    {
        public Task<ProxyProfileDto?> GetAsync(Guid id, CancellationToken ct) => Task.FromResult(id == profile.Id ? profile : null);
        public Task<IReadOnlyList<ProxyProfileDto>> ListAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<ProxyProfileDto?> GetActiveAsync(CancellationToken ct) => Task.FromResult<ProxyProfileDto?>(profile);
        public Task<ProxyProfileDto> UpsertAsync(Guid? id, string name, string engineId, long? expectedRevision, Func<Task<bool>> canCommit, CancellationToken ct) => throw new NotSupportedException();
        public Task<ProxyProfileDto?> SetActiveAsync(Guid id, CancellationToken ct, MihomoSubscriptionRefresh? refresh = null) => throw new NotSupportedException();
        public Task ValidatePublicationAsync(MihomoProfilePublication selection, CancellationToken ct) => throw new NotSupportedException();
        public Task CommitPublicationAsync(Guid operationId, MihomoProfilePublication selection, string identity, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FixturePlatform(Scenario scenario) : IProxyPlatformService, IAsyncDisposable
    {
        public Task<ProxyPlatformCapabilities> GetCapabilitiesAsync(CancellationToken ct) =>
            Task.FromResult(new ProxyPlatformCapabilities(false, false, false, false, false, false, new(false, false, false, false)));

        public ValueTask DisposeAsync() => scenario.FailCleanup
            ? ValueTask.FromException(new IOException("Unconfirmed fixture overview cleanup.")) : ValueTask.CompletedTask;
    }

    private sealed class FixtureRecovery : IProxyTunSafetyService
    {
        public Task<string?> EnableAsync(Guid profileId, IPAddress? address, CancellationToken ct) => throw new NotSupportedException();
        public Task<string?> DisableAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<string?> EmergencyDisableAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<ProxyTunRecoveryReference?> CaptureRecoveryAsync(bool includeCurrentSession, CancellationToken ct) => throw new NotSupportedException();
        public Task<string?> RecoverAsync(ProxyTunRecoveryReference reference, CancellationToken ct) => throw new NotSupportedException();
        public Task<ProxyRecoveryStatusDto> GetStatusAsync(CancellationToken ct) => Task.FromResult(new ProxyRecoveryStatusDto(false, false, null));
    }

    private sealed class Scenario(bool holdController)
    {
        internal bool HoldController { get; } = holdController;
        internal bool FailCleanup { get; init; }
        internal string? WriteProblem { get; init; }
        internal HttpStatusCode Status { get; init; } = HttpStatusCode.OK;
        internal string RoutingMode { get; init; } = "direct";
        internal int ControllerCalls;
        internal WeakReference? PlatformResource;
        internal readonly TaskCompletionSource ControllerEntered = Signal();
        internal readonly TaskCompletionSource ControllerCancelled = Signal();
        internal readonly TaskCompletionSource ResponseEntered = Signal();
        internal readonly TaskCompletionSource Disconnected = Signal();
        internal readonly TaskCompletionSource CleanupEntered = Signal();
        internal readonly TaskCompletionSource RequestExited = Signal();
        internal readonly TaskCompletionSource ReleaseController = Signal();
        internal readonly TaskCompletionSource ReleaseResponse = Signal();
        internal readonly TaskCompletionSource ReleaseCleanup = Signal();

        private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class ControllerScope(Scenario scenario) : IAsyncDisposable
    {
        internal IMihomoControllerClient CreateClient() =>
            new MihomoControllerClient(new HttpClient(new ControllerTransport(scenario)), new StaticProxySecretStore(), new());

        public async ValueTask DisposeAsync()
        {
            scenario.CleanupEntered.TrySetResult();
            await scenario.ReleaseCleanup.Task;
        }
    }

    private sealed class ControllerTransport(Scenario scenario) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            using var cancellation = ct.Register(() => scenario.ControllerCancelled.TrySetResult());
            Interlocked.Increment(ref scenario.ControllerCalls);
            scenario.ControllerEntered.TrySetResult();
            if (scenario.HoldController) await scenario.ReleaseController.Task;
            ct.ThrowIfCancellationRequested();
            var body = request.RequestUri!.AbsolutePath switch
            {
                "/proxies/node/delay" => "{\"delay\":42}",
                "/traffic" => "{\"up\":1,\"down\":2}\n",
                "/logs" => "{\"type\":\"info\",\"payload\":\"fixture\"}\n",
                "/version" => "{\"version\":\"v1.19.10\"}",
                "/proxies" => "{\"proxies\":{}}",
                "/configs" => "{\"mode\":\"" + scenario.RoutingMode + "\",\"dns\":{\"enable\":true,\"enhanced-mode\":\"fake-ip\"}}",
                _ => "{\"uploadTotal\":3,\"downloadTotal\":4,\"connections\":[{\"id\":\"fixture\"}],\"memory\":5}"
            };
            return new HttpResponseMessage(scenario.Status) { Content = new StringContent(body) };
        }
    }

    private sealed class FixtureDiagnostics : IProxyDiagnosticLogStore
    {
        public Task WriteAsync(string level, string message, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Observation must not write diagnostics.");
        public Task<IReadOnlyList<ProxyLogEntryDto>> ReadAsync(int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ProxyLogEntryDto>>([new(DateTimeOffset.UnixEpoch, "warning", "fixture diagnostic")]);
    }
}
