using RelaxKonOS.Server.Hubs;
using System.Net;
using System.Security.Claims;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Protocol.Privileged;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.EventAlerts;
using RelaxKonOS.Protocol.ProcessGuardian;
using RelaxKonOS.Guardian.Agent;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.EventAlerts;
using RelaxKonOS.Server.Startup;

internal static class EventAlertChecks
{
    private sealed class AlertHostMode : IServerModeResolver
    {
        internal volatile bool DeploymentEnabled = true;
        public ServerMode Mode => ServerMode.System;
        public ServerCapabilitiesDto Describe() => throw new NotSupportedException();
        public bool Supports(ServerHostFeature feature) => feature != ServerHostFeature.ApplicationDeployments || DeploymentEnabled;
    }

    private sealed class AlertAuditFixture : ISecurityAuditWriter, IHostElevationSessionStore
    {
        internal volatile bool CanRead = true;
        internal volatile bool CanManage = true;
        internal Action? DuringAudit;
        internal int Count;
        internal string? ReviewedTarget;
        public bool IsGranted(ClaimsPrincipal principal, HostElevationCapability capability, string target) =>
            capability == HostElevationCapability.CriticalAlertSuppress && ReviewedTarget == target;
        public DateTimeOffset Grant(ClaimsPrincipal principal, HostElevationCapability capability, string target,
            bool includeDescendants, string authenticationMethod, string? correlationId) => throw new NotSupportedException();
        public void Revoke(ClaimsPrincipal principal) => ReviewedTarget = null;

        public Task<bool> TryWriteAsync(SecurityAuditEvent entry, CancellationToken cancellationToken)
        {
            TestAssert.Assert(entry.Outcome == ObservabilityOutcome.Started, "A pre-commit audit claimed success.");
            Interlocked.Increment(ref Count);
            DuringAudit?.Invoke();
            return Task.FromResult(true);
        }
    }

    private static async Task VerifyAlertMutationsAsync(HttpClient client, EventAlertStore store,
        OperationalAlertDto initial, AlertAuditFixture access)
    {
        var path = $"{EventAlertApiRoutes.Alerts}/{initial.AlertId:D}";
        access.DuringAudit = () => access.CanRead = false;
        using (var response = await client.GetAsync(path))
            TestAssert.Assert(response.StatusCode == HttpStatusCode.Forbidden && (await response.Content.ReadAsByteArrayAsync()).Length == 0,
                "A revoked reader received alert detail.");
        access.CanRead = true;
        client.DefaultRequestHeaders.Remove("X-Test-Role");
        client.DefaultRequestHeaders.Add("X-Test-Role", "controller");
        var version = initial.Version;
        var actions = 0;
        foreach (var operation in new[] { "acknowledgement", "suppression", "unsuppress", "resolve" })
        {
            Task<HttpResponseMessage> Send(long? expected)
            {
                var url = path + "/" + (operation == "unsuppress" ? "suppression" : operation) +
                    (expected is null ? "" : "?expectedVersion=" + expected);
                return operation switch
                {
                    "unsuppress" => client.DeleteAsync(url),
                    "suppression" => client.PostAsJsonAsync(url, new SuppressAlertRequest("maintenance", DateTimeOffset.UtcNow.AddHours(1))),
                    "resolve" => client.PostAsJsonAsync(url, new ResolveAlertRequest("verified")),
                    _ => client.PostAsJsonAsync(url, new AcknowledgeAlertRequest("investigating"))
                };
            }
            access.DuringAudit = null;
            using (var missing = await Send(null))
                TestAssert.Assert(missing.StatusCode == HttpStatusCode.BadRequest, "Unconditional alert write accepted.");
            access.DuringAudit = () => access.CanManage = false;
            using (var denied = await Send(version))
                TestAssert.Assert(denied.StatusCode == HttpStatusCode.Forbidden, "Handoff during audit allowed " + operation);
            access.DuringAudit = null;
            access.CanManage = true;
            var unchanged = await store.GetDetailAsync(initial.AlertId, default);
            TestAssert.Assert(unchanged?.Alert.Version == version && unchanged.Actions.Count == actions, "Revoked action persisted.");
            var attempts = await Task.WhenAll(Send(version), Send(version));
            using var success = attempts.Single(r => r.StatusCode == HttpStatusCode.OK);
            using var conflict = attempts.Single(r => r.StatusCode == HttpStatusCode.Conflict);
            var result = await success.Content.ReadFromJsonAsync<OperationalAlertDto>(RelaxKonOsJsonOptions.Default);
            version++;
            actions++;
            TestAssert.Assert(result?.Version == version && (await conflict.Content.ReadAsStringAsync()).Contains(EventAlertProblemCodes.VersionConflict) &&
                (await store.GetDetailAsync(initial.AlertId, default))?.Actions.Count == actions, "Concurrent alert action repeated.");
        }
        Console.WriteLine("PASS revoked detail withheld, four unversioned writes rejected, four audit handoffs denied, one commit per concurrent pair.");
    }

