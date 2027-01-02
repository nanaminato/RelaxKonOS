using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Databases;
using RelaxKonOS.Protocol.Workspace;

internal sealed class DatabaseCapabilityChecks : HttpMessageHandler
{
    private static readonly string Ref1 = new('A', 128), Rev1 = new('B', 64), ConnRef = new('C', 128);
    private int calls;
    private string? fault;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.Headers.Authorization?.Parameter != "fixture-token") throw new Exception("Missing session");
        calls++;
        var route = request.RequestUri!.PathAndQuery;
        var reply = new HttpResponseMessage(HttpStatusCode.OK);
        if (fault != "cache") reply.Headers.CacheControl = new() { NoStore = true };
        object body;
        var pgInstances = DatabaseObservationRoutes.Instances.Replace("{engine}", "postgresql");
        var pgTest = DatabaseObservationRoutes.TestConnection.Replace("{engine}", "postgresql");
        var pgObjects = DatabaseObservationRoutes.Objects.Replace("{engine}", "postgresql");

        if (request.Method == HttpMethod.Get && route == pgInstances)
        {
            var item = new DatabaseInstanceItem(Ref1, DatabaseEngineKind.PostgreSql, DatabaseInstanceSource.NativeService,
                "PostgreSQL 16 main", "16.4", DatabaseServiceState.Running, DatabaseConnectionState.NotTested,
                DatabaseCredentialState.Available, DatabaseMaintenanceEvidence.Verified, DatabaseBackupState.Scheduled, Rev1,
                new("database.testConnection", ActionAvailability.Allowed, null),
                new("database.observeObjects", ActionAvailability.Allowed, null),
                new("database.maintenance", ActionAvailability.RequiresConfirmation, "confirm"), Guid.NewGuid());
            var sources = new List<ObservationSource> { new("database.postgresql", ObservationSourceStatus.Succeeded, []) };
            if (fault is "hint" or "foreign" or "missing" or "denied" or "escalation")
            {
                const string source = "database.postgresql.containers";
                if (fault == "denied") sources.Add(new(source, ObservationSourceStatus.Failed, [new(source, "failed", true)]));
                else if (fault != "missing") sources.Add(new(fault == "foreign" ? "database.mysql.containers" : source,
                    ObservationSourceStatus.Succeeded, []));
                item = item with
                {
                    Source = DatabaseInstanceSource.Container, CredentialRef = null,
                    CredentialState = DatabaseCredentialState.Missing, MaintenanceEvidence = DatabaseMaintenanceEvidence.None,
                    BackupState = DatabaseBackupState.None, TestConnection = new("database.testConnection", ActionAvailability.Denied, "missing"),
                    ObserveObjects = fault == "escalation" ? item.ObserveObjects : new("database.observeObjects", ActionAvailability.Denied, "missing"),
                    Maintenance = new("database.maintenance", ActionAvailability.Denied, "external")
                };
            }
            body = new Observation<DatabaseInstanceItem>(ObservationSummary.Create(DateTimeOffset.UtcNow, sources), [item]);
        }
        else if (request.Method == HttpMethod.Post && route == pgTest)
        {
            var req = await request.Content!.ReadFromJsonAsync<TestDatabaseConnectionRequest>(RelaxKonOsJsonOptions.Default, ct);
            if (req?.InstanceRef != Ref1 || req.CredentialRef == Guid.Empty) throw new Exception("Invalid test request");
            body = new DatabaseConnectionTestResult(Ref1, ConnRef, DatabaseConnectionState.Verified, "16.4", true);
        }
        else if (request.Method == HttpMethod.Post && route == pgObjects)
        {
            var req = await request.Content!.ReadFromJsonAsync<ObserveDatabaseObjectsRequest>(RelaxKonOsJsonOptions.Default, ct);
            if (req?.InstanceRef != Ref1 || req.ConnectionRef != ConnRef) throw new Exception("Invalid object request");
            body = new DatabaseObjectObservation(Ref1, ConnRef, new(
                ObservationSummary.Create(DateTimeOffset.UtcNow, [new("database.postgresql.objects", ObservationSourceStatus.Succeeded, [])]),
                [new DatabaseObjectItem(new('D', 64), "database", "app_prod", "app_owner")]));
        }
        else throw new Exception("Unexpected database route: " + route);

        reply.Content = JsonContent.Create(body, body.GetType(), options: RelaxKonOsJsonOptions.Default);
        return reply;
    }

    internal static async Task RunAsync()
    {
        var id = new AppId("relaxkonos.database");
        var permissions = new CertificateCapabilityChecks.Permission(id.Value);
        var session = DispatchProxy.Create<IAuthSession, TailscaleScopeAuthFixture>();
        var auth = (TailscaleScopeAuthFixture)(object)session;
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "db-observe.json"));
        using var handler = new DatabaseCapabilityChecks();
        using var http = new HttpClient(handler);
        using var lifetime = new CancellationTokenSource();
        IServerDatabaseObservation client = new ServerDatabaseObservationCapability(id, permissions,
            new ExternalServerConnection(memory.Capture(session)), http, lifetime.Token);

        static async Task Reject<T>(Func<Task> op) where T : Exception
        {
            try { await op(); }
            catch (T) { return; }
            throw new Exception("Expected " + typeof(T).Name);
        }

        await Reject<UnauthorizedAccessException>(() => client.ObserveAsync(DatabaseEngineKind.PostgreSql, default));
        if (handler.calls != 0) throw new Exception("Unauthorized database SDK read reached network");

        permissions.Granted.Add(AppPermissions.ServerDatabasesRead);
        handler.fault = "cache";
        await Reject<JsonException>(() => client.ObserveAsync(DatabaseEngineKind.PostgreSql, default));
        foreach (var invalid in new[] { "foreign", "missing", "denied", "escalation" })
        {
            handler.fault = invalid;
            await Reject<JsonException>(() => client.ObserveAsync(DatabaseEngineKind.PostgreSql, default));
        }
        handler.fault = "hint";
        var hints = await client.ObserveAsync(DatabaseEngineKind.PostgreSql, default);
        var hint = hints.Instances!.Items.Single();
        if (client.CanTestConnection(hints, hint)) throw new Exception("Container allowed SQL access.");
        await Reject<UnauthorizedAccessException>(() => client.TestConnectionAsync(hints, hint, Guid.NewGuid(), default));
        Console.WriteLine("PASS database SDK requires successful matching container source and rejects elevated hints.");
        handler.fault = null;

        var ws = await client.ObserveAsync(DatabaseEngineKind.PostgreSql, default);
        var item = ws.Instances!.Items.Single();
        var cred = item.CredentialRef!.Value;
        await Reject<UnauthorizedAccessException>(() => client.TestConnectionAsync(ws, item, Guid.NewGuid(), default));
        if (!client.CanTestConnection(ws, item) || client.CanTestConnection(ws, item with { }))
            throw new Exception("Forged database instance accepted");

        var conn = await client.TestConnectionAsync(ws, item, cred, default);
        await Reject<UnauthorizedAccessException>(() => client.ObserveObjectsAsync(ws, item, conn with { }, cred, null, default));
        var objects = await client.ObserveObjectsAsync(ws, item, conn, cred, null, default);
        if (objects.Objects.Items.Single().Name != "app_prod") throw new Exception("Missing observed database object");

        // Role change invalidates workspace and active connection
        auth.Role = DeviceRole.Observer;
        if (client.IsCurrent(ws)) throw new Exception("Database workspace survived role change");
        await Reject<UnauthorizedAccessException>(() => client.ObserveObjectsAsync(ws, item, conn, cred, null, default));

        lifetime.Cancel();
        Console.WriteLine("PASS database SDK scoping, cache rejection, forged instance rejection and connection invalidation.");
    }
}
