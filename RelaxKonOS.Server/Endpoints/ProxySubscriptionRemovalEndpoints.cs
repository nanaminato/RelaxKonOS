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
        app.MapGet(ProxyApiRoutes.SubscriptionOrphans, (HttpContext context, ModuleResidencyCoordinator coordinator) =>
            RemovalAsync(context, coordinator, (store, _, _, _, _, _) =>
                Task.FromResult<IResult>(Results.Ok(store.Orphans()))))
            .RequireAuthorization("ProxyManage").WithTags("Proxy");
        app.MapGet(ProxyApiRoutes.SubscriptionRemovalReceipts + "/{planId}", (string planId, HttpContext context,
            ModuleResidencyCoordinator coordinator) => RemovalAsync(context, coordinator, (store, _, _, _, _, _) =>
                Task.FromResult<IResult>(store.Find(planId) is { } receipt ? Results.Ok(receipt) : Results.NotFound())))
            .RequireAuthorization("ProxyManage").WithTags("Proxy");
        app.MapPost(Route(ProxyApiRoutes.SubscriptionRemovalReviewPattern), (Guid subscriptionId, HttpContext context,
            ModuleResidencyCoordinator coordinator) => RemovalAsync(context, coordinator, async (store, _, scope, _, _, ct) =>
                await store.ReviewAsync(subscriptionId, scope, ct) is { } review
                    ? Results.Ok(review) : Problem(ProxyProblemCodes.SubscriptionRemovalBlocked, 409)))
            .RequireAuthorization("ProxyManage").WithTags("Proxy");
        app.MapPost(Route(ProxyApiRoutes.SubscriptionRemovalApplyPattern), (Guid subscriptionId,
            SubscriptionRemovalRequest request, HttpContext context, ModuleResidencyCoordinator coordinator) =>
            RemovalAsync(context, coordinator, async (store, actor, scope, authorized, audit, ct) =>
            {
                async Task<bool> Record(string result, string? problem, CancellationToken token)
                {
                    try
                    {
                        await audit.RecordAsync(actor.ToString("D"), "subscription.remove", result, problem, token);
                        return true;
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                    {
                        return false;
                    }
                }

                if (!await Record("started", null, ct)) return Problem(ProxyProblemCodes.SubscriptionAuditUnavailable, 503);
                SubscriptionRemovalReceipt? receipt;
                try { receipt = await store.ApplyAsync(subscriptionId, scope, actor, request, authorized, ct); }
                catch
                {
                    await Record("failed", ProxyProblemCodes.SubscriptionRemovalUnavailable, CancellationToken.None);
                    throw;
                }
                if (receipt == null)
                    return await Record("failed", ProxyProblemCodes.SubscriptionRemovalBlocked, CancellationToken.None)
                        ? Problem(ProxyProblemCodes.SubscriptionRemovalBlocked, 409)
                        : Problem(ProxyProblemCodes.SubscriptionAuditUnavailable, 503);
                return await Record("succeeded", null, CancellationToken.None)
                    ? Results.Ok(receipt) : Problem(ProxyProblemCodes.SubscriptionRemovalAuditIncomplete, 503);
            }))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(8192))
            .RequireAuthorization("ProxyManage").WithTags("Proxy");
    }

    private static Task RemovalAsync(HttpContext context, ModuleResidencyCoordinator coordinator,
        Func<ProxySubscriptionRemoval, Guid, string, Func<bool>, ProxyAuditStore, CancellationToken, Task<IResult>> execute) =>
        ProxyRequestScopeOwner.ExecuteAsync(context, coordinator, async (services, ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var user = context.User;
            if (!Guid.TryParse(Actor(user), out var actor) || actor == Guid.Empty ||
                !Guid.TryParse(user.FindFirstValue("sid"), out var session) || session == Guid.Empty ||
                !Guid.TryParse(user.FindFirstValue("workspace_id"), out var workspace) || workspace == Guid.Empty ||
                !Guid.TryParse(user.FindFirstValue("device_id"), out var device) || device == Guid.Empty)
                return Results.Unauthorized();

            var store = services.GetService<ProxySubscriptionRemoval>();
            if (store == null) return Problem(ProxyProblemCodes.SubscriptionRemovalUnavailable, 503);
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
                return Problem(ProxyProblemCodes.SubscriptionRemovalUnavailable, 503);
            }
        });
}
