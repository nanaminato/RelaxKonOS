using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Databases;
using RelaxKonOS.Server.Databases;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Startup;

namespace RelaxKonOS.Server.Endpoints;

// Core owns native discovery and credentials for both bundled and supervised database modules.
internal static class DatabaseObservationEndpoints
{
    private static readonly JsonSerializerOptions Wire = new(RelaxKonOsJsonOptions.Default)
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        PropertyNameCaseInsensitive = false,
        RespectRequiredConstructorParameters = true,
        NumberHandling = JsonNumberHandling.Strict
    };

    private static DatabaseEngineKind? ParseEngine(string? segment) => segment switch
    {
        "postgresql" => DatabaseEngineKind.PostgreSql,
        "mysql" => DatabaseEngineKind.MySql,
        _ => null
    };

    internal static void MapDatabaseObservation(this IEndpointRouteBuilder app, bool supervised = false)
    {
        foreach (var path in new[] { DatabaseObservationRoutes.Instances, DatabaseObservationRoutes.TestConnection, DatabaseObservationRoutes.Objects })
        {
            var post = path != DatabaseObservationRoutes.Instances;
            app.MapMethods(path, [post ? "POST" : "GET"], async (HttpContext http, ObservationScopeFactory scopes,
                DatabaseObserver observer, IAuthorizationService authorization, CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                if (http.Request.Query.Count != 0 || post && !http.Request.HasJsonContentType()) return Results.BadRequest();
                var engine = ParseEngine(http.Request.RouteValues["engine"] as string);
                if (engine == null) return Results.BadRequest();
                var actor = http.User;
                var hosts = supervised ? http.RequestServices.GetRequiredService<ModuleHostSupervisor>() : null;
                using var lease = hosts?.AcquireConnection(Startup.ServerModules.DatabaseId, trustedProvider: true);
                if (supervised && lease == null) return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
                bool CurrentModule()
                {
                    if (!ReferenceEquals(actor, http.User)) return false;
                    if (hosts == null) return true;
                    using var active = hosts.AcquireConnection(Startup.ServerModules.DatabaseId, trustedProvider: true);
                    return active != null && active.GenerationId == lease!.GenerationId &&
                        !lease.Stopping.IsCancellationRequested && hosts.CanAccessDatabaseObservation(actor);
                }
                if (!CurrentModule()) return Results.Forbid();
                var policy = ObservationPolicy.Databases;
                var scope = await scopes.CreateAsync(actor, policy, ct);
                if (scope?.SessionId == null) return Results.Forbid();
                async Task<bool> Manage() => (await authorization.AuthorizeAsync(actor, null, "DatabasesManage")).Succeeded;
                var manage = await Manage();
                if (!CurrentModule()) return Results.Forbid();
                ObservationScope? dockerScope = null;
                async Task<bool> Current(CancellationToken token) =>
                    !token.IsCancellationRequested && ReferenceEquals(actor, http.User) &&
                    (dockerScope == null || await scopes.CreateAsync(actor, ObservationPolicy.Docker, token) == dockerScope) &&
                    await scopes.CreateAsync(actor, policy, token) == scope && await Manage() == manage && CurrentModule();
                try
                {
                    object? result;
                    if (path == DatabaseObservationRoutes.Instances)
                    {
                        var docker = http.RequestServices.GetService<DatabaseContainerDiscovery>();
                        dockerScope = docker == null ? null : await scopes.CreateAsync(actor, ObservationPolicy.Docker, ct);
                        result = await observer.ObserveInstancesAsync(scope, engine.Value, manage, Current, ct, lease?.GenerationId,
                            dockerScope == null ? null : token => docker!.ReadAsync(engine.Value, dockerScope, Current, token));
                    }
                    else if (path == DatabaseObservationRoutes.TestConnection)
                    {
                        var req = await http.Request.ReadFromJsonAsync<TestDatabaseConnectionRequest>(Wire, ct);
                        if (req == null || !DatabaseInstanceItem.ValidReference(req.InstanceRef) || req.CredentialRef == Guid.Empty)
                            return Results.BadRequest();
                        result = await observer.TestConnectionAsync(scope, engine.Value, req.InstanceRef, req.CredentialRef, Current, ct, lease?.GenerationId);
                    }
                    else
                    {
                        var req = await http.Request.ReadFromJsonAsync<ObserveDatabaseObjectsRequest>(Wire, ct);
                        if (req == null || !DatabaseInstanceItem.ValidReference(req.InstanceRef) ||
                            !DatabaseInstanceItem.ValidReference(req.ConnectionRef) || req.CredentialRef == Guid.Empty ||
                            req.ParentRef != null && !DatabaseInstanceItem.ValidDigest(req.ParentRef))
                            return Results.BadRequest();
                        result = await observer.ObserveObjectsAsync(scope, engine.Value, req.InstanceRef, req.ConnectionRef,
                            req.CredentialRef, req.ParentRef, Current, ct, lease?.GenerationId);
                    }
                    if (!await Current(ct)) return Results.Forbid();
                    ct.ThrowIfCancellationRequested();
                    return result == null ? Results.Conflict() : Results.Ok(result);
                }
                catch (JsonException) { return Results.BadRequest(); }
                catch (UnauthorizedAccessException) { return Results.Forbid(); }
                catch (Exception e) when (e is IOException or TimeoutException) { return Results.StatusCode(503); }
            }).RequireAuthorization("DatabasesRead");
        }
    }
}
