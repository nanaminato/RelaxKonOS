using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Protocol.Firewall;
using RelaxKonOS.Server.Firewall;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.ServerModule.Firewall.Contracts;

namespace RelaxKonOS.Server.Endpoints;

// The isolated host maps this instead of the numbered CRUD group, never alongside it.
internal static class FirewallObservationEndpoints
{
    internal const string ManagePolicy = "FirewallManage";

    internal static void AddFirewallObservation(this IServiceCollection services)
    {
        const string id = RelaxKonOS.Server.Startup.ServerModules.FirewallId;
        services.AddSingleton<IUfwObservation>(sp =>
            ModuleServiceProxy<IUfwObservation>.Create(sp.GetRequiredService<ModuleResidencyCoordinator>(), id));
        services.AddSingleton<IWindowsFirewallObservation>(sp =>
            ModuleServiceProxy<IWindowsFirewallObservation>.Create(sp.GetRequiredService<ModuleResidencyCoordinator>(), id));
    }

    internal static void MapFirewallObservation(this IEndpointRouteBuilder routes,
        Func<ObservationScope, CancellationToken, Task<FirewallReadGrant?>> authorize,
        FirewallReferenceLedger references,
        Func<FirewallReadGrant, FirewallRuleChange, CancellationToken, Task<FirewallInspection?>> inspect)
    {
        var policy = ObservationPolicy.Firewall;
        routes.MapGet(FirewallApiRoutes.Rules, (HttpContext context, CancellationToken ct) =>
            Handle(context, null, ct)).RequireAuthorization(policy.ReadPolicy);
        routes.MapPost(FirewallApiRoutes.RulePreview, (HttpContext context, FirewallRuleChange change, CancellationToken ct) =>
            Handle(context, change, ct)).RequireAuthorization(policy.ReadPolicy, ManagePolicy);

        async Task<IResult> Handle(HttpContext context, FirewallRuleChange? change, CancellationToken ct)
        {
            var services = context.RequestServices;
            var scopes = services.GetRequiredService<ObservationScopeFactory>();
            context.Response.Headers.CacheControl = "no-store";
            if (context.Request.Query.Count != 0) return Results.BadRequest();
            var scope = await scopes.CreateAsync(context.User, policy, ct);
            if (scope == null) return Results.Forbid();
            var grant = await authorize(scope, ct);
            if (grant == null || grant.Scope != scope) return Results.Forbid();

            async Task<bool> Current(FirewallReadGrant expected, CancellationToken token) =>
                expected == grant && await scopes.CreateAsync(context.User, policy, token) == scope &&
                await authorize(scope, token) == grant;

            async Task<bool> Manage(FirewallReadGrant expected, CancellationToken token) =>
                (await services.GetRequiredService<IAuthorizationService>().AuthorizeAsync(context.User, null, ManagePolicy)).Succeeded &&
                await Current(expected, token);

            var clock = services.GetRequiredService<TimeProvider>();
            var observer = new FirewallRuleObservation(services.GetRequiredService<IUfwObservation>(),
                services.GetRequiredService<IWindowsFirewallObservation>(), clock, Current);
            try
            {
                if (change != null)
                {
                    async Task<FirewallChangeEvidence?> Inspect(FirewallReadGrant target, FirewallRuleChange intent,
                        CancellationToken token) => await references.InspectAsync(target, intent,
                            await inspect(target, intent, token), token);
                    var review = new FirewallRuleReview(observer, clock, Manage, Inspect);
                    return Results.Ok(await review.PreviewRuleChangeAsync(grant, change, ct));
                }
                var snapshot = await observer.ReadAsync(grant, ct);
                ct.ThrowIfCancellationRequested();
                return Results.Ok(snapshot);
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (FirewallReviewException error)
            {
                return Results.Problem(statusCode: error.Status, title: error.Code,
                    extensions: new Dictionary<string, object?> { ["problemCode"] = error.Code });
            }
        }
    }
}
