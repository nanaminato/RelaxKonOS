using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Tunnels;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Tunnels;

namespace RelaxKonOS.Server.Endpoints;

// Isolated pilot host only. Grant administration is separate from these application routes.
internal static class FrpcObservationEndpoints
{
    private static readonly JsonSerializerOptions Wire = new(RelaxKonOsJsonOptions.Default)
    {
        AllowDuplicateProperties = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        PropertyNameCaseInsensitive = false, RespectRequiredConstructorParameters = true,
        NumberHandling = JsonNumberHandling.Strict
    };

    internal static void MapFrpcObservation(this IEndpointRouteBuilder app)
    {
        foreach (var path in new[] { TunnelApiRoutes.Instances, TunnelApiRoutes.Drafts, TunnelApiRoutes.InstanceProxies,
            TunnelApiRoutes.Bind, TunnelApiRoutes.Unbind })
        {
            var write = path is TunnelApiRoutes.Bind or TunnelApiRoutes.Unbind;
            app.MapMethods(path, [write ? "POST" : "GET"], async (HttpContext http, ObservationScopeFactory scopes,
                FrpcObserver observer, FrpcAccessStore store, IAuthorizationService authorization, CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                if (http.Request.Query.Count != 0 || write && !http.Request.HasJsonContentType()) return Results.BadRequest();
                var policy = ObservationPolicy.Tunnels;
                var scope = await scopes.CreateAsync(http.User, policy, ct);
                if (scope?.SessionId == null) return Results.Forbid();
                async Task<bool> Manage() => (await authorization.AuthorizeAsync(http.User, null, "TunnelsManage")).Succeeded;
                var manage = await Manage();
                async Task<bool> Current() => await scopes.CreateAsync(http.User, policy, ct) == scope && await Manage() == manage;
                async Task<bool> CanManage(CancellationToken _) => manage && await Current();
                if (write && !manage) return Results.Forbid();
                try
                {
                    object? result;
                    if (path == TunnelApiRoutes.Drafts) result = await store.DraftsAsync(scope, ct);
                    else if (path == TunnelApiRoutes.Instances)
                        result = await observer.InventoryAsync(store, scope, manage, Current, ct);
                    else
                    {
                        var bind = path == TunnelApiRoutes.Bind
                            ? await http.Request.ReadFromJsonAsync<BindFrpcProfileRequest>(Wire, ct) : null;
                        var unlink = path == TunnelApiRoutes.Unbind
                            ? await http.Request.ReadFromJsonAsync<UnbindFrpcProfileRequest>(Wire, ct) : null;
                        var reference = bind?.InstanceRef ?? unlink?.InstanceRef ?? http.Request.RouteValues["instanceRef"] as string;
                        if (!FrpcInstanceDto.ValidReference(reference) || bind != null &&
                            (bind.ProfileId == Guid.Empty || bind.ProfileRevision <= 0 || bind.Revision is not { Length: 64 } ||
                             !bind.Revision.All(char.IsAsciiHexDigitUpper)) || unlink?.BindingId == Guid.Empty)
                            return Results.BadRequest();
                        var row = await observer.LocateAsync(store, scope, reference!, ct);
                        if (row == null || !await Current() || write && !row.CanBind) return Results.Forbid();
                        if (bind != null)
                        {
                            var id = await store.BindAsync(scope, row.Target, new(bind.ProfileId, bind.ProfileRevision,
                                reference![64..], bind.Revision), observer, CanManage, ct);
                            result = id == null ? null : new FrpcBindingReceipt(reference!, id.Value, false, bind.ProfileId, bind.ProfileRevision);
                        }
                        else if (unlink != null)
                        {
                            // Removal addresses the platform binding, even when its service is offline.
                            result = await store.UnbindAsync(scope, row.Target, unlink.BindingId, CanManage, ct)
                                ? new FrpcBindingReceipt(reference!, unlink.BindingId, true, null, null) : null;
                        }
                        else
                        {
                            var view = await observer.ReadAsync(scope, row.Target, store.AuthorizeAsync, reference![64..], ct);
                            if (view == null) return Results.Conflict();
                            await store.AuditReadAsync(scope, row, ct);
                            if (view.Configuration is not { } config) return Results.StatusCode(503);
                            result = new FrpcProxyView(reference, view.Instance.Revision, config.ServerRef, config.ServerPort,
                                config.TokenDeclared, config.Proxies.Select(p =>
                                    new FrpcProxyDto(p.Name, p.Protocol, p.LocalPort, p.RemotePort)).ToArray());
                        }
                    }
                    if (!await Current()) return Results.Forbid();
                    ct.ThrowIfCancellationRequested();
                    return result == null ? Results.Conflict() : Results.Ok(result);
                }
                catch (JsonException) { return Results.BadRequest(); }
                catch (UnauthorizedAccessException) { return Results.Forbid(); }
                catch (Exception e) when (e is IOException or Microsoft.Data.Sqlite.SqliteException or TimeoutException)
                { return Results.StatusCode(503); }
            }).RequireAuthorization(write ? "TunnelsManage" : "TunnelsRead");
        }
    }
}
