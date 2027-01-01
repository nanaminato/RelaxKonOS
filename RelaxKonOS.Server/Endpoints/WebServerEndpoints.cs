using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.WebServer;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Protocol.Installations;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.HostMode;

namespace RelaxKonOS.Server.Endpoints;

public static class WebServerEndpoints
{
    internal const string ReadPolicy = "WebServersRead";
    internal const string ManagePolicy = "WebServersManage";

    public static IEndpointRouteBuilder MapWebServerEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(WebServerApiRoutes.WebServers).RequireAuthorization(ReadPolicy)
            .WithTags("WebServers").RequireHostFeature(ServerHostFeature.WebServer);
        group.AddEndpointFilter(ObservationRequestAccess.FilterAsync);
        var manage = group.MapGroup("").RequireAuthorization(ManagePolicy);
        NginxRetainedEndpoints.Map(manage);
        group.MapGet(WebServerApiRoutes.CurrentNginxPattern, async (RelaxKonOS.Server.WebServer.WebServerMetadataRepository metadata,
            RelaxKonOS.Server.WebServer.IWebServerManager manager, CancellationToken ct) =>
        {
            var id = await metadata.ReadCurrentNginxAsync(ct);
            // A sole installation needs no manual choice. A stale explicit selection remains unavailable.
            return RelaxKonOS.Server.WebServer.WebServerMetadataRepository.ResolveCurrentNginx(id, await manager.ListAsync(ct));
        });
        manage.MapPut(WebServerApiRoutes.CurrentNginxPattern, async (CurrentNginxDto request, HttpContext context,
            RelaxKonOS.Server.WebServer.WebServerMetadataRepository metadata,
            RelaxKonOS.Server.WebServer.IWebServerManager manager, CancellationToken ct) =>
        {
            if (!(await manager.ListAsync(ct)).Any(server => server.Id == request.ServerId && server.ProviderId == "nginx"))
                return Results.BadRequest(new { problemCode = "webserver.instance_not_found" });
            if (!await ObservationRequestAccess.For(context).CurrentAsync()) return Results.StatusCode(403);
            await metadata.SelectCurrentNginxAsync(request.ServerId!, ct);
            return Results.Ok(request);
        });
        group.MapGet(WebServerApiRoutes.ManagedInstallCatalogPattern, (RelaxKonOS.Server.WebServer.NginxWebServerManager manager, CancellationToken ct) => manager.GetManagedInstallCatalogAsync(ct));
        group.MapGet(WebServerApiRoutes.ManagedInstallDownloadPattern, async (string? version, RelaxKonOS.Server.WebServer.NginxWebServerManager manager, CancellationToken ct) =>
            await manager.GetManagedInstallDownloadAsync(version, ct) is { } download ? Results.Ok(download) : Results.NotFound());
        group.MapPost(WebServerApiRoutes.DiscoverPattern, (RelaxKonOS.Server.WebServer.IWebServerManager manager, CancellationToken ct) => manager.DiscoverAsync(ct));
        group.MapGet(WebServerApiRoutes.CollectionPattern, (RelaxKonOS.Server.WebServer.IWebServerManager manager, CancellationToken ct) => manager.ListAsync(ct));
        group.MapGet(WebServerApiRoutes.IntegrationCandidatesPattern, (RelaxKonOS.Server.WebServer.IWebServerManager manager, CancellationToken ct) => manager.ListIntegrationCandidatesAsync(ct));
        group.MapGet(WebServerApiRoutes.ByIdPattern, async (string id, RelaxKonOS.Server.WebServer.IWebServerManager manager, CancellationToken ct) =>
            (await manager.ListAsync(ct)).FirstOrDefault(server => server.Id == id) is { } item ? Results.Ok(item) : Results.NotFound());
        group.MapGet(WebServerApiRoutes.StatusPattern, async (string id, RelaxKonOS.Server.WebServer.IWebServerManager manager, CancellationToken ct) =>
            await manager.GetStatusAsync(id, ct) is { } status ? Results.Ok(status) : Results.NotFound());
        manage.MapPost(WebServerApiRoutes.TestConfigurationPattern, async (string id, HttpContext context, RelaxKonOS.Server.WebServer.IWebServerManager manager, CancellationToken ct) =>
            await manager.TestConfigurationAsync(id, ObservationRequestAccess.For(context).CurrentAsync, ct) is { } result ? Results.Ok(result) : Results.NotFound());
        manage.MapPost(WebServerApiRoutes.IntegrateCandidatePattern, async (string candidateId, IntegrateWebServerRequest request, HttpContext context,
            IHostElevationSessionStore elevations, RelaxKonOS.Server.WebServer.IWebServerManager manager, ILoggerFactory loggers, CancellationToken ct) =>
        {
            if (!elevations.IsGranted(context.User, HostElevationCapability.NginxConfigurationWrite, candidateId))
            {
                loggers.CreateLogger("WebServerAuthorization").LogWarning("Nginx integration request was denied before execution because its elevation grant is missing. CandidateId={CandidateId}, User={User}", candidateId, Actor(context));
                return ElevationRequired("This Nginx configuration operation needs administrator authorization for the instance in this session.", "webserver.elevation_required");
            }
            return await StartAsync(context.Request, key => manager.IntegrateCandidateAsync(candidateId, key, request, Admission(context, elevations, HostElevationCapability.NginxConfigurationWrite, candidateId), ct));
        });
        manage.MapPost(WebServerApiRoutes.LifecyclePattern, async (string id, string action, HttpContext context,
            IHostElevationSessionStore elevations, RelaxKonOS.Server.WebServer.IWebServerManager manager, CancellationToken ct) =>
        {
            if (!Enum.TryParse<WebServerLifecycleAction>(action, ignoreCase: true, out var lifecycle))
                return Results.BadRequest(new { problemCode = "webserver.lifecycle_action_invalid" });
            var capability = lifecycle == WebServerLifecycleAction.EnableAcmeHttp01
                ? HostElevationCapability.NginxConfigurationWrite
                : HostElevationCapability.NginxLifecycle;
            if (!elevations.IsGranted(context.User, capability, id))
                return ElevationRequired("This Nginx operation needs administrator authorization for the instance in this session.");
            return await StartAsync(context.Request, key => manager.ApplyLifecycleAsync(id, lifecycle, key, Admission(context, elevations, capability, id), ct));
        });
        manage.MapPost(WebServerApiRoutes.ReloadPattern, async (string id, HttpContext context,
            IHostElevationSessionStore elevations, RelaxKonOS.Server.WebServer.IWebServerManager manager, CancellationToken ct) =>
        {
            if (!elevations.IsGranted(context.User, HostElevationCapability.NginxLifecycle, id))
                return ElevationRequired("This Nginx reload needs administrator authorization for the instance in this session.");
            return await StartAsync(context.Request, key => manager.ReloadAsync(id, key, Admission(context, elevations, HostElevationCapability.NginxLifecycle, id), ct));
        });
        group.MapGet(WebServerApiRoutes.OperationsPattern, async (Guid operationId, HttpContext context, RelaxKonOS.Server.WebServer.WebServerOperationStore operations, CancellationToken ct) =>
            await operations.GetAsync(operationId, Actor(context), ct) is { } operation ? Results.Ok(operation) : Results.NotFound());
        manage.MapPost(WebServerApiRoutes.CompensateIntegrationPattern, async (Guid operationId, IntegrateWebServerRequest request,
            HttpContext context, IHostElevationSessionStore elevations, RelaxKonOS.Server.WebServer.WebServerOperationStore operations, CancellationToken ct) =>
        {
            var original = await operations.GetAsync(operationId, Actor(context), ct);
            if (original is not { Kind: "integrate" }) return Results.NotFound();
            if (!elevations.IsGranted(context.User, HostElevationCapability.NginxConfigurationWrite, original.InstanceId))
                return ElevationRequired("Nginx integration compensation needs administrator authorization for the original instance.");
            if (!request.Confirmed) return Results.BadRequest(new { problemCode = "webserver.confirmation_required" });
            var accepted = await operations.CompensateIntegrationAsync(operationId, Actor(context),
                Admission(context, elevations, HostElevationCapability.NginxConfigurationWrite, original.InstanceId).CurrentAsync, ct);
            return accepted is null
                ? Results.Conflict(new { problemCode = "webserver.integration_compensation_unavailable" })
                : Results.Accepted(value: accepted);
        });
        manage.MapPost(WebServerApiRoutes.CompensateWebRootPattern, async (Guid operationId, IntegrateWebServerRequest request,
            HttpContext context, IHostElevationSessionStore elevations, RelaxKonOS.Server.WebServer.WebServerOperationStore operations, CancellationToken ct) =>
        {
            var original = await operations.GetAsync(operationId, Actor(context), ct);
            if (original is not { Kind: "enable-acme-http01" }) return Results.NotFound();
            if (!elevations.IsGranted(context.User, HostElevationCapability.NginxConfigurationWrite, original.InstanceId))
                return ElevationRequired("Nginx WebRoot compensation needs administrator authorization for the original instance.");
            if (!request.Confirmed) return Results.BadRequest(new { problemCode = "webserver.confirmation_required" });
            var accepted = await operations.CompensateWebRootAsync(operationId, Actor(context),
                Admission(context, elevations, HostElevationCapability.NginxConfigurationWrite, original.InstanceId).CurrentAsync, ct);
            return accepted is null
                ? Results.Conflict(new { problemCode = "webserver.webroot_compensation_unavailable" })
                : Results.Accepted(value: accepted);
        });
        manage.MapPost(WebServerApiRoutes.CancelOperationPattern, async (Guid operationId, HttpContext context, RelaxKonOS.Server.WebServer.WebServerOperationStore operations, CancellationToken ct) =>
            await operations.CancelAsync(operationId, Actor(context), ObservationRequestAccess.For(context).CurrentAsync, ct) is { } operation ? Results.Ok(operation) : Results.NotFound());
        return app;
    }

    private static async Task<IResult> StartAsync(HttpRequest request, Func<string, Task<WebServerOperationDto?>> start)
    {
        var key = request.Headers["Idempotency-Key"].ToString();
        if (string.IsNullOrWhiteSpace(key) || key.Length > 128)
            return Results.BadRequest(new { problemCode = "webserver.idempotency_key_required" });
        var operation = await start(key);
        if (operation is null) return Results.NotFound();
        if (operation.OperationId == Guid.Empty)
        {
            var status = operation.ProblemCode == "webserver.admission_denied"
                || operation.ProblemCode.EndsWith("elevation_required", StringComparison.Ordinal)
                ? StatusCodes.Status403Forbidden
                : StatusCodes.Status409Conflict;
            return Results.Problem(statusCode: status, extensions: new Dictionary<string, object?> { ["problemCode"] = operation.ProblemCode });
        }
        return new ResidentOperationResult(RelaxKonOS.Server.Startup.ServerModules.WebServerId, Results.Accepted($"{WebServerApiRoutes.WebServers}/operations/{operation.OperationId}", operation));
    }

    private static WebServerAdmission Admission(HttpContext context, IHostElevationSessionStore elevations,
        HostElevationCapability capability, string target)
    {
        var access = ObservationRequestAccess.For(context);
        return new(access.Actor, async () => await access.CurrentAsync()
            && elevations.IsGranted(context.User, capability, target));
    }

    private static string Actor(HttpContext context) => ObservationRequestAccess.For(context).Actor;

    private static IResult ElevationRequired(string detail, string problemCode = "webserver.elevation_required") => Results.Problem(statusCode: StatusCodes.Status403Forbidden,
        title: problemCode, detail: detail, type: "https://relaxkonos.app/problems/elevation-required",
        extensions: new Dictionary<string, object?> { ["problemCode"] = problemCode });
}
