using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Server.Components;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Protocol.Databases;
using RelaxKonOS.Protocol.Installations;
using RelaxKonOS.Server.Databases;
using RelaxKonOS.Server.Installations;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.ServerModule.Database.Contracts;

namespace RelaxKonOS.Server.Endpoints;

internal static class DatabaseEndpoints
{
    internal static void MapDatabaseCredentialEndpoints(this IEndpointRouteBuilder endpoints, bool supervised = false)
    {
        Map(PostgreSqlRoutes.Credentials, InstallationServiceId.PostgreSqlAccounts);
        Map(MySqlRoutes.Credentials, InstallationServiceId.MySqlAccounts);

        void Map(string path, InstallationServiceId id) =>
            endpoints.MapPost(path, async (PostgreSqlCredentialRequest request, HttpContext http,
                IDatabaseQueryHost queries, PostgreSqlCredentialStore credentials, IAuthorizationService authorization,
                IHostElevationSessionStore elevations, CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                var actor = http.User;
                if (!InstallationEndpoints.CanInstall(actor, id)) return Results.Forbid();
                var hosts = supervised ? http.RequestServices.GetRequiredService<ModuleHostSupervisor>() : null;
                using var lease = hosts?.AcquireConnection(Startup.ServerModules.DatabaseId, trustedProvider: true);
                if (supervised && lease is null) return Results.StatusCode(503);
                var capability = InstallationEndpoints.Capability(id);
                var target = InstallationEndpoints.Target(id);
                bool Elevated() => elevations.IsGranted(actor, capability, target);
                async Task<bool> Current()
                {
                    ct.ThrowIfCancellationRequested();
                    if (!ReferenceEquals(actor, http.User) || !InstallationEndpoints.CanInstall(actor, id) ||
                        !(await authorization.AuthorizeAsync(actor, http, "DatabasesManage")).Succeeded ||
                        !ReferenceEquals(actor, http.User) || !Elevated() || !ReferenceEquals(actor, http.User)) return false;
                    if (hosts is null) return true;
                    using var active = hosts.AcquireConnection(Startup.ServerModules.DatabaseId, trustedProvider: true);
                    return active != null && active.GenerationId == lease!.GenerationId &&
                        !lease.Stopping.IsCancellationRequested && hosts.CanAccessDatabaseObservation(actor);
                }

                if (!Elevated()) return Results.Problem(statusCode: 403, title: "elevation-required");
                if (!await Current()) return Results.Forbid();
                var mysql = id == InstallationServiceId.MySqlAccounts;
                if (request.InstanceId == Guid.Empty || request.Reference == Guid.Empty ||
                    !(mysql ? MySqlAccountCommand.Password(request.Password) : PostgreSqlAccountValidation.Password(request.Password)))
                    return Results.Problem(statusCode: 400, title: "database.credential_invalid");
                try
                {
                    bool valid;
                    if (mysql)
                    {
                        var state = await queries.ReadMySqlAsync(ct);
                        valid = state.Installed && state.InstanceId == request.InstanceId && state.PendingOperationId is null;
                    }
                    else
                    {
                        var state = await queries.ReadPostgreSqlAsync(request.InstanceId, ct);
                        valid = state.Installed && state.Managed && !state.DataDeleted && !state.PackageRemoved &&
                            state.InstanceId == request.InstanceId && state.PendingOperationId is null;
                    }
                    if (!await Current()) return Results.Forbid();
                    if (!valid) return Results.Problem(statusCode: 409, title: "database.instance_invalid");
                    var staged = await credentials.StageAsync(request, InstallationEndpoints.Actor(actor), Current, ct);
                    return await Current() ? Results.Ok(staged) : Results.Forbid();
                }
                catch (UnauthorizedAccessException) { return Results.Forbid(); }
                catch (ComponentLifecycleException) { return Results.StatusCode(503); }
            }).RequireAuthorization("DatabasesManage");
    }

    internal static async Task<bool> CanReadAsync(IAuthorizationService authorization, System.Security.Claims.ClaimsPrincipal actor) =>
        (await authorization.AuthorizeAsync(actor, null, "DatabasesRead")).Succeeded &&
        (await authorization.AuthorizeAsync(actor, null, RuntimeCatalogEndpoints.ReadPolicy)).Succeeded;

    internal static void ProtectDatabaseRead(this RouteHandlerBuilder route) =>
        route.RequireAuthorization("DatabasesRead", RuntimeCatalogEndpoints.ReadPolicy)
            .AddEndpointFilter(async (context, next) =>
            {
                var http = context.HttpContext;
                http.Response.Headers.CacheControl = "no-store";
                var actor = http.User;
                var result = await next(context);
                http.RequestAborted.ThrowIfCancellationRequested();
                return await CanReadAsync(http.RequestServices.GetRequiredService<IAuthorizationService>(), actor) &&
                    ReferenceEquals(http.User, actor) ? result : Results.Forbid();
            });

    internal static void MapDatabaseObservationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPostgreSqlObservationEndpoints();
        endpoints.MapGet(MySqlRoutes.State,
            async (IDatabaseQueryHost queries, CancellationToken ct) =>
            {
                try { return Results.Ok(await queries.ReadMySqlAsync(ct)); }
                catch (InstallationException)
                { return Results.Problem(statusCode: 503); }
            }).ProtectDatabaseRead();
    }
}
