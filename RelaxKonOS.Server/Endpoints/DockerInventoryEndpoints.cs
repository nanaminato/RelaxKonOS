using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.UserExecution;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.Endpoints;

internal static class DockerInventoryEndpoints
{
    internal const string ManagePolicy = "DockerManage";

    internal delegate Task<T> Read<T>(DockerReadGrant grant, Func<CancellationToken, Task<bool>> current, CancellationToken ct);

    internal static async Task<bool> AllowedAsync(HttpContext context, ObservationScopeFactory scopes,
        ObservationScope scope, CancellationToken ct, bool manage, ObservationScope? files)
    {
        ct.ThrowIfCancellationRequested();
        if (manage && !(await context.RequestServices.GetRequiredService<IAuthorizationService>()
                .AuthorizeAsync(context.User, null, ManagePolicy)).Succeeded) return false;
        if (files != null && await scopes.CreateAsync(context.User, ObservationPolicy.ReadFile, ct) != files)
            return false;
        return await scopes.CreateAsync(context.User, ObservationPolicy.Docker, ct) == scope;
    }

    // Resolving the CLI context and /info can outlive a session or a controller grant.
    // Check both sides of that I/O, including the last probe before returning a receipt.
    internal static async Task<DockerReadGrant?> ResolveGrantAsync(HttpContext context,
        ObservationScopeFactory scopes, ObservationScope scope,
        Func<ObservationScope, CancellationToken, Task<DockerReadGrant?>> authorize,
        CancellationToken ct, bool manage = true, ObservationScope? files = null)
    {
        if (scope.SessionId is not Guid session || session == Guid.Empty || scope.DeviceId == Guid.Empty ||
            scope.SubjectId == Guid.Empty || scope.WorkspaceId == Guid.Empty || !await AllowedAsync(context, scopes, scope, ct, manage, files)) return null;
        var result = await authorize(scope, ct);
        ct.ThrowIfCancellationRequested();
        if (result == null || result.Scope != scope || result.Generation == Guid.Empty ||
            string.IsNullOrWhiteSpace(result.Endpoint) || string.IsNullOrWhiteSpace(result.EngineId) ||
            !await AllowedAsync(context, scopes, scope, ct, manage, files)) return null;
        ct.ThrowIfCancellationRequested();
        return result;
    }

    // The host supplies a grant for the already selected Engine.
    internal static void MapDockerInventory(this IEndpointRouteBuilder routes,
        Func<ObservationScope, CancellationToken, Task<DockerReadGrant?>> authorize,
        Read<DockerInventorySnapshot> observe)
        => routes.MapAuthorizedRead(DockerApiRoutes.Inventory, authorize, observe);

    internal static void MapDockerCatalog(this IEndpointRouteBuilder routes,
        Func<ObservationScope, CancellationToken, Task<DockerReadGrant?>> authorize,
        Read<DockerResourceCatalog?> observe) =>
        routes.MapAuthorizedRead(DockerApiRoutes.Catalog, authorize, observe);

    private static void MapAuthorizedRead<T>(this IEndpointRouteBuilder routes, string route,
        Func<ObservationScope, CancellationToken, Task<DockerReadGrant?>> authorize,
        Read<T> observe)
    {
        var policy = ObservationPolicy.Docker;
        routes.MapGet(route, async (HttpContext context, ObservationScopeFactory scopes,
            CancellationToken ct) =>
        {
            var scope = await scopes.CreateAsync(context.User, policy, ct);
            if (scope == null) return Results.Forbid();
            var grant = await ResolveGrantAsync(context, scopes, scope, authorize, ct, manage: false);
            if (grant == null) return Results.Forbid();
            T result;
            try
            {
                result = await observe(grant, token => AllowedAsync(context, scopes, scope, token, false, null), ct);
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            ct.ThrowIfCancellationRequested();
            if (await ResolveGrantAsync(context, scopes, scope, authorize, ct, manage: false) != grant)
                return Results.Forbid();
            ct.ThrowIfCancellationRequested();
            if (result is null) return DockerEndpoints.Problem("docker.inventory_unavailable", 503);
            return Results.Ok(result);
        }).RequireAuthorization(policy.ReadPolicy);
    }

    internal static void MapDockerSourceReview(this IEndpointRouteBuilder routes,
        Func<ObservationScope, CancellationToken, Task<DockerReadGrant?>> authorize,
        Read<DockerInventorySnapshot> observe)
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
            var scope = await scopes.CreateAsync(context.User, ObservationPolicy.Docker, ct);
            if (scope == null) return Results.Forbid();
            var fileScope = await scopes.CreateAsync(context.User, ObservationPolicy.ReadFile, ct);
            if (fileScope?.Execution == null || fileScope with { Policy = scope.Policy, Execution = null } != scope)
                return Results.Forbid();
            var grant = await ResolveGrantAsync(context, scopes, scope, authorize, ct, files: fileScope);
            if (grant == null) return Results.Forbid();

            async Task<bool> Current(DockerReadGrant expected, CancellationToken token) =>
                await ResolveGrantAsync(context, scopes, scope, authorize, token, files: fileScope) == expected;

            var access = new ComposeUserSourceAccess(context.User, scopes, services.GetRequiredService<IUserExecutionTransport>());
            var sources = new DockerComposeSources(access,
                (expected, token) => observe(expected, check => AllowedAsync(context, scopes, scope, check, true, fileScope), token),
                services.GetRequiredService<TimeProvider>());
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
