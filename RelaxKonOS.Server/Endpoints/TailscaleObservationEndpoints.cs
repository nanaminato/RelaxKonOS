using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Tailscale;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Tailscale;
using RelaxKonOS.Server.Startup.Modules;
using RelaxKonOS.ServerModule.Tailscale.Contracts;
using static RelaxKonOS.Protocol.Tailscale.TailscaleNodeState;

namespace RelaxKonOS.Server.Endpoints;

internal static class TailscaleObservationEndpoints
{
    internal const string ManagePolicy = "TailscaleManage";
    private static readonly JsonSerializerOptions Wire = new(RelaxKonOsJsonOptions.Default)
    {
        AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        PropertyNameCaseInsensitive = false, NumberHandling = JsonNumberHandling.Strict
    };

    internal static void AddTailscaleObservation(this IServiceCollection services) =>
        services.AddSingleton(sp => ModuleServiceProxy<ITailscaleNodeReader>.Create(
            sp.GetRequiredService<ModuleResidencyCoordinator>(), TailscaleModule.ModuleId));

    internal static void MapTailscaleStatus(this IEndpointRouteBuilder routes,
        Func<ObservationScope, CancellationToken, Task<Guid?>> currentGeneration)
    {
        routes.MapGet(TailscaleEndpoints.Status, async (HttpContext http, ObservationScopeFactory scopes,
            ITailscaleNodeReader reader, IHostElevationSessionStore grants, TimeProvider clock, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (http.Request.Query.Count != 0) return Results.BadRequest();
            var actor = http.User;
            var grant = await ReadGrantAsync(http, actor, scopes, grants, currentGeneration, ct);
            if (grant == null) return Results.Forbid();
            var sample = await reader.ReadAsync(ct);
            if (await ReadGrantAsync(http, actor, scopes, grants, currentGeneration, ct) != grant) return Results.Forbid();
            ct.ThrowIfCancellationRequested();
            return Results.Ok(Project(sample, grant, clock.GetUtcNow()));
        }).RequireAuthorization(ObservationPolicy.Tailscale.ReadPolicy).WithTags("Tailscale");
    }

    private static async Task<TailscaleReadGrant?> ReadGrantAsync(HttpContext http, ClaimsPrincipal actor, ObservationScopeFactory scopes,
        IHostElevationSessionStore grants, Func<ObservationScope, CancellationToken, Task<Guid?>> currentGeneration,
        CancellationToken ct)
    {
        if (!ReferenceEquals(actor, http.User)) return null;
        var scope = await scopes.CreateAsync(actor, ObservationPolicy.Tailscale, ct);
        if (scope == null || scope.SubjectId == Guid.Empty || scope.DeviceId == Guid.Empty || scope.WorkspaceId == Guid.Empty)
            return null;
        var generation = await currentGeneration(scope, ct);
        if (generation == null || generation == Guid.Empty) return null;
        var manage = await http.RequestServices.GetRequiredService<IAuthorizationService>()
            .AuthorizeAsync(actor, null, ManagePolicy);
        // Session validity can change while resolving the generation or management policy.
        if (await scopes.CreateAsync(actor, ObservationPolicy.Tailscale, ct) != scope) return null;
        var details = manage.Succeeded &&
            grants.IsGranted(actor, HostElevationCapability.HostNetworkChange, TailscaleAccess.Resource);
        return ReferenceEquals(actor, http.User) ? new(scope, generation.Value, details) : null;
    }

