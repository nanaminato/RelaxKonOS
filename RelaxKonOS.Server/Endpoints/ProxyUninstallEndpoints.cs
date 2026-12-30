using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Stateless;

namespace RelaxKonOS.Server.Endpoints;

public static partial class ProxyEndpoints
{
    // An uninstall proof cannot be submitted to the immediate removal endpoint
    // or vice versa. Both otherwise use the same resource eligibility checks.
    private static string UninstallScope(string scope) => "uninstall/" + scope;

    private static BusinessUninstall? ProxyHandoff(HttpContext context) =>
        context.RequestServices.GetService<IServerModeResolver>()?.Supports(ServerHostFeature.Proxy) == true
            ? context.RequestServices.GetService<BusinessUninstall>() : null;

    private static void MapProxyUninstallEndpoints(IEndpointRouteBuilder app)
    {
        app.MapPost(Route(ProxyApiRoutes.ProfileUninstallReviewPattern), (Guid profileId, HttpContext context,
            ModuleResidencyCoordinator coordinator) => RemovalAsync(context, coordinator, ProfilePolicy,
                async (store, _, scope, _, _, ct) => ProxyHandoff(context) != null &&
                    await store.ReviewProfileAsync(profileId, UninstallScope(scope), ct) is { } plan
                        ? Results.Ok(plan) : Problem(ProfilePolicy.Blocked, 409)))
            .RequireAuthorization("ProxyManage").WithTags("Proxy");
        app.MapPost(Route(ProxyApiRoutes.SubscriptionUninstallReviewPattern), (Guid subscriptionId, HttpContext context,
            ModuleResidencyCoordinator coordinator) => RemovalAsync(context, coordinator, SubscriptionPolicy,
                async (store, _, scope, _, _, ct) => ProxyHandoff(context) != null &&
                    await store.ReviewAsync(subscriptionId, UninstallScope(scope), ct) is { } plan
                        ? Results.Ok(plan) : Problem(SubscriptionPolicy.Blocked, 409)))
            .RequireAuthorization("ProxyManage").WithTags("Proxy");
        app.MapPost(Route(ProxyApiRoutes.ProfileUninstallAuthorizePattern), (Guid profileId,
            ProfileRemovalRequest request, HttpContext context, ModuleResidencyCoordinator coordinator) =>
            AuthorizeProxyUninstall(context, coordinator, ProfilePolicy, scope =>
                ProxyRecordRemoval.VerifyProfile(profileId, scope, request)))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(8192))
            .RequireAuthorization("ProxyManage").WithTags("Proxy");
        app.MapPost(Route(ProxyApiRoutes.SubscriptionUninstallAuthorizePattern), (Guid subscriptionId,
            SubscriptionRemovalRequest request, HttpContext context, ModuleResidencyCoordinator coordinator) =>
            AuthorizeProxyUninstall(context, coordinator, SubscriptionPolicy, scope =>
                ProxyRecordRemoval.VerifySubscription(subscriptionId, scope, request)))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(8192))
            .RequireAuthorization("ProxyManage").WithTags("Proxy");
        app.MapPost(Route(ProxyApiRoutes.UninstallRevokePattern), (RevokeUninstallRequest request, HttpContext context,
            ModuleResidencyCoordinator coordinator) => RemovalAsync(context, coordinator, ProfilePolicy,
                (_, _, _, authorized, _, _) => Task.FromResult<IResult>(
                    !ProxyApiRoutes.IsUninstallAuthorizationId(request.AuthorizationId) ? Results.BadRequest() :
                    authorized() &&
                    BusinessRemovalScope.From(context.User) is { } scope &&
                    ProxyHandoff(context)?.Revoke(scope, context.User, request.AuthorizationId) == true
                        ? Results.NoContent() : Results.NotFound())))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(1024))
            .RequireAuthorization("ProxyManage").WithTags("Proxy");
    }

    private static Task AuthorizeProxyUninstall(HttpContext context, ModuleResidencyCoordinator coordinator,
        RemovalPolicy policy, Func<string, ProxyRemovalSelection?> verify) =>
        RemovalAsync(context, coordinator, policy, async (store, actor, scope, authorized, audit, ct) =>
        {
            if (ProxyHandoff(context) is not { } handoff || verify(UninstallScope(scope)) is not { } selection ||
                BusinessRemovalScope.From(context.User)?.UserId != actor || !authorized())
                return Problem(policy.Blocked, 409);
            await audit.RecordAsync(actor.ToString("D"), policy.Action + ".uninstall", "requested", null, ct);
            var approval = await store.WithIdleRemovalAsync(() => authorized()
                ? handoff.AuthorizeProxy(context.User, selection, audit.StateDirectory, ct) : null, ct);
            return approval == null ? Problem(policy.Blocked, 409) : Results.Ok(approval);
        });
}
