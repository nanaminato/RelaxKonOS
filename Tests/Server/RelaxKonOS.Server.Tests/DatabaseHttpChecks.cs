using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Databases;
using RelaxKonOS.Server.Databases;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Startup;

internal static class DatabaseHttpChecks
{
    internal static async Task LiveContainersAsync(string postgres, string mysql)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        var ct = timeout.Token;
        var scope = new ObservationScope(Environment.MachineName, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), "databases", ObservationPolicy.Docker, null);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IDockerEngineService>(new DockerCliEngineService(new(), new DisabledDockerProxyResolver(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<DockerCliEngineService>.Instance));
        services.AddSingleton<IDockerEngineHostController>(sp => new DockerEngineHostController(null!,
            sp.GetRequiredService<ILogger<DockerEngineHostController>>()));
        services.AddSingleton<DockerEngineControlService>();
        services.AddScoped(DockerEndpointReader.Local);
        services.AddScoped(DatabaseContainerDiscovery.Local);
        await using var root = services.BuildServiceProvider();
        await using var serviceScope = root.CreateAsyncScope();
        var discovery = serviceScope.ServiceProvider.GetRequiredService<DatabaseContainerDiscovery>();
        using var profiles = new DatabaseProfiles(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build());
        var observer = new DatabaseObserver(new HostDatabaseObservationSource(profiles));
        foreach (var (engine, name) in new[] { (DatabaseEngineKind.PostgreSql, postgres), (DatabaseEngineKind.MySql, mysql) })
        {
            Task<bool> Active(CancellationToken token) => Task.FromResult(!token.IsCancellationRequested);
            var result = await observer.ObserveInstancesAsync(scope with { Policy = ObservationPolicy.Databases },
                engine, true, Active, ct, containers: token => discovery.ReadAsync(engine, scope, Active, token));
            var sourceId = engine == DatabaseEngineKind.PostgreSql ? "database.postgresql" : "database.mysql";
            if (result.Summary.Outcome != ObservationOutcome.Complete || result.Summary.Sources.Count != 2 ||
                !result.Summary.Sources.Select(s => s.SourceId).SequenceEqual([sourceId, sourceId + ".containers"]))
            {
                var daemon = await serviceScope.ServiceProvider.GetRequiredService<DockerEngineControlService>().ObserveAsync(ct);
                Console.WriteLine($"Daemon running {daemon?.Running}");
                throw new Exception("Docker container discovery unavailable or incomplete");
            }
            var item = result.Items.Single(row => row.DisplayName.TrimStart('/') == name);
            if (item.ServiceState != DatabaseServiceState.Running || item.Source != DatabaseInstanceSource.Container ||
                item.CredentialRef != null || item.Maintenance.Availability != ActionAvailability.Denied ||
                item.TestConnection.Availability != ActionAvailability.Denied || item.ObserveObjects.Availability != ActionAvailability.Denied)
                throw new Exception("Live container was not a read-only candidate");
            Console.WriteLine($"PASS {engine} live Windows services and Docker Desktop candidate {name}, running, no credentials, connection, catalog or maintenance rights.");
        }
    }

    internal static async Task RunAsync(ObservationScopeFactory scopes, ClaimsPrincipal principal)
    {
        var imageId = "sha256:" + new string('e', 64);
        foreach (var repository in new[] { "postgres", "mysql" })
        {
            foreach (var name in new[] { repository, "library/" + repository, "docker.io/" + repository,
                         "docker.io/library/" + repository })
            foreach (var suffix in new[] { "", ":18-alpine", "@" + imageId, ":8.4@" + imageId })
                TestAssert.Assert(DatabaseContainerDiscovery.MatchesImage(name + suffix, repository), "Official image lost");
            foreach (var suffix in new[] { ":", ":.bad", ":-bad", ":tag:bad", ":5000/other", "@invalid",
                         "@sha256:123", ":@" + imageId, ":tag@" + imageId + "x", ":" + new string('x', 129) })
                TestAssert.Assert(!DatabaseContainerDiscovery.MatchesImage(repository + suffix, repository), "Invalid SQL image accepted");
        }
        Console.WriteLine("PASS database official Docker repositories, tag and digest validation for PostgreSQL and MySQL.");
        var source = new DatabaseObservationChecks();
        var pgId = "pg/16/main";
        var mysqlId = "mysql/default";
        source.candidates.AddRange([
            new(DatabaseEngineKind.PostgreSql, DatabaseInstanceSource.NativeService, pgId, "PostgreSQL 16 main",
                "16.4", DatabaseServiceState.Running, DatabaseCredentialState.Available, DatabaseMaintenanceEvidence.Verified,
                DatabaseBackupState.Scheduled, "fp-pg-16-main"),
            new(DatabaseEngineKind.MySql, DatabaseInstanceSource.NativeService, mysqlId, "MySQL 8.0",
                "8.0.39", DatabaseServiceState.Running, DatabaseCredentialState.Available, DatabaseMaintenanceEvidence.None,
                DatabaseBackupState.None, "fp-mysql-default")
        ]);

        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ProgressTestAuthentication>("test", _ => { });
        builder.Services.AddAuthorization(options => AuthenticationServiceRegistration.AddWorkspacePolicies(options, (_, _) => true));
        builder.Services.AddSingleton(scopes);
        builder.Services.AddSingleton(new ModuleHostSupervisor(builder.Environment, builder.Configuration,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ModuleHostSupervisor>.Instance, null!));
        builder.Services.AddSingleton(new DatabaseObserver(source));
        var running = false;
        var switched = false;
        var replace = false;
        var empty = false;
        var catalogs = 0;
        var engineId = "fixture-engine";
        builder.Services.AddSingleton(new DatabaseContainerDiscovery(
            _ => Task.FromResult<DockerDaemonObservation?>(new(running, true, new string('A', 64))),
            (scope, _) => Task.FromResult<DockerReadGrant?>(new(scope, scope.SessionId!.Value, "private-endpoint", switched ? "replaced" : engineId)),
            (_, _, _) =>
            {
                catalogs++;
                switched = replace;
                if (empty) return Task.FromResult<IReadOnlyList<DockerContainerCandidate>?>([]);
                return Task.FromResult<IReadOnlyList<DockerContainerCandidate>?>([
                    new(new string('a', 64), "pg-test", "docker.io/library/postgres:18", imageId, "running"),
                    new(new string('b', 64), "mysql-test", "mysql:8", imageId, "exited"),
                    new(new string('c', 64), "unrelated", "local/mysql:8", imageId, "running"),
                    new(new string('d', 64), "registry", "mysql:5000/other", imageId, "running")
                ]);
            }));
        await using var app = builder.Build();
        app.UseAuthentication();
        app.Use((context, next) =>
        {
            if (context.User.IsInRole("observer")) context.User = principal;
            else if (context.User.IsInRole("controller"))
            {
                var identity = new ClaimsIdentity(principal.Identity!);
                identity.AddClaim(new("role", "controller"));
                context.User = new ClaimsPrincipal(identity);
            }
            return next(context);
        });
        app.UseAuthorization();
        app.MapDatabaseObservation();
        app.MapGroup("/supervised").MapDatabaseObservation(supervised: true);
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        async Task<string> Send(string route, HttpStatusCode status, string? role = "observer", object? payload = null)
        {
            using var msg = new HttpRequestMessage(payload == null ? HttpMethod.Get : HttpMethod.Post, route);
            if (role != null) msg.Headers.Add("X-Test-Role", role);
            if (payload != null) msg.Content = JsonContent.Create(payload, options: RelaxKonOsJsonOptions.Default);
            using var response = await client.SendAsync(msg);
            var body = await response.Content.ReadAsStringAsync();
            if (response.StatusCode != status || response.IsSuccessStatusCode && response.Headers.CacheControl?.NoStore != true ||
                body.Contains(pgId) || body.Contains(mysqlId))
                throw new Exception($"Unexpected database HTTP response {response.StatusCode}, expected {status}");
            return body;
        }

        var pgRoute = DatabaseObservationRoutes.Instances.Replace("{engine}", "postgresql");
        var pgTest = DatabaseObservationRoutes.TestConnection.Replace("{engine}", "postgresql");
        var pgObjects = DatabaseObservationRoutes.Objects.Replace("{engine}", "postgresql");

        await Send(pgRoute, HttpStatusCode.Unauthorized, null);
        await Send(pgRoute, HttpStatusCode.Forbidden, "guest");
        await Send(pgRoute + "?host=127.0.0.1", HttpStatusCode.BadRequest);
        await Send(DatabaseObservationRoutes.Instances.Replace("{engine}", "sqlite"), HttpStatusCode.BadRequest);
        await Send("/supervised" + pgRoute, HttpStatusCode.ServiceUnavailable);
        await Send("/supervised" + pgTest, HttpStatusCode.ServiceUnavailable, payload: new { });
        await Send("/supervised" + pgObjects, HttpStatusCode.ServiceUnavailable, payload: new { });
        if (source.DiscoveryCalls != 0) throw new Exception("Denied HTTP requests reached database provider");

        var observerList = JsonSerializer.Deserialize<Observation<DatabaseInstanceItem>>(
            await Send(pgRoute, HttpStatusCode.OK, "observer"), RelaxKonOsJsonOptions.Default)!;
        var controllerList = JsonSerializer.Deserialize<Observation<DatabaseInstanceItem>>(
            await Send(pgRoute, HttpStatusCode.OK, "controller"), RelaxKonOsJsonOptions.Default)!;
        if (observerList.Items.Single().Maintenance.Availability != ActionAvailability.Denied ||
            controllerList.Items.Single().Maintenance.Availability != ActionAvailability.RequiresConfirmation)
            throw new Exception("Database HTTP role maintenance boundary mismatch");

        if (catalogs != 0 || observerList.Summary.Outcome != ObservationOutcome.Partial)
            throw new Exception("Stopped Engine was contacted or missing source was not marked");
        if (observerList.Summary.Sources is not [{ Status: ObservationSourceStatus.Succeeded },
            { SourceId: "database.postgresql.containers", Status: ObservationSourceStatus.Failed }])
            throw new Exception("Docker failure attributed to native discovery.");
        source.NativeUnavailable = true;
        async Task CheckSources(ObservationOutcome outcome, int count, ObservationSourceStatus containerStatus)
        {
            var observed = JsonSerializer.Deserialize<Observation<DatabaseInstanceItem>>(
                await Send(pgRoute, HttpStatusCode.OK, "controller"), RelaxKonOsJsonOptions.Default)!;
            if (observed.Summary.Outcome != outcome || observed.Items.Count != count ||
                observed.Summary.Sources is not [{ SourceId: "database.postgresql", Status: ObservationSourceStatus.Failed },
                    { SourceId: "database.postgresql.containers" } container] || container.Status != containerStatus)
                throw new Exception("Container discovery masked native failure or lost independent evidence.");
        }
        await CheckSources(ObservationOutcome.Unavailable, 0, ObservationSourceStatus.Failed);
        running = true;
        empty = true;
        await CheckSources(ObservationOutcome.Partial, 0, ObservationSourceStatus.Succeeded);
        empty = false;
        await CheckSources(ObservationOutcome.Partial, 1, ObservationSourceStatus.Succeeded);
        source.NativeUnavailable = false;
        Console.WriteLine("PASS database container and native source outcomes remain independent on failure, empty and populated lists.");
        foreach (var engine in new[] { "postgresql", "mysql" })
        {
            var route = DatabaseObservationRoutes.Instances.Replace("{engine}", engine);
            var body = await Send(route, HttpStatusCode.OK, "controller");
            var list = JsonSerializer.Deserialize<Observation<DatabaseInstanceItem>>(body, RelaxKonOsJsonOptions.Default)!;
            var candidate = list.Items.Single(row => row.Source == DatabaseInstanceSource.Container);
            if (candidate.DisplayName != (engine == "mysql" ? "mysql-test" : "pg-test") || candidate.CredentialRef != null ||
                candidate.Maintenance.Availability != ActionAvailability.Denied || candidate.TestConnection.Availability != ActionAvailability.Denied ||
                candidate.ObserveObjects.Availability != ActionAvailability.Denied || body.Contains(engineId) ||
                body.Contains("private-endpoint") || body.Contains(new string('a', 64)))
                throw new Exception("Unexpected container disclosure or authority");
            await Send(DatabaseObservationRoutes.TestConnection.Replace("{engine}", engine), HttpStatusCode.Conflict,
                "controller", new TestDatabaseConnectionRequest(candidate.InstanceRef, Guid.NewGuid()));
        }
        replace = true;
        await Send(pgRoute, HttpStatusCode.Forbidden);
        replace = switched = false;
        Console.WriteLine("PASS database container candidates, stopped daemon, Engine change, credential and maintenance isolation.");

        var item = observerList.Items.Single();
        var cred = item.CredentialRef!.Value;
        await Send(pgTest, HttpStatusCode.Conflict, "observer", new TestDatabaseConnectionRequest(item.InstanceRef, Guid.NewGuid()));
        await Send(pgTest, HttpStatusCode.BadRequest, "observer", new { item.InstanceRef, CredentialRef = cred, password = "secret" });
        var conn = JsonSerializer.Deserialize<DatabaseConnectionTestResult>(
            await Send(pgTest, HttpStatusCode.OK, "observer", new TestDatabaseConnectionRequest(item.InstanceRef, cred)),
            RelaxKonOsJsonOptions.Default)!;
        if (conn.State != DatabaseConnectionState.Verified || conn.ConnectionRef == null)
            throw new Exception("Database HTTP connection test failed");

        var objects = JsonSerializer.Deserialize<DatabaseObjectObservation>(
            await Send(pgObjects, HttpStatusCode.OK, "observer",
                new ObserveDatabaseObjectsRequest(item.InstanceRef, conn.ConnectionRef, cred)),
            RelaxKonOsJsonOptions.Default)!;
        if (objects.Objects.Summary.Outcome != ObservationOutcome.Complete || objects.Objects.Items.Single().Name != "app_prod")
            throw new Exception("Database HTTP object observation failed");

        // Same-port target replacement returns 409 Conflict
        source.ActiveServerIdentity = "replaced-cluster-uuid";
        await Send(pgObjects, HttpStatusCode.Conflict, "observer",
            new ObserveDatabaseObjectsRequest(item.InstanceRef, conn.ConnectionRef, cred));

        // Backup restore trial verification (must reject source == target, non-empty target, or digest mismatch)
        var srcId = Guid.NewGuid();
        var dstId = Guid.NewGuid();
        var digest = new string('B', 64);
        var req = new BackupRestoreTrialRequest(srcId, dstId, digest, ["app_prod.orders"], ["SELECT:app_reader"]);
        var goodEvidence = new BackupRestoreTrialEvidence(true, digest,
            new HashSet<string> { "app_prod.orders" }, new HashSet<string> { "SELECT:app_reader" });
        if (!PostgreSqlBackupRestoreTrial.Verify(req, goodEvidence) ||
            PostgreSqlBackupRestoreTrial.Verify(req with { TargetInstanceId = srcId }, goodEvidence) ||
            PostgreSqlBackupRestoreTrial.Verify(req, goodEvidence with { TargetWasEmpty = false }) ||
            PostgreSqlBackupRestoreTrial.Verify(req, goodEvidence with { ActualManifestDigest = new('C', 64) }))
            throw new Exception("Backup restore trial boundary violated");

        // Verify platform-aware Linux discovery contract (Unsupported on Windows, Succeeded/Partial on Linux)
        var nativeDiscovery = await LinuxDatabaseDiscovery.DiscoverAsync(DatabaseEngineKind.MySql, default);
        if (!OperatingSystem.IsLinux() && nativeDiscovery.Status != ObservationSourceStatus.Unsupported)
            throw new Exception("Linux discovery did not return Unsupported on non-Linux");
        if (OperatingSystem.IsLinux() && nativeDiscovery.Status is not (ObservationSourceStatus.Succeeded or ObservationSourceStatus.Failed))
            throw new Exception("Linux native MySQL discovery failed unexpectedly");

        Console.WriteLine("PASS database HTTP authorization, redaction, role boundaries, target replacement, restore trial and Linux discovery.");
    }
}
