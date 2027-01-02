using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.GatewayProxy;
using RelaxKonOS.Server.GatewayProxy;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Stateless;

namespace RelaxKonOS.Server.Endpoints;

// Native observations are independent of the renderer's saved draft and maintenance receipts.
internal static class SquidObservationEndpoints
{
    private enum Route { Configuration, Status, Preview, Validate, Apply, Receipt }
    private static readonly JsonSerializerOptions Wire = new(RelaxKonOsJsonOptions.Default)
    {
        AllowDuplicateProperties = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        PropertyNameCaseInsensitive = false, RespectRequiredConstructorParameters = true,
        NumberHandling = JsonNumberHandling.Strict
    };

    internal static void MapSquidObservation(this IEndpointRouteBuilder app,
        Func<ObservationScope, CancellationToken, Task<Guid?>> currentGeneration,
        Func<HttpContext, Func<IServiceProvider, CancellationToken, Task<IResult>>, Task> executeScoped)
    {
        var policy = ObservationPolicy.Squid;
        Map(GatewayProxyRoutes.NativeConfiguration, Route.Configuration);
        Map(GatewayProxyRoutes.NativeStatus, Route.Status);
        Map(GatewayProxyRoutes.ListenerPreview, Route.Preview);
        Map(GatewayProxyRoutes.ListenerValidate, Route.Validate);
        Map(GatewayProxyRoutes.ListenerApply, Route.Apply);
        Map(GatewayProxyRoutes.ListenerReceipt, Route.Receipt);

        void Map(string path, Route route)
        {
            bool management = route is Route.Preview or Route.Validate or Route.Apply or Route.Receipt;
            Task ExecuteAsync(HttpContext context)
            {
                context.Response.Headers.CacheControl = "no-store";
                var principal = context.User;
                if (BusinessRemovalScope.From(principal) is not { } login)
                    return Results.Forbid().ExecuteAsync(context);
                var access = new WorkspaceRequestAccess(context, principal, login, management ? "ProxyManage" : policy.ReadPolicy);
                return executeScoped(context, (services, ct) => HandleAsync(context, access,
                    services.GetRequiredService<ObservationScopeFactory>(),
                    services.GetRequiredService<SquidNativeReader>(),
                    services.GetRequiredService<IAuthorizationService>(), route, ct));
            }
            app.MapMethods(path, [management ? "POST" : "GET"], ExecuteAsync)
                .RequireAuthorization(management ? "ProxyManage" : policy.ReadPolicy);
        }

        async Task<IResult> HandleAsync(HttpContext context, WorkspaceRequestAccess access, ObservationScopeFactory scopes,
            SquidNativeReader reader, IAuthorizationService authorization, Route route, CancellationToken ct)
        {
            if (!await access.CurrentAsync()) return Results.Forbid();
            if (context.Request.Query.Count != 0) return Results.BadRequest();
            var scope = await scopes.CreateAsync(context.User, policy, ct);
            if (scope == null || !reader.SupportsRead) return Results.Forbid();
            var generation = await currentGeneration(scope, ct);
            if (generation == null || generation == Guid.Empty) return Results.Forbid();
            async Task<bool> MayManage() => (await authorization.AuthorizeAsync(context.User, null, "ProxyManage")).Succeeded;
            var manage = await MayManage();
            if (!access.Matches()) return Results.Forbid();
            async Task<bool> Current() => access.Matches() && reader.SupportsRead &&
                await scopes.CreateAsync(context.User, policy, ct) == scope &&
                await currentGeneration(scope, ct) == generation && await MayManage() == manage && await access.CurrentAsync();
            async Task<bool> Authorized() => manage && await Current();
            try
            {
                object? value;
                if (route is Route.Preview or Route.Validate or Route.Apply or Route.Receipt)
                {
                    if (!manage) return Results.Forbid();
                    if (!context.Request.HasJsonContentType()) return Results.BadRequest();
                    if (route == Route.Preview)
                    {
                        var intent = await context.Request.ReadFromJsonAsync<SquidListenerIntent>(Wire, ct);
                        if (intent == null) return Results.BadRequest();
                        value = await reader.PreviewAsync(scope, generation.Value, intent, Authorized, ct);
                    }
                    else if (route == Route.Apply)
                    {
                        var submission = await context.Request.ReadFromJsonAsync<SquidListenerSubmission>(Wire, ct);
                        if (submission == null) return Results.BadRequest();
                        value = await reader.PublishAsync(scope, generation.Value, submission, Authorized, ct);
                    }
                    else if (route == Route.Receipt)
                    {
                        var query = await context.Request.ReadFromJsonAsync<SquidListenerQuery>(Wire, ct);
                        if (query == null) return Results.BadRequest();
                        value = await reader.ReceiptAsync(scope, generation.Value, query, Authorized, ct);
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
