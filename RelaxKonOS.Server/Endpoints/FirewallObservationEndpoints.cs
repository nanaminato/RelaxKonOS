using RelaxKonOS.Protocol.Firewall;
using RelaxKonOS.Server.Firewall;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.ServerModule.Firewall.Contracts;

namespace RelaxKonOS.Server.Endpoints;

// The isolated host maps this instead of the numbered CRUD group, never alongside it.
internal static class FirewallObservationEndpoints
{
    internal static void AddFirewallObservation(this IServiceCollection services)
    {
        const string id = RelaxKonOS.Server.Startup.ServerModules.FirewallId;
        services.AddSingleton<IUfwObservation>(sp =>
            ModuleServiceProxy<IUfwObservation>.Create(sp.GetRequiredService<ModuleResidencyCoordinator>(), id));
        services.AddSingleton<IWindowsFirewallObservation>(sp =>
            ModuleServiceProxy<IWindowsFirewallObservation>.Create(sp.GetRequiredService<ModuleResidencyCoordinator>(), id));
    }

    internal static void MapFirewallObservation(this IEndpointRouteBuilder routes,
        Func<ObservationScope, CancellationToken, Task<FirewallReadGrant?>> authorize)
    {
        var policy = ObservationPolicy.Firewall;
        routes.MapGet(FirewallApiRoutes.Rules, async (HttpContext context, ObservationScopeFactory scopes,
            IUfwObservation ufw, IWindowsFirewallObservation windows, TimeProvider clock, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (context.Request.Query.Count != 0) return Results.BadRequest();
            var scope = await scopes.CreateAsync(context.User, policy, ct);
            if (scope == null) return Results.Forbid();
            var grant = await authorize(scope, ct);
            if (grant == null || grant.Scope != scope) return Results.Forbid();

            async Task<bool> Current(FirewallReadGrant expected, CancellationToken token) =>
                expected == grant && await scopes.CreateAsync(context.User, policy, token) == scope &&
                await authorize(scope, token) == grant;

            var observer = new FirewallRuleObservation(ufw, windows, clock, Current);
            try
            {
                var snapshot = await observer.ReadAsync(grant, ct);
                ct.ThrowIfCancellationRequested();
                return Results.Ok(snapshot);
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
        }).RequireAuthorization(policy.ReadPolicy);
    }
}
