using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.Residency;

namespace RelaxKonOS.Server.Endpoints;

public static partial class ProxyEndpoints
{
    internal static void MapSubscriptionRemovalEndpoints(this IEndpointRouteBuilder app)
    {
        MapProxyUninstallEndpoints(app);
        app.MapGet(ProxyApiRoutes.SubscriptionOrphans, (HttpContext context, ModuleResidencyCoordinator coordinator) =>
            RemovalAsync(context, coordinator, SubscriptionPolicy, (store, _, _, _, _, _) =>
                Task.FromResult<IResult>(Results.Ok(store.Orphans()))))
            .RequireAuthorization("ProxyManage").WithTags("Proxy");
        app.MapGet(ProxyApiRoutes.SubscriptionRemovalReceipts + "/{planId}", (string planId, HttpContext context,
            ModuleResidencyCoordinator coordinator) => RemovalAsync(context, coordinator, SubscriptionPolicy, (store, _, _, _, _, _) =>
                Task.FromResult<IResult>(store.Find(planId) is { } receipt ? Results.Ok(receipt) : Results.NotFound())))
            .RequireAuthorization("ProxyManage").WithTags("Proxy");
        app.MapPost(Route(ProxyApiRoutes.SubscriptionRemovalReviewPattern), (Guid subscriptionId, HttpContext context,
            ModuleResidencyCoordinator coordinator) => RemovalAsync(context, coordinator, SubscriptionPolicy, async (store, _, scope, _, _, ct) =>
                await store.ReviewAsync(subscriptionId, scope, ct) is { } review
                    ? Results.Ok(review) : Problem(ProxyProblemCodes.SubscriptionRemovalBlocked, 409)))
            .RequireAuthorization("ProxyManage").WithTags("Proxy");
        app.MapPost(Route(ProxyApiRoutes.SubscriptionRemovalApplyPattern), (Guid subscriptionId,
            SubscriptionRemovalRequest request, HttpContext context, ModuleResidencyCoordinator coordinator) =>
            RemovalAsync(context, coordinator, SubscriptionPolicy, (store, actor, scope, authorized, audit, ct) =>
                AuditedRemovalAsync(SubscriptionPolicy, actor, audit, ct,
                    () => store.ApplyAsync(subscriptionId, scope, actor, request, authorized, ct))))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(8192))
            .RequireAuthorization("ProxyManage").WithTags("Proxy");
    }

    internal static void MapProxyProfileRemovalEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(ProxyApiRoutes.ProfileRemovalReceipts + "/{planId}", (string planId, HttpContext context,
            ModuleResidencyCoordinator coordinator) => RemovalAsync(context, coordinator, ProfilePolicy, (store, _, _, _, _, _) =>
                Task.FromResult<IResult>(store.FindProfile(planId) is { } receipt ? Results.Ok(receipt) : Results.NotFound())))
            .RequireAuthorization("ProxyManage").WithTags("Proxy");
        app.MapPost(Route(ProxyApiRoutes.ProfileRemovalReviewPattern), (Guid profileId, HttpContext context,
            ModuleResidencyCoordinator coordinator) => RemovalAsync(context, coordinator, ProfilePolicy, async (store, _, scope, _, _, ct) =>
                await store.ReviewProfileAsync(profileId, scope, ct) is { } review
                    ? Results.Ok(review) : Problem(ProxyProblemCodes.ProfileRemovalBlocked, 409)))
            .RequireAuthorization("ProxyManage").WithTags("Proxy");
        app.MapPost(Route(ProxyApiRoutes.ProfileRemovalApplyPattern), (Guid profileId,
            ProfileRemovalRequest request, HttpContext context, ModuleResidencyCoordinator coordinator) =>
            RemovalAsync(context, coordinator, ProfilePolicy, (store, actor, scope, authorized, audit, ct) =>
                AuditedRemovalAsync(ProfilePolicy, actor, audit, ct,
                    () => store.ApplyProfileAsync(profileId, scope, actor, request, authorized, ct))))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(8192))
            .RequireAuthorization("ProxyManage").WithTags("Proxy");
    }

    private sealed record RemovalPolicy(string Action, string Blocked, string Unavailable, string AuditUnavailable,
        string AuditIncomplete);

    private static readonly RemovalPolicy SubscriptionPolicy = new("subscription.remove",
        ProxyProblemCodes.SubscriptionRemovalBlocked, ProxyProblemCodes.SubscriptionRemovalUnavailable,
        ProxyProblemCodes.SubscriptionAuditUnavailable, ProxyProblemCodes.SubscriptionRemovalAuditIncomplete);
    private static readonly RemovalPolicy ProfilePolicy = new("profile.remove",
        ProxyProblemCodes.ProfileRemovalBlocked, ProxyProblemCodes.ProfileRemovalUnavailable,
        ProxyProblemCodes.ProfileAuditUnavailable, ProxyProblemCodes.ProfileRemovalAuditIncomplete);

    private static async Task<IResult> AuditedRemovalAsync<T>(RemovalPolicy policy, Guid actor, ProxyAuditStore audit,
        CancellationToken ct, Func<Task<T?>> apply) where T : class
    {
        async Task<bool> Record(string result, string? problem, CancellationToken token)
        {
            try
            {
                await audit.RecordAsync(actor.ToString("D"), policy.Action, result, problem, token);
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                return false;
            }
        }

        if (!await Record("started", null, ct)) return Problem(policy.AuditUnavailable, 503);
        T? receipt;
        try { receipt = await apply(); }
        catch
        {
            await Record("failed", policy.Unavailable, CancellationToken.None);
            throw;
        }
        if (receipt == null)
            return await Record("failed", policy.Blocked, CancellationToken.None)
                ? Problem(policy.Blocked, 409)
                : Problem(policy.AuditUnavailable, 503);
        return await Record("succeeded", null, CancellationToken.None)
            ? Results.Ok(receipt) : Problem(policy.AuditIncomplete, 503);
    }

    private static Task RemovalAsync(HttpContext context, ModuleResidencyCoordinator coordinator, RemovalPolicy policy,
        Func<ProxyRecordRemoval, Guid, string, Func<bool>, ProxyAuditStore, CancellationToken, Task<IResult>> execute) =>
        ProxyRequestScopeOwner.ExecuteAsync(context, coordinator, async (services, ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            if (context.Request.QueryString.HasValue) return Results.BadRequest();
            var user = context.User;
            if (!Guid.TryParse(Actor(user), out var actor) || actor == Guid.Empty ||
                !Guid.TryParse(user.FindFirstValue("sid"), out var session) || session == Guid.Empty ||
                !Guid.TryParse(user.FindFirstValue("workspace_id"), out var workspace) || workspace == Guid.Empty ||
                !Guid.TryParse(user.FindFirstValue("device_id"), out var device) || device == Guid.Empty)
                return Results.Unauthorized();

            var store = services.GetService<ProxyRecordRemoval>();
            if (store == null) return Problem(policy.Unavailable, 503);
            var authorization = context.RequestServices.GetRequiredService<IAuthorizationService>();
            bool Authorized() => authorization.AuthorizeAsync(user, null, "ProxyManage").GetAwaiter().GetResult().Succeeded;
            try
            {
                return await execute(store, actor, $"{actor:D}/{session:D}/{workspace:D}/{device:D}", Authorized,
                    services.GetRequiredService<ProxyAuditStore>(), ct);
            }
            catch (Exception error) when (error is SqliteException or IOException or InvalidDataException or
                UnauthorizedAccessException or System.Text.Json.JsonException or FormatException or
                System.Security.SecurityException or RelaxKonOS.ManagedRuntimes.RuntimePolicyException)
            {
                return Problem(policy.Unavailable, 503);
            }
        });
}
