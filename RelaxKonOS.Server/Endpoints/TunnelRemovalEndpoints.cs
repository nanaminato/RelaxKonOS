using System.Text.Json;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Tunnels;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Tunnels;

namespace RelaxKonOS.Server.Endpoints;

internal static partial class FrpcObservationEndpoints
{
    internal static void MapTunnelRemovals(this IEndpointRouteBuilder app)
    {
        foreach (var path in new[] { TunnelApiRoutes.ReviewRemoval, TunnelApiRoutes.ApplyRemoval, TunnelApiRoutes.RemovalReceipt,
                     TunnelApiRoutes.ReviewUninstall, TunnelApiRoutes.AuthorizeUninstall, TunnelApiRoutes.RevokeUninstall })
        {
            var receipt = path == TunnelApiRoutes.RemovalReceipt;
            var revoke = path == TunnelApiRoutes.RevokeUninstall;
            var uninstall = revoke || path == TunnelApiRoutes.ReviewUninstall || path == TunnelApiRoutes.AuthorizeUninstall;
            app.MapMethods(path, [receipt ? "GET" : "POST"], async (HttpContext http, ObservationScopeFactory scopes,
                FrpcAccessStore store, CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                if (uninstall) http.Response.Headers["Referrer-Policy"] = "no-referrer";
                if (http.Request.Query.Count != 0 || !receipt && !http.Request.HasJsonContentType()) return Results.BadRequest();
                var policy = ObservationPolicy.Tunnels;
                var principal = http.User;
                if (BusinessRemovalScope.From(principal) is not { } login) return Results.Forbid();
                var access = new WorkspaceRequestAccess(http, principal, login, "TunnelsManage");
                var scope = await scopes.CreateAsync(principal, policy, ct);
                if (scope?.SessionId == null || !await access.CurrentAsync()) return Results.Forbid();
                async Task<bool> Authorized() => access.Matches() &&
                    await scopes.CreateAsync(principal, policy, ct) == scope && await access.CurrentAsync();
                try
                {
                    if (receipt)
                    {
                        if (!Guid.TryParse(http.Request.RouteValues["operationId"] as string, out var id)) return Results.BadRequest();
                        var result = await store.RemovalReceiptAsync(scope, id, ct);
                        if (!await Authorized()) return Results.Forbid();
                        return result == null ? Results.NotFound() : Results.Ok(result);
                    }
                    var handoff = uninstall && http.RequestServices.GetService<IServerModeResolver>()?.Supports(ServerHostFeature.Tunnels) == true
                        ? http.RequestServices.GetService<BusinessUninstall>() : null;
                    if (uninstall && handoff == null) return Results.Forbid();
                    if (revoke)
                    {
                        var body = await http.Request.ReadFromJsonAsync<RevokeTunnelUninstallRequest>(Wire, ct);
                        if (body?.AuthorizationId is not { } id || !TunnelApiRoutes.IsUninstallAuthorizationId(id))
                            return Results.BadRequest();
                        if (!await Authorized()) return Results.Forbid();
                        return handoff!.Revoke(login, principal, id)
                            ? Results.NoContent() : Results.NotFound();
                    }
                    if (http.RequestServices.GetRequiredService<ITunnelProvider>() is not FrpTunnelProvider frp) return Results.StatusCode(503);
                    if (path is TunnelApiRoutes.ReviewRemoval or TunnelApiRoutes.ReviewUninstall)
                    {
                        var request = await http.Request.ReadFromJsonAsync<ReviewTunnelRemovalRequest>(Wire, ct);
                        if (request == null) return Results.BadRequest();
                        var review = await store.ReviewRemovalAsync(scope, request, frp.HoldStoppedAsync, Authorized, ct, uninstall);
                        if (!await Authorized()) return Results.Forbid();
                        if (review != null) return Results.Ok(review);
                    }
                    else
                    {
                        var request = await http.Request.ReadFromJsonAsync<ApplyTunnelRemovalRequest>(Wire, ct);
                        if (request == null) return Results.BadRequest();
                        if (!uninstall)
                        {
                            var result = await store.ApplyRemovalAsync(scope, request, frp.HoldStoppedAsync, Authorized, ct);
                            if (!await Authorized()) return Results.Forbid();
                            if (result != null) return Results.Ok(result);
                        }
                        else if (await Authorized() && store.ReadRemovalReview(scope, request, uninstall: true) is { } draft)
                        {
                            using var lease = await frp.HoldStoppedAsync(draft.Target.ProfileId, draft.Mode, ct);
                            if (lease != null && await Authorized() &&
                                handoff!.AuthorizeTunnel(principal, draft, frp.HoldStoppedAsync, ct) is { } result)
                                return Results.Ok(result);
                        }
                    }
                    return Results.Problem(statusCode: 409, title: "tunnel.removal_blocked",
                        type: "https://relaxkonos.app/problems/tunnel.removal_blocked",
                        extensions: new Dictionary<string, object?> { ["problemCode"] = "tunnel.removal_blocked" });
                }
                catch (JsonException) { return Results.BadRequest(); }
                catch (UnauthorizedAccessException) { return Results.Forbid(); }
                catch (SqliteException) { return Results.StatusCode(503); }
            }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(8192))
                .RequireAuthorization("TunnelsManage");
        }
    }
}
