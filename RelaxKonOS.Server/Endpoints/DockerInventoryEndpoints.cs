using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.Endpoints;

internal static class DockerInventoryEndpoints
{
    // Pilot registration only. The host supplies a grant for the already selected Engine.
    internal static void MapDockerInventory(this IEndpointRouteBuilder routes,
        Func<ObservationScope, CancellationToken, Task<DockerReadGrant?>> authorize,
        Func<DockerReadGrant, CancellationToken, Task<DockerInventorySnapshot>> observe)
    {
        var policy = ObservationPolicy.Docker;
        routes.MapGet(DockerApiRoutes.Inventory, async (HttpContext context, ObservationScopeFactory scopes,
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
            return Results.Ok(result);
        }).RequireAuthorization(policy.ReadPolicy);
    }
}
