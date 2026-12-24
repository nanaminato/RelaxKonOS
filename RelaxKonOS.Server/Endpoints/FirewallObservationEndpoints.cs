using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Protocol.Firewall;
using RelaxKonOS.Server.Firewall;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.ServerModule.Firewall.Contracts;

namespace RelaxKonOS.Server.Endpoints;

// Native rules and policy share the same scoped observation and revision checks.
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
        Func<FirewallReadGrant, FirewallRuleChange, CancellationToken, Task<FirewallInspection?>> inspect,
        Func<FirewallReadGrant, FirewallPolicyIntent, CancellationToken, Task<FirewallPolicyEvidence?>> inspectPolicy)
    {
        var policy = ObservationPolicy.Firewall;
        routes.MapGet(FirewallApiRoutes.Rules, (HttpContext context, CancellationToken ct) =>
            Handle(context, null, ct)).RequireAuthorization(policy.ReadPolicy);
        routes.MapPost(FirewallApiRoutes.RulePreview, (HttpContext context, FirewallRuleChange change, CancellationToken ct) =>
            Handle(context, change, ct)).RequireAuthorization(policy.ReadPolicy, ManagePolicy);

        routes.MapPost(FirewallApiRoutes.RuleApply, (HttpContext context, FirewallOperationRequest request, CancellationToken ct) =>
            Handle(context, null, ct, request)).RequireAuthorization(policy.ReadPolicy, ManagePolicy);
        routes.MapGet(FirewallApiRoutes.Operation, (HttpContext context, Guid operationId, CancellationToken ct) =>
            Handle(context, null, ct, operationId: operationId)).RequireAuthorization(policy.ReadPolicy, ManagePolicy);

        routes.MapGet(FirewallApiRoutes.Policy, (HttpContext context, CancellationToken ct) =>
            Handle(context, null, ct, policyRead: true)).RequireAuthorization(policy.ReadPolicy);
        routes.MapPost(FirewallApiRoutes.PolicyPreview, (HttpContext context, FirewallPolicyIntent intent, CancellationToken ct) =>
            Handle(context, null, ct, policyIntent: intent)).RequireAuthorization(policy.ReadPolicy, ManagePolicy);
        routes.MapPost(FirewallApiRoutes.PolicyApply, (HttpContext context, FirewallPolicyRequest body, CancellationToken ct) =>
            Handle(context, null, ct, policyRequest: body)).RequireAuthorization(policy.ReadPolicy, ManagePolicy);
        routes.MapGet(FirewallApiRoutes.PolicyOperation, (HttpContext context, Guid operationId, CancellationToken ct) =>
            Handle(context, null, ct, policyOperation: operationId)).RequireAuthorization(policy.ReadPolicy, ManagePolicy);

        async Task<IResult> Handle(HttpContext context, FirewallRuleChange? change, CancellationToken ct,
            FirewallOperationRequest? request = null, Guid? operationId = null, bool policyRead = false,
            FirewallPolicyIntent? policyIntent = null, FirewallPolicyRequest? policyRequest = null, Guid? policyOperation = null)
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
                if (policyRead)
                {
                    var allowed = await Manage(grant, ct);
                    var (rules, state) = await observer.ObserveAsync(grant, ct);
                    if (allowed && !await Manage(grant, ct)) return Results.Forbid();
                    var revision = state.Supported ? rules.RuleSetRevision : null;
                    return Results.Ok(new FirewallPolicyObservation(rules.Rules.Summary, revision,
                        state.Project(), allowed && revision != null));
                }
                if (policyIntent != null || policyRequest != null || policyOperation != null)
                {
                    if (policyOperation == Guid.Empty) return Results.BadRequest();
                    var review = new FirewallPolicyReview(observer, clock, (g, _, token) => Manage(g, token), inspectPolicy);
                    if (policyIntent != null)
                    {
                        var preview = await review.PreviewAsync(grant, policyIntent, ct);
                        return Results.Ok(new FirewallPolicyReviewResult(preview.Change, preview.Before.Project(),
                            preview.Blockers, preview.ReviewId, preview.ExpiresAt));
                    }
                    Task<bool> Elevated(FirewallReadGrant expected, HostElevationCapability capability, string target,
                        CancellationToken token)
                    {
                        token.ThrowIfCancellationRequested();
                        return Task.FromResult(expected == grant && services.GetRequiredService<IHostElevationSessionStore>()
                            .IsGranted(context.User, capability, target));
                    }
                    var deployment = new ReviewedPolicyDeployment(review,
                        new(references, services.GetRequiredService<IDataProtectionProvider>(), clock),
                        services.GetService<IConditionalFirewallHost<VerifiedFirewallPolicy>>()
                            ?? throw new FirewallReviewException("firewall.operation_unavailable", 503), clock, Manage, Elevated);
                    var receipt = policyRequest != null
                        ? await deployment.ApplyPolicyAsync(grant, policyRequest, ct)
                        : await deployment.GetOperationAsync(grant, policyOperation!.Value, ct);
                    if (receipt == null) throw new FirewallReviewException("firewall.receipt_unknown", 404);
                    return Results.Ok(receipt);
                }
                if (change != null || request != null || operationId != null)
                {
                    async Task<FirewallChangeEvidence?> Inspect(FirewallReadGrant target, FirewallRuleChange intent,
                        CancellationToken token) => await references.InspectAsync(target, intent,
                            await inspect(target, intent, token), token);
                    var review = new FirewallRuleReview(observer, clock, Manage, Inspect);
                    if (change != null) return Results.Ok(await review.PreviewRuleChangeAsync(grant, change, ct));
                    if (operationId == Guid.Empty) return Results.BadRequest();

                    Task<bool> Elevated(FirewallReadGrant expected, FirewallOperationRequest operation, CancellationToken token)
                    {
                        token.ThrowIfCancellationRequested();
                        return Task.FromResult(expected == grant && services.GetRequiredService<IHostElevationSessionStore>()
                            .IsGranted(context.User, HostElevationCapability.FirewallRuleApply, operation.ElevationTarget()));
                    }
                    var journal = new FirewallOperationJournal<VerifiedFirewallChange>(references, services.GetRequiredService<IDataProtectionProvider>(), clock);
                    var deployment = new ReviewedFirewallDeployment(review, journal,
                        services.GetService<IConditionalFirewallHost<VerifiedFirewallChange>>()
                            ?? throw new FirewallReviewException("firewall.operation_unavailable", 503), clock, Manage, Elevated);
                    var receipt = request != null
                        ? await deployment.ApplyRuleChangeAsync(grant, request, ct)
                        : await deployment.GetOperationAsync(grant, operationId!.Value, ct);
                    if (receipt == null) throw new FirewallReviewException("firewall.receipt_unknown", 404);
                    return Results.Ok(receipt);
                }
                var controller = await Manage(grant, ct);
                var snapshot = await observer.ReadAsync(grant, ct);
                if (controller)
                {
                    if (!await Manage(grant, ct)) return Results.Forbid();
                    snapshot = FirewallRuleObservation.ForController(snapshot);
                }
                ct.ThrowIfCancellationRequested();
                return Results.Ok(snapshot);
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (Exception error) when (error is SqliteException or CryptographicException or InvalidDataException or
                JsonException or IOException or TimeoutException or FirewallExecutionException or FirewallRulesUnavailableException)
            {
                ct.ThrowIfCancellationRequested();
                return Results.Problem(statusCode: 503, title: "firewall.operation_unavailable",
                    extensions: new Dictionary<string, object?> { ["problemCode"] = "firewall.operation_unavailable" });
            }
            catch (FirewallReviewException error)
            {
                return Results.Problem(statusCode: error.Status, title: error.Code,
                    extensions: new Dictionary<string, object?> { ["problemCode"] = error.Code });
            }
        }
    }
}
