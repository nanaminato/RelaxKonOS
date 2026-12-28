using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.Tunnels;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Tunnels;

namespace RelaxKonOS.Server.Endpoints;

internal static partial class FrpcObservationEndpoints
{
    internal static void MapTunnelRemovals(this IEndpointRouteBuilder app)
    {
        foreach (var path in new[] { TunnelApiRoutes.ReviewRemoval, TunnelApiRoutes.ApplyRemoval, TunnelApiRoutes.RemovalReceipt })
        {
            var receipt = path == TunnelApiRoutes.RemovalReceipt;
            app.MapMethods(path, [receipt ? "GET" : "POST"], async (HttpContext http, ObservationScopeFactory scopes,
                IAuthorizationService authorization, FrpcAccessStore store, ITunnelProvider provider, CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                if (http.Request.Query.Count != 0 || !receipt && !http.Request.HasJsonContentType()) return Results.BadRequest();
                var policy = ObservationPolicy.Tunnels;
                var scope = await scopes.CreateAsync(http.User, policy, ct);
                if (scope?.SessionId == null) return Results.Forbid();
                async Task<bool> Authorized() => await scopes.CreateAsync(http.User, policy, ct) == scope &&
                    (await authorization.AuthorizeAsync(http.User, null, "TunnelsManage")).Succeeded;
                try
                {
                    if (receipt)
                    {
                        if (!Guid.TryParse(http.Request.RouteValues["operationId"] as string, out var id)) return Results.BadRequest();
                        var result = await store.RemovalReceiptAsync(scope, id, ct);
                        if (!await Authorized()) return Results.Forbid();
                        return result == null ? Results.NotFound() : Results.Ok(result);
                    }
                    if (provider is not FrpTunnelProvider frp) return Results.StatusCode(503);
                    if (path == TunnelApiRoutes.ReviewRemoval)
                    {
                        var request = await http.Request.ReadFromJsonAsync<ReviewTunnelRemovalRequest>(Wire, ct);
                        if (request == null) return Results.BadRequest();
                        var review = await store.ReviewRemovalAsync(scope, request, frp.HoldStoppedAsync, Authorized, ct);
                        if (review != null) return Results.Ok(review);
                    }
                    else
                    {
                        var request = await http.Request.ReadFromJsonAsync<ApplyTunnelRemovalRequest>(Wire, ct);
                        if (request == null) return Results.BadRequest();
                        var result = await store.ApplyRemovalAsync(scope, request, frp.HoldStoppedAsync, Authorized, ct);
                        if (result != null) return Results.Ok(result);
                    }
                    return Results.Problem(statusCode: 409, title: "tunnel.removal_blocked",
                        type: "https://relaxkonos.app/problems/tunnel.removal_blocked",
                        extensions: new Dictionary<string, object?> { ["problemCode"] = "tunnel.removal_blocked" });
                }
                catch (JsonException) { return Results.BadRequest(); }
                catch (UnauthorizedAccessException) { return Results.Forbid(); }
                catch (SqliteException) { return Results.StatusCode(503); }
            }).RequireAuthorization("TunnelsManage");
        }
    }
}