    private static async Task DockerCommitChecksAsync(string root, EventAlertStore store)
    {
        var stat = "23 (dockerd) S " + string.Concat(Enumerable.Repeat("0 ", 18)) + "98765 1";
        TestAssert.Assert(DockerProcessStamp.ActiveStartTicks(23, stat) == 98765 &&
            DockerProcessStamp.ActiveStartTicks(24, stat) == null &&
            DockerProcessStamp.ActiveStartTicks(23, stat.Replace(" S ", " Z ")) == null &&
            DockerProcessStamp.ActiveStartTicks(23, stat.Replace("dockerd", "proxy")) == null &&
            DockerProcessStamp.ActiveStartTicks(23, "23 (dockerd) R") == null,
            "A dead, replaced or unidentified process may not confirm an observation.");

        var id = Guid.NewGuid();
        var health = new DockerApiHealth(store, new() { InstanceId = id.ToString() },
            Microsoft.Extensions.Logging.Abstractions.NullLogger<DockerApiHealth>.Instance);
        var notifications = 0;
        store.AlertChanged += _ => { notifications++; return Task.CompletedTask; };
        async Task<int> Count() => (await store.ListEventsAsync(10, null, null, null, null, default)).Items.Count;
        TestAssert.Assert(await Count() == 0, "Unexpected initial events.");
        using var db = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(root, "docker-commit.db"), Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadWrite
        }.ToString());
        db.Open();
        async Task RejectLateAsync(DockerApiHealth.Observation observation, bool healthy, int expected,
            Func<bool>? samePeer = null, Func<Task>? exit = null)
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var alive = 1;
            var checks = 0;
            bool Current()
            {
                var valid = samePeer?.Invoke() ?? Volatile.Read(ref alive) == 1;
                Interlocked.Increment(ref checks);
                started.TrySetResult();
                return valid;
            }
            var attempt = observation.Begin();
            using var writer = db.BeginTransaction();
            var reporting = Task.Run(() => observation.ReportAsync(attempt, healthy, Current));
            await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await Task.Delay(120);
            TestAssert.Assert(!reporting.IsCompleted && Volatile.Read(ref checks) == 1, "The competing writer did not block the sample.");
            if (exit == null) Volatile.Write(ref alive, 0);
            else
            {
                await exit();
                TestAssert.Assert(!samePeer!(), "Exited child still supplied a valid observation.");
            }
            writer.Rollback();
            await reporting.WaitAsync(TimeSpan.FromSeconds(3));
            TestAssert.Assert(checks == 2 && await Count() == expected && notifications == expected,
                "Stale Docker observation committed a baseline, transition or notification.");
        }

        var source = health.EngineInfo;
        await RejectLateAsync(source, true, 0);
        await source.ReportAsync(source.Begin(), false, static () => true);
        TestAssert.Assert(await Count() == 0, "Stale baseline authorized an incident.");
        await source.ReportAsync(source.Begin(), true, static () => true);
        if (OperatingSystem.IsWindows())
        {
            await DockerWindowsPeerChecks.RunAsync((current, exit) => RejectLateAsync(source, false, 0, current, exit));
            Console.WriteLine("PASS Windows private pipe worker exited behind SQLite writer, timeout withheld after PID and creation-time recheck.");
        }
        else if (OperatingSystem.IsLinux())
        {
            // A private child supplies only the comm and lifetime fields. This does not
            // assert service ownership, cgroup membership or Docker socket identity.
            using var child = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/bin/sh")
            {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
                ArgumentList = { "-c", "printf dockerd > /proc/self/comm && echo ready && read line" }
            }) ?? throw new InvalidOperationException();
            try
            {
                TestAssert.Assert(await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(3)) == "ready",
                    "Linux child did not initialize its process name.");
                var current = new DockerProcessStamp(null, null, child.Id, null).TrackObservation(false)
                    ?? throw new InvalidOperationException("Missing Linux start ticks.");
                TestAssert.Assert(current(), "Live Linux child was not observed.");
                await RejectLateAsync(source, false, 0, current, async () =>
                {
                    await child.StandardInput.WriteLineAsync("exit");
                    await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3));
                });
            }
            finally
            {
                child.StandardInput.Close();
                await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3));
            }
            Console.WriteLine("PASS Linux private child exited behind SQLite writer, timeout withheld after /proc start-time recheck.");
        }
        else await RejectLateAsync(source, false, 0);
        await source.ReportAsync(source.Begin(), false, static () => true);
        TestAssert.Assert(await Count() == 1 && notifications == 1, "Current daemon timeout lost.");
        await RejectLateAsync(source, true, 1);
        await source.ReportAsync(source.Begin(), true, static () => true);
        TestAssert.Assert(await Count() == 2 && notifications == 2, "Current daemon recovery lost.");
        Console.WriteLine("PASS Docker generation changed during SQLite writer waits: baseline, timeout and recovery rolled back, two valid edges notified once.");
    }

    private sealed class BusyDockerHelper(DockerServiceSample sample, Action? beforeReply = null) : IPrivilegedOperationTransport
    {
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Calls;
        private int _reading;

        public async Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Calls);
            if (Interlocked.Exchange(ref _reading, 1) != 0) return new(false);
            try
            {
                await Release.Task.WaitAsync(cancellationToken);
                beforeReply?.Invoke();
                return new(true, DockerAvailability: sample);
            }
            finally { Volatile.Write(ref _reading, 0); }
        }
    }

    // Explicit live check only. The failed restart targets a random nonexistent
    // service. No installed service name or health endpoint is accepted as input.
    internal static async Task VerifyMonitorAsync()
    {
        var root = Directory.CreateTempSubdirectory("rk-monitor-");
        try
        {
            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = root.FullName, Args = [] });
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            await using var app = builder.Build();
            var ready = false;
            var probes = 0;
            app.MapGet("/healthz", () =>
            {
                Interlocked.Increment(ref probes);
                return Microsoft.AspNetCore.Http.Results.StatusCode(Volatile.Read(ref ready) ? 200 : 503);
            });
            await app.StartAsync();
            var options = new RelaxKonOS.Guardian.Agent.GuardianAgentOptions("unused", "unused", root.FullName, false,
                new("rk-absent-" + Guid.NewGuid().ToString("N"), app.Urls.Single() + "/healthz", 1, 2, 2));
            var binding = Path.Combine(root.FullName, "server-monitor.enabled");
            var content = $"{options.ProtectedServerMonitor.ServiceName}\n{options.ProtectedServerMonitor.HealthUrl}\n";
            if (OperatingSystem.IsWindows())
            {
                File.WriteAllText(binding, content + "wrong");
                using var rejected = ProtectedServerMonitor.OpenWindowsBinding(options);
                TestAssert.Assert(rejected == null, "Mismatched monitor binding was accepted.");
                File.WriteAllText(binding, content);
                using (var acquired = ProtectedServerMonitor.OpenWindowsBinding(options))
                {
                    TestAssert.Assert(acquired != null, "Correct monitor binding was not acquired.");
                    var refused = false;
                    try { File.Delete(binding); }
                    catch (IOException) { refused = true; }
                    TestAssert.Assert(refused, "An in-flight restart lost its binding.");
                }
                File.Delete(binding);
            }
            var journal = new GuardianEventJournal(root.FullName);
            await journal.TakeOverAsync(default);
            var monitor = new ProtectedServerMonitor(options, journal,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<ProtectedServerMonitor>.Instance);
            var store = new EventAlertStore(builder.Environment, new EventAlertsOptions(),
                new ObservabilitySanitizer(new ObservabilityOptions()));
            await store.ListAlertsAsync(1, null, null, null, default);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            var run = monitor.RunAsync(timeout.Token);
            try
            {
                var cursor = new GuardianEventCursor(Guid.Empty, 0);
                async Task Receive(bool recovery)
                {
                    GuardianEventBatch page;
                    while ((page = journal.Read(cursor)).Items.Count == 0) await Task.Delay(100, timeout.Token);
                    TestAssert.Assert(page.Items.Count == 1 && page.Items[0].Workload == null &&
                        page.Items[0].Recovered == recovery, "Incorrect protected Server transition.");
                    var wire = JsonSerializer.SerializeToUtf8Bytes(page, RelaxKonOsJsonOptions.Default);
                    cursor = await GuardianEventCollector.CommitAsync(store,
                        JsonSerializer.Deserialize<GuardianEventBatch>(wire, RelaxKonOsJsonOptions.Default)!, cursor, timeout.Token);
                }
                if (OperatingSystem.IsWindows())
                {
                    await Task.Delay(2500, timeout.Token);
                    TestAssert.Assert(!run.IsCompleted && Volatile.Read(ref probes) == 0 && journal.Read(cursor).Items.Count == 0,
                        "A detached Windows monitor probed Core or emitted a spurious incident.");
                    File.WriteAllText(binding, content);
                }
                await Receive(false);
                TestAssert.Assert((await store.ListAlertsAsync(10, null, null, null, default)).Items.Single() is
                    { Status: OperationalAlertStatus.Open, Type: "guardian.server_restart_failed" }, "Missing restart incident.");
                Volatile.Write(ref ready, true);
                await Receive(true);
                TestAssert.Assert((await store.ListAlertsAsync(10, null, null, null, default)).Items.Single() is
                    { OccurrenceCount: 1, Status: OperationalAlertStatus.Resolved } && journal.Read(cursor).Items.Count == 0,
                    "The healthy Server did not close the restart incident.");
                if (OperatingSystem.IsWindows())
                {
                    while (true)
                    {
                        try { File.Delete(binding); break; }
                        catch (IOException) { await Task.Delay(30, timeout.Token); }
                    }
                    var prior = Volatile.Read(ref probes);
                    Volatile.Write(ref ready, false);
                    await Task.Delay(2500, timeout.Token);
                    TestAssert.Assert(prior == Volatile.Read(ref probes) && journal.Read(cursor).Items.Count == 0,
                        "Revoked binding did not suspend Windows probes.");
                    Console.WriteLine("PASS Windows monitor binding, in-flight exclusion, attach and detach.");
                }
                Console.WriteLine("PASS protected Server restart refusal, journal, 503 to 200 health transition and resolved incident.");
            }
            finally { timeout.Cancel(); await run; await app.StopAsync(); }
        }
        finally
        {
            // This live check is the only suite in its process. Release pooled
            // handles before removing the SQLite files on Windows.
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            root.Delete(recursive: true);
        }
    }

    internal static async Task VerifyReadEndpointsAsync(string root, string? desktopRunner = null, string? archive = null, bool phone = false)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = root, Args = [] });
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            foreach (var converter in RelaxKonOsJsonOptions.Default.Converters)
                options.SerializerOptions.Converters.Add(converter);
        });
        using var certificate = phone ? CreateLoopbackCertificate() : null;
        if (certificate == null) builder.WebHost.UseUrls("http://127.0.0.1:0");
        else builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Loopback, 0);
            options.Listen(IPAddress.Loopback, 0, listener => listener.UseHttps(certificate));
        });
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ProgressTestAuthentication>("test", _ => { });
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        var access = new AlertAuditFixture();
        var mode = new AlertHostMode();
        builder.Services.AddSingleton<IServerModeResolver>(mode);
        var ownerDb = new DbContextOptionsBuilder<RelaxKonOsDbContext>().UseSqlite(
            $"Data Source={Path.Combine(root, "alert-owner.db")}").Options;
        builder.Services.AddScoped(_ => new RelaxKonOsDbContext(ownerDb));
        builder.Services.AddAuthorization(options => AuthenticationServiceRegistration.AddWorkspacePolicies(options, (_, control) =>
            access.CanRead && (!control || access.CanManage)));
        var sanitizer = new ObservabilitySanitizer(new ObservabilityOptions());
        var options = new EventAlertsOptions { DatabasePath = "event-alerts-http.db" };
        var store = new EventAlertStore(builder.Environment, options, sanitizer);
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(store);
        builder.Services.AddSignalR();
        builder.Services.AddSingleton<EventAlertSubscriptions>();
        builder.Services.AddSingleton<EventAlertNotificationHub>();
        builder.Services.AddSingleton<IObservabilitySanitizer>(sanitizer);
        builder.Services.AddSingleton<ICorrelationContextAccessor, CorrelationContextAccessor>();
        builder.Services.AddSingleton<ISecurityAuditWriter>(access);
        builder.Services.AddSingleton<IHostElevationSessionStore>(access);
        await using var app = builder.Build();
        var agentId = Guid.NewGuid();
        var core = new GuardianAvailabilityState(store);
        var desktopReads = 0;
        var connections = 0;
        var abortFirst = new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
        var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var missed = Guid.NewGuid();
        var correlation = Guid.NewGuid();
        var publisher = new OperationalEventPublisher(store, sanitizer);
        var subscribed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var phoneOpened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var phoneReplay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string? phoneAction = null;
        var historySent = false;
        app.Use(async (http, next) =>
        {
            if (http.Request.IsHttps)
            {
                // Only the synthetic deployment may be acknowledged after reading the recovery.
                var path = http.Request.Path;
                if (http.Request.Method == "POST" && Volatile.Read(ref historySent) && path == phoneAction &&
                    http.Request.Headers.Authorization == "Bearer alert-fixture")
                {
                    http.Request.Headers["X-Test-Role"] = "controller";
                    await next(http);
                    if (http.Response.StatusCode == 409) phoneReplay.TrySetResult();
                    return;
                }
                if (http.Request.Method != "GET" || (path != EventAlertApiRoutes.Alerts && path != EventAlertApiRoutes.Events) ||
                    http.Request.Headers.Authorization != "Bearer alert-fixture")
                {
                    http.Response.StatusCode = 403;
                    return;
                }
                http.Request.Headers["X-Test-Role"] = "observer";
                if (path == EventAlertApiRoutes.Events)
                    http.Response.OnStarting(() =>
                    {
                        if (http.Response.StatusCode == 200) Volatile.Write(ref historySent, true);
                        return Task.CompletedTask;
                    });
                await next(http);
                if (path == EventAlertApiRoutes.Events) return;
                if (http.Response.StatusCode == 200) phoneOpened.TrySetResult();
                return;
            }
            if (http.Request.Path.StartsWithSegments(EventAlertApiRoutes.Hub) &&
                http.Request.Headers.Authorization == "Bearer fixture-token")
            {
                http.Request.Headers["X-Test-Role"] = "observer";
                if (http.Request.Method == "GET" && Interlocked.Increment(ref connections) == 1)
                {
                    abortFirst.SetResult(http.Abort);
                    try { await next(http); }
                    finally { disconnected.TrySetResult(); }
                    return;
                }
            }
            if (!phone && desktopRunner != null && http.Request.Method == "POST" && http.Request.Path == "/fixture/drop")
            {
                var abort = await abortFirst.Task.WaitAsync(TimeSpan.FromSeconds(5), http.RequestAborted);
                abort();
                await disconnected.Task.WaitAsync(TimeSpan.FromSeconds(5), http.RequestAborted);
                await publisher.PublishAsync(new("missed", "deployment.operation_failed", missed, correlation, "deployment.build_failed"));
                http.Response.StatusCode = 204;
                return;
            }
            if (!phone && desktopRunner != null && http.Request.Method == "POST" && http.Request.Path == "/fixture/recover")
            {
                TestAssert.Assert(Volatile.Read(ref connections) == 2 && Volatile.Read(ref desktopReads) == 4,
                    "Missed change was not reconciled by the second subscription.");
                await publisher.PublishAsync(new("missed-ok", "deployment.operation_failed", missed, correlation,
                    "deployment.recovered", IsRecovery: true));
                http.Response.StatusCode = 204;
                return;
            }
            if (http.Request.Method == "POST" && http.Request.Path == "/fixture/selected" && desktopRunner != null)
            {
                await subscribed.Task.WaitAsync(TimeSpan.FromSeconds(8), http.RequestAborted);
                await core.ObserveAsync(agentId, true, http.RequestAborted);
                await core.ObserveAsync(agentId, true, http.RequestAborted);
                http.Response.StatusCode = 204;
                return;
            }
            // The package runner later launches a separate window for timeline activation.
            if (http.Request.Headers["X-Test-Alert-Window"] == "initial" && http.Request.Path == EventAlertApiRoutes.Alerts &&
                Interlocked.Increment(ref desktopReads) == 2)
            {
                await next(http);
                subscribed.TrySetResult();
                return;
            }
            await next(http);
        });
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapEventAlertEndpoints();
        app.MapHub<EventAlertsHub>(EventAlertApiRoutes.Hub);
        app.Services.GetRequiredService<EventAlertNotificationHub>().Attach();
        await app.StartAsync();
        var resource = Guid.NewGuid();
        await publisher.PublishAsync(new("http-failure", "deployment.operation_failed", resource, Guid.NewGuid(), "deployment.build_failed"));
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single(url => url.StartsWith("http://", StringComparison.Ordinal))) };
        using var anonymous = await client.GetAsync(EventAlertApiRoutes.Alerts);
        TestAssert.Assert(anonymous.StatusCode == HttpStatusCode.Unauthorized, "An anonymous request read the alert summary.");
        client.DefaultRequestHeaders.Add("X-Test-Role", "observer");
        using var retired = await client.GetAsync(EventAlertApiRoutes.Root + "/summary");
        TestAssert.Assert(retired.StatusCode == HttpStatusCode.NotFound, "Standalone event summary route remains active.");
        var alerts = await client.GetFromJsonAsync<EventAlertPageDto<OperationalAlertDto>>(EventAlertApiRoutes.Alerts, RelaxKonOsJsonOptions.Default);
        TestAssert.Assert(alerts?.Summary is { OpenCount: 1 } && alerts.Items is [{ Status: OperationalAlertStatus.Open, ProblemCode: "deployment.build_failed" }],
            "The observer did not receive the published alert from the desktop read routes.");
        TestAssert.Assert(alerts!.Items[0].RemediationTarget.ResourceId == resource, "Authorized target redacted.");
        mode.DeploymentEnabled = false;
        var masked = await client.GetFromJsonAsync<EventAlertPageDto<OperationalAlertDto>>(EventAlertApiRoutes.Alerts, RelaxKonOsJsonOptions.Default);
        var hidden = await client.GetFromJsonAsync<EventAlertPageDto<OperationalEventDto>>(EventAlertApiRoutes.Events, RelaxKonOsJsonOptions.Default);
        TestAssert.Assert(masked!.Items.Single().RemediationTarget == new RemediationTargetDto(RemediationTargetKind.None) &&
            masked.Items.Single().LastEventId == Guid.Empty && hidden!.Items.Single() is { OperationId: null, Evidence: null,
                ResourceReference.Length: 0, RemediationTarget.ResourceId: null } && hidden.Items.Single().CorrelationId == Guid.Empty,
            "Disabled host feature disclosed a deployment resource.");
        using (var forbidden = await client.GetAsync($"{EventAlertApiRoutes.Alerts}/{alerts.Items[0].AlertId}"))
            TestAssert.Assert(forbidden.StatusCode == HttpStatusCode.Forbidden, "Disabled source disclosed detail.");
        mode.DeploymentEnabled = true;
        Console.WriteLine("PASS disabled deployment masks both pages and blocks detail before audit.");
        var openAlerts = await client.GetFromJsonAsync<EventAlertPageDto<OperationalAlertDto>>(
            EventAlertApiRoutes.Alerts + "?pageSize=50&status=open&severity=error", RelaxKonOsJsonOptions.Default);
        var failures = await client.GetFromJsonAsync<EventAlertPageDto<OperationalEventDto>>(
            EventAlertApiRoutes.Events + "?pageSize=50&source=deployment&severity=error&type=deployment.operation_failed",
            RelaxKonOsJsonOptions.Default);
        TestAssert.Assert(openAlerts?.Items is [{ Status: OperationalAlertStatus.Open }] &&
            failures?.Items is [{ Source: OperationalEventSource.Deployment }], "Mobile filters failed to find the incident.");
        var excluded = await client.GetFromJsonAsync<EventAlertPageDto<OperationalAlertDto>>(
            EventAlertApiRoutes.Alerts + "?status=acknowledged&severity=error", RelaxKonOsJsonOptions.Default);
        var other = await client.GetFromJsonAsync<EventAlertPageDto<OperationalEventDto>>(
            EventAlertApiRoutes.Events + "?source=eventCenter&severity=warning", RelaxKonOsJsonOptions.Default);
        TestAssert.Assert(excluded is { Items.Count: 0, Summary.OpenCount: 1 } && other is { Items.Count: 0, Summary.OpenCount: 1 }, "Event or alert filters were ignored.");
        foreach (var query in new[] { "/alerts?status=Open", "/alerts?status=0", "/alerts?status=",
                     "/alerts?severity=error&severity=warning", "/events?source=eventcenter", "/events?severity=1" })
        {
            using var invalid = await client.GetAsync(EventAlertApiRoutes.Root + query);
            TestAssert.Assert(invalid.StatusCode == HttpStatusCode.BadRequest &&
                (await invalid.Content.ReadAsStringAsync()).Contains(EventAlertProblemCodes.InvalidRequest),
                "Invalid enum query accepted or missing problem code: " + query);
        }
        Console.WriteLine("PASS retired summary route returns 404, filtered events and alerts retain the global summary.");
        Console.WriteLine("PASS HTTP camelCase alert status, severity and event source, exclusions and six invalid filters.");
        using var denied = await client.PostAsJsonAsync(EventAlertApiRoutes.Alerts + "/" + alerts!.Items[0].AlertId + "/acknowledgement?expectedVersion=" + alerts.Items[0].Version,
            new { note = "test" });
        TestAssert.Assert(denied.StatusCode == HttpStatusCode.Forbidden, "An observer could acknowledge an alert.");
        if (desktopRunner is not null && archive is not null)
        {
            TestAssert.Assert(Path.GetFileName(archive) == "relaxkonos.event-alerts.roapp", "Supply the official Event & Alert Center archive.");
            var standby = new GuardianAvailabilityState(new EventAlertStore(builder.Environment, options, sanitizer, standby: true));
            await core.ObserveAsync(agentId, true, default);
            await core.ObserveAsync(agentId, true, default);
            for (var i = 0; i < 3; i++) await standby.ObserveAsync(agentId, false, default);
            if (certificate != null)
            {
                var port = new Uri(app.Urls.Single(url => url.StartsWith("https://", StringComparison.Ordinal))).Port;
                var incident = (await store.ListAlertsAsync(50, null, null, null, default)).Items.Single(a => a.Type == "guardian.agent_unavailable");
                var pin = certificate.GetCertHashString(HashAlgorithmName.SHA256);
                using var check = new HttpClient(new HttpClientHandler
                {
                    UseProxy = false,
                    ServerCertificateCustomValidationCallback = (_, leaf, _, _) =>
                        leaf?.GetCertHashString(HashAlgorithmName.SHA256) == pin
                });
                using var untrusted = await check.GetAsync($"https://127.0.0.1:{port}" + EventAlertApiRoutes.Alerts);
                TestAssert.Assert(untrusted.StatusCode == HttpStatusCode.Forbidden, "Unexpected phone fixture response.");
                Console.WriteLine("PASS loopback TLS leaf matches pin and anonymous access is forbidden.");
                phoneAction = $"{EventAlertApiRoutes.Alerts}/{alerts.Items[0].AlertId:D}/acknowledgement";
                Console.WriteLine($"ALERT_PHONE {port} {pin} {incident.AlertId:D}");
                Console.Out.Flush();
                await phoneOpened.Task.WaitAsync(TimeSpan.FromMinutes(2));
            }
            await RunDesktopPackageAsync(desktopRunner, archive, "RK_TEST_EVENT_ALERTS_PORT", client.BaseAddress.Port,
                new("RK_TEST_ALERT_RECONNECT", phone ? "0" : "1"));
            if (phone) await phoneReplay.Task.WaitAsync(TimeSpan.FromSeconds(60));
            var refreshed = await store.ListAlertsAsync(50, null, null, null, default);
            TestAssert.Assert(desktopReads == (phone ? 3 : 5) && refreshed.Summary.OpenCount == (phone ? 0 : 1) &&
                refreshed.Items.Single(row => row.Type == "guardian.agent_unavailable") is
                { Status: OperationalAlertStatus.Resolved, OccurrenceCount: 1 },
                "Desktop refresh missed the Guardian recovery or repeated a read.");
        }
        var target = alerts.Items[0];
        if (phone)
        {
            var mobile = await store.GetDetailAsync(target.AlertId, default);
            TestAssert.Assert(mobile?.Alert.Status == OperationalAlertStatus.Acknowledged &&
                mobile.Alert.Version == target.Version + 1 && mobile.Actions.Count == 1,
                "Phone acknowledgement or stale replay changed the wrong projection.");
            Console.WriteLine("PASS phone acknowledged the deployment after desktop recovery, stale replay 409, one action persisted.");
            await publisher.PublishAsync(new("http-other", "deployment.operation_failed", Guid.NewGuid(), Guid.NewGuid(), "deployment.build_failed"));
            target = (await store.ListAlertsAsync(50, null, OperationalAlertStatus.Open, null, default)).Items.Single();
        }
        else TestAssert.Assert(access.Count == 0, "An observer performed a management audit.");
        await VerifyAlertMutationsAsync(client, store, target, access);
        var criticalSource = new GuardianAvailabilityState(store);
        var criticalId = Guid.NewGuid();
        for (var i = 0; i < 2; i++) await criticalSource.ObserveAsync(criticalId, true, default);
        for (var i = 0; i < 3; i++) await criticalSource.ObserveAsync(criticalId, false, default);
        var critical = (await store.ListAlertsAsync(50, null, OperationalAlertStatus.Open, EventAlertSeverity.Critical, default)).Items.Single();
        var route = $"{EventAlertApiRoutes.Alerts}/{critical.AlertId:D}/suppression?expectedVersion={critical.Version}";
        var suppression = new SuppressAlertRequest("planned maintenance",
            DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds()));
        using (var deniedCritical = await client.PostAsJsonAsync(route, suppression))
            TestAssert.Assert(deniedCritical.StatusCode == HttpStatusCode.Forbidden &&
                (await deniedCritical.Content.ReadAsStringAsync()).Contains("elevation-required"), "Controller suppressed without review.");
        access.ReviewedTarget = suppression.ElevationTarget(critical.AlertId, critical.Version);
        using (var drift = await client.PostAsJsonAsync(route, suppression with { Reason = "different" }))
            TestAssert.Assert(drift.StatusCode == HttpStatusCode.Forbidden, "A different suppression used the review.");
        access.DuringAudit = () => access.ReviewedTarget = null;
        using (var revoked = await client.PostAsJsonAsync(route, suppression))
            TestAssert.Assert(revoked.StatusCode == HttpStatusCode.Forbidden, "Grant revoked during audit still suppressed.");
        access.DuringAudit = null;
        access.ReviewedTarget = suppression.ElevationTarget(critical.AlertId, critical.Version);
        using var accepted = await client.PostAsJsonAsync(route, suppression);
        var verified = await store.GetDetailAsync(critical.AlertId, default);
        TestAssert.Assert(accepted.StatusCode == HttpStatusCode.OK && verified?.Alert.Status == OperationalAlertStatus.Suppressed &&
            verified.Actions.Count == 1 && verified.Alert.Version == critical.Version + 1, "Reviewed suppression was not exclusive.");
        Console.WriteLine("PASS critical alert HTTP denies bare controller, changed reason and audit revocation, one exact suppression persisted.");
        await using var owners = new RelaxKonOsDbContext(ownerDb);
        await owners.Database.EnsureCreatedAsync();
        var profile = new TunnelServerProfile { Id = Guid.NewGuid(), UserId = "progress-test", Name = "test", Revision = 1 };
        var tunnel = new TunnelDefinition { Id = Guid.NewGuid(), ServerProfileId = profile.Id,
            UserId = profile.UserId, Name = "isolated", Revision = 1 };
        owners.Add(profile);
        owners.Add(tunnel);
        await owners.SaveChangesAsync();
        foreach (var recovered in new[] { true, false })
            await store.AppendAsync(new($"tunnel:{Guid.NewGuid():N}", EventAlertCatalog.TunnelDisconnected,
                tunnel.Id, Guid.NewGuid(), recovered ? "tunnel.recovered" : "tunnel.disconnected", null,
                EventAlertSeverity.Warning, null, recovered, DateTimeOffset.UtcNow), default);
        var incidentRow = (await store.ListAlertsAsync(50, null, null, null, default)).Items.Single(r => r.Type == "tunnel.disconnected");
        var incidentPath = $"{EventAlertApiRoutes.Alerts}/{incidentRow.AlertId:D}";
        using (var own = await client.GetAsync(incidentPath))
            TestAssert.Assert(own.IsSuccessStatusCode, "Owner lost tunnel detail.");
        access.DuringAudit = () => { profile.UserId = "different"; owners.SaveChanges(); };
        using (var changedOwner = await client.PostAsJsonAsync(incidentPath + "/acknowledgement?expectedVersion=1", new AcknowledgeAlertRequest(null)))
            TestAssert.Assert(changedOwner.StatusCode == HttpStatusCode.Forbidden, "Profile ownership changed during audit.");
        access.DuringAudit = null;
        var restricted = await client.GetFromJsonAsync<EventAlertPageDto<OperationalAlertDto>>(EventAlertApiRoutes.Alerts, RelaxKonOsJsonOptions.Default);
        TestAssert.Assert(restricted!.Items.Single(r => r.AlertId == incidentRow.AlertId).RemediationTarget.ResourceId is null &&
            (await store.GetDetailAsync(incidentRow.AlertId, default))?.Actions.Count == 0, "Foreign profile disclosed or modified.");
        profile.UserId = "progress-test";
        tunnel.UserId = "different";
        await owners.SaveChangesAsync();
        using (var foreign = await client.GetAsync(incidentPath))
            TestAssert.Assert(foreign.StatusCode == HttpStatusCode.Forbidden, "Foreign definition exposed through owned profile.");
        Console.WriteLine("PASS SQLite tunnel definition and profile ownership, mid-audit transfer denied, no action or resource leak.");
        await app.StopAsync();
    }

    private static X509Certificate2 CreateLoopbackCertificate()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(san.Build());
        // Schannel needs an imported key for the temporary Kestrel listener.
        using var leaf = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddMinutes(10));
        var pfx = leaf.Export(X509ContentType.Pfx);
        try { return X509CertificateLoader.LoadPkcs12(pfx, null); }
        finally { CryptographicOperations.ZeroMemory(pfx); }
    }

    internal static async Task RunDesktopPackageAsync(string desktopRunner, string archive, string portVariable, int port,
        KeyValuePair<string, string>? environment = null, KeyValuePair<string, string>? credential = null)
    {
        var runnerPath = Path.GetFullPath(desktopRunner);
        var frameworkDependent = Path.GetExtension(runnerPath).Equals(".dll", StringComparison.OrdinalIgnoreCase);
        var start = new System.Diagnostics.ProcessStartInfo(frameworkDependent ? "dotnet" : runnerPath) { UseShellExecute = false };
        if (frameworkDependent) start.ArgumentList.Add(runnerPath);
        start.ArgumentList.Add("--official-roapp-only");
        start.ArgumentList.Add(Path.GetFullPath(archive));
        start.Environment[portVariable] = port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (environment is { } setting) start.Environment[setting.Key] = setting.Value;
        if (credential is { } token) start.Environment[token.Key] = token.Value;
        using var desktop = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("Could not start the desktop package fixture.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try { await desktop.WaitForExitAsync(timeout.Token); }
        finally { if (!desktop.HasExited) desktop.Kill(entireProcessTree: true); }
        TestAssert.Assert(desktop.ExitCode == 0, "The installed desktop package failed its loopback HTTP acceptance.");
    }

    private static async Task VerifyGuardianExecutorAsync(string root)
    {
        var directory = Directory.CreateDirectory(Path.Combine(root, "guardian-handoff")).FullName;
        var options = new RelaxKonOS.Guardian.Agent.GuardianAgentOptions("unused", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            directory, OperatingSystem.IsLinux(), new ProtectedServerMonitorOptions());
        for (var generation = 1; generation <= 2; generation++)
        {
            using var owner = File.Open(Path.Combine(directory, ".owner.lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
            await new WorkloadJournal(options, new(owner)).TakeOverAsync(new Dictionary<string, ProcessDefinitionDto>(), default);
            await new ScriptClaimJournal(options).TakeOverAsync([], default);
        }

        using var workloads = WorkloadJournal.Open(directory);
        using var scripts = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(directory, "script-claims.db"), Pooling = false,
            Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly
        }.ToString());
        scripts.Open();
        using var supervisor = workloads.CreateCommand();
        using var queue = scripts.CreateCommand();
        supervisor.CommandText = "SELECT 1 FROM supervisor WHERE generation=2 AND previous<>executor";
        queue.CommandText = "SELECT 1 FROM queue WHERE generation=2 AND previous<>executor";
        TestAssert.Assert(supervisor.ExecuteScalar() != null && queue.ExecuteScalar() != null,
            "Guardian workload or script ownership did not advance on reopening.");
        Console.WriteLine("PASS Guardian workload and script journals reopened under different executors at generation two.");
    }

    private static async Task VerifyWatchLeaseAsync(string root, IObservabilitySanitizer sanitizer)
    {
        var path = Path.Combine(root, "owner");
        using var original = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        using var lease = new WatchLease(root, original);
        var options = new EventAlertsOptions { DatabasePath = "replaced-watch.db" };
        var services = new ServiceCollection();
        services.AddSingleton<IHostEnvironment>(new TestHostEnvironment(root));
        services.AddSingleton(options);
        services.AddSingleton(sanitizer);
        services.AddSingleton(lease);
        services.AddStandbyEventStore();
        using var provider = services.BuildServiceProvider();
        var stale = provider.GetRequiredService<EventAlertStore>();
        var id = Guid.NewGuid();
        var definition = EventAlertCatalog.TunnelDisconnected;
        EventAlertStore.AppendRequest Sample(bool healthy) => new($"tunnel:{Guid.NewGuid():N}", definition,
            id, Guid.NewGuid(), healthy ? "tunnel.reconnected" : definition.Type, null,
            definition.DefaultSeverity, null, healthy, DateTimeOffset.UtcNow);
        await stale.AppendAsync(Sample(true), default);
        var notifications = 0;
        stale.AlertChanged += _ => { notifications++; return Task.CompletedTask; };
        try
        {
            await stale.AppendAsync(Sample(false), default, confirmObservation: _ =>
            {
                File.Move(path, path + ".prior");
                File.WriteAllText(path, "");
                return Task.FromResult(true);
            });
            throw new InvalidOperationException("Stale standby committed after owner replacement.");
        }
        catch (IOException) when (lease.Lost.IsCancellationRequested) { }
        TestAssert.Assert(notifications == 0 && (await stale.ListEventsAsync(10, null, null, null, null, default)).Items.Count == 0,
            "Replaced owner leaked an event or notification.");
        using var replacement = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var fresh = new WatchLease(root, replacement);
        var next = new EventAlertStore(new TestHostEnvironment(root), options, sanitizer, standby: true, watch: fresh);
        await next.AppendAsync(Sample(false), default);
        await next.AppendAsync(Sample(true), default);
        TestAssert.Assert((await next.ListEventsAsync(10, null, null, null, null, default)).Items.Count == 2,
            "Successor did not recover the previous baseline.");
        Console.WriteLine("PASS Linux standby owner replaced during SQLite projection, cancelled old lifetime, no notification, successor committed both edges.");
    }

    private static async Task VerifyStandbyWriterContentionAsync(string root, IObservabilitySanitizer sanitizer)
    {
        var options = new EventAlertsOptions { DatabasePath = "standby-contention.db" };
        var services = new ServiceCollection();
        services.AddSingleton<IHostEnvironment>(new TestHostEnvironment(root));
        services.AddSingleton(options);
        services.AddSingleton(sanitizer);
        services.AddStandbyEventStore();
        using var provider = services.BuildServiceProvider();
        var store = provider.GetRequiredService<EventAlertStore>();
        if (OperatingSystem.IsLinux())
            await VerifyWatchLeaseAsync(root, sanitizer);
        var id = Guid.NewGuid();
        var running = new DockerServiceSample(DockerServiceState.Running, new string('a', 64), 100, 0, 0, 90);
        var stopped = running with { State = DockerServiceState.Inactive, ActiveExit = 120, InactiveEnter = 130 };
        var gap = TimeSpan.FromSeconds(15);
        await store.RecordDockerAsync(id, running, gap, default);

        async Task VerifyBlockedAsync(string source, Func<CancellationToken, Task> sample)
        {
            using var db = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
                { DataSource = Path.Combine(root, options.DatabasePath), Pooling = false }.ToString());
            db.Open();
            using var blocker = db.BeginTransaction();
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var attempt = Task.Run(async () =>
            {
                using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                started.SetResult();
                try
                {
                    await sample(budget.Token);
                    throw new InvalidOperationException("Blocked standby accepted a sample.");
                }
                catch (Microsoft.Data.Sqlite.SqliteException e) when (e.SqliteErrorCode is 5 or 6) { }
                catch (OperationCanceledException) when (budget.IsCancellationRequested) { }
                return elapsed.Elapsed;
            });
            await started.Task;
            try { await Task.WhenAny(attempt, Task.Delay(TimeSpan.FromSeconds(3))); }
            finally { blocker.Rollback(); }
            var elapsed = await attempt;
            TestAssert.Assert(elapsed < TimeSpan.FromSeconds(2),
                $"Standby held execution past the sample budget during SQLite contention ({elapsed.TotalMilliseconds:F0} ms).");
            Console.WriteLine($"PASS {source} standby SQLite contention returned in {elapsed.TotalMilliseconds:F0} ms.");
        }
        await VerifyBlockedAsync("Docker", ct => store.RecordDockerAsync(id, stopped, gap, ct));
        async Task<int> Events() => (await store.ListEventsAsync(10, null, null, null, null, default)).Items.Count;
        TestAssert.Assert(await Events() == 0, "Busy standby left a partial outage.");
        await store.RecordDockerAsync(id, stopped, gap, default);
        await store.RecordDockerAsync(id, stopped, gap, default);
        var coreStore = new EventAlertStore(new TestHostEnvironment(root), options, sanitizer);
        async Task RejectDelayedAsync(DockerServiceSample delayed, int expected)
        {
            try
            {
                await coreStore.RecordDockerAsync(id, delayed, gap, default);
                throw new InvalidOperationException("Out-of-order Docker sample committed.");
            }
            catch (InvalidDataException) { }
            TestAssert.Assert(await Events() == expected, "Delayed Docker sample changed event history.");
        }
        await RejectDelayedAsync(running, 1);
        await RejectDelayedAsync(running with { ActiveEnter = stopped.InactiveEnter }, 1);
        var restarted = stopped with { State = DockerServiceState.Running, InactiveExit = 160, ActiveEnter = 170 };
        await store.RecordDockerAsync(id, restarted, gap, default);
        await RejectDelayedAsync(stopped, 2);
        await RejectDelayedAsync(running with { State = DockerServiceState.Suspended }, 2);
        TestAssert.Assert(await Events() == 2 && (await store.ListAlertsAsync(10, null, null, null, default)).Items.Single()
            is { Status: OperationalAlertStatus.Resolved, OccurrenceCount: 1 }, "Standby lost a transition after contention.");
        await coreStore.RecordDockerAsync(id, running with { Scope = new string('b', 64) }, gap, default);
        TestAssert.Assert(await Events() == 2, "A fresh boot inherited the previous clock.");
        Console.WriteLine("PASS Docker Core and standby reject delayed recovery, equal conflicting edge, stale stop and stale suspension, accept new boot.");
        var guardian = new GuardianAvailabilityState(store);
        async Task GuardianAsync(bool healthy, CancellationToken ct = default)
        {
            for (var i = 0; i < (healthy ? 2 : 3); i++) await guardian.ObserveAsync(id, healthy, ct);
        }
        await GuardianAsync(true);
        await VerifyBlockedAsync("Guardian", ct => GuardianAsync(false, ct));
        TestAssert.Assert(await Events() == 2, "Blocked Guardian heartbeat created an outage.");
        guardian = new GuardianAvailabilityState(store);
        await GuardianAsync(false);
        await GuardianAsync(false);
        await GuardianAsync(true);

        var tunnel = EventAlertCatalog.TunnelDisconnected;
        Task TunnelAsync(bool healthy, CancellationToken ct = default) =>
            store.AppendAsync(new($"tunnel:{Guid.NewGuid():N}", tunnel, id, Guid.NewGuid(),
                healthy ? "tunnel.reconnected" : tunnel.Type, null, tunnel.DefaultSeverity, null,
                healthy, DateTimeOffset.UtcNow), ct);
        await TunnelAsync(true);
        await VerifyBlockedAsync("Tunnel", ct => TunnelAsync(false, ct));
        TestAssert.Assert(await Events() == 4, "Blocked tunnel projection created an outage.");
        await TunnelAsync(false);
        await TunnelAsync(false);
        await TunnelAsync(true);
        var alerts = (await store.ListAlertsAsync(10, null, null, null, default)).Items;
        TestAssert.Assert(await Events() == 6 && alerts.Count == 3 &&
            alerts.All(a => a is { Status: OperationalAlertStatus.Resolved, OccurrenceCount: 1 }),
            "Standby contention lost a transition or duplicated an alert.");
        Console.WriteLine("PASS Docker, Guardian and tunnel contention left no partial outage, one incident and one recovery each.");
    }

    internal static async Task VerifyAppendProjectionAndRecoveryAsync(string root)
    {
        await CertificateRenewalAlertChecks.RunAsync(root);
        await TerminalOperationAlertChecks.RunAsync(root);
        var options = new EventAlertsOptions { DatabasePath = "event-alerts-test.db" };
        options.Validate();
        var sanitizer = new ObservabilitySanitizer(new ObservabilityOptions { AuditHmacKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) });
        await VerifyGuardianExecutorAsync(root);
        var executor = WorkloadJournal.ExecutorIdentity();
        if (OperatingSystem.IsLinux())
        {
            var effective = File.ReadLines("/proc/self/status").Single(line => line.StartsWith("Uid:", StringComparison.Ordinal))
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)[2];
            TestAssert.Assert(executor == "uid:" + effective, "Guardian handoff did not use the effective UID.");
            Console.WriteLine($"PASS Guardian effective Linux UID for handoff, empty account name={string.IsNullOrEmpty(Environment.UserName)}.");
        }
        if (OperatingSystem.IsWindows())
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            TestAssert.Assert(executor == identity.User?.Value, "Guardian handoff did not use the Windows SID.");
            Console.WriteLine("PASS Guardian current Windows SID for handoff.");
        }
        await VerifyStandbyWriterContentionAsync(root, sanitizer);
        await TunnelAlertChecks.RunAsync(root, sanitizer);
        var store = new EventAlertStore(new TestHostEnvironment(root), options, sanitizer);
        var publisher = new OperationalEventPublisher(store, sanitizer);
        var resourceId = Guid.NewGuid();
        var correlationId = Guid.NewGuid();

        var replayOptions = new EventAlertsOptions { DatabasePath = "event-alerts-baseline.db" };
        var replay = new EventAlertStore(new TestHostEnvironment(root), replayOptions, sanitizer);
        await replay.ListAlertsAsync(1, null, null, null, default);
        var duringOutage = DateTimeOffset.UtcNow;
        await Task.Delay(20);
        replay = new EventAlertStore(new TestHostEnvironment(root), replayOptions, sanitizer);
        var replayPublisher = new OperationalEventPublisher(replay, sanitizer);
        var notifications = 0;
        replay.AlertChanged += _ => { notifications++; return Task.CompletedTask; };
        OperationalEventSignal Signal(string key, DateTimeOffset when, bool recovery = false) =>
            new(key, "guardian.workload_failed", resourceId, correlationId, "guardian.workload_failed",
                IsRecovery: recovery, OccurredAt: when);
        await replayPublisher.PublishAsync(Signal("past", duringOutage.AddDays(-1)));
        TestAssert.Assert(notifications == 0 &&
            (await replay.ListAlertsAsync(10, null, null, null, default)).Items.Count == 0,
            "Imported history opened an alert in a fresh store.");
        await replayPublisher.PublishAsync(Signal("outage", duringOutage));
        await replayPublisher.PublishAsync(Signal("outage", duringOutage));
        await replayPublisher.PublishAsync(Signal("recovery", duringOutage.AddSeconds(2), true));
        await replayPublisher.PublishAsync(Signal("late", duringOutage.AddSeconds(1)));
        TestAssert.Assert(notifications == 2 &&
            (await replay.ListEventsAsync(10, null, null, null, null, default)).Items.Count == 4 &&
            (await replay.ListAlertsAsync(10, null, null, null, default)).Items.Single().Status == OperationalAlertStatus.Resolved,
            "A restart lost an outage event, duplicated its notification or let a late signal reopen a resolved alert.");
        // Reopen after both transitions. Neither event may notify a new subscriber
        // again, even when the recovery is the first input after restart.
        replay = new EventAlertStore(new TestHostEnvironment(root), replayOptions, sanitizer);
        replay.AlertChanged += _ => { notifications++; return Task.CompletedTask; };
        replayPublisher = new OperationalEventPublisher(replay, sanitizer);
        await replayPublisher.PublishAsync(Signal("recovery", duringOutage.AddSeconds(2), true));
        await replayPublisher.PublishAsync(Signal("outage", duringOutage));
        TestAssert.Assert(notifications == 2 &&
            (await replay.ListEventsAsync(10, null, null, null, null, default)).Items.Count == 4 &&
            (await replay.ListAlertsAsync(10, null, null, null, default)).Items.Single().Status == OperationalAlertStatus.Resolved,
            "Replaying the durable source in reverse order duplicated an alert or a timeline entry.");
        Console.WriteLine("PASS persistent event baseline, retained history, reverse replay after reopening, deduplication and late delivery.");

        var collectorOptions = new EventAlertsOptions { DatabasePath = "event-alerts-guardian.db" };
        var core = new EventAlertStore(new TestHostEnvironment(root), collectorOptions, sanitizer);
        await core.ListAlertsAsync(1, null, null, null, default);
        var journal = new GuardianEventJournal(root);
        await journal.TakeOverAsync(default);
        var zero = new GuardianEventCursor(Guid.Empty, 0);
        journal.Observe(resourceId, true);
        journal.Observe(resourceId, false);
        journal.Observe(resourceId, false);
        var batch = journal.Read(zero);
        TestAssert.Assert(batch.Items is [{ Sequence: 1, Recovered: false }], "Guardian transition was not deduplicated.");
        var committed = await GuardianEventCollector.CommitAsync(core, batch, zero, default);
        // Interrupt both processes before returning the committed cursor to the Agent.
        var stale = journal;
        journal = new GuardianEventJournal(root);
        await journal.TakeOverAsync(default);
        try
        {
            stale.Read(committed);
            throw new InvalidOperationException("Replaced observer acknowledged an outstanding event.");
        }
        catch (InvalidDataException) { }
        try
        {
            stale.ObserveProtectedServer(false);
            throw new InvalidOperationException("Replaced observer appended an event.");
        }
        catch (InvalidDataException) { }
        core = new EventAlertStore(new TestHostEnvironment(root), collectorOptions, sanitizer);
        journal.Observe(resourceId, true);
        try
        {
            journal.Read(committed with { Sequence = 2 });
            throw new InvalidOperationException("Guardian retired a transition that was never delivered.");
        }
        catch (InvalidDataException) { }
        var replayed = journal.Read(zero);
        TestAssert.Assert(replayed.Source == committed.Source && replayed.Items.Count == 2,
            "A process restart lost the unacknowledged failure or forgot its recovery.");
        var receiptCursor = await GuardianEventCollector.CommitAsync(core, replayed, zero, default);
        TestAssert.Assert(receiptCursor.Sequence == 2 && journal.Read(receiptCursor).Items.Count == 0 &&
            (await core.ListEventsAsync(10, null, null, null, null, default)).Items.Count == 2 &&
            (await core.ListAlertsAsync(10, null, null, null, default)).Items.Single() is
                { OccurrenceCount: 1, Status: OperationalAlertStatus.Resolved }, "Lost acknowledgement replay changed the projection.");
        try
        {
            journal.Read(receiptCursor with { Sequence = 3 });
            throw new InvalidOperationException("Guardian retired an unrecorded event.");
        }
        catch (InvalidDataException) { }
        try
        {
            await GuardianEventCollector.CommitAsync(core, new(receiptCursor.Source, 2,
                [new(4, resourceId, DateTimeOffset.UtcNow, false)]), receiptCursor, default);
            throw new InvalidOperationException("Guardian collector skipped a sequence.");
        }
        catch (InvalidDataException) { }
        for (var i = 0; i < 66; i++) journal.Observe(resourceId, i % 2 == 1);
        var page = journal.Read(receiptCursor);
        TestAssert.Assert(page.Items.Count == 64 && page.Items[^1].Sequence == 66, "Guardian did not bound its first page.");
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
            { DataSource = Path.Combine(root, "workload-events.db"), Pooling = false,
                Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadWrite }.ToString()))
        {
            db.Open();
            using var query = db.CreateCommand();
            long Value(string sql)
            {
                query.CommandText = sql;
                return (long)query.ExecuteScalar()!;
            }
            void Change(string sql)
            {
                query.CommandText = sql;
                query.ExecuteNonQuery();
            }
            async Task RejectAsync()
            {
                var candidate = new GuardianEventJournal(root);
                try
                {
                    await candidate.TakeOverAsync(default);
                    throw new InvalidOperationException("Inconsistent pending events allowed observer takeover.");
                }
                catch (InvalidDataException) { }
                TestAssert.Assert(Value("SELECT generation FROM observer") == 2 &&
                    Value("SELECT acknowledged FROM source") == 2 && Value("SELECT delivered FROM source") == 66,
                    "Failed takeover changed the observer or cursor.");
            }
            Change("CREATE TABLE saved AS SELECT * FROM outbound; DELETE FROM outbound WHERE seq=67");
            await RejectAsync(); // Missing row beyond the first page.
            Change("INSERT INTO outbound SELECT * FROM saved WHERE seq=67; UPDATE outbound SET recovered=0 WHERE seq=68");
            await RejectAsync(); // Latest signal disagrees with the persisted healthy state.
            Change("UPDATE outbound SET recovered=1 WHERE seq=68; DELETE FROM outbound WHERE seq=4");
            try
            {
                journal.Read(new(page.Source, 66));
                throw new InvalidOperationException("Acknowledged a page with missing rows.");
            }
            catch (InvalidDataException) { }
            TestAssert.Assert(Value("SELECT COUNT(*) FROM outbound") == 65 && Value("SELECT acknowledged FROM source") == 2,
                "A rejected acknowledgement removed pending rows.");
            Change("INSERT INTO outbound SELECT * FROM saved WHERE seq=4; DROP TABLE saved");
            var replacement = new GuardianEventJournal(root);
            await replacement.TakeOverAsync(default);
            TestAssert.Assert(Value("SELECT generation FROM observer WHERE previous<>executor") == 3 &&
                replacement.Read(zero).Items.SequenceEqual(page.Items), "Observer did not retain the original delivered page.");
            journal = replacement;
        }
        Console.WriteLine("PASS event observer fencing, rejected tail gap, inconsistent health and incomplete acknowledgement, then exact page replay.");
        var tail = journal.Read(new(page.Source, 66));
        TestAssert.Assert(tail.Items.Count == 2 && tail.Items[0].Sequence == 67 && tail.Items[1].Sequence == 68,
            "Guardian lost the unacknowledged tail of a multi-page outage.");
        Console.WriteLine("PASS durable Guardian outbox, pagination, acknowledged cursor, restart, duplicate replay, gap refusal and verified recovery.");

        await DockerCommitChecksAsync(root, new EventAlertStore(new TestHostEnvironment(root),
            new EventAlertsOptions { DatabasePath = "docker-commit.db" }, sanitizer, standby: true));

        await VerifyGuardianHandoffAsync();

        async Task VerifyGuardianHandoffAsync()
        {
            var options = new EventAlertsOptions { DatabasePath = "guardian-handoff.db" };
            var active = new EventAlertStore(new TestHostEnvironment(root), options, sanitizer);
            var standby = new EventAlertStore(new TestHostEnvironment(root), options, sanitizer, standby: true);
            var core = new GuardianAvailabilityState(active);
            var watch = new GuardianAvailabilityState(standby);
            async Task Confirm(GuardianAvailabilityState owner, bool healthy)
            {
                for (var i = 0; i < (healthy ? 2 : 3); i++) await owner.ObserveAsync(resourceId, healthy, default);
            }
            async Task<int> Count() => (await active.ListEventsAsync(10, null, null, null, null, default)).Items.Count;
            await Confirm(core, true);
            await Confirm(watch, false);
            TestAssert.Assert(await Count() == 1, "Standby missed the first Guardian outage.");
            await Confirm(core, true);
            TestAssert.Assert(await Count() == 2, "Core suppressed recovery after the standby reported an outage.");
            await Confirm(watch, false);
            await Confirm(watch, false);
            TestAssert.Assert(await Count() == 3, "Standby suppressed or duplicated a new Guardian outage after Core recovery.");
            await Confirm(core, true);
            await Confirm(new GuardianAvailabilityState(standby), true);
            TestAssert.Assert(await Count() == 4 && (await active.ListAlertsAsync(10, null, null, null, default)).Items
                .All(item => item.Status == OperationalAlertStatus.Resolved), "Guardian standby restart duplicated a transition.");
            Console.WriteLine("PASS Guardian Core and standby alternate two outages and two recoveries, no duplicates after restart.");
        }

        var heartbeatOptions = new EventAlertsOptions { DatabasePath = "guardian-heartbeat.db" };
        EventAlertStore HeartbeatStore() => new(new TestHostEnvironment(root), heartbeatOptions, sanitizer);
        var heartbeatStore = HeartbeatStore();
        var monitor = new GuardianAvailabilityState(heartbeatStore);
        async Task Samples(params bool[] samples)
        {
            foreach (var sample in samples) await monitor.ObserveAsync(resourceId, sample, default);
        }
        await Samples(false, false, false, true, true, false, false, true, false, false);
        TestAssert.Assert((await heartbeatStore.ListEventsAsync(10, null, null, null, null, default)).Items.Count == 0,
            "Unconfirmed installation or brief IPC disruption created an incident.");
        await Samples(false, false);
        heartbeatStore = HeartbeatStore();
        monitor = new GuardianAvailabilityState(heartbeatStore);
        await Samples(false, false, false, true);
        TestAssert.Assert((await heartbeatStore.ListAlertsAsync(10, null, null, null, default)).Items.Single() is
            { OccurrenceCount: 1, Status: OperationalAlertStatus.Open }, "Outage duplicated or cleared after restart.");
        await Samples(true, true);
        TestAssert.Assert((await heartbeatStore.ListAlertsAsync(10, null, null, null, default)).Items.Single() is
            { OccurrenceCount: 1, Status: OperationalAlertStatus.Resolved } &&
            (await heartbeatStore.ListEventsAsync(10, null, null, null, null, default)).Items.Count == 2,
            "Two confirmed heartbeats did not resolve exactly one Agent outage.");
        Console.WriteLine("PASS Guardian availability baseline, transient IPC failures, restart during outage and stable recovery.");

        Directory.CreateDirectory(Path.Combine(root, "data", "module-management"));
        var dockerOptions = new EventAlertsOptions { DatabasePath = "guardian-heartbeat.db", DockerSampleSeconds = 5 };
        DockerAvailabilityMonitor DockerMonitor(IPrivilegedOperationTransport? transport = null) => new(HeartbeatStore(), dockerOptions,
            new() { InstanceId = resourceId.ToString() }, transport ?? new CapturingPrivilegedTransport(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<DockerAvailabilityMonitor>.Instance, ApiObserver(), new TestHostEnvironment(root));
        await VerifyWindowsDockerAsync();
        async Task VerifyWindowsDockerAsync()
        {
            if (OperatingSystem.IsWindows())
            {
                TestAssert.Assert(RelaxKonOS.Server.WindowsServiceProcess.Interpret(16, 1, 0) == 0 &&
                    RelaxKonOS.Server.WindowsServiceProcess.Interpret(16, 4, 42) == 42 &&
                    RelaxKonOS.Server.WindowsServiceProcess.Interpret(16, 4, 0) == null &&
                    RelaxKonOS.Server.WindowsServiceProcess.Interpret(16, 1, 42) == null &&
                    RelaxKonOS.Server.WindowsServiceProcess.Interpret(16, 3, 0) == null &&
                    RelaxKonOS.Server.WindowsServiceProcess.Interpret(32, 1, 0) == null &&
                    RelaxKonOS.Server.WindowsServiceProcess.OwnProcessPid("missing-" + Guid.NewGuid().ToString("N")) == null,
                    "Missing, shared or transitioning SCM service reported a confirmed state.");
                Console.WriteLine("PASS Windows SCM missing-service query and stopped, running, pending, shared and inconsistent status classification.");
            }
            var settings = new EventAlertsOptions { DatabasePath = "docker-scm.db", DockerServiceProbeEnabled = true,
                DockerStoppedSamples = 4 };
            TestAssert.Assert(settings.HasDockerProbes && !settings.DockerApiProbeEnabled, "SCM-only standby skipped.");
            EventAlertStore Open() => new(new TestHostEnvironment(root), settings, sanitizer);
            DockerAvailabilityMonitor Create() => new(Open(), settings, new() { InstanceId = resourceId.ToString() },
                null, Microsoft.Extensions.Logging.Abstractions.NullLogger<DockerAvailabilityMonitor>.Instance,
                ApiObserver(), new TestHostEnvironment(root));
            var down = new DockerAvailabilityMonitor.WindowsSample(Running: null);
            var up = new DockerAvailabilityMonitor.WindowsSample(new(null, null, 500, 900));
            var next = new DockerAvailabilityMonitor.WindowsSample(new(null, null, 500, 901));
            async Task Feed(DockerAvailabilityMonitor host, params DockerAvailabilityMonitor.WindowsSample?[] values)
            {
                foreach (var sample in values)
                    await host.ObserveWindowsAsync(resourceId, sample, () => sample, default);
            }
            async Task<int> Count() => (await Open().ListEventsAsync(10, null, null, null, null, default)).Items.Count;
            using (var core = Create())
            {
                await Feed(core, down, down, down, down, up, next, down, down, down, down);
                TestAssert.Assert(await Count() == 0, "An unproven Windows Engine established a heartbeat.");
                await Feed(core, up, up);
            }
            using (var standby = Create())
            {
                await Feed(standby, down, down, down, null, down, down, down);
                TestAssert.Assert(await Count() == 0, "Unknown SCM evidence did not interrupt stopped samples.");
                await standby.ObserveWindowsAsync(resourceId, down, () => next, default);
                await Feed(standby, down, down, down);
                TestAssert.Assert(await Count() == 0, "Reactivation before SQLite commit leaked an outage.");
                await Feed(standby, down, down);
                TestAssert.Assert(await Count() == 1, "Standby missed the confirmed stop.");
            }
            using var restarted = Create();
            await Feed(restarted, down, down, down, down, up, next);
            await restarted.ObserveWindowsAsync(resourceId, next, () => null, default);
            TestAssert.Assert(await Count() == 1, "Unverified service or reused PID resolved the outage.");
            await Feed(restarted, next, next, next);
            TestAssert.Assert(await Count() == 2 && (await Open().ListAlertsAsync(10, null, null, null, default)).Items.Single()
                is { OccurrenceCount: 1, Status: OperationalAlertStatus.Resolved },
                "Restart did not resolve exactly one Windows Docker incident.");
            Console.WriteLine("PASS Windows Docker simulated SCM samples, durable Core/standby/Core handoff, stale commit refusal and one recovery.");
        }

        var activeSample = new DockerServiceSample(DockerServiceState.Running, new string('a', 64), 100, 0, 0, 90);
        var stoppedSample = activeSample with { State = DockerServiceState.Inactive, ActiveExit = 120, InactiveEnter = 130 };
        var validReply = new PrivilegedOperationResult(true, DockerAvailability: activeSample);
        foreach (var invalid in new[]
        {
            validReply with { Version = "old" }, validReply with { ExitCode = 1 }, validReply with { Error = "failure" },
            validReply with { OutputBase64 = "AA==" }, validReply with { ProblemCode = PrivilegedProblemCode.AccessDenied },
            validReply with { DockerAvailability = activeSample with { ActiveEnter = 0 } },
            validReply with { DockerAvailability = activeSample with { Scope = new string('A', 64) } },
            validReply with { DockerAvailability = activeSample with { InactiveExit = -1 } },
            validReply with { DockerAvailability = activeSample with { State = (DockerServiceState)999 } }
        })
        {
            using var rejecting = DockerMonitor(new SystemAuthenticationTransport(invalid));
            TestAssert.Assert(await rejecting.SampleAsync(default) == null, "Ambiguous Docker Helper reply accepted");
        }
        var blocked = new BusyDockerHelper(activeSample);
        using (var bounded = DockerMonitor(blocked))
        {
            TestAssert.Assert(await bounded.SampleAsync(default).WaitAsync(TimeSpan.FromSeconds(5)) == null,
                "Stalled Docker service read returned a sample");
            blocked.Release.SetResult();
            TestAssert.Assert(await bounded.SampleAsync(default) == activeSample && blocked.Calls == 2,
                "Stalled Docker service read retained the sampling gate");
        }
        Console.WriteLine("PASS Docker service sampling rejects nine ambiguous replies, bounds a stalled read and releases the gate.");
        if (OperatingSystem.IsLinux()) await DockerSampleSocketChecks.RunAsync(DockerMonitor, activeSample);
        var stopped = new SystemAuthenticationTransport(new(true, DockerAvailability: stoppedSample));
        TestAssert.Assert(await DockerMonitor(stopped).SampleAsync(default) == stoppedSample &&
            stopped.LastRequest == new PrivilegedOperationRequest(PrivilegedOperationKind.DockerEngineAvailability) &&
            await DockerMonitor(new SystemAuthenticationTransport(new(false, DockerAvailability: activeSample))).SampleAsync(default) == null &&
            await DockerMonitor().SampleAsync(default) == null,
            "Only a successful, explicit passive observation can prove engine availability.");
        var busy = new BusyDockerHelper(activeSample);
        using (var sampling = DockerMonitor(busy))
        using (var cancel = new CancellationTokenSource())
        {
            var firstSample = sampling.SampleAsync(default);
            var queued = sampling.SampleAsync(cancel.Token);
            var generationCurrent = true;
            var staleWaiter = sampling.SampleAsync(default, (check, token) =>
                generationCurrent ? check(token) : Task.CompletedTask);
            generationCurrent = false;
            var otherSamples = Enumerable.Range(0, 6).Select(_ => sampling.SampleAsync(default)).ToArray();
            cancel.Cancel();
            busy.Release.SetResult();
            try { await queued; throw new InvalidOperationException("Cancelled confirmation reached Helper."); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            var samples = await Task.WhenAll(otherSamples.Append(firstSample)).WaitAsync(TimeSpan.FromSeconds(3));
            TestAssert.Assert(await staleWaiter == null && samples.All(item => item == activeSample) && busy.Calls == 7,
                "Competing Engine probes lost their service confirmations.");
            Console.WriteLine("PASS six Docker confirmations and passive sample serialized, cancelled and stale waiters skipped.");
        }
        using (var deadline = new CancellationTokenSource())
        {
            // The transport may finish successfully just as the offline sample budget expires.
            var delayedHelper = new BusyDockerHelper(activeSample, deadline.Cancel);
            using var sampling = DockerMonitor(delayedHelper);
            var delayedSample = sampling.SampleAsync(deadline.Token);
            delayedHelper.Release.SetResult();
            try
            {
                await delayedSample.WaitAsync(TimeSpan.FromSeconds(3));
                throw new InvalidOperationException("Expired Docker Helper sample escaped into service monitoring.");
            }
            catch (OperationCanceledException ex) when (ex.CancellationToken == deadline.Token) { }
            TestAssert.Assert(await sampling.SampleAsync(default).WaitAsync(TimeSpan.FromSeconds(3)) == activeSample &&
                delayedHelper.Calls == 2, "Expired sample blocked the next Docker observation.");
            Console.WriteLine("PASS Docker Helper success past cancellation discarded, next sample accepted.");
        }
        var docker = DockerMonitor();
        async Task<double> DockerSamples(params bool?[] values)
        {
            var delay = TimeSpan.Zero;
            foreach (var value in values) delay = await docker.ObserveAsync(resourceId,
                value is true ? activeSample : value is false ? stoppedSample : null, default);
            return delay.TotalSeconds;
        }
        async Task<int> DockerEvents() => (await HeartbeatStore().ListEventsAsync(10, null,
            "docker.engine_unavailable", null, null, default)).Items.Count;
        // Same instance as the Agent above. Its healthy checkpoint must not enable Docker incidents.
        await DockerSamples(false, false, false);
        activeSample = Restart(activeSample, 100);
        stoppedSample = activeSample with { State = DockerServiceState.Inactive, ActiveExit = 520, InactiveEnter = 530 };
        await DockerSamples(true, true, false, false, null, false, false);
        TestAssert.Assert(await DockerEvents() == 0, "An unverified or interrupted sample caused a Docker outage.");
        TestAssert.Assert(await DockerSamples(false) == 10 && await DockerSamples(false) == 20 &&
            await DockerSamples(null, null, null, null, null) == 300 && await DockerSamples(true) == 5,
            "Docker retries did not back off, cap or reset.");
        docker = DockerMonitor();
        await DockerSamples(false, false, false);
        activeSample = Restart(activeSample, 100);
        await DockerSamples(true, null, true);
        TestAssert.Assert(await DockerEvents() == 1, "Docker outage duplicated or cleared before stable recovery.");
        await DockerSamples(true, true);
        var incident = (await HeartbeatStore().ListAlertsAsync(10, null, null, null, default)).Items
            .Single(row => row.Type == "docker.engine_unavailable");
        TestAssert.Assert(await DockerEvents() == 2 && incident is { OccurrenceCount: 1, Status: OperationalAlertStatus.Resolved },
            "Stable Docker recovery was not recorded exactly once.");
        docker = DockerMonitor();
        stoppedSample = activeSample with { State = DockerServiceState.Inactive, ActiveExit = 920, InactiveEnter = 930 };
        await DockerSamples(false, false, false);
        TestAssert.Assert(await DockerEvents() == 3, "A new outage after Core restart was missed.");
        Console.WriteLine("PASS Docker service baseline, unknown observations, retry cap, restart and recovery.");

        static DockerServiceSample Restart(DockerServiceSample current, long stoppedUsec) => current with
        {
            ActiveExit = current.ActiveEnter + 100, InactiveEnter = current.ActiveEnter + 200,
            InactiveExit = current.ActiveEnter + 200 + stoppedUsec,
            ActiveEnter = current.ActiveEnter + 300 + stoppedUsec
        };
        activeSample = Restart(activeSample, 20_000_000);
        await DockerSamples(true, true);
        TestAssert.Assert(await DockerEvents() == 4, "A stop observed before restart was counted twice.");
        activeSample = Restart(activeSample, 14_999_999);
        docker = DockerMonitor();
        await DockerSamples(true, true);
        activeSample = Restart(activeSample, 20_000_000) with { Scope = new string('b', 64) };
        await DockerSamples(true, true);
        activeSample = Restart(activeSample, 20_000_000) with { ActiveExit = 1 };
        await DockerSamples(true, true);
        TestAssert.Assert(await DockerEvents() == 4, "Short, unrelated or stale systemd intervals raised an incident.");
        var beforeRollback = activeSample;
        activeSample = Restart(activeSample, 15_000_000);
        await DockerSamples(true);
        activeSample = Restart(activeSample, 15_000_000);
        await DockerSamples(true);
        TestAssert.Assert(await DockerEvents() == 4, "Different activations were treated as stable recovery.");
        using (var db = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
            { DataSource = Path.Combine(root, heartbeatOptions.DatabasePath), Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadWrite }.ToString()))
        {
            db.Open();
            using var trigger = db.CreateCommand();
            trigger.CommandText = "UPDATE event_source_checkpoints SET updated_at='9999' WHERE source_name='docker-heartbeat';";
            TestAssert.Assert(trigger.ExecuteNonQuery() == 1, "Missing Docker heartbeat.");
            try
            {
                await DockerSamples(true);
                throw new InvalidOperationException("The activation was consumed despite clock rollback.");
            }
            catch (InvalidDataException) { }
            trigger.CommandText = "UPDATE event_source_checkpoints SET updated_at='2000-01-01T00:00:00.0000000Z' WHERE source_name='docker-heartbeat';";
            trigger.ExecuteNonQuery();
            trigger.CommandText = """
                CREATE TRIGGER interrupt_recovery BEFORE INSERT ON operational_events
                WHEN NEW.problem_code = 'docker.engine_recovered'
                BEGIN SELECT RAISE(ABORT,'interrupt recovery'); END;
                """;
            trigger.ExecuteNonQuery();
            try
            {
                await DockerSamples(true);
                throw new InvalidOperationException("Failed recovery write was ignored.");
            }
            catch (Microsoft.Data.Sqlite.SqliteException e) when (e.SqliteErrorCode == 19) { }
            trigger.CommandText = "DROP TRIGGER interrupt_recovery;";
            trigger.ExecuteNonQuery();
        }
        TestAssert.Assert(await DockerEvents() == 4, "Partial offline interval committed.");
        // The failed projection must not fence out the last committed sample.
        await HeartbeatStore().RecordDockerAsync(resourceId, beforeRollback, TimeSpan.FromSeconds(15), default);
        Console.WriteLine("PASS Docker service watermark rolled back with interrupted recovery.");
        docker = DockerMonitor();
        await DockerSamples(true, true);
        docker = DockerMonitor();
        await DockerSamples(true, true);
        var dockerResolved = (await HeartbeatStore().ListAlertsAsync(10, null, null, null, default)).Items
            .Single(row => row.Type == "docker.engine_unavailable");
        TestAssert.Assert(await DockerEvents() == 6 && dockerResolved is { OccurrenceCount: 3, Status: OperationalAlertStatus.Resolved },
            "The latest complete systemd gap was lost or duplicated.");
        Console.WriteLine("PASS Docker activation scope, duration, atomic rollback, crash retry and restart deduplication.");

        static string[] State(char value) => ["Name:\tdockerd", $"State:\t{value} (test)"];
        static DockerServiceState? Execution(string freezer, char leader, params char[] threads) =>
            RelaxKonOS.PrivilegedHelper.DockerExecutionProbe.Classify(freezer, State(leader), threads.Select(State));
        TestAssert.Assert(Execution("running", 'R') == DockerServiceState.Running &&
            Execution("running", 'S') == DockerServiceState.Running &&
            Execution("running", 'T', 'T', 'T') == DockerServiceState.Suspended &&
            Execution("frozen", 'S') == DockerServiceState.Suspended &&
            Execution("frozen-by-parent", 'R') == DockerServiceState.Suspended &&
            Execution("running", 'T', 'T', 'S') == null && Execution("running", 'T') == null &&
            Execution("running", 't') == null && Execution("running", 'D') == null &&
            Execution("freezing", 'S') == null && Execution("thawing", 'T') == null &&
            Execution("running", 'T', Enumerable.Repeat('T', 4097).ToArray()) == null,
            "Ambiguous task states must not establish an engine outage or recovery.");
        var suspended = activeSample with { State = DockerServiceState.Suspended };
        var wireSample = JsonSerializer.SerializeToNode(suspended, RelaxKonOsJsonOptions.Default)!.AsObject();
        TestAssert.Assert(wireSample.Deserialize<DockerServiceSample>(RelaxKonOsJsonOptions.Default) == suspended &&
            wireSample.Remove("state"), "The Helper must send the explicit Docker service state.");
        foreach (var field in new[] { "missing", "running" })
        {
            if (field == "running") wireSample["running"] = true;
            try
            {
                wireSample.Deserialize<DockerServiceSample>(RelaxKonOsJsonOptions.Default);
                throw new InvalidOperationException("An incomplete or obsolete Helper observation was accepted.");
            }
            catch (JsonException) { }
        }
        async Task SampleDocker(DockerServiceSample value) => await docker.ObserveAsync(resourceId, value, default);
        await SampleDocker(suspended);
        await SampleDocker(suspended);
        await SampleDocker(suspended with { State = (DockerServiceState)0 });
        await SampleDocker(suspended);
        await SampleDocker(suspended);
        TestAssert.Assert(await DockerEvents() == 6, "Unknown engine state did not interrupt the threshold.");
        await SampleDocker(suspended);
        docker = DockerMonitor();
        await SampleDocker(suspended);
        await SampleDocker(suspended);
        await SampleDocker(suspended);
        await SampleDocker(activeSample);
        await SampleDocker(suspended with { ActiveEnter = 0 });
        await SampleDocker(activeSample);
        TestAssert.Assert(await DockerEvents() == 7, "Suspend/restart duplicated an outage or resolved without two good samples.");
        await SampleDocker(activeSample);
        TestAssert.Assert(await DockerEvents() == 8, "Resume within one systemd activation did not resolve the incident.");
        Console.WriteLine("PASS Docker group stop, unit freeze, uncertain samples, stable same-activation recovery.");

        DockerApiHealth ApiObserver() => new(HeartbeatStore(), new() { InstanceId = resourceId.ToString() },
            Microsoft.Extensions.Logging.Abstractions.NullLogger<DockerApiHealth>.Instance);
        async Task<int> ApiEvents() => (await HeartbeatStore().ListEventsAsync(10, null,
            "docker.api_timeout", null, null, default)).Items.Count;
        async Task<int> InventoryEvents() => (await HeartbeatStore().ListEventsAsync(10, null,
            "docker.inventory_timeout", null, null, default)).Items.Count;
        var health = ApiObserver();
        var apiObserver = health.EngineInfo;
        await apiObserver.ReportAsync(apiObserver.Begin(), false, static () => true);
        TestAssert.Assert(await ApiEvents() == 0, "A service heartbeat cannot establish API health.");
        await apiObserver.ReportAsync(apiObserver.Begin(), true, static () => true);
        var slow = apiObserver.Begin();
        var concurrent = apiObserver.Begin();
        var late = apiObserver.Begin();
        await apiObserver.ReportAsync(apiObserver.Begin(), true, static () => true);
        await apiObserver.ReportAsync(slow, false, static () => true);
        TestAssert.Assert(await ApiEvents() == 1, "A faster success hid a concurrent info timeout.");
        await apiObserver.ReportAsync(concurrent, true, static () => true);
        TestAssert.Assert(await ApiEvents() == 1, "An in-flight success recovered an info timeout.");
        apiObserver = ApiObserver().EngineInfo;
        await apiObserver.ReportAsync(apiObserver.Begin(), false, static () => true);
        docker = DockerMonitor();
        await SampleDocker(activeSample);
        await SampleDocker(activeSample);
        TestAssert.Assert(await ApiEvents() == 1 && await DockerEvents() == 8,
            "Overlapping requests, restart or service health changed the API timeout.");
        await apiObserver.ReportAsync(apiObserver.Begin(), true, static () => true);
        await apiObserver.ReportAsync(apiObserver.Begin(), true, static () => true);
        await health.EngineInfo.ReportAsync(late, false, static () => true);
        TestAssert.Assert(await ApiEvents() == 2 && await DockerEvents() == 8, "Expected a single API recovery.");
        Console.WriteLine("PASS Faster success cannot mask a Docker timeout, stale success cannot resolve it and late duplicate cannot reopen it.");
        var inventory = health.Inventory;
        await inventory.ReportAsync(inventory.Begin(), false, static () => true);
        TestAssert.Assert(await InventoryEvents() == 0, "Engine information established a resource list baseline.");
        await inventory.ReportAsync(inventory.Begin(), true, static () => true);
        var pending = inventory.Begin();
        var overlap = inventory.Begin();
        await inventory.ReportAsync(inventory.Begin(), true, static () => true);
        await inventory.ReportAsync(pending, false, static () => true);
        await inventory.ReportAsync(overlap, true, static () => true);
        var restarted = ApiObserver();
        await restarted.EngineInfo.ReportAsync(restarted.EngineInfo.Begin(), true, static () => true);
        await restarted.Inventory.ReportAsync(restarted.Inventory.Begin(), false, static () => true);
        TestAssert.Assert(await InventoryEvents() == 1, "Restart or engine information changed a resource list incident.");
        await restarted.Inventory.ReportAsync(restarted.Inventory.Begin(), true, static () => true);
        TestAssert.Assert(await InventoryEvents() == 2 && await ApiEvents() == 2 && await DockerEvents() == 8,
            "Resource list recovery affected another checkpoint.");
        Console.WriteLine("PASS Docker inventory timeout has an independent baseline and recovery.");
        Console.WriteLine("PASS Docker API baseline, concurrent results, persisted timeout and independent recovery.");

        var checks = 0;
        var stalledProbe = new TaskCompletionSource<bool?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool?> Probe(CancellationToken _, Func<CancellationToken, Task<bool>> __) { checks++; return stalledProbe.Task; }
        Task<DockerServiceSample?> Confirm(CancellationToken _) => Task.FromResult<DockerServiceSample?>(activeSample);
        docker = DockerMonitor();
        await DockerSamples(true, true);
        await docker.ScheduleProbe(docker.Info, activeSample, static () => true, Probe, Confirm, default);
        dockerOptions.DockerApiProbeEnabled = true;
        await DockerSamples(false);
        await docker.ScheduleProbe(docker.Info, stoppedSample, static () => true, Probe, Confirm, default);
        await DockerSamples(true);
        await docker.ScheduleProbe(docker.Info, activeSample, static () => true, Probe, Confirm, default);
        TestAssert.Assert(checks == 0, "Disabled, stopped or unconfirmed service initiated a socket read.");
        await DockerSamples(true);
        var inflight = docker.ScheduleProbe(docker.Info, activeSample, static () => true, Probe, _ => Task.FromResult<DockerServiceSample?>(
            activeSample with { ActiveEnter = 180 }), default);
        TestAssert.Assert(docker.ScheduleProbe(docker.Info, activeSample, static () => true, Probe, Confirm, default) == inflight && checks == 1,
            "A stalled Engine request spawned concurrent probes.");
        using var standby = DockerMonitor();
        await standby.ObserveAsync(resourceId, activeSample, default);
        await standby.ObserveAsync(resourceId, activeSample, default);
        var foreignReads = 0;
        Task<bool?> OtherRead(CancellationToken _, Func<CancellationToken, Task<bool>> __) { foreignReads++; return Task.FromResult<bool?>(false); }
        await standby.ScheduleProbe(standby.Info, activeSample, static () => true, OtherRead, Confirm, default);
        TestAssert.Assert(foreignReads == 0, "Core and standby started overlapping info reads.");
        await DockerSamples(true, true);
        stalledProbe.SetResult(false);
        await inflight;
        await standby.ScheduleProbe(standby.Info, activeSample, static () => true, OtherRead, Confirm, default,
            (_, _) => Task.CompletedTask);
        await standby.ScheduleProbe(standby.Info, activeSample, static () => false, OtherRead, Confirm, default);
        await standby.ScheduleProbe(standby.Info, activeSample, static () => true, OtherRead, Confirm, default,
            (check, _) => check(new CancellationToken(true)));
        TestAssert.Assert(foreignReads == 0 && await ApiEvents() == 2,
            "A stale generation, replaced service or expired ownership budget initiated an Engine request.");
        var guards = 0;
        await standby.ScheduleProbe(standby.Info, activeSample, static () => true, OtherRead, Confirm, default,
            (check, token) => ++guards == 1 ? check(token) : Task.CompletedTask);
        TestAssert.Assert(guards == 2 && foreignReads == 1 && await ApiEvents() == 2,
            "Lost ownership advanced a checkpoint or prevented the next owner from probing.");
        Console.WriteLine("PASS Docker Core and standby share probe locks and reject late observations after handoff.");
        var confirmations = 0;
        Task<DockerServiceSample?> CountConfirmation(CancellationToken token)
        {
            confirmations++;
            return Confirm(token);
        }
        await standby.ScheduleProbe(standby.Info, activeSample, static () => true, (_, _) =>
        {
            dockerOptions.DockerApiProbeEnabled = false;
            return Task.FromResult<bool?>(false);
        }, CountConfirmation, default);
        dockerOptions.DockerApiProbeEnabled = true;
        TestAssert.Assert(confirmations == 0 && await ApiEvents() == 2, "Disabled in-flight probe reached Helper or alert store.");
        Console.WriteLine("PASS disabled in-flight Docker probe skipped confirmation and checkpoint.");
        if (OperatingSystem.IsLinux())
        {
            var path = Path.Combine(root, "data", "module-management", standby.Info.File);
            void Replace(string suffix)
            {
                File.Move(path, path + suffix);
                File.WriteAllText(path, "");
            }
            await standby.ScheduleProbe(standby.Info, activeSample, static () => true, (_, _) =>
            {
                Replace(".read");
                return Task.FromResult<bool?>(false);
            }, CountConfirmation, default);
            TestAssert.Assert(confirmations == 0 && await ApiEvents() == 2, "Old source lock authorized Helper confirmation.");
            await standby.ScheduleProbe(standby.Info, activeSample, static () => true, OtherRead, token =>
            {
                Replace(".confirm");
                return CountConfirmation(token);
            }, default);
            TestAssert.Assert(confirmations == 1 && await ApiEvents() == 2, "Replaced probe lease committed a stale timeout.");
            Console.WriteLine("PASS Linux Docker source lock replaced during Engine read and Helper confirmation, no stale event.");
        }
        await docker.ScheduleProbe(docker.Info, activeSample, static () => true, (_, _) => throw new UnauthorizedAccessException(), Confirm, default);
        await docker.ScheduleProbe(docker.Info, activeSample, static () => true, (_, _) => Task.FromResult<bool?>(null), Confirm, default);
        TestAssert.Assert(await ApiEvents() == 2, "Inconclusive probes changed health.");
        await docker.ScheduleProbe(docker.Info, activeSample, static () => true, Probe, Confirm, default);
        TestAssert.Assert(await ApiEvents() == 3, "Confirmed timeout was not recorded.");
        using var shutdown = new CancellationTokenSource();
        await docker.ScheduleProbe(docker.Info, activeSample, static () => true, (_, _) => Task.FromResult<bool?>(true),
            ct => { shutdown.Cancel(); return Confirm(ct); }, shutdown.Token);
        TestAssert.Assert(await ApiEvents() == 3, "Shutdown recovered an open incident.");
        await docker.ScheduleProbe(docker.Info, activeSample, static () => true, (_, _) => Task.FromResult<bool?>(true), Confirm, default);
        TestAssert.Assert(await ApiEvents() == 4 && await InventoryEvents() == 2, "Background recovery crossed sources.");
        Console.WriteLine("PASS Docker opt-in probe, stable activation, single flight, denied read, shutdown and recovery.");

        var lists = new TaskCompletionSource<bool?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var listCalls = 0;
        Task<bool?> ReadLists(CancellationToken _, Func<CancellationToken, Task<bool>> __) { listCalls++; return lists.Task; }
        await docker.ScheduleProbe(docker.Inventory, activeSample, static () => true, ReadLists, Confirm, default);
        TestAssert.Assert(listCalls == 0, "Enabling /info enabled background inventory reads.");
        dockerOptions.DockerInventoryProbeEnabled = true;
        var blockedList = docker.ScheduleProbe(docker.Inventory, activeSample, static () => true, ReadLists, Confirm, default);
        TestAssert.Assert(docker.ScheduleProbe(docker.Inventory, activeSample, static () => true, ReadLists, Confirm, default) == blockedList &&
            listCalls == 1, "More than one inventory probe in flight.");
        var infoDuringList = docker.ScheduleProbe(docker.Info, activeSample, static () => true, (_, _) => Task.FromResult<bool?>(true), Confirm, default);
        await infoDuringList.WaitAsync(TimeSpan.FromSeconds(3));
        TestAssert.Assert(!blockedList.IsCompleted, "An info result ended a list probe.");
        lists.SetResult(false);
        await blockedList;
        TestAssert.Assert(await InventoryEvents() == 3 && await ApiEvents() == 4, "Inventory timeout crossed sources.");
        await docker.ScheduleProbe(docker.Inventory, activeSample, static () => true, (_, _) => Task.FromResult<bool?>(true),
            _ => Task.FromResult<DockerServiceSample?>(activeSample with { ActiveEnter = 180 }), default);
        await docker.ScheduleProbe(docker.Inventory, activeSample, static () => true, (_, _) => throw new UnauthorizedAccessException(), Confirm, default);
        await docker.ScheduleProbe(docker.Inventory, activeSample, static () => true, (_, _) => Task.FromResult<bool?>(null), Confirm, default);
        await docker.ScheduleProbe(docker.Inventory, activeSample, static () => true, (_, _) => Task.FromResult<bool?>(true), Confirm, shutdown.Token);
        TestAssert.Assert(await InventoryEvents() == 3, "Unconfirmed or cancelled read resolved inventory incident.");
        dockerOptions.DockerApiProbeEnabled = false;
        var beforeListsOnly = checks;
        await docker.ScheduleProbe(docker.Info, activeSample, static () => true, Probe, Confirm, default);
        await docker.ScheduleProbe(docker.Inventory, activeSample, static () => true, (_, _) => Task.FromResult<bool?>(true), Confirm, default);
        TestAssert.Assert(await InventoryEvents() == 4 && await ApiEvents() == 4 && checks == beforeListsOnly,
            "Independent inventory recovery forced engine monitoring.");
        Console.WriteLine("PASS Docker opt-in inventory, independent single flights, activation drift and isolated recovery.");

        async Task<int> NetworkEvents() => (await HeartbeatStore().ListEventsAsync(10, null,
            "docker.network_inspect_timeout", null, null, default)).Items.Count;
        var pendingNetwork = new TaskCompletionSource<bool?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var networkCalls = 0;
        Task<bool?> Inspect(CancellationToken _, Func<CancellationToken, Task<bool>> __) { networkCalls++; return pendingNetwork.Task; }
        await docker.ScheduleProbe(docker.NetworkInspect, activeSample, static () => true, Inspect, Confirm, default);
        TestAssert.Assert(networkCalls == 0, "Inventory opted into inspection.");
        dockerOptions.DockerNetworkInspectProbeEnabled = true;
        await docker.ScheduleProbe(docker.NetworkInspect, activeSample, static () => true, (_, _) => Task.FromResult<bool?>(false), Confirm, default);
        TestAssert.Assert(await NetworkEvents() == 0, "An inspection timeout without a baseline created an incident.");
        await docker.ScheduleProbe(docker.NetworkInspect, activeSample, static () => true, (_, _) => Task.FromResult<bool?>(true), Confirm, default);
        var inspecting = docker.ScheduleProbe(docker.NetworkInspect, activeSample, static () => true, Inspect, Confirm, default);
        TestAssert.Assert(docker.ScheduleProbe(docker.NetworkInspect, activeSample, static () => true, Inspect, Confirm, default) == inspecting,
            "An outstanding inspection was replaced.");
        await standby.ScheduleProbe(standby.NetworkInspect, activeSample, static () => true, Inspect, Confirm, default).WaitAsync(TimeSpan.FromSeconds(3));
        TestAssert.Assert(networkCalls == 1 && !docker.DrainAsync().IsCompleted, "Inspection lease or drain failed.");
        pendingNetwork.SetResult(false);
        await inspecting;
        await docker.ScheduleProbe(docker.NetworkInspect, activeSample, static () => true, (_, _) => Task.FromResult<bool?>(true),
            _ => Task.FromResult<DockerServiceSample?>(activeSample with { ActiveEnter = 180 }), default);
        await docker.ScheduleProbe(docker.NetworkInspect, activeSample, static () => true, (_, _) => Task.FromResult<bool?>(null), Confirm, default);
        await docker.ScheduleProbe(docker.NetworkInspect, activeSample, static () => true, (_, _) => Task.FromResult<bool?>(true), Confirm, default,
            (_, _) => Task.CompletedTask);
        TestAssert.Assert(await NetworkEvents() == 1 && await InventoryEvents() == 4 && await ApiEvents() == 4,
            "Unverified inspection changed a checkpoint.");
        await standby.ScheduleProbe(standby.NetworkInspect, activeSample, static () => true, (_, _) => Task.FromResult<bool?>(true), Confirm, default);
        TestAssert.Assert(await NetworkEvents() == 2, "New execution owner did not resolve inspection.");
        Console.WriteLine("PASS Network inspection opt-in, baseline, separate lease, generation guard and handoff.");

        TestAssert.Assert(docker.Lists.All(item => !item.Probe.Enabled), "List reads must be opt-in.");
        dockerOptions.DockerContainerListProbeEnabled = true;
        dockerOptions.DockerImageListProbeEnabled = true;
        dockerOptions.DockerNetworkListProbeEnabled = true;
        dockerOptions.DockerVolumeListProbeEnabled = true;
        var listTypes = new[] { "docker.container_list_timeout", "docker.image_list_timeout", "docker.network_list_timeout", "docker.volume_list_timeout" };
        TestAssert.Assert(docker.Lists.Select(x => x.Probe.File).Distinct().Count() == 4, "List probes share a lease.");
        foreach (var (source, _) in docker.Lists)
        {
            await docker.ScheduleProbe(source, activeSample, static () => true, (_, _) => Task.FromResult<bool?>(true), Confirm, default);
            await docker.ScheduleProbe(source, activeSample, static () => true, (_, _) => Task.FromResult<bool?>(false), Confirm, default);
        }
        for (var i = 0; i < listTypes.Length; i++)
        {
            await standby.ScheduleProbe(standby.Lists[i].Probe, activeSample, static () => true,
                (_, _) => Task.FromResult<bool?>(true), Confirm, default);
            for (var j = 0; j < listTypes.Length; j++)
                TestAssert.Assert((await HeartbeatStore().ListEventsAsync(10, null, listTypes[j], null, null, default)).Items.Count ==
                    (j <= i ? 2 : 1), "List recovery changed an unrelated incident.");
        }
        Console.WriteLine("PASS Docker list probes default off, four distinct leases and separate standby recoveries.");

        TestAssert.Assert(docker.Resources.Count == 0, "Target reads must be opt-in.");
        dockerOptions.DockerContainerInspectId = new string('e', 64);
        dockerOptions.DockerContainerStatsId = new string('e', 64);
        dockerOptions.DockerContainerLogsId = new string('e', 64);
        dockerOptions.DockerImageInspectId = "sha256:" + new string('e', 64);
        dockerOptions.DockerTargetNetworkInspectId = new string('e', 64);
        dockerOptions.DockerVolumeInspectName = "private-target-one";
        var selected = DockerMonitor();
        TestAssert.Assert(selected.Resources.Count == 6, "Not all targeted sources were registered.");
        async Task ReportTargets(DockerAvailabilityMonitor owner, bool? ok)
        {
            await owner.ObserveAsync(resourceId, activeSample, default);
            await owner.ObserveAsync(resourceId, activeSample, default);
            foreach (var (source, _) in owner.Resources)
                await owner.ScheduleProbe(source, activeSample, static () => true, (_, _) => Task.FromResult(ok), Confirm, default);
        }
        await ReportTargets(selected, false);
        await ReportTargets(selected, true);
        await ReportTargets(selected, false);
        await ReportTargets(selected, null);
        dockerOptions.DockerContainerInspectId = new string('f', 64);
        dockerOptions.DockerContainerStatsId = new string('f', 64);
        dockerOptions.DockerContainerLogsId = new string('f', 64);
        dockerOptions.DockerImageInspectId = "sha256:" + new string('f', 64);
        dockerOptions.DockerTargetNetworkInspectId = new string('f', 64);
        dockerOptions.DockerVolumeInspectName = "private-target-two";
        var changedTarget = DockerMonitor();
        await ReportTargets(changedTarget, false);
        await ReportTargets(changedTarget, true);
        foreach (var type in new[] { "docker.container_inspect_timeout", "docker.container_stats_timeout", "docker.container_logs_timeout", "docker.image_inspect_timeout", "docker.target_network_inspect_timeout", "docker.volume_inspect_timeout" })
        {
            var history = (await HeartbeatStore().ListEventsAsync(10, null, type, null, null, default)).Items;
            TestAssert.Assert(history.Count == 1 && !JsonSerializer.Serialize(history).Contains("private-target") &&
                !JsonSerializer.Serialize(history).Contains("sha256:") &&
                !JsonSerializer.Serialize(history).Contains(new string('e', 64)),
                "Another target changed an incident or exposed the configured path.");
        }
        await ReportTargets(selected, true);
        foreach (var type in new[] { "docker.container_inspect_timeout", "docker.container_stats_timeout", "docker.container_logs_timeout", "docker.image_inspect_timeout", "docker.target_network_inspect_timeout", "docker.volume_inspect_timeout" })
            TestAssert.Assert((await HeartbeatStore().ListEventsAsync(10, null, type, null, null, default)).Items.Count == 2,
                "The original target did not recover.");
        Console.WriteLine("PASS Docker target isolation, default off, separate baselines and original target recovery.");

        async Task<int> VersionEvents() => (await HeartbeatStore().ListEventsAsync(10, null,
            "docker.version_timeout", null, null, default)).Items.Count;
        var versionCalls = 0;
        var stalled = new TaskCompletionSource<bool?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool?> ReadVersion(CancellationToken _, Func<CancellationToken, Task<bool>> __) { versionCalls++; return stalled.Task; }
        await docker.ScheduleProbe(docker.Version, activeSample, static () => true, ReadVersion, Confirm, default);
        TestAssert.Assert(versionCalls == 0, "Version monitoring must be explicitly enabled.");
        dockerOptions.DockerVersionProbeEnabled = true;
        await docker.ScheduleProbe(docker.Version, activeSample, static () => true, (_, _) => Task.FromResult<bool?>(false), Confirm, default);
        TestAssert.Assert(await VersionEvents() == 0, "Timeout before version baseline.");
        await docker.ScheduleProbe(docker.Version, activeSample, static () => true, (_, _) => Task.FromResult<bool?>(true), Confirm, default);
        var pendingVersion = docker.ScheduleProbe(docker.Version, activeSample, static () => true, ReadVersion, Confirm, default);
        await standby.ScheduleProbe(standby.Version, activeSample, static () => true, ReadVersion, Confirm, default).WaitAsync(TimeSpan.FromSeconds(3));
        TestAssert.Assert(versionCalls == 1 && !docker.DrainAsync().IsCompleted, "Version lease or drain failed.");
        stalled.SetResult(false);
        await pendingVersion;
        await docker.ScheduleProbe(docker.Version, activeSample, static () => true, (_, _) => Task.FromResult<bool?>(null), Confirm, default);
        await docker.ScheduleProbe(docker.Version, activeSample, static () => true, (_, _) => Task.FromResult<bool?>(true), Confirm, default,
            (_, _) => Task.CompletedTask);
        await docker.ScheduleProbe(docker.Version, activeSample, static () => true, (_, _) => Task.FromResult<bool?>(true),
            _ => Task.FromResult<DockerServiceSample?>(activeSample with { ActiveEnter = 181 }), default);
        TestAssert.Assert(await VersionEvents() == 1 && await NetworkEvents() == 2 &&
            await InventoryEvents() == 4 && await ApiEvents() == 4, "Invalid or unrelated version recovery.");
        await standby.ScheduleProbe(standby.Version, activeSample, static () => true, (_, _) => Task.FromResult<bool?>(true), Confirm, default);
        TestAssert.Assert(await VersionEvents() == 2, "Version handoff failed.");
        Console.WriteLine("PASS Docker version opt-in, baseline, isolated timeout, lease, ownership and recovery.");

        async Task<int> PingEvents() => (await HeartbeatStore().ListEventsAsync(10, null,
            "docker.ping_timeout", null, null, default)).Items.Count;
        var pingCalls = 0;
        var pendingPing = new TaskCompletionSource<bool?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool?> ReadPing(CancellationToken _, Func<CancellationToken, Task<bool>> __) { pingCalls++; return pendingPing.Task; }
        await docker.ScheduleProbe(docker.Ping, activeSample, static () => true, ReadPing, Confirm, default);
        TestAssert.Assert(pingCalls == 0, "Ping probe enabled by default.");
        dockerOptions.DockerPingProbeEnabled = true;
        await docker.ScheduleProbe(docker.Ping, activeSample, static () => true, (_, _) => Task.FromResult<bool?>(false), Confirm, default);
        TestAssert.Assert(await PingEvents() == 0, "Ping timeout without a baseline.");
        await docker.ScheduleProbe(docker.Ping, activeSample, static () => true, (_, _) => Task.FromResult<bool?>(true), Confirm, default);
        var ping = docker.ScheduleProbe(docker.Ping, activeSample, static () => true, ReadPing, Confirm, default);
        await standby.ScheduleProbe(standby.Ping, activeSample, static () => true, ReadPing, Confirm, default).WaitAsync(TimeSpan.FromSeconds(3));
        TestAssert.Assert(pingCalls == 1 && !docker.DrainAsync().IsCompleted, "Ping not protected by lease and drain.");
        pendingPing.SetResult(false);
        await ping;
        await docker.ScheduleProbe(docker.Ping, activeSample, static () => true, (_, _) => Task.FromResult<bool?>(null), Confirm, default);
        await docker.ScheduleProbe(docker.Ping, activeSample, static () => true, (_, _) => Task.FromResult<bool?>(true), Confirm, default,
            (_, _) => Task.CompletedTask);
        await docker.ScheduleProbe(docker.Ping, activeSample, static () => true, (_, _) => Task.FromResult<bool?>(true),
            _ => Task.FromResult<DockerServiceSample?>(activeSample with { ActiveEnter = 181 }), default);
        await docker.ScheduleProbe(docker.Version, activeSample, static () => true, (_, _) => Task.FromResult<bool?>(true), Confirm, default);
        TestAssert.Assert(await PingEvents() == 1 && await VersionEvents() == 2, "Unverified or unrelated ping recovery.");
        await standby.ScheduleProbe(standby.Ping, activeSample, static () => true, (_, _) => Task.FromResult<bool?>(true), Confirm, default);
        TestAssert.Assert(await PingEvents() == 2, "Ping handoff failed.");
        Console.WriteLine("PASS Docker ping opt-in, baseline, isolated timeout, lease, ownership and recovery.");

        // Both readers survive a handoff. Each sees the same local result as
        // before, while the other reader has advanced the durable checkpoint.
        for (var i = 0; i < 2; i++)
            await docker.ScheduleProbe(docker.Version, activeSample, static () => true, (_, _) => Task.FromResult<bool?>(false), Confirm, default);
        TestAssert.Assert(await VersionEvents() == 3, "Returning observer lost the next version timeout or duplicated it.");
        for (var i = 0; i < 2; i++)
            await standby.ScheduleProbe(standby.Version, activeSample, static () => true, (_, _) => Task.FromResult<bool?>(true), Confirm, default);
        TestAssert.Assert(await VersionEvents() == 4 && await NetworkEvents() == 2 &&
            await InventoryEvents() == 4 && await ApiEvents() == 4, "Recovery after repeated handoff crossed sources.");
        Console.WriteLine("PASS Docker repeated handoff preserves the next timeout and recovery without duplicates.");

        // Move only the fixture's checkpoint. No change to the system clock.
        void ShiftCheckpoint(string source, string time)
        {
            using var db = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
                { DataSource = Path.Combine(root, heartbeatOptions.DatabasePath), Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadWrite }.ToString());
            db.Open();
            using var update = db.CreateCommand();
            update.CommandText = "UPDATE event_source_checkpoints SET updated_at=$at WHERE source_name=$source AND source_instance_id=$id";
            update.Parameters.AddWithValue("$at", time);
            update.Parameters.AddWithValue("$source", source);
            update.Parameters.AddWithValue("$id", resourceId.ToString("N"));
            TestAssert.Assert(update.ExecuteNonQuery() == 1, "Missing availability checkpoint.");
        }
        var rollback = ApiObserver().Inventory;
        foreach (var healthy in new[] { false, true })
        {
            var before = await InventoryEvents();
            ShiftCheckpoint("docker-inventory", "9999");
            await rollback.ReportAsync(rollback.Begin(), healthy, static () => true);
            TestAssert.Assert(await InventoryEvents() == before, "A backdated inventory sample changed the incident.");
            ShiftCheckpoint("docker-inventory", "2000");
            await rollback.ReportAsync(rollback.Begin(), healthy, static () => true);
            await rollback.ReportAsync(rollback.Begin(), healthy, static () => true);
            TestAssert.Assert(await InventoryEvents() == before + 1, "Inventory change lost after clock rollback.");
        }
        ShiftCheckpoint("guardian-heartbeat", "9999");
        try
        {
            await Samples(false, false, false);
            throw new InvalidOperationException("Guardian treated a backdated outage as committed.");
        }
        catch (InvalidDataException) { }
        ShiftCheckpoint("guardian-heartbeat", "2000");
        await Samples(false, false, false, true, true);
        TestAssert.Assert((await heartbeatStore.ListAlertsAsync(10, null, null, null, default)).Items
            .Single(a => a.Type == EventAlertCatalog.GuardianAgentUnavailable.Type) is
            { OccurrenceCount: 2, Status: OperationalAlertStatus.Resolved }, "Guardian outage lost after clock rollback.");
        Console.WriteLine("PASS Inventory and Guardian retry backdated transitions once after clock recovery.");

        await publisher.PublishAsync(new("deployment-failure-1", "deployment.operation_failed", resourceId, correlationId,
            "deployment.build_failed", Evidence: "token=should-not-be-visible"));
        var first = await store.ListAlertsAsync(10, null, null, null, CancellationToken.None);
        TestAssert.Assert(first.Items.Count == 1 && first.Items[0].Status == OperationalAlertStatus.Open,
            "A failure signal did not open its projected alert.");
        TestAssert.Assert(first.Items[0].Severity == EventAlertSeverity.Error, "Catalog default severity was not used.");
        var detail = await store.GetDetailAsync(first.Items[0].AlertId, CancellationToken.None) ?? throw new InvalidOperationException("Projected alert disappeared.");
        TestAssert.Assert(detail.Events[0].Evidence?.Contains("[redacted]", StringComparison.Ordinal) == true,
            "Operational event evidence bypassed the sanitizer.");

        var suppressionChecks = 0;
        try
        {
            await store.SuppressAsync(first.Items[0].AlertId, new("test-actor", first.Items[0].Version,
                () => Task.FromResult(++suppressionChecks == 1)), "cancelled maintenance", DateTimeOffset.UtcNow.AddHours(1), default);
            throw new InvalidOperationException("Revoked suppression committed.");
        }
        catch (UnauthorizedAccessException) when (suppressionChecks == 2) { }
        var unchanged = await store.GetDetailAsync(first.Items[0].AlertId, default);
        TestAssert.Assert(unchanged?.Alert == first.Items[0] && unchanged.Actions.Count == 0, "Revoked suppression left a partial action.");
        Console.WriteLine("PASS suppression revoked before commit rolled back the alert and action.");
        var acknowledged = await store.AcknowledgeAsync(first.Items[0].AlertId, new("test-actor", first.Items[0].Version, () => Task.FromResult(true)), "Investigating", CancellationToken.None);
        TestAssert.Assert(acknowledged?.Status == OperationalAlertStatus.Acknowledged && acknowledged.AcknowledgedByReference?.StartsWith("hmac:v1:", StringComparison.Ordinal) == true,
            "Acknowledgement did not retain a safe actor reference.");
        await publisher.PublishAsync(new("deployment-failure-2", "deployment.operation_failed", resourceId, correlationId,
            "deployment.build_failed"));
        var repeated = await store.GetDetailAsync(first.Items[0].AlertId, CancellationToken.None) ?? throw new InvalidOperationException("Repeated alert disappeared.");
        TestAssert.Assert(repeated.Alert.Status == OperationalAlertStatus.Acknowledged && repeated.Alert.OccurrenceCount == 2,
            "Repeated failure created a new alert or cleared acknowledgement.");

        await publisher.PublishAsync(new("deployment-recovery-1", "deployment.operation_failed", resourceId, correlationId,
            "deployment.recovered", IsRecovery: true));
        var resolved = await store.GetDetailAsync(first.Items[0].AlertId, CancellationToken.None) ?? throw new InvalidOperationException("Resolved alert disappeared.");
        TestAssert.Assert(resolved.Alert.Status == OperationalAlertStatus.Resolved && resolved.Alert.ResolutionReason == "source-recovered",
            "A recovery signal did not resolve the matching open alert.");
        var events = await store.ListEventsAsync(10, null, null, null, null, CancellationToken.None);
        TestAssert.Assert(events.Items.Count == 3, "The immutable event timeline lost a projected signal.");

        // A deployment recovery is a later operation, so it has a different operation ID but
        // must target the same application-level alert.
        var applicationId = Guid.NewGuid();
        await publisher.PublishAsync(new("deployment-application-failure", "deployment.operation_failed", applicationId, correlationId,
            "deployment.build_failed", OperationId: Guid.NewGuid()));
        var applicationAlert = (await store.ListAlertsAsync(10, null, null, null, CancellationToken.None)).Items
            .Single(item => item.RemediationTarget.ResourceId == applicationId);
        await publisher.PublishAsync(new("deployment-application-recovery", "deployment.operation_failed", applicationId, correlationId,
            "deployment.recovered", OperationId: Guid.NewGuid(), IsRecovery: true));
        var recoveredApplicationAlert = await store.GetDetailAsync(applicationAlert.AlertId, CancellationToken.None)
            ?? throw new InvalidOperationException("Application-level alert disappeared.");
        TestAssert.Assert(recoveredApplicationAlert.Alert.Status == OperationalAlertStatus.Resolved,
            "A later successful deployment did not resolve the failed application's alert.");

        // Suppression only hides a still-active condition. A verified recovery must close it
        // instead of letting the expiry task reopen a stale alert.
        var suppressedResourceId = Guid.NewGuid();
        await publisher.PublishAsync(new("suppressed-failure", "deployment.operation_failed", suppressedResourceId, correlationId,
            "deployment.build_failed"));
        var suppressedAlert = (await store.ListAlertsAsync(10, null, null, null, CancellationToken.None)).Items
            .Single(item => item.RemediationTarget.ResourceId == suppressedResourceId);
        await store.SuppressAsync(suppressedAlert.AlertId, new("test-actor", suppressedAlert.Version, () => Task.FromResult(true)), "known maintenance", DateTimeOffset.UtcNow.AddHours(1), CancellationToken.None);
        await publisher.PublishAsync(new("suppressed-recovery", "deployment.operation_failed", suppressedResourceId, correlationId,
            "deployment.recovered", IsRecovery: true));
        var recoveredSuppressedAlert = await store.GetDetailAsync(suppressedAlert.AlertId, CancellationToken.None)
            ?? throw new InvalidOperationException("Suppressed alert disappeared.");
        TestAssert.Assert(recoveredSuppressedAlert.Alert.Status == OperationalAlertStatus.Resolved
            && recoveredSuppressedAlert.Alert.ResolutionReason == "source-recovered",
            "A recovery signal did not close a suppressed alert.");

        var backupApplicationId = Guid.NewGuid();
        await publisher.PublishAsync(new("backup-definition-failed", "backup.definition_failed", backupApplicationId, Guid.NewGuid(),
            "backup-recovery.store_unavailable", OperationId: Guid.NewGuid()));
        var backupAlert = (await store.ListAlertsAsync(20, null, null, null, CancellationToken.None)).Items
            .Single(item => item.Type == "backup.definition_failed" && item.RemediationTarget.ResourceId == backupApplicationId);
        await publisher.PublishAsync(new("backup-definition-recovered", "backup.definition_failed", backupApplicationId, Guid.NewGuid(),
            "backup-recovery.recovered", OperationId: Guid.NewGuid(), IsRecovery: true));
        var recoveredBackupAlert = await store.GetDetailAsync(backupAlert.AlertId, CancellationToken.None)
            ?? throw new InvalidOperationException("Backup alert disappeared.");
        TestAssert.Assert(recoveredBackupAlert.Alert.Status == OperationalAlertStatus.Resolved,
            "A verified backup did not resolve the application backup failure alert.");
    }
}
