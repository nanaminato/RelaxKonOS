using System.Net;
using System.Net.Http.Json;
using RelaxKonOS.Client.Services.Databases;
using RelaxKonOS.Client.Services.Installation;
using RelaxKonOS.Protocol.Common;
using System.Reflection;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Databases;
using RelaxKonOS.Protocol.Installations;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Workspace;

internal static class DatabaseScopeChecks
{
    public static async Task RunAsync()
    {
        var id = new AppId("relaxkonos.database");
        var permissions = new CertificateCapabilityChecks.Permission(id.Value);
        var session = DispatchProxy.Create<IAuthSession, TailscaleScopeAuthFixture>();
        var auth = (TailscaleScopeAuthFixture)(object)session;
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "database-sdk-memory.json"));
        await VerifyDispatchAsync(id, memory);
        var transport = new Transport();
        var broker = new Broker();
        using var lifetime = new CancellationTokenSource();
        var scoped = new ServerDatabaseCapability(id, permissions, new ExternalServerConnection(memory.Capture(session)),
            () => transport, lifetime.Token, () => transport, () => transport, broker);
        IDatabaseInstallationOperations installation = scoped;
        object options = new { };
        IServerMySql mysql = scoped;
        var request = new PostgreSqlCredentialRequest(Guid.NewGuid(), Guid.NewGuid(), "test-only");
        await RejectAsync<UnauthorizedAccessException>(() => scoped.ReadAsync(default));
        await RejectAsync<UnauthorizedAccessException>(() => mysql.ReadAsync(default));

        permissions.Granted.Add(AppPermissions.ServerDatabasesRead);
        await scoped.ReadAsync(default, request.InstanceId);
        await mysql.ReadAsync(default);
        await RejectAsync<UnauthorizedAccessException>(() => scoped.StageCredentialAsync(request, default));
        await RejectAsync<UnauthorizedAccessException>(() => mysql.StageCredentialAsync(request, default));
        permissions.Granted.Add(AppPermissions.ServerDatabasesManage);
        auth.Role = DeviceRole.Observer;
        await RejectAsync<UnauthorizedAccessException>(() => scoped.StageCredentialAsync(request, default));
        await RejectAsync<UnauthorizedAccessException>(() => mysql.StageCredentialAsync(request, default));
        await RejectAsync<UnauthorizedAccessException>(() => installation.StartAsync(
            InstallationServiceId.MySql, InstallationOperationKind.Configure, options, "observer-key", default));
        await RejectAsync<UnauthorizedAccessException>(() => installation.RequestAuthorizationAsync(InstallationServiceId.MySqlAccounts));
        auth.Role = DeviceRole.Controller;
        await RejectAsync<UnauthorizedAccessException>(() => installation.RequestAuthorizationAsync(InstallationServiceId.Nginx));
        if (!await installation.RequestAuthorizationAsync(InstallationServiceId.MySqlAccounts)
            || broker.LastGrant != (HostElevationCapability.DatabaseAccountsManage, "mysqlaccounts") || broker.RequestCount != 1)
            throw new InvalidOperationException("The database authorization request escaped the selected installation service.");
        await RejectAsync<UnauthorizedAccessException>(() => installation.StartAsync(
            InstallationServiceId.Nginx, InstallationOperationKind.Configure, options, "foreign-key", default));
        var foreign = Guid.NewGuid();
        transport.ForeignOperation = foreign;
        if (await installation.GetAsync(foreign, default) is not null)
            throw new InvalidOperationException("Foreign installation details escaped the database capability.");
        await RejectAsync<UnauthorizedAccessException>(() => installation.CancelAsync(foreign, default));
        var operation = await installation.StartAsync(InstallationServiceId.MySql, InstallationOperationKind.Configure,
            options, "original-key", default);
        if (operation is null || transport.SubmissionKey != "original-key"
            || await installation.CancelAsync(operation.OperationId, default) is null || transport.Cancels != 1)
            throw new InvalidOperationException("Database installation did not preserve submission and cancellation scope.");
        transport.Override = operation with { Service = InstallationServiceId.Nginx };
        await RejectAsync<InstallationApiException>(() => installation.StartAsync(InstallationServiceId.MySql,
            InstallationOperationKind.Configure, options, "wrong-service", default));
        await RejectAsync<InstallationApiException>(() => installation.GetActiveAsync(InstallationServiceId.MySql, default));
        transport.Override = operation with { Kind = InstallationOperationKind.Repair };
        await RejectAsync<InstallationApiException>(() => installation.StartAsync(InstallationServiceId.MySql,
            InstallationOperationKind.Configure, options, "wrong-kind", default));
        transport.Override = operation with { OperationId = Guid.Empty };
        if (await installation.GetAsync(Guid.Empty, default) is not null
            || await installation.CancelAsync(Guid.Empty, default) is not null || transport.Cancels != 1)
            throw new InvalidOperationException("Empty ID allowed a read or cancellation.");
        transport.Override = operation;
        foreach (var other in new[] { operation with { Service = InstallationServiceId.PostgreSql },
                     operation with { Kind = InstallationOperationKind.Install }, operation with { OperationId = Guid.NewGuid() } })
        {
            transport.CancelResult = other;
            await RejectAsync<InstallationApiException>(() => installation.CancelAsync(operation.OperationId, default));
        }
        transport.CancelResult = null;
        transport.Override = null;
        Console.WriteLine("PASS database capability rejects empty IDs and mismatched start, active and cancellation receipts");
        await scoped.StageCredentialAsync(request, default);
        await RejectAsync<InstallationApiException>(() => mysql.StageCredentialAsync(request, default));
        if (transport.MySqlStages != 1 || transport.MySqlReads != 1)
            throw new InvalidOperationException("MySQL scope did not preserve the credential authorization response.");
        if (transport.Instance != request.InstanceId || transport.Staged != 1)
            throw new InvalidOperationException("PostgreSQL scope dispatched an unauthorized write or changed the selected instance.");

        broker.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        broker.Pending.SetException(new RelaxKonOsAuthException(new(
            "https://relaxkonos.app/problems/elevation-password-invalid", "Invalid credentials", 403, null, null)));
        try
        {
            await installation.RequestAuthorizationAsync(InstallationServiceId.MySqlAccounts);
            throw new InvalidOperationException("A rejected database grant unexpectedly succeeded.");
        }
        catch (InstallationAuthorizationException error) when (error.ProblemCode == "elevation-password-invalid") { }

        var pending = scoped.MaintenancePlanAsync(default);
        broker.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var pendingGrant = installation.RequestAuthorizationAsync(InstallationServiceId.PostgreSqlMaintenance);
        auth.ServiceId = "https://replacement.invalid";
        auth.NotifyStateChanged();
        if (!transport.PendingToken.IsCancellationRequested)
            throw new InvalidOperationException("The previous PostgreSQL request token was not cancelled.");
        transport.Pending.SetResult(null!);
        if (!broker.PendingToken.IsCancellationRequested)
            throw new InvalidOperationException("The previous server authorization was not cancelled.");
        broker.Pending.SetResult(true);
        await RejectAsync<OperationCanceledException>(() => pendingGrant);
        await RejectAsync<OperationCanceledException>(() => pending);
        await RejectAsync<InvalidOperationException>(() => scoped.ReadAsync(default));
        await RejectAsync<InvalidOperationException>(() => mysql.ReadAsync(default));
        Console.WriteLine("Database scoped reads, controller-gated credential staging, installation isolation, and host switching passed.");
    }

    private static async Task RejectAsync<T>(Func<Task> operation) where T : Exception
    {
        try { await operation(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private sealed class Broker : IHostElevationBroker
    {
        public (HostElevationCapability, string) LastGrant { get; private set; }
        public int RequestCount { get; private set; }
        public CancellationToken PendingToken { get; private set; }
        public TaskCompletionSource<bool>? Pending { get; set; }

        public Task<bool> RequestGrantAsync(HostElevationCapability capability, string target,
            CancellationToken cancellationToken = default)
        {
            LastGrant = (capability, target);
            RequestCount++;
            PendingToken = cancellationToken;
            return Pending?.Task ?? Task.FromResult(true);
        }

        public Task<T> ExecuteAsync<T>(HostElevationCapability capability, string target, Func<Task<T>> operation,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private static async Task VerifyDispatchAsync(AppId app, UsageMemoryStore memory)
    {
        var auth = WorkspaceRecoveryChecks.Login();
        var login = (WorkspaceLoginFixture)(object)auth;
        var permissions = new CertificateCapabilityChecks.Permission(app.Value);
        permissions.Granted.UnionWith([AppPermissions.ServerDatabasesRead, AppPermissions.ServerDatabasesManage]);
        var handler = new DatabaseHttp();
        using var databaseHttp = new HttpClient(handler, disposeHandler: false);
        using var installationHttp = new HttpClient(new AuthenticatedHttpHandler(auth) { InnerHandler = handler });
        var capability = new ServerDatabaseCapability(app, permissions, new ExternalServerConnection(memory.Capture(auth)),
            () => new PostgreSqlClient(databaseHttp, auth), default, () => new MySqlClient(databaseHttp, auth),
            () => new InstallationClient(installationHttp, auth), null);
        var request = new PostgreSqlCredentialRequest(Guid.NewGuid(), Guid.NewGuid(), "fixture");
        var mysql = (IServerMySql)capability;
        foreach (var stage in new Func<Task>[] { () => capability.StageCredentialAsync(request, default),
            () => mysql.StageCredentialAsync(request, default) })
        {
            var before = handler.Calls;
            login.OnToken = () => permissions.Revision++;
            await RejectAsync<UnauthorizedAccessException>(stage);
            if (handler.Calls != before) throw new InvalidOperationException("Revoked staging dispatched.");
            handler.Response = () => new(HttpStatusCode.OK) { Content = JsonContent.Create(new PostgreSqlCredentialReference(request.Reference)) };
            await RejectAsync<InstallationApiException>(stage);
            handler.Response = () => Receipt(Guid.NewGuid());
            await RejectAsync<InstallationApiException>(stage);
            handler.Response = () => new(HttpStatusCode.NoContent);
            await RejectAsync<InstallationApiException>(stage);
            foreach (var title in new[] { "forbidden", "elevation-required" })
            {
                handler.Response = () => new(HttpStatusCode.Forbidden) { Content = JsonContent.Create(new { title }) };
                try { await stage(); throw new Exception("Denied staging succeeded."); }
                catch (InstallationApiException error) when (error.Status == HttpStatusCode.Forbidden &&
                    error.ProblemCode == (title == "forbidden" ? "database.credential_unavailable" : title)) { }
            }
            handler.Response = () => Receipt(request.Reference);
            await stage();
        }
        var old = new PostgreSqlClient(databaseHttp, auth);
        login.OnToken = () => login.Address = "http://other.invalid";
        await RejectAsync<InvalidOperationException>(() => old.ReadAsync(default));
        login.Address = "http://fixture.invalid";
        Console.WriteLine("PASS PostgreSQL and MySQL grant revision, credential reference, no-store, explicit elevation and endpoint change.");

        var service = InstallationServiceId.PostgreSqlMaintenance;
        Task Start() => capability.StartAsync(service, InstallationOperationKind.Configure, new { }, "test-key", default);
        var count = handler.Calls;
        login.OnToken = () => permissions.Revision++;
        await RejectAsync<UnauthorizedAccessException>(Start);
        if (handler.Calls != count) throw new Exception("Revoked database maintenance reached HTTP.");
        handler.Response = () => new(HttpStatusCode.Unauthorized) { Content = JsonContent.Create(new { }) };
        await RejectAsync<InstallationApiException>(Start);
        if (handler.Calls != count + 1) throw new Exception("Database maintenance request replayed.");
        Console.WriteLine("PASS database maintenance denied before HTTP and 401 once.");

        using var download = new HandoffDownload(() => login.Role = DeviceRole.Observer);
        var packages = new InstallationClient(installationHttp, auth, download);
        Task Fetch() => packages.DownloadAndUploadPackageAsync(InstallationServiceId.MySql,
            "https://fixture.invalid/package", "fixture.zip", default);
        login.Role = DeviceRole.Observer;
        await RejectAsync<InstallationApiException>(Fetch);
        if (download.Calls != 0) throw new Exception("Observer started a package download.");
        foreach (var redirect in new[] { true, false })
        {
            login.Role = DeviceRole.Controller;
            download.Redirect = redirect;
            var before = download.Calls;
            await RejectAsync<InstallationApiException>(Fetch);
            if (download.Calls != before + 1 || handler.Calls != count + 1)
                throw new Exception("Download continued after control handoff.");
        }
        login.Role = DeviceRole.Controller;
        using var body = new HandoffStream(() => login.Role = DeviceRole.Observer);
        download.Body = body;
        await RejectAsync<InstallationApiException>(Fetch);
        if (body.Reads != 1 || handler.Calls != count + 1)
            throw new Exception("Package body continued after control handoff.");
        Console.WriteLine("PASS package download blocked before observer request, redirect, next body read and upload on handoff.");

        static HttpResponseMessage Receipt(Guid id)
        {
            var reply = new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new PostgreSqlCredentialReference(id)) };
            reply.Headers.CacheControl = new() { NoStore = true };
            return reply;
        }
    }

    private sealed class HandoffStream(Action handoff) : MemoryStream([1, 2])
    {
        public int Reads;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            Reads++;
            handoff();
            return base.ReadAsync(buffer[..1], ct);
        }
    }

    private sealed class HandoffDownload(Action handoff) : HttpMessageHandler, IHttpClientFactory
    {
        public int Calls;
        public bool Redirect;
        public Stream? Body;
        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            if (Body is not null) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(Body) });
            handoff();
            if (!Redirect) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1]) });
            var response = new HttpResponseMessage(HttpStatusCode.Found);
            response.Headers.Location = new Uri("https://fixture.invalid/next");
            return Task.FromResult(response);
        }
    }

    private sealed class DatabaseHttp : HttpMessageHandler
    {
        public int Calls;
        public Func<HttpResponseMessage> Response = () => throw new Exception("Unexpected request.");
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            if (request.Headers.Authorization?.Parameter != "fixture-token" ||
                !request.Options.TryGetValue(RelaxKonOS.Client.Services.Diagnostics.NetworkDiagnosticsHandler.SkipRequestBodyCapture,
                    out var skip) || !skip) throw new Exception("Missing bearer or diagnostic suppression.");
            return Task.FromResult(Response());
        }
    }

    private sealed class Transport : IServerPostgreSql, IServerMySql, IInstallationOperations
    {
        public Guid ForeignOperation { get; set; }
        public string? SubmissionKey { get; private set; }
        public int Cancels { get; private set; }
        private InstallationOperationDto? _operation;
        public InstallationOperationDto? Override { get; set; }
        public InstallationOperationDto? CancelResult { get; set; }

        public Task<InstallationOperationDto?> StartAsync(InstallationServiceId service, InstallationOperationKind kind,
            object options, string key, CancellationToken cancellationToken)
        {
            SubmissionKey = key;
            _operation = Override ?? CreateOperation(Guid.NewGuid(), service);
            return Task.FromResult<InstallationOperationDto?>(_operation);
        }

        public Task<InstallationOperationDto?> GetAsync(Guid id, CancellationToken cancellationToken) =>
            Task.FromResult(id == ForeignOperation ? CreateOperation(id, InstallationServiceId.Nginx) : Override ?? _operation);

        public Task<InstallationOperationDto?> GetActiveAsync(InstallationServiceId service, CancellationToken cancellationToken) =>
            Task.FromResult(Override ?? _operation);

        public Task<InstallationOperationDto?> CancelAsync(Guid id, CancellationToken cancellationToken)
        {
            Cancels++;
            return Task.FromResult(CancelResult ?? Override ?? _operation);
        }

        private static InstallationOperationDto CreateOperation(Guid id, InstallationServiceId service) =>
            new(id, service, InstallationOperationKind.Configure, InstallationOperationState.Queued, InstallationStage.Queued,
                null, null, DateTimeOffset.UtcNow, null, null, true);

        public Guid? Instance { get; private set; }
        public int Staged { get; private set; }
        public int MySqlStages { get; private set; }
        public int MySqlReads { get; private set; }
        public CancellationToken PendingToken { get; private set; }
        public TaskCompletionSource<PostgreSqlState> Pending { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<PostgreSqlState> ReadAsync(CancellationToken cancellationToken, Guid? instance = null)
        {
            Instance = instance;
            return Task.FromResult<PostgreSqlState>(null!);
        }

        public Task<PostgreSqlState> MaintenancePlanAsync(CancellationToken cancellationToken)
        {
            PendingToken = cancellationToken;
            return Pending.Task;
        }

        public Task<PostgreSqlState> MigrationPlanAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        Task<MySqlState?> IServerMySql.ReadAsync(CancellationToken cancellationToken)
        {
            MySqlReads++;
            return Task.FromResult<MySqlState?>(null);
        }

        Task IServerMySql.StageCredentialAsync(PostgreSqlCredentialRequest request, CancellationToken cancellationToken)
        {
            MySqlStages++;
            throw new InstallationApiException("database.credential_unavailable", HttpStatusCode.Forbidden);
        }

        public Task StageCredentialAsync(PostgreSqlCredentialRequest request, CancellationToken cancellationToken)
        {
            Staged++;
            return Task.CompletedTask;
        }
    }
}
