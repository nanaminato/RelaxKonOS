using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.UserExecution;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.Endpoints;

internal static class DockerInventoryEndpoints
{
    internal const string ManagePolicy = "DockerManage";

    // The host supplies a grant for the already selected Engine.
    internal static void MapDockerInventory(this IEndpointRouteBuilder routes,
        Func<ObservationScope, CancellationToken, Task<DockerReadGrant?>> authorize,
        Func<DockerReadGrant, CancellationToken, Task<DockerInventorySnapshot>> observe)
        => routes.MapAuthorizedRead(DockerApiRoutes.Inventory, authorize, observe);

    internal static void MapDockerCatalog(this IEndpointRouteBuilder routes,
        Func<ObservationScope, CancellationToken, Task<DockerReadGrant?>> authorize,
        Func<DockerReadGrant, CancellationToken, Task<DockerResourceCatalog?>> observe) =>
        routes.MapAuthorizedRead(DockerApiRoutes.Catalog, authorize, observe);

    private static void MapAuthorizedRead<T>(this IEndpointRouteBuilder routes, string route,
        Func<ObservationScope, CancellationToken, Task<DockerReadGrant?>> authorize,
        Func<DockerReadGrant, CancellationToken, Task<T>> observe)
    {
        var policy = ObservationPolicy.Docker;
        routes.MapGet(route, async (HttpContext context, ObservationScopeFactory scopes,
            CancellationToken ct) =>
        {
            var scope = await scopes.CreateAsync(context.User, policy, ct);
            if (scope == null) return Results.Forbid();
            var grant = await authorize(scope, ct);
            if (grant == null || grant.Scope != scope) return Results.Forbid();
            var result = await observe(grant, ct);
            ct.ThrowIfCancellationRequested();
            if (await scopes.CreateAsync(context.User, policy, ct) != scope ||
                await authorize(scope, ct) != grant) return Results.Forbid();
            ct.ThrowIfCancellationRequested();
            if (result is null) return DockerEndpoints.Problem("docker.inventory_unavailable", 503);
            return Results.Ok(result);
        }).RequireAuthorization(policy.ReadPolicy);
    }

    internal static void MapDockerSourceReview(this IEndpointRouteBuilder routes,
        Func<ObservationScope, CancellationToken, Task<DockerReadGrant?>> authorize,
        Func<DockerReadGrant, CancellationToken, Task<DockerInventorySnapshot>> observe)
    {
        routes.MapPost(DockerApiRoutes.ComposeSource, (HttpContext context, SelectComposeSource request,
            CancellationToken ct) => HandleAsync(context, request.Target, request.Selection, null, ct))
            .RequireAuthorization(ObservationPolicy.Docker.ReadPolicy, ManagePolicy);
        routes.MapPost(DockerApiRoutes.ComposeReview, (HttpContext context, ReviewComposeSource request,
            CancellationToken ct) => HandleAsync(context, request.Target, null, request.SourceRef, ct))
            .RequireAuthorization(ObservationPolicy.Docker.ReadPolicy, ManagePolicy);

        async Task<IResult> HandleAsync(HttpContext context, ComposeSourceTarget? target,
            ComposeSourceSelection? selection, string? sourceRef, CancellationToken ct)
        {
            if (target?.ProjectRef is not { Length: 64 } || !target.ProjectRef.All(char.IsAsciiHexDigitUpper) ||
                selection == null && sourceRef is not { Length: > 0 and <= 131072 }) return DockerEndpoints.Problem("docker.source_invalid", 400);
            if (string.IsNullOrWhiteSpace(target.ExpectedRevision)) return DockerEndpoints.Problem("docker.revision_required", 428);
            if (target.ExpectedRevision.Length != 64 || !target.ExpectedRevision.All(char.IsAsciiHexDigitUpper))
                return DockerEndpoints.Problem("docker.source_invalid", 400);

            var services = context.RequestServices;
            var scopes = services.GetRequiredService<ObservationScopeFactory>();
            var policies = services.GetRequiredService<IAuthorizationService>();
            var scope = await scopes.CreateAsync(context.User, ObservationPolicy.Docker, ct);
            if (scope == null) return Results.Forbid();
            var fileScope = await scopes.CreateAsync(context.User, ObservationPolicy.ReadFile, ct);
            if (fileScope?.Execution == null || fileScope with { Policy = scope.Policy, Execution = null } != scope)
                return Results.Forbid();
            var grant = await authorize(scope, ct);
            if (grant == null || grant.Scope != scope) return Results.Forbid();

            async Task<bool> Current(DockerReadGrant expected, CancellationToken token) =>
                (await policies.AuthorizeAsync(context.User, null, ManagePolicy)).Succeeded &&
                await scopes.CreateAsync(context.User, ObservationPolicy.Docker, token) == scope &&
                await scopes.CreateAsync(context.User, ObservationPolicy.ReadFile, token) == fileScope &&
                await authorize(scope, token) == expected;

            var access = new ComposeUserSourceAccess(context.User, scopes, services.GetRequiredService<IUserExecutionTransport>());
            var sources = new DockerComposeSources(access, observe, services.GetRequiredService<TimeProvider>());
            try
            {
                if (!await Current(grant, ct)) return Results.Forbid();
                IResult result = selection != null
                    ? Results.Ok(await sources.SelectAsync(grant, target, selection, ct))
                    : Results.Ok(await sources.PreviewAsync(grant, target, sourceRef!, Current,
                        services.GetRequiredService<IComposePreviewRenderer>(), ct));
                if (!await Current(grant, ct)) return Results.Forbid();
                ct.ThrowIfCancellationRequested();
                context.Response.Headers.CacheControl = "no-store";
                return result;
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (DockerReadException error)
            {
                return error.ProblemCode switch
                {
                    "docker.source_invalid" => DockerEndpoints.Problem(error.ProblemCode, 400),
                    "docker.source_conflict" => DockerEndpoints.Problem(error.ProblemCode, 409),
                    "docker.revision_required" => DockerEndpoints.Problem(error.ProblemCode, 428),
                    _ => DockerEndpoints.Problem("docker.source_unavailable", 503)
                };
            }
            catch (Exception e) when (e is IOException or TimeoutException or UserExecutionException)
            {
                ct.ThrowIfCancellationRequested();
                return DockerEndpoints.Problem("docker.source_unavailable", 503);
            }
        }
    }
}
