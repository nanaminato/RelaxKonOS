using RelaxKonOS.Protocol.GatewayProxy;
using RelaxKonOS.Server.GatewayProxy;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.Endpoints;

// The pilot host maps this instead of the snapshot-based configuration route.
internal static class SquidObservationEndpoints
{
    internal static void MapSquidObservation(this IEndpointRouteBuilder app,
        Func<ObservationScope, CancellationToken, Task<Guid?>> currentGeneration)
    {
        var policy = ObservationPolicy.Squid;
        app.MapGet(GatewayProxyRoutes.Configuration, (HttpContext context, ObservationScopeFactory scopes,
            SquidNativeReader reader, CancellationToken ct) => ReadAsync(context, scopes, reader, false, ct))
            .RequireAuthorization(policy.ReadPolicy);
        app.MapGet(GatewayProxyRoutes.Status, (HttpContext context, ObservationScopeFactory scopes,
            SquidNativeReader reader, CancellationToken ct) => ReadAsync(context, scopes, reader, true, ct))
            .RequireAuthorization(policy.ReadPolicy);

        async Task<IResult> ReadAsync(HttpContext context, ObservationScopeFactory scopes,
            SquidNativeReader reader, bool runtime, CancellationToken ct)
        {
            context.Response.Headers.CacheControl = "no-store";
            if (context.Request.Query.Count != 0) return Results.BadRequest();
            var scope = await scopes.CreateAsync(context.User, policy, ct);
            if (scope == null || !reader.SupportsRead) return Results.Forbid();
            var generation = await currentGeneration(scope, ct);
            if (generation == null) return Results.Forbid();
            try
            {
                object value = runtime ? await reader.ObserveRuntimeAsync(scope, generation.Value, ct)
                    : await reader.ObserveConfigurationAsync(scope, generation.Value, ct);
                if (!reader.SupportsRead || await scopes.CreateAsync(context.User, policy, ct) != scope ||
                    await currentGeneration(scope, ct) != generation) return Results.Forbid();
                ct.ThrowIfCancellationRequested();
                return Results.Ok(value);
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
        }
    }
}
