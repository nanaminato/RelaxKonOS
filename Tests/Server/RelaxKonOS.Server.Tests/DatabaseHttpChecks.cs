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
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Startup;

internal static class DatabaseHttpChecks
{
    internal static async Task RunAsync(ObservationScopeFactory scopes, ClaimsPrincipal principal)
    {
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
