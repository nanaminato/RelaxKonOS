using RelaxKonOS.Server.Startup;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Protocol.Installations;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.HostMode;

namespace RelaxKonOS.Server.Endpoints;

public static class WebServerEndpoints
{
    public static IEndpointRouteBuilder MapWebServerEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(WebServerApiRoutes.WebServers).RequireAuthorization().WithTags("WebServers").RequireHostFeature(ServerHostFeature.WebServer);
        group.MapGet(WebServerApiRoutes.CurrentNginxPattern, async (RelaxKonOS.Server.WebServer.WebServerMetadataRepository metadata,
            RelaxKonOS.Server.WebServer.IWebServerManager manager, CancellationToken ct) =>
        {
            var id = await metadata.ReadCurrentNginxAsync(ct);
            // A sole installation needs no manual choice. A stale explicit selection remains unavailable.
            return RelaxKonOS.Server.WebServer.WebServerMetadataRepository.ResolveCurrentNginx(id, await manager.ListAsync(ct));
        });
        group.MapPut(WebServerApiRoutes.CurrentNginxPattern, async (CurrentNginxDto request,
            RelaxKonOS.Server.WebServer.WebServerMetadataRepository metadata,
            RelaxKonOS.Server.WebServer.IWebServerManager manager, CancellationToken ct) =>
        {
            if (!(await manager.ListAsync(ct)).Any(server => server.Id == request.ServerId && server.ProviderId == "nginx"))
                return Results.BadRequest(new { problemCode = "webserver.instance_not_found" });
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
        group.MapPost(WebServerApiRoutes.TestConfigurationPattern, async (string id, RelaxKonOS.Server.WebServer.IWebServerManager manager, CancellationToken ct) =>
            await manager.TestConfigurationAsync(id, ct) is { } result ? Results.Ok(result) : Results.NotFound());
        group.MapPost(WebServerApiRoutes.IntegrateCandidatePattern, async (string candidateId, IntegrateWebServerRequest request, HttpContext context,
            IHostElevationSessionStore elevations, RelaxKonOS.Server.WebServer.IWebServerManager manager, ILoggerFactory loggers, CancellationToken ct) =>
        {
            if (!elevations.IsGranted(context.User, HostElevationCapability.NginxConfigurationWrite, candidateId))
            {
                loggers.CreateLogger("WebServerAuthorization").LogWarning("Nginx integration request was denied before execution because its elevation grant is missing. CandidateId={CandidateId}, User={User}", candidateId, Actor(context) ?? "<anonymous>");
                return ElevationRequired("This Nginx configuration operation needs administrator authorization for the instance in this session.", "webserver.elevation_required");
            }
            return await StartAsync(context.Request, key => manager.IntegrateCandidateAsync(candidateId, key, request, Actor(context), ct));
        });
        group.MapPost(WebServerApiRoutes.LifecyclePattern, async (string id, string action, HttpContext context,
            IHostElevationSessionStore elevations, RelaxKonOS.Server.WebServer.IWebServerManager manager, CancellationToken ct) =>
        {
            if (!Enum.TryParse<WebServerLifecycleAction>(action, ignoreCase: true, out var lifecycle))
                return Results.BadRequest(new { problemCode = "webserver.lifecycle_action_invalid" });
            var capability = lifecycle == WebServerLifecycleAction.EnableAcmeHttp01
                ? HostElevationCapability.NginxConfigurationWrite
                : HostElevationCapability.NginxLifecycle;
            if (!elevations.IsGranted(context.User, capability, id))
                return ElevationRequired("This Nginx operation needs administrator authorization for the instance in this session.");
            return await StartAsync(context.Request, key => manager.ApplyLifecycleAsync(id, lifecycle, key, Actor(context), ct));
        });
        group.MapPost(WebServerApiRoutes.ReloadPattern, async (string id, HttpContext context,
            IHostElevationSessionStore elevations, RelaxKonOS.Server.WebServer.IWebServerManager manager, CancellationToken ct) =>
        {
            if (!elevations.IsGranted(context.User, HostElevationCapability.NginxLifecycle, id))
                return ElevationRequired("This Nginx reload needs administrator authorization for the instance in this session.");
            return await StartAsync(context.Request, key => manager.ReloadAsync(id, key, Actor(context), ct));
        });
        group.MapGet(WebServerApiRoutes.SitesPattern, async (string id, RelaxKonOS.Server.WebServer.IWebServerManager manager, CancellationToken ct) =>
            await manager.ListSitesAsync(id, ct) is { } sites ? Results.Ok(sites) : Results.NotFound());
        group.MapPost(WebServerApiRoutes.SitesPattern, async (string id, UpsertWebServerSiteRequest request, HttpContext context,
            IHostElevationSessionStore elevations, RelaxKonOS.Server.WebServer.IWebServerManager manager, CancellationToken ct) =>
        {
            if (!elevations.IsGranted(context.User, HostElevationCapability.NginxConfigurationWrite, id))
                return ElevationRequired("This Nginx site-configuration operation needs administrator authorization for the instance in this session.");
            try
            {
                return await manager.UpsertSiteAsync(id, request, ct) is { } site
                    ? Results.Ok(site)
                    : Results.BadRequest(new { problemCode = "webserver.site_save_failed" });
            }
            catch (RelaxKonOS.Server.WebServer.NginxWebServerManager.WebServerSiteValidationException exception)
            {
                return Results.BadRequest(new { problemCode = exception.ProblemCode });
            }
            catch (RelaxKonOS.Server.WebServer.NginxWebServerManager.WebServerSiteConflictException exception)
            {
                return Results.Conflict(new { problemCode = exception.ProblemCode });
            }
            catch (RelaxKonOS.Server.WebServer.NginxWebServerManager.WebServerSiteApplyException exception)
            {
                return Results.BadRequest(new { problemCode = exception.ProblemCode });
            }
        });
        group.MapDelete(WebServerApiRoutes.SiteByIdPattern, async (string id, string siteId, [Microsoft.AspNetCore.Mvc.FromBody] DeleteWebServerSiteRequest request, HttpContext context,
            IHostElevationSessionStore elevations, RelaxKonOS.Server.WebServer.IWebServerManager manager, CancellationToken ct) =>
        {
            if (!elevations.IsGranted(context.User, HostElevationCapability.NginxConfigurationWrite, id))
                return ElevationRequired("This Nginx site-configuration operation needs administrator authorization for the instance in this session.");
            try
            {
                return await manager.DeleteSiteAsync(id, siteId, request, ct) switch { true => Results.NoContent(), false => Results.NotFound(), _ => Results.BadRequest(new { problemCode = "webserver.site_delete_failed" }) };
            }
            catch (RelaxKonOS.Server.WebServer.NginxWebServerManager.WebServerSiteConflictException exception)
            {
                return Results.Conflict(new { problemCode = exception.ProblemCode });
            }
        });
        group.MapGet(WebServerApiRoutes.OperationsPattern, async (Guid operationId, RelaxKonOS.Server.WebServer.WebServerOperationStore operations, CancellationToken ct) =>
            await operations.GetAsync(operationId, ct) is { } operation ? Results.Ok(operation) : Results.NotFound());
        group.MapPost(WebServerApiRoutes.CompensateIntegrationPattern, async (Guid operationId, IntegrateWebServerRequest request,
            HttpContext context, IHostElevationSessionStore elevations, RelaxKonOS.Server.WebServer.WebServerOperationStore operations, CancellationToken ct) =>
        {
            var original = await operations.GetAsync(operationId, ct);
            if (original is not { Kind: "integrate" }) return Results.NotFound();
            if (!elevations.IsGranted(context.User, HostElevationCapability.NginxConfigurationWrite, original.InstanceId))
                return ElevationRequired("Nginx integration compensation needs administrator authorization for the original instance.");
            if (!request.Confirmed) return Results.BadRequest(new { problemCode = "webserver.confirmation_required" });
            var accepted = await operations.CompensateIntegrationAsync(operationId, Actor(context), ct);
            return accepted is null
                ? Results.Conflict(new { problemCode = "webserver.integration_compensation_unavailable" })
                : Results.Accepted(value: accepted);
        });
        group.MapPost(WebServerApiRoutes.CompensateWebRootPattern, async (Guid operationId, IntegrateWebServerRequest request,
            HttpContext context, IHostElevationSessionStore elevations, RelaxKonOS.Server.WebServer.WebServerOperationStore operations, CancellationToken ct) =>
        {
            var original = await operations.GetAsync(operationId, ct);
            if (original is not { Kind: "enable-acme-http01" }) return Results.NotFound();
            if (!elevations.IsGranted(context.User, HostElevationCapability.NginxConfigurationWrite, original.InstanceId))
                return ElevationRequired("Nginx WebRoot compensation needs administrator authorization for the original instance.");
            if (!request.Confirmed) return Results.BadRequest(new { problemCode = "webserver.confirmation_required" });
            var accepted = await operations.CompensateWebRootAsync(operationId, Actor(context), ct);
            return accepted is null
                ? Results.Conflict(new { problemCode = "webserver.webroot_compensation_unavailable" })
                : Results.Accepted(value: accepted);
        });
        group.MapPost(WebServerApiRoutes.CancelOperationPattern, async (Guid operationId, RelaxKonOS.Server.WebServer.WebServerOperationStore operations, CancellationToken ct) =>
            await operations.CancelAsync(operationId, ct) is { } operation ? Results.Ok(operation) : Results.NotFound());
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
            var status = operation.ProblemCode.EndsWith("elevation_required", StringComparison.Ordinal)
                ? StatusCodes.Status403Forbidden
                : StatusCodes.Status409Conflict;
            return Results.Problem(statusCode: status, extensions: new Dictionary<string, object?> { ["problemCode"] = operation.ProblemCode });
        }
        return new ResidentOperationResult(RelaxKonOS.Server.Startup.ServerModules.WebServerId, Results.Accepted($"{WebServerApiRoutes.WebServers}/operations/{operation.OperationId}", operation));
    }

    private static string? Actor(HttpContext context) => context.User.FindFirst(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Name)?.Value
        ?? context.User.Identity?.Name;

    private static IResult ElevationRequired(string detail, string problemCode = "webserver.elevation_required") => Results.Problem(statusCode: StatusCodes.Status403Forbidden,
        title: problemCode, detail: detail, type: "https://relaxkonos.app/problems/elevation-required",
        extensions: new Dictionary<string, object?> { ["problemCode"] = problemCode });
}
