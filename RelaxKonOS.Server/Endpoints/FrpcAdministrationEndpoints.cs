using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Tunnels;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Tunnels;

namespace RelaxKonOS.Server.Endpoints;

internal static partial class FrpcObservationEndpoints
{
    internal static bool SupportsGrant(FrpcOwner owner, string? access) => owner switch
    {
        FrpcOwner.LinuxSystemd => access is "read" or "bind" or "publish",
        FrpcOwner.WindowsComponent => access is "read" or "bind",
        _ => false
    };

    internal static void MapFrpcAdministration(this IEndpointRouteBuilder app)
    {
        foreach (var path in new[] { TunnelApiRoutes.GrantAccess, TunnelApiRoutes.RevokeAccess })
        {
            app.MapPost(path, async (HttpContext http, ObservationScopeFactory scopes, FrpcAccessStore store,
                IHostElevationSessionStore grants, IServerModeResolver mode, IAuthorizationService authorization,
                TimeProvider clock, CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                if (!(OperatingSystem.IsLinux() || OperatingSystem.IsWindows()) || mode.Mode != ServerMode.System ||
                    !mode.Supports(ServerHostFeature.Tunnels) ||
                    !mode.Supports(ServerHostFeature.PrivilegedOperations)) return Results.Forbid();
                if (http.Request.Query.Count != 0 || !http.Request.HasJsonContentType()) return Results.BadRequest();
                var owner = OperatingSystem.IsWindows() ? FrpcOwner.WindowsComponent : FrpcOwner.LinuxSystemd;
                var principal = http.User;
                var scope = await scopes.CreateAsync(principal, ObservationPolicy.Tunnels, ct);
                if (scope?.SessionId == null || scope.AppId != null) return Results.Forbid();
                async Task<bool> Authorized(string target, CancellationToken token) =>
                    ReferenceEquals(http.User, principal) && await scopes.CreateAsync(principal, ObservationPolicy.Tunnels, token) == scope &&
                    (await authorization.AuthorizeAsync(principal, null, "TunnelsManage")).Succeeded &&
                    ReferenceEquals(http.User, principal) && grants.IsGranted(principal, HostElevationCapability.FrpcInstanceAccess, target);

                try
                {
                    if (path == TunnelApiRoutes.RevokeAccess)
                    {
                        var revoke = await http.Request.ReadFromJsonAsync<RevokeFrpcAccessRequest>(Wire, ct);
                        if (revoke is not { Confirmed: true } || !GrantFrpcAccessRequest.ValidElevationTarget(revoke.ElevationTarget()))
                            return Results.BadRequest();
                        if (!await Authorized(revoke.ElevationTarget(), ct)) return Results.Forbid();
                        var removed = await store.RevokeAsync(scope, scope,
                            new(owner, revoke.ServiceId.ToString("N")), revoke.Generation,
                            (_, _, _, token) => Authorized(revoke.ElevationTarget(), token), ct);
                        if (!await Authorized(revoke.ElevationTarget(), ct)) return Results.Forbid();
                        return removed ? Results.Ok(new FrpcAccessReceipt(revoke.Generation, true)) : Results.Conflict();
                    }

                    var grant = await http.Request.ReadFromJsonAsync<GrantFrpcAccessRequest>(Wire, ct);
                    if (grant is not { Confirmed: true } || !SupportsGrant(owner, grant.Access) ||
                        !GrantFrpcAccessRequest.ValidElevationTarget(grant.ElevationTarget())) return Results.BadRequest();
                    var expires = DateTimeOffset.FromUnixTimeSeconds(grant.Expires);
                    var now = clock.GetUtcNow();
                    if (expires <= now || expires > now.AddDays(1)) return Results.BadRequest();
                    if (!await Authorized(grant.ElevationTarget(), ct)) return Results.Forbid();
                    var rights = grant.Access switch
                    {
                        "read" => FrpcAccess.Read,
                        "bind" => FrpcAccess.Read | FrpcAccess.Bind,
                        _ => FrpcAccess.Read | FrpcAccess.Bind | FrpcAccess.Publish
                    };
                    var assignment = new FrpcAssignment(scope, new(owner, grant.ServiceId.ToString("N")),
                        rights, expires) { RequestId = grant.RequestId };
                    var generation = await store.AssignAsync(scope, assignment,
                        (_, _, token) => Authorized(grant.ElevationTarget(), token), ct);
                    if (!await Authorized(grant.ElevationTarget(), ct)) return Results.Forbid();
                    return generation == null ? Results.Conflict() : Results.Ok(new FrpcAccessReceipt(generation.Value, false));
                }
                catch (JsonException) { return Results.BadRequest(); }
                catch (UnauthorizedAccessException) { return Results.Forbid(); }
                catch (Exception e) when (e is IOException or Microsoft.Data.Sqlite.SqliteException or TimeoutException)
                { return Results.StatusCode(503); }
            }).RequireAuthorization("TunnelsManage");
        }
    }
}
