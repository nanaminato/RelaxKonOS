using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Tunnels;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Secrets;
using RelaxKonOS.Server.Tunnels;
using RelaxKonOS.ServerModule.Tunnels.Contracts;

namespace RelaxKonOS.Server.Endpoints;

// Grant administration is separate from these application routes.
internal static partial class FrpcObservationEndpoints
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
                var principal = http.User;
                var scope = await scopes.CreateAsync(principal, policy, ct);
                if (scope?.SessionId == null) return Results.Forbid();
                async Task<bool> Manage() => (await authorization.AuthorizeAsync(principal, null, "TunnelsManage")).Succeeded;
                var manage = await Manage();
                async Task<bool> Current() => ReferenceEquals(http.User, principal) && await scopes.CreateAsync(principal, policy, ct) == scope && await Manage() == manage && ReferenceEquals(http.User, principal);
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

    internal static void MapFrpcPublication(this IEndpointRouteBuilder app)
    {
        foreach (var path in new[] { TunnelApiRoutes.PublishPreview, TunnelApiRoutes.PublishApply, TunnelApiRoutes.PublicationStatus })
        {
            var write = path != TunnelApiRoutes.PublicationStatus;
            app.MapMethods(path, [write ? "POST" : "GET"], async (HttpContext http, ObservationScopeFactory scopes,
                FrpcObserver observer, FrpcAccessStore store, DataProtectionSecretStore secrets, ITunnelExecution module,
                FrpcPublicationTransaction tx, IAuthorizationService authorization, CancellationToken ct) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                if (http.Request.Query.Count != 0 || write && !http.Request.HasJsonContentType()) return Results.BadRequest();
                var policy = ObservationPolicy.Tunnels;
                var principal = http.User;
                var scope = await scopes.CreateAsync(principal, policy, ct);
                if (scope?.SessionId == null) return Results.Forbid();
                async Task<bool> Manage() => (await authorization.AuthorizeAsync(principal, null, "TunnelsManage")).Succeeded;
                if (!await Manage()) return Results.Forbid();
                async Task<bool> CanManage(CancellationToken _) =>
                    ReferenceEquals(http.User, principal) && await scopes.CreateAsync(principal, policy, ct) == scope && await Manage() && ReferenceEquals(http.User, principal);
                try
                {
                    if (path == TunnelApiRoutes.PublishPreview)
                    {
                        var req = await http.Request.ReadFromJsonAsync<PreviewFrpcPublishRequest>(Wire, ct);
                        if (req == null || !FrpcInstanceDto.ValidReference(req.InstanceRef) ||
                            req.Revision is not { Length: 64 } || !req.Revision.All(char.IsAsciiHexDigitUpper) ||
                            req.BindingId == Guid.Empty || req.ProfileRevision <= 0)
                            return Results.BadRequest();
                        var row = await observer.LocateAsync(store, scope, req.InstanceRef, ct);
                        if (row == null || !row.CanPublish || !await CanManage(ct)) return Results.Forbid();
                        if (!tx.SupportsPublication(row.Target)) return Results.StatusCode(503);
                        var intent = new FrpcPublishIntent(req.InstanceRef, req.Revision, req.BindingId, req.ProfileRevision);
                        var review = await store.PreviewPublishAsync(scope, intent, observer, secrets, module, CanManage, ct);
                        if (!await CanManage(ct)) return Results.Forbid();
                        if (review == null) return Results.Conflict();
                        return Results.Ok(new FrpcPublishReviewDto(
                            review.Intent.InstanceRef, review.Intent.Revision, review.Intent.BindingId,
                            review.Intent.ProfileRevision, review.OperationId, review.ExpiresAt,
                            review.PreviousCount, review.DesiredCount, review.Proof));
                    }
                    if (path == TunnelApiRoutes.PublishApply)
                    {
                        var req = await http.Request.ReadFromJsonAsync<ApplyFrpcPublishRequest>(Wire, ct);
                        if (req?.Review == null || !req.Confirmed) return Results.BadRequest();
                        req.Review.OnDeserialized();
                        var dto = req.Review;
                        var review = new FrpcPublishReview(
                            new FrpcPublishIntent(dto.InstanceRef, dto.Revision, dto.BindingId, dto.ProfileRevision),
                            dto.OperationId, dto.ExpiresAt, dto.PreviousCount, dto.DesiredCount, dto.Proof);
                        var result = await tx.ApplyAsync(scope, review, CanManage, ct);
                        if (!await CanManage(ct)) return Results.Forbid();
                        if (result.Commit == FrpcCommitState.NotSubmitted && result.Outcome == FrpcPublishOutcome.Denied)
                            return Results.Forbid();
                        return Results.Ok(MapReceipt(review.OperationId, result));
                    }
                    if (!Guid.TryParse(http.Request.RouteValues["operationId"] as string, out var opId) || opId == Guid.Empty)
                        return Results.BadRequest();
                    var queried = await tx.QueryAsync(scope, opId, CanManage, ct);
                    if (!await CanManage(ct)) return Results.Forbid();
                    return queried == null ? Results.NotFound() : Results.Ok(MapReceipt(opId, queried));
                }
                catch (JsonException) { return Results.BadRequest(); }
                catch (UnauthorizedAccessException) { return Results.Forbid(); }
                catch (Exception e) when (e is IOException or Microsoft.Data.Sqlite.SqliteException or TimeoutException)
                { return Results.StatusCode(503); }
            }).RequireAuthorization("TunnelsManage");
        }
    }

    private static FrpcPublishReceiptDto MapReceipt(Guid operationId, FrpcPublishResult result) =>
        new(operationId, (FrpcPublishCommitState)(int)result.Commit, (FrpcPublishOutcomeKind)(int)result.Outcome);
}
