using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.GatewayProxy;
using RelaxKonOS.Server.GatewayProxy;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.Endpoints;

// The pilot host maps this instead of the snapshot-based configuration route.
internal static class SquidObservationEndpoints
{
    private enum Route { Configuration, Status, Preview, Validate }
    private static readonly JsonSerializerOptions Wire = new(RelaxKonOsJsonOptions.Default)
    {
        AllowDuplicateProperties = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        PropertyNameCaseInsensitive = false, RespectRequiredConstructorParameters = true,
        NumberHandling = JsonNumberHandling.Strict
    };

    internal static void MapSquidObservation(this IEndpointRouteBuilder app,
        Func<ObservationScope, CancellationToken, Task<Guid?>> currentGeneration)
    {
        var policy = ObservationPolicy.Squid;
        Map(GatewayProxyRoutes.Configuration, Route.Configuration);
        Map(GatewayProxyRoutes.Status, Route.Status);
        Map(GatewayProxyRoutes.Preview, Route.Preview);
        Map(GatewayProxyRoutes.Validate, Route.Validate);

        void Map(string path, Route route)
        {
            bool management = route is Route.Preview or Route.Validate;
            app.MapMethods(path, [management ? "POST" : "GET"],
                (HttpContext context, ObservationScopeFactory scopes, SquidNativeReader reader,
                    IAuthorizationService authorization, CancellationToken ct) =>
                    HandleAsync(context, scopes, reader, authorization, route, ct))
                .RequireAuthorization(management ? "ProxyManage" : policy.ReadPolicy);
        }

        async Task<IResult> HandleAsync(HttpContext context, ObservationScopeFactory scopes,
            SquidNativeReader reader, IAuthorizationService authorization, Route route, CancellationToken ct)
        {
            context.Response.Headers.CacheControl = "no-store";
            if (context.Request.Query.Count != 0) return Results.BadRequest();
            var scope = await scopes.CreateAsync(context.User, policy, ct);
            if (scope == null || !reader.SupportsRead) return Results.Forbid();
            var generation = await currentGeneration(scope, ct);
            if (generation == null || generation == Guid.Empty) return Results.Forbid();
            async Task<bool> MayManage() => (await authorization.AuthorizeAsync(context.User, null, "ProxyManage")).Succeeded;
            var manage = await MayManage();
            async Task<bool> Current() => reader.SupportsRead && await scopes.CreateAsync(context.User, policy, ct) == scope &&
                await currentGeneration(scope, ct) == generation && await MayManage() == manage;
            async Task<bool> Authorized() => manage && await Current();
            try
            {
                object? value;
                if (route is Route.Preview or Route.Validate)
                {
                    if (!manage) return Results.Forbid();
                    if (!context.Request.HasJsonContentType()) return Results.BadRequest();
                    if (route == Route.Preview)
                    {
                        var intent = await context.Request.ReadFromJsonAsync<SquidListenerIntent>(Wire, ct);
                        if (intent == null) return Results.BadRequest();
                        value = await reader.PreviewAsync(scope, generation.Value, intent, Authorized, ct);
                    }
                    else
                    {
                        var review = await context.Request.ReadFromJsonAsync<SquidListenerReview>(Wire, ct);
                        if (review == null) return Results.BadRequest();
                        value = await reader.ValidateAsync(scope, generation.Value, review, Authorized, ct);
                    }
                }
                else value = route == Route.Status ? await reader.ObserveRuntimeAsync(scope, generation.Value, ct)
                    : await reader.ObserveConfigurationAsync(scope, generation.Value, manage, ct);
                if (!await Current()) return Results.Forbid();
                ct.ThrowIfCancellationRequested();
                return value == null ? Results.Conflict() : Results.Ok(value);
            }
            catch (JsonException) { return Results.BadRequest(); }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (Exception e) when (e is IOException or TimeoutException or OperationCanceledException && !ct.IsCancellationRequested)
            { return Results.StatusCode(503); }
        }
    }
}