    internal static void MapTailscaleReviewedControl(this IEndpointRouteBuilder routes,
        Func<ObservationScope, CancellationToken, Task<Guid?>> currentGeneration,
        Func<HttpContext, TailscaleReadGrant, string, CancellationToken, Task<TailscaleAccessEvidence?>> inspect)
    {
        var policy = ObservationPolicy.Tailscale;
        routes.MapGet(TailscaleEndpoints.Control, (HttpContext http, ObservationScopeFactory scopes,
            ITailscaleNodeReader reader, IHostElevationSessionStore grants, TimeProvider clock, CancellationToken ct) =>
            ReadAsync(http, scopes, reader, grants, clock, ct)).RequireAuthorization(policy.ReadPolicy);

        routes.MapPost(TailscaleEndpoints.Operations, (HttpContext http, ObservationScopeFactory scopes,
            ITailscaleNodeReader reader, IHostElevationSessionStore grants, TimeProvider clock, CancellationToken ct) =>
            ReadAsync(http, scopes, reader, grants, clock, ct, login: false)).RequireAuthorization(policy.ReadPolicy);
        routes.MapPost(TailscaleEndpoints.LoginOperations, (HttpContext http, ObservationScopeFactory scopes,
            ITailscaleNodeReader reader, IHostElevationSessionStore grants, TimeProvider clock, CancellationToken ct) =>
            ReadAsync(http, scopes, reader, grants, clock, ct, login: true)).RequireAuthorization(policy.ReadPolicy);

        routes.MapGet(TailscaleEndpoints.LoginChallenge,
            (Guid operationId, HttpContext http, ObservationScopeFactory scopes, ITailscaleNodeReader reader,
                IHostElevationSessionStore grants, TimeProvider clock, CancellationToken ct) =>
                ReadAsync(http, scopes, reader, grants, clock, ct, true, operationId, challenge: true))
            .RequireAuthorization(policy.ReadPolicy);

        foreach (var loginRoute in new[] { false, true })
        {
            routes.MapGet(loginRoute ? TailscaleEndpoints.LoginRecovery : TailscaleEndpoints.Recovery,
                (Guid operationId, HttpContext http, ObservationScopeFactory scopes, ITailscaleNodeReader reader,
                    IHostElevationSessionStore grants, TimeProvider clock, CancellationToken ct) =>
                    ReadAsync(http, scopes, reader, grants, clock, ct, loginRoute, operationId, recovery: true))
                .RequireAuthorization(policy.ReadPolicy);
            routes.MapPost(loginRoute ? TailscaleEndpoints.LoginClose : TailscaleEndpoints.Close,
                (Guid operationId, HttpContext http, ObservationScopeFactory scopes, ITailscaleNodeReader reader,
                    IHostElevationSessionStore grants, TimeProvider clock, CancellationToken ct) =>
                    ReadAsync(http, scopes, reader, grants, clock, ct, loginRoute, operationId, recovery: true))
                .RequireAuthorization(policy.ReadPolicy);
            routes.MapPost(loginRoute ? TailscaleEndpoints.LoginExecute : TailscaleEndpoints.Execute,
                (Guid operationId, HttpContext http, ObservationScopeFactory scopes, ITailscaleNodeReader reader,
                    IHostElevationSessionStore grants, TimeProvider clock, CancellationToken ct) =>
                    ReadAsync(http, scopes, reader, grants, clock, ct, loginRoute, operationId, true))
                .RequireAuthorization(policy.ReadPolicy);
            routes.MapGet(loginRoute ? TailscaleEndpoints.LoginOperation : TailscaleEndpoints.Operation,
                (Guid operationId, HttpContext http, ObservationScopeFactory scopes, ITailscaleNodeReader reader,
                    IHostElevationSessionStore grants, TimeProvider clock, CancellationToken ct) =>
                    ReadAsync(http, scopes, reader, grants, clock, ct, loginRoute, operationId))
                .RequireAuthorization(policy.ReadPolicy);
        }

        async Task<IResult> ReadAsync(HttpContext http, ObservationScopeFactory scopes,
            ITailscaleNodeReader reader, IHostElevationSessionStore grants, TimeProvider clock, CancellationToken ct,
            bool? login = null, Guid? operationId = null, bool execute = false, bool challenge = false, bool recovery = false)
        {
            http.Response.Headers.CacheControl = "no-store";
            if (http.Request.Query.Count != 0) return Results.BadRequest();
            var actor = http.User;
            var grant = await ReadGrantAsync(http, actor, scopes, grants, currentGeneration, ct);
            if (grant == null) return Results.Forbid();
            async Task<bool> Current(TailscaleReadGrant expected, CancellationToken token) =>
                grant == expected && await ReadGrantAsync(http, actor, scopes, grants, currentGeneration, token) == expected;
            var review = new TailscaleControlReview(reader, clock, Current,
                (subject, instance, token) => inspect(http, subject, instance, token));
            try
            {
                if (login == null) return Results.Ok(await review.ReadAsync(grant, ct));
                if (!grant.Manage) return Results.Problem(statusCode: 403, title: "tailscale.elevation_required",
                    extensions: new Dictionary<string, object?> { ["problemCode"] = "tailscale.elevation_required" });
                if (execute && !http.Request.HasJsonContentType()) return Results.BadRequest();
                if (operationId is Guid id)
                {
                    if (id == Guid.Empty) return Results.BadRequest();
                    if (recovery)
                    {
                        if (!await Current(grant, ct)) return Results.Forbid();
                        var response = await RecoverAsync(http, actor, grant, login.Value, id, Current, ct);
                        return await Current(grant, ct) ? response : Results.Forbid();
                    }
                    if (challenge)
                    {
                        http.Response.Headers["Referrer-Policy"] = "no-referrer";
                        var reference = await review.ChallengeScopeAsync(grant, ct);
                        var service = http.RequestServices.GetRequiredService<ITailscaleLogin>();
                        var response = await service.ReadReviewedChallengeAsync(actor, id, reference, ct);
                        if (await review.ChallengeScopeAsync(grant, ct) != reference ||
                            response.ExpiresAt <= clock.GetUtcNow()) return Results.Conflict();
                        return Results.Ok(response);
                    }
                    var execution = execute ? await http.Request.ReadFromJsonAsync<TailscaleScopedExecution>(Wire, ct) : null;
                    if (execute && (execution?.Plan?.Request.OperationId != id || !execution.Confirmed ||
                        (execution.Plan.Request.Action == "login") != login.Value)) return Results.BadRequest();

                    async Task<TailscaleControlApproval> Verify(CancellationToken token)
                    {
                        try { return await review.RevalidateAsync(grant, execution!.Plan, token); }
                        catch (UnauthorizedAccessException)
                        {
                            throw new TailscaleControlException(403, "tailscale.elevation_required");
                        }
                    }

                    if (!await Current(grant, ct)) return Results.Forbid();
                    IResult result;
                    if (login.Value)
                    {
                        var service = http.RequestServices.GetRequiredService<ITailscaleLogin>();
                        var operation = execution == null ? await service.GetAsync(actor, id, ct)
                            : await service.ExecuteReviewedAsync(actor, execution, async token => (await Verify(token)).Revision, ct);
                        result = Results.Ok(new TailscaleScopedLoginReceipt(id, operation.State, operation.Closure != null));
                    }
                    else
                    {
                        var service = http.RequestServices.GetRequiredService<ITailscaleControl>();
                        var operation = execution == null ? await service.GetAsync(actor, id, ct)
                            : await service.ExecuteReviewedAsync(actor, execution, Verify, ct);
                        result = Results.Ok(new TailscaleScopedReceipt(id, operation.Action, operation.State, operation.Closure != null));
                    }
                    return await Current(grant, ct) ? result : Results.Forbid();
                }
                if (!http.Request.HasJsonContentType()) return Results.BadRequest();
                var request = await http.Request.ReadFromJsonAsync<TailscaleScopedPrepare>(Wire, ct);
                if (request == null || (request.Action == "login") != login.Value) return Results.BadRequest();
                return Results.Ok(await review.PrepareAsync(grant, request, ct));
            }
            catch (JsonException) { return Results.BadRequest(); }
            catch (TailscaleControlException error)
            {
                // A failed operation can also disclose login, recovery or node state.
                if (!await Current(grant, ct)) return Results.Forbid();
                return Results.Problem(statusCode: error.StatusCode, title: error.ProblemCode,
                    extensions: new Dictionary<string, object?> { ["problemCode"] = error.ProblemCode });
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
        }
    }

    private static async Task<IResult> RecoverAsync(HttpContext http, ClaimsPrincipal actor, TailscaleReadGrant grant, bool login, Guid id,
        Func<TailscaleReadGrant, CancellationToken, Task<bool>> current, CancellationToken ct)
    {
        string Sign(string revision, DateTimeOffset expiresAt) =>
            TailscaleControlReview.RecoveryReference(grant, id, login, revision, expiresAt);
        IResult Preview(string state, bool closed, bool canClose, string? revision, DateTimeOffset? expiry)
        {
            var token = !closed && canClose && revision != null && expiry.HasValue ? Sign(revision, expiry.Value) : null;
            var result = new TailscaleScopedRecovery(id, login, state, closed, token, token == null ? null : expiry);
            result.OnDeserialized();
            return Results.Ok(result);
        }

        if (HttpMethods.IsGet(http.Request.Method))
        {
            if (login)
            {
                var snapshot = await http.RequestServices.GetRequiredService<ITailscaleLogin>().ReadRecoveryAsync(actor, id, ct);
                return Preview(snapshot.Observation?.BackendState ?? "Unavailable", snapshot.Closure != null,
                    snapshot.CanClose, snapshot.Observation?.Revision, snapshot.ExpiresAt);
            }
            var control = await http.RequestServices.GetRequiredService<ITailscaleControl>().ReadRecoveryAsync(actor, id, ct);
            var state = control.Observation switch
            {
                null => "Unavailable",
                { Authenticated: false } => "Unauthenticated",
                { Connected: true } => "Running",
                _ => "Stopped"
            };
            return Preview(state, control.Closure != null, control.CanClose, control.Observation?.Revision, control.ExpiresAt);
        }

        if (!http.Request.HasJsonContentType()) return Results.BadRequest();
        var request = await http.Request.ReadFromJsonAsync<TailscaleScopedClose>(Wire, ct);
        if (!await current(grant, ct)) return Results.Forbid();
        if (request?.OperationId != id || !request.Confirmed || request.ReviewId is not { Length: 64 } ||
            !request.ReviewId.All(char.IsAsciiHexDigitUpper)) return Results.BadRequest();
        async Task<bool> Verify(string revision, DateTimeOffset expiry, CancellationToken token) =>
            Sign(revision, expiry) == request.ReviewId && await current(grant, token);
        if (login)
        {
            var operation = await http.RequestServices.GetRequiredService<ITailscaleLogin>().CloseReviewedAsync(actor, id, Verify, ct);
            return Results.Ok(new TailscaleScopedLoginReceipt(id, operation.State, operation.Closure != null));
        }
        var result = await http.RequestServices.GetRequiredService<ITailscaleControl>().CloseReviewedAsync(actor, id, Verify, ct);
        return Results.Ok(new TailscaleScopedReceipt(id, result.Action, result.State, result.Closure != null));
    }

    private static Observation<TailscaleNodeItem> Project(TailscaleNodeSample sample, TailscaleReadGrant grant, DateTimeOffset now)
    {
        sample.OnDeserialized();
        var details = grant.Manage;
        static ObservationSource Gap(string source, string code, bool unsupported = false) =>
            new(source, unsupported ? ObservationSourceStatus.Unsupported : ObservationSourceStatus.Failed,
                [new(source, code, !unsupported)]);
        static ObservationSource Ok(string source) => new(source, ObservationSourceStatus.Succeeded, []);
        const string service = "tailscale.service", status = "tailscale.status", peers = "tailscale.peers";
        if (sample.State == Unsupported)
            return new(ObservationSummary.Create(now, [Gap(service, "unsupported", true)]), []);

        var sources = new List<ObservationSource>
        {
            sample.Service == TailscaleServiceState.Unknown ? Gap(service, "service_unknown") : Ok(service)
        };
        var problem = sample.State switch
        {
            TimedOut => "timeout",
            Changed => "observation_changed",
            Unreachable => "unreachable",
            InvalidResponse => "invalid_response",
            _ => null
        };
        if (problem != null) sources.Add(Gap(status, problem));
        else if (sample.Status != null) sources.Add(Ok(status));
        if (details && sample.Status?.Self != null)
            sources.Add(sample.PeersComplete ? Ok(peers) : Gap(peers, "peer_coverage_unknown"));

        var summary = ObservationSummary.Create(now, sources);
        if (summary.Outcome == ObservationOutcome.Unavailable) return new(summary, []);
        var visible = details ? sample.Status : null;
        var item = new TailscaleNodeItem(sample.State, sample.Service, !details,
            TailscaleControlReview.Reference(grant, sample), sample.Status?.Version,
            visible?.Self, visible?.TailnetName, visible?.Account, visible?.Peers);
        item.OnDeserialized();
        return new(summary, [item]);
    }
}
