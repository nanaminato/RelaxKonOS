using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.ServerModule.Docker.Contracts;

namespace RelaxKonOS.Server.Endpoints;

public static partial class DockerEndpoints
{
    public static IEndpointRouteBuilder MapDockerEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup($"/{RelaxKonOS.Protocol.Common.RelaxKonOsEndpoints.ApiVersionPrefix}/docker").RequireAuthorization(Observations.ObservationPolicy.Docker.ReadPolicy).WithTags("Docker").RequireHostFeature(ServerHostFeature.Docker);
        group.AddEndpointFilter(ObservationRequestAccess.DockerFilterAsync);
        // Direct writes, raw configuration and log output require control access. The native inventory has its own scope checks.
        var control = group.MapGroup("").RequireAuthorization(DockerInventoryEndpoints.ManagePolicy);
        group.MapGet("/status", (HttpContext http, CancellationToken _) =>
            ReadEngineAsync(http, false, async (engine, ct) => Results.Ok(await engine.GetStatusAsync(ct)), status: true));
        control.MapGet("/containers/{id}", (string id, HttpContext http) => ReadEngineAsync(http, true, async (engine, ct) =>
        {
            if (!DockerResourceCatalog.IsFullId(id) || await engine.GetContainerAsync(id, ct) is not { } details || details.Id != id)
                return Results.NotFound();
            return Results.Ok(DockerApplicationResourcePolicy.IsManagedContainer(details) ? details with { Environment = [] } : details);
        }));
        control.MapGet("/networks/{id}", (string id, HttpContext http) => ReadEngineAsync(http, true, async (engine, ct) =>
            DockerResourceCatalog.IsFullId(id) && await engine.GetNetworkAsync(id, ct) is { } details && details.Id == id
                ? Results.Ok(details) : Results.NotFound()));
        control.MapGet("/volumes/{name}", (string name, HttpContext http) => ReadEngineAsync(http, true, async (engine, ct) =>
            await engine.GetVolumeAsync(name, ct) is { } details && details.Name == name
                ? Results.Ok(details) : Results.NotFound()));
        control.MapGet("/containers/{id}/logs", (string id, int? tail, HttpContext http) => ReadEngineAsync(http, true, async (engine, ct) =>
        {
            if (!DockerResourceCatalog.IsFullId(id) || await engine.GetContainerAsync(id, ct) is not { } details || details.Id != id)
                return Results.NotFound();
            if (DockerApplicationResourcePolicy.IsManagedContainer(details))
                throw new DockerStackException(DockerStackProblem.ApplicationResourceManaged);
            return await engine.GetContainerLogsAsync(id, tail ?? 200, ct) is { } logs ? Results.Ok(logs) : Results.NotFound();
        }));
        group.MapGet("/containers/{id}/stats", (string id, HttpContext http) => ReadEngineAsync(http, false, async (engine, ct) =>
            DockerResourceCatalog.IsFullId(id) && await engine.GetContainerStatsAsync(id, ct) is { } stats && stats.ContainerId == id
                ? Results.Ok(stats) : Results.NotFound()));
        group.MapGet("/stacks", (HttpContext http) => ComposeReadAsync(http,
            static async (compose, ct) => Results.Ok(await compose.ListAsync(ct))));
        // Preview is a read of the actual Compose parser, with its own process and temporary file.
        control.MapPost("/compose/drafts/review", (DockerStackDefinitionDto definition, HttpContext http) => ComposeReadAsync(http,
            async (compose, ct) => Results.Ok(await compose.PreviewAsync(definition, ct))));
        // Every mutation is a durable operation. The 202 answers with the record that will still be
        // readable after the phone that asked for it is gone or the server has restarted.
        control.MapPost("/compose/drafts/apply", (DockerStackDeployRequest request, HttpContext http, RelaxKonOS.Server.Docker.DockerStackOperationCoordinator coordinator, CancellationToken ct) =>
            HandleAsync(async () => Accepted(await coordinator.DeployAsync(ObservationRequestAccess.For(http).CurrentAsync, request, ObservationRequestAccess.For(http).Actor, Key(http), ct), coordinator)));
        group.MapGet("/stacks/{name}/operations", (string name, int? limit, RelaxKonOS.Server.Docker.DockerStackOperationCoordinator coordinator) =>
            Handle(() => Results.Ok(coordinator.History(name, limit ?? 20))));
        group.MapGet("/stacks/{name}/operations/active", (string name, RelaxKonOS.Server.Docker.DockerStackOperationCoordinator coordinator) =>
            Handle(() => coordinator.GetActive(name) is { } operation ? Results.Ok(operation) : Results.NotFound()));
        group.MapGet("/stack-operations/{operationId:guid}", (Guid operationId, RelaxKonOS.Server.Docker.DockerStackOperationCoordinator coordinator) =>
            Handle(() => coordinator.Get(operationId) is { } operation ? Results.Ok(operation) : Results.NotFound()));
        group.MapGet("/stack-operations/by-request", (HttpContext http, RelaxKonOS.Server.Docker.DockerStackOperationCoordinator coordinator) =>
            Handle(() => coordinator.GetByRequest(ObservationRequestAccess.For(http).Actor, Key(http)) is { } operation ? Results.Ok(operation) : Results.NotFound()));
        // Why a step failed is a read of the same operation, so it stays a separate call: listing
        // operations must not carry command output nobody asked to see.
        control.MapGet("/stack-operations/{operationId:guid}/diagnostics", (Guid operationId, RelaxKonOS.Server.Docker.DockerStackOperationCoordinator coordinator) =>
            Handle(() => Results.Ok(coordinator.Diagnostics(operationId))));
        control.MapPost("/stack-operations/{operationId:guid}/cancel", (Guid operationId, HttpContext http, RelaxKonOS.Server.Docker.DockerStackOperationCoordinator coordinator) =>
            Handle(() => Results.Ok(coordinator.Cancel(operationId, Key(http)))));
        control.MapGet("/stacks/{name}/definition", (string name, HttpContext http) => ComposeReadAsync(http,
            async (compose, ct) => await compose.GetDefinitionAsync(name, ct) is { } definition ? Results.Ok(definition) : Results.NotFound()));
        group.MapGet("/stacks/{name}/services", (string name, HttpContext http) => ComposeReadAsync(http,
            async (compose, ct) => Results.Ok(await compose.ListServicesAsync(name, ct))));
        MapSourceUninstall(control);
        control.MapPost("/compose/projects/{name}/{action}/review", (string name, string action, HttpContext http) =>
            ComposeReadAsync(http, async (compose, ct) =>
            {
                if (!DockerStackActionRoutes.TryParseAction(action, out var kind))
                    return Problem(DockerStackProblem.ValidationFailed, 400);
                DockerApplicationResourcePolicy.RequireUnmanagedProject(name);
                var reviews = http.RequestServices.GetRequiredService<DockerProjectReviews>();
                reviews.RequireLive(http.User);
                var impact = kind == DockerStackOperationKind.Discard
                    ? await compose.InspectDiscardAsync(name, ct)
                    : await compose.InspectActionAsync(name, ct);
                if (!await ObservationRequestAccess.For(http).CurrentAsync()) return Results.Forbid();
                return Results.Ok(reviews.Issue(http.User, name, action, impact));
            }));
        control.MapPost("/compose/projects/{name}/{action}/apply", (string name, string action,
            DockerStackActionRequest request, HttpContext http, DockerStackOperationCoordinator coordinator) =>
            HandleAsync(async () =>
            {
                if (!DockerStackActionRoutes.TryParseAction(action, out var kind))
                    return Problem(DockerStackProblem.ValidationFailed, 400);
                if (string.IsNullOrWhiteSpace(request.ExpectedRevision)) return Problem(DockerStackProblem.DefinitionChanged, 428);
                if (!request.Confirmed) return Problem(DockerStackProblem.ConfirmationRequired, 400);
                if (!DockerStackValidation.IsValidReference(request.ExpectedRevision))
                    return Problem(DockerStackProblem.DefinitionChanged, 409);
                DockerApplicationResourcePolicy.RequireUnmanagedProject(name);
                var actor = ObservationRequestAccess.For(http).Actor;
                var key = Key(http);
                var reviews = http.RequestServices.GetRequiredService<DockerProjectReviews>();
                reviews.RequireLive(http.User);
                if (coordinator.ReplayAction(name, kind, request.ExpectedRevision, actor, key) is { } previous)
                    return Accepted(previous, coordinator);
                reviews.Verify(http.User, name, action, request);
                var current = await coordinator.InspectActionAsync(name, kind, http.RequestAborted);
                if (current.Revision != request.ExpectedRevision) return Problem(DockerStackProblem.DefinitionChanged, 409);
                reviews.Verify(http.User, name, action, request);
                async Task<bool> CanQueue()
                {
                    if (!await ObservationRequestAccess.For(http).CurrentAsync()) return false;
                    reviews.Verify(http.User, name, action, request);
                    return true;
                }
                return Accepted(await coordinator.ApplyActionAsync(CanQueue, name, kind, current.Revision, request.Confirmed, actor, key, http.RequestAborted), coordinator);
            }));
        return app;
    }

    private static async Task<IResult> ReadEngineAsync(HttpContext http, bool manage,
        Func<IDockerEngineService, CancellationToken, Task<IResult>> read, bool status = false)
    {
        http.Response.Headers.CacheControl = "no-store";
        var services = http.RequestServices;
        var ct = http.RequestAborted;
        var scopes = services.GetRequiredService<ObservationScopeFactory>();
        var authorization = services.GetRequiredService<IAuthorizationService>();
        var scope = await scopes.CreateAsync(http.User, ObservationPolicy.Docker, ct);
        if (scope == null) return Results.Forbid();
        var reader = services.GetRequiredService<DockerEndpointReader>();

        // Status remains available while the daemon is stopped. Other reads must
        // also verify the Engine ID, including after a potentially slow CLI call.
        Task<DockerReadGrant?> Authorize() => reader.Authorize(scope, status, ct);
        async Task<bool> Current() =>
            await scopes.CreateAsync(http.User, ObservationPolicy.Docker, ct) == scope &&
            (!manage || (await authorization.AuthorizeAsync(http.User, null, DockerInventoryEndpoints.ManagePolicy)).Succeeded);

        try
        {
            var grant = await Authorize();
            if (grant?.Scope != scope || !await Current()) return Results.Forbid();
            var result = await HandleAsync(() => read(reader.Pin(grant.Endpoint), ct));
            if (await Authorize() != grant || !await Current()) return Results.Forbid();
            ct.ThrowIfCancellationRequested();
            return result;
        }
        catch (Exception error) when (error is DockerReadException or IOException or TimeoutException or System.Text.Json.JsonException)
        {
            ct.ThrowIfCancellationRequested();
            if (!await Current()) return Results.Forbid();
            var problem = error is DockerReadException failure ? failure.ProblemCode : "docker.inventory_unavailable";
            return status ? Results.Ok(new DockerStatusDto(false, problem, null, null, null)) : Problem(problem, 503);
        }
    }

    private static Task ComposeReadAsync(HttpContext context, Func<IDockerComposeService, CancellationToken, Task<IResult>> read) =>
        ResidentScopedResponse.ExecuteAsync(context, context.RequestServices.GetRequiredService<IResidentModuleWorkLeaseSource>(), RelaxKonOS.Server.Startup.ServerModules.DockerId,
            async (services, ct) =>
            {
                var access = ObservationRequestAccess.For(context);
                if (!await access.CurrentAsync()) return Results.Forbid();
                // ResidentScopedResponse revalidates this same observation before serialization.
                return await HandleAsync(() => read(services.GetRequiredService<IDockerComposeService>(), ct));
            },
            static error => error is DockerComposeCleanupException);

    /// <summary>An idempotency key is mandatory for every action that can change the host.</summary>
    private static string Key(HttpContext http) => http.Request.Headers["Idempotency-Key"].ToString();

    private static IResult Accepted(DockerStackOperationDto operation, DockerStackOperationCoordinator coordinator)
    {
        var receipt = Results.Accepted(DockerApiRoutes.StackOperation(operation.OperationId), operation);
        // The original work owns the cleanup gate. Reading its durable receipt requires no new work.
        return coordinator.HoldsCleanupResponsibility(operation.OperationId) ? receipt : new ResidentOperationResult(RelaxKonOS.Server.Startup.ServerModules.DockerId, receipt);
    }

    private static IResult Handle(Func<IResult> action)
    {
        try { return action(); }
        catch (DockerStackException error) { return Problem(error.ProblemCode, error.StatusCode); }
        catch (RelaxKonOS.Server.Docker.DockerReadException error) { return Problem(error.ProblemCode, StatusCodes.Status503ServiceUnavailable); }
        catch (UnauthorizedAccessException) { return Results.Unauthorized(); }
    }

    private static async Task<IResult> HandleAsync(Func<Task<IResult>> action)
    {
        try { return await action(); }
        catch (DockerStackException error) { return Problem(error.ProblemCode, error.StatusCode); }
        catch (RelaxKonOS.Server.Docker.DockerReadException error) { return Problem(error.ProblemCode, StatusCodes.Status503ServiceUnavailable); }
        catch (UnauthorizedAccessException) { return Results.Unauthorized(); }
    }

    internal static IResult Problem(string code, int status) => Results.Problem(statusCode: status, title: code,
        type: "https://relaxkonos.app/problems/" + code, extensions: new Dictionary<string, object?> { ["problemCode"] = code });
}
