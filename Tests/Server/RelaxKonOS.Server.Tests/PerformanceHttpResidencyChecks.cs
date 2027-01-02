using Microsoft.AspNetCore.SignalR.Client;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Hubs;
using RelaxKonOS.PrivilegedHelper;
using RelaxKonOS.ServerModule.Abstractions;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.SystemMonitor;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.SystemPerformance;

internal static class PerformanceHttpResidencyChecks
{
    internal static async Task RunDesktopAsync(string root, string desktop, string archive)
    {
        TestAssert.Assert(Path.GetFileName(archive) == "relaxkonos.taskmanager.roapp", "Supply the official Task Manager archive.");
        await using var app = CreateLiveHost(root, _ => true);
        await app.StartAsync();
        await EventAlertChecks.RunDesktopPackageAsync(desktop, archive, "RK_TEST_PERFORMANCE_PORT", new Uri(app.Urls.Single()).Port);
        await app.StopAsync();
    }

    private static WebApplication CreateLiveHost(string root, Func<ClaimsPrincipal, bool> current)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = root, Args = [] });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ProgressTestAuthentication>("test", _ => { });
        builder.Services.AddAuthorization(options => RelaxKonOS.Server.Startup.AuthenticationServiceRegistration.AddWorkspacePolicies(options, (user, _) => current(user)));
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddSignalR();
        var mode = new ProgressTestMode();
        builder.Services.AddSingleton<RelaxKonOS.Server.HostMode.IServerModeResolver>(mode);
        builder.Services.AddSingleton<IPrivilegedOperationTransport, DisabledPrivilegedOperationTransport>();
        builder.Services.AddSingleton<IHostElevationSessionStore>(new HostElevationSessionStore(
            new TestHostAccountPrivilegeService(), mode, new HostElevationSessionState()));
        var modules = RelaxKonOS.Server.Startup.ServerModules.CreateManaged(new HashSet<string> { RelaxKonOS.Server.Startup.ServerModules.SystemPerformanceId });
        var context = ServerModuleContext.Create(builder.Configuration, builder.Environment, "memory");
        modules.ConfigureServices(builder, context);
        var app = builder.Build();
        // The desktop hub creates its own HTTP client. Bind only the known test bearer to the observer fixture.
        app.Use((http, next) =>
        {
            if (http.Request.Headers.Authorization.ToString() == "Bearer fixture-token")
                http.Request.Headers["X-Test-Role"] = "observer";
            return next(http);
        });
        app.UseAuthentication();
        app.UseAuthorization();
        modules.MapEndpoints(app, context);
        return app;
    }

    internal static async Task VerifyHandoffAsync()
    {
        var root = Directory.CreateTempSubdirectory("rk-performance-live-");
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            var ct = timeout.Token;
            var revoke = 0;
            await using var app = CreateLiveHost(root.FullName, user =>
                !user.IsInRole("observer") || Volatile.Read(ref revoke) == 0);
            await app.StartAsync(ct);
            var endpoint = app.Urls.Single() + RelaxKonOsEndpoints.PerformanceHubPath;
            HubConnection Connect(string role) => new HubConnectionBuilder().WithUrl(endpoint,
                options => options.Headers.Add("X-Test-Role", role)).Build();
            await using var viewer = Connect("observer");
            await using var other = Connect("controller");
            var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            viewer.Closed += _ => { stopped.TrySetResult(); return Task.CompletedTask; };
            long seen = 0, retained = 0;
            viewer.On<PerformanceRealtimeSnapshotDto>(PerformanceHubEvents.OnPerformanceSnapshot,
                sample => { Interlocked.Exchange(ref seen, sample.Sequence); });
            other.On<PerformanceRealtimeSnapshotDto>(PerformanceHubEvents.OnPerformanceSnapshot,
                sample => { Interlocked.Exchange(ref retained, sample.Sequence); });
            await Task.WhenAll(viewer.StartAsync(ct), other.StartAsync(ct));
            await Task.WhenAll(viewer.InvokeAsync(PerformanceHubMethods.Subscribe, ct),
                other.InvokeAsync(PerformanceHubMethods.Subscribe, ct));
            while (Volatile.Read(ref seen) == 0 || Volatile.Read(ref retained) == 0) await Task.Delay(25, ct);
            Interlocked.Exchange(ref revoke, 1);
            await stopped.Task.WaitAsync(ct);
            var last = Volatile.Read(ref seen);
            var baseline = Volatile.Read(ref retained);
            while (Volatile.Read(ref retained) <= baseline) await Task.Delay(25, ct);
            TestAssert.Assert(viewer.State == HubConnectionState.Disconnected && other.State == HubConnectionState.Connected
                && last == Volatile.Read(ref seen) && last < Volatile.Read(ref retained),
                "Revoked viewer remained subscribed or interrupted another connection.");
            try
            {
                await viewer.StartAsync(ct);
                throw new Exception("Revoked observer reopened the performance hub.");
            }
            catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.Forbidden) { }
            await other.InvokeAsync(PerformanceHubMethods.Unsubscribe, ct);
            await other.StopAsync(ct);
            var subscriptions = app.Services.GetRequiredService<PerformanceSubscriptionRegistry>();
            TestAssert.Assert(!subscriptions.NeedsCollection, "Demand survived the final unsubscribe.");
            Console.WriteLine("PASS two live SignalR connections, revoked observer disconnected, reconnect 403, peer advanced and last unsubscribe removed sample demand.");
            await app.StopAsync(ct);
        }
        finally { root.Delete(true); }
    }

    internal static async Task RunAsync()
    {
        var count = 0;
        void Check(bool ok, string text)
        { if (!ok) throw new Exception(text); Console.WriteLine($"PASS HTTP RESIDENCY {++count}: {text}"); }
        await using (var f = new Fixture())
        {
            Check(f.Endpoint(SystemMonitorApiRoutes.PerformanceInfo).Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>().Any(m => m.StatusCode == 200 && m.Type == typeof(PerformanceInfoDto))
                && f.Endpoint(SystemMonitorApiRoutes.PerformanceHistory).Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>().Any(m => m.StatusCode == 200 && m.Type == typeof(IReadOnlyList<PerformanceRealtimeSnapshotDto>)),
                "Wrapped info and history endpoints retain their exact successful response metadata");
            using var request = new CancellationTokenSource();
            var context = f.Context(request.Token);
            var stream = new ObservedStream(() => f.Active); context.Response.Body = stream;
            await new SystemPerformanceResult(Results.Ok(new { value = "protected" })).ExecuteAsync(context);
            Check(Encoding.UTF8.GetString(stream.ToArray()).Contains("protected") && stream.MinimumLeases == 1,
                "Actual Results.Ok JSON writes execute while a real coordinator lease is held");
            Check(f.Active == 0 && context.RequestAborted == request.Token, "Successful JSON execution releases protection and restores the original request token");
            context = f.Context(request.Token); stream = new ObservedStream(() => f.Active); context.Response.Body = stream;
            await new SystemPerformanceResult(Results.File(new byte[] { 1, 2, 3, 4 }, "image/png")).ExecuteAsync(context);
            Check(stream.ToArray().SequenceEqual(new byte[] { 1, 2, 3, 4 }) && stream.MinimumLeases == 1 && context.Response.ContentType == "image/png",
                "Actual Results.File byte transfer executes under work protection without changing content");
            Check(f.Active == 0 && context.RequestAborted == request.Token, "File completion releases its lease and restores the caller token");
            var blocked = new ControlledResult(); context = f.Context(request.Token);
            var execution = new SystemPerformanceResult(blocked).ExecuteAsync(context); await blocked.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check(f.Active == 1 && !execution.IsCompleted, "An unfinished response execution owns its actual work lease");
            request.Cancel();
            Check(blocked.Token.IsCancellationRequested && !execution.IsCompleted && f.Active == 1,
                "Client cancellation signals the response but cannot detach a non-cooperative result Task");
            blocked.Done.TrySetResult();
            try { await execution; throw new Exception("Cancelled response succeeded"); } catch (OperationCanceledException) { }
            Check(f.Active == 0 && context.RequestAborted == request.Token, "Actual cancelled response completion returns protection and restores the original token");
        }
        await using (var f = new Fixture())
        {
            using var request = new CancellationTokenSource(); var context = f.Context(request.Token); var blocked = new ControlledResult();
            var execution = new SystemPerformanceResult(blocked).ExecuteAsync(context); await blocked.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var shutdown = f.Coordinator.DisposeAsync().AsTask();
            Check(blocked.Token.IsCancellationRequested && !shutdown.IsCompleted && f.Active == 1 && !execution.IsCompleted,
                "Coordinator stop signals the response token and waits for the real unfinished execution");
            blocked.Done.TrySetResult();
            try { await execution; throw new Exception("Stopped response succeeded"); } catch (OperationCanceledException) { }
            await shutdown.WaitAsync(TimeSpan.FromSeconds(5));
            Check(f.Active == 0 && context.RequestAborted == request.Token, "Coordinator drain follows actual response completion rather than cancellation notification");
            var refused = new ControlledResult();
            try { await new SystemPerformanceResult(refused).ExecuteAsync(f.Context()); throw new Exception("Closed coordinator accepted response"); }
            catch (ModuleUnavailableException) { }
            Check(!refused.Entered.Task.IsCompleted, "Closed coordinator refuses response execution without invoking the inner result");
        }
        await using (var f = new Fixture())
        {
            using var request = new CancellationTokenSource(); var context = f.Context(request.Token); var failed = new ControlledResult();
            failed.Done.TrySetException(new IOException("test write"));
            try { await new SystemPerformanceResult(failed).ExecuteAsync(context); throw new Exception("Write failure hidden"); } catch (IOException) { }
            Check(f.Active == 0 && context.RequestAborted == request.Token, "Response failure propagates while returning its lease and restoring the original request token");
            request.Cancel(); var cancelled = new ControlledResult(); var acquired = f.Source.Acquisitions;
            try { await new SystemPerformanceResult(cancelled).ExecuteAsync(context); throw new Exception("Precancelled result accepted"); } catch (OperationCanceledException) { }
            Check(!cancelled.Entered.Task.IsCompleted && f.Source.Acquisitions == acquired, "Precancelled response performs neither lease admission nor inner execution");
        }
        await using (var f = new Fixture())
        {
            var denied = f.KillContext(true);
            await f.KillEndpoint.RequestDelegate!(denied);
            Check(denied.Response.StatusCode == 403 && f.Processes.Kills == 0 && f.Source.Acquisitions == 0,
                "Actual process endpoint rejects insufficient elevation before business or response lease admission");
            f.Processes.BeforeReturn = () => f.Coordinator.DisposeAsync().AsTask();
            var response = f.KillContext(false);
            try { await f.KillEndpoint.RequestDelegate!(response); throw new Exception("Stopped result accepted"); } catch (ModuleUnavailableException) { }
            Check(f.Processes.Kills == 1 && response.Response.Body.Length == 0,
                "Response admission failure after a termination receipt cannot replay the actual endpoint business operation");
        }
        Console.WriteLine($"Performance HTTP residency checks passed: {count}");
    }

    private sealed class ControlledResult : IResult
    {
        internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal CancellationToken Token;
        public async Task ExecuteAsync(HttpContext context)
        { Token = context.RequestAborted; Entered.TrySetResult(); await Done.Task; }
    }
    private sealed class ObservedStream(Func<int> leases) : MemoryStream
    {
        internal int MinimumLeases = int.MaxValue;
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        { MinimumLeases = Math.Min(MinimumLeases, leases()); return base.WriteAsync(buffer, ct); }
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct)
        { MinimumLeases = Math.Min(MinimumLeases, leases()); return base.WriteAsync(buffer, offset, count, ct); }
    }
    private sealed class Source(ISystemPerformanceWorkLeaseSource inner) : ISystemPerformanceWorkLeaseSource
    {
        internal int Acquisitions;
        public ValueTask<IModuleWorkLease> AcquireAsync(CancellationToken ct)
        { Interlocked.Increment(ref Acquisitions); return inner.AcquireAsync(ct); }
    }
    private sealed class Processes : IProcessService
    {
        internal int Kills;
        internal Func<Task>? BeforeReturn;
        public async Task<KillProcessResultDto> KillAsync(int id, DateTimeOffset start, bool elevated = false, CancellationToken ct = default)
        { Kills++; if (BeforeReturn is { } action) await action(); return new(true, false, "", null); }
        public Task<ProcessPageDto> QueryAsync(int page, int size, string? filter, string? sort, bool descending, bool elevated = false, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ProcessIconContent?> GetIconAsync(int id, DateTimeOffset start, bool elevated = false, CancellationToken ct = default) => throw new NotSupportedException();
    }
    private sealed class Grants : IHostElevationSessionStore
    {
        public bool IsGranted(ClaimsPrincipal principal, HostElevationCapability capability, string target) => false;
        public DateTimeOffset Grant(ClaimsPrincipal principal, HostElevationCapability capability, string target, bool descendants, string method, string? correlationId = null) => throw new NotSupportedException();
        public void Revoke(ClaimsPrincipal principal) => throw new NotSupportedException();
    }
    private sealed class BodyDetection : IHttpRequestBodyDetectionFeature { public bool CanHaveBody => true; }
    private sealed class Fixture : IAsyncDisposable
    {
        private readonly WebApplication _app;
        internal readonly Processes Processes = new();
        internal ModuleResidencyCoordinator Coordinator => _app.Services.GetRequiredService<ModuleResidencyCoordinator>();
        internal Source Source => (Source)_app.Services.GetRequiredService<ISystemPerformanceWorkLeaseSource>();
        internal int Active => Coordinator.Describe(RelaxKonOS.Server.Startup.ServerModules.SystemPerformanceId)?.ActiveLeases ?? 0;
        internal RouteEndpoint KillEndpoint { get; }
        internal RouteEndpoint Endpoint(string route) => ((IEndpointRouteBuilder)_app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Single(endpoint => endpoint.RoutePattern.RawText == route);
        internal Fixture()
        {
            var builder = WebApplication.CreateBuilder(); builder.Logging.ClearProviders();
            var modules = RelaxKonOS.Server.Startup.ServerModules.CreateManaged(new HashSet<string> { RelaxKonOS.Server.Startup.ServerModules.SystemPerformanceId });
            modules.ConfigureServices(builder, ServerModuleContext.Create(builder.Configuration, builder.Environment, "memory"));
            builder.Services.RemoveAll<ISystemPerformanceWorkLeaseSource>();
            builder.Services.AddSingleton<ISystemPerformanceWorkLeaseSource>(sp => new Source(new SystemPerformanceWorkLeaseSource(sp.GetRequiredService<ModuleResidencyCoordinator>())));
            builder.Services.AddSingleton<IProcessService>(Processes); builder.Services.AddSingleton<IHostElevationSessionStore, Grants>();
            builder.Services.AddAuthorization(options => AuthenticationServiceRegistration.AddWorkspacePolicies(options, (_, _) => true));
            _app = builder.Build(); _app.MapSystemMonitorEndpoints();
            KillEndpoint = ((IEndpointRouteBuilder)_app).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
                .Single(endpoint => endpoint.RoutePattern.RawText == SystemMonitorApiRoutes.ProcessKill);
        }
        internal DefaultHttpContext Context(CancellationToken request = default)
        {
            var context = new DefaultHttpContext { RequestServices = _app.Services, RequestAborted = request };
            context.Response.Body = new MemoryStream(); return context;
        }
        internal DefaultHttpContext KillContext(bool elevated)
        {
            var context = Context();
            context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("role", "controller")], "test"));
            context.Request.Method = "DELETE"; context.Request.RouteValues["id"] = "42";
            var body = Encoding.UTF8.GetBytes("{\"expectedStartTime\":\"2026-10-01T00:00:00Z\",\"elevated\":" + (elevated ? "true" : "false") + "}");
            context.Request.ContentType = "application/json"; context.Request.ContentLength = body.Length;
            context.Request.Body = new MemoryStream(body); context.Features.Set<IHttpRequestBodyDetectionFeature>(new BodyDetection());
            return context;
        }
        public ValueTask DisposeAsync() => _app.DisposeAsync();
    }
}
