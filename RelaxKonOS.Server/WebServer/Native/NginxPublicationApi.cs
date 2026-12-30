using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Privileged;

namespace RelaxKonOS.Server.WebServer.Native;

internal sealed class NginxPublicationApi(NginxReadSession reads, NginxSiteObservation presenter,
    IHostElevationSessionStore elevations, NginxWebServerManager nginx, WebServerOperationStore operations)
{
    internal static void Map(IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(WebServerApiRoutes.Publications).RequireAuthorization()
            .RequireHostFeature(ServerHostFeature.WebServer).WithTags("WebServers")
            .AddEndpointFilter(async (context, next) =>
            {
                context.HttpContext.Response.Headers.CacheControl = "no-store";
                if (context.HttpContext.Request.Query.Count != 0) return Results.BadRequest();
                try { return await next(context); }
                catch (NginxWebServerManager.WebServerSiteValidationException e)
                { return Results.BadRequest(new { problemCode = e.ProblemCode }); }
                catch (NginxWebServerManager.WebServerSiteConflictException e)
                { return Results.Conflict(new { problemCode = e.ProblemCode }); }
                catch (NginxWebServerManager.WebServerSiteApplyException e)
                { return Results.UnprocessableEntity(new { problemCode = e.ProblemCode }); }
                catch (UnauthorizedAccessException) { return Results.Forbid(); }
                catch (IOException) { return Results.StatusCode(503); }
            });
        group.MapGet("", (string id, [FromServices] NginxPublicationApi api, ClaimsPrincipal user, CancellationToken ct) =>
            api.ListAsync(id, user, ct));
        group.MapGet("/operations/{operationId:guid}", (string id, Guid operationId, [FromServices] NginxPublicationApi api,
            ClaimsPrincipal user, CancellationToken ct) => api.ReceiptAsync(id, operationId, null, user, ct));
        group.MapPost("/operations/{operationId:guid}/acknowledge", (string id, Guid operationId,
            AcknowledgeNginxPublication request, [FromServices] NginxPublicationApi api, ClaimsPrincipal user, CancellationToken ct) =>
            api.ReceiptAsync(id, operationId, request, user, ct));
        group.MapPost("/preview", (string id, NginxPublicationIntent intent, [FromServices] NginxPublicationApi api,
            ClaimsPrincipal user, CancellationToken ct) => api.ChangeAsync(id, intent, null, user, ct));
        group.MapPost("/commit", (string id, NginxPublicationCommit commit, [FromServices] NginxPublicationApi api,
            ClaimsPrincipal user, CancellationToken ct) => api.ChangeAsync(id, commit.Intent, commit, user, ct));
    }

    private async Task<IResult> ListAsync(string id, ClaimsPrincipal user, CancellationToken ct)
    {
        var scope = await reads.CaptureAsync(user, ct);
        if (scope == null) return Results.Forbid();
        var records = await nginx.PublicationsAsync(id, NginxApplySession.Actor(scope), ct);
        if (scope != await reads.CaptureAsync(user, ct)) return Results.Forbid();
        return records == null ? Results.NotFound() : Results.Ok(records);
    }

    private async Task<IResult> ReceiptAsync(string id, Guid operationId, AcknowledgeNginxPublication? request,
        ClaimsPrincipal user, CancellationToken ct)
    {
        if (operationId == Guid.Empty) return Results.BadRequest();
        var scope = await reads.CaptureAsync(user, ct);
        if (scope == null) return Results.Forbid();
        var actor = NginxApplySession.Actor(scope);
        var receipt = await operations.PublicationAsync(id, operationId, actor, ct);
        if (scope != await reads.CaptureAsync(user, ct)) return Results.Forbid();
        if (receipt == null) return Results.NotFound();
        if (request == null) return Results.Ok(receipt);
        if (!request.Confirmed || request.ExpectedRevision is not { Length: 64 } revision ||
            !revision.All(char.IsAsciiHexDigitLower)) return Results.BadRequest();
        async Task<bool> Authorized(CancellationToken token) => await reads.CanManageAsync(user)
            && scope == await reads.CaptureAsync(user, token)
            && elevations.IsGranted(user, HostElevationCapability.NginxConfigurationWrite, id);
        if (!await reads.CanManageAsync(user)) return Results.Forbid();
        if (!await Authorized(ct)) return Results.Json(new { problemCode = "webserver.elevation_required" }, statusCode: 403);
        using var work = await operations.AdmitPublicationAsync(ct);
        receipt = await nginx.AcknowledgePublicationAsync(id, operationId, actor, revision, Authorized, ct);
        if (scope != await reads.CaptureAsync(user, ct)) return Results.Forbid();
        return receipt == null ? Results.NotFound() : Results.Ok(receipt);
    }

    internal static NginxPublicationReview Sign(byte[] key, Guid operationId, string instance, NginxPublicationIntent intent,
        string siteId, string name, long expiry)
    {
        var review = new NginxPublicationReview(operationId, "", expiry, intent.ExpectedRevision!, siteId, name,
            intent.Definition == null, intent.Definition?.GrantNginxReadAccess == true);
        var input = JsonSerializer.SerializeToUtf8Bytes(new { purpose = "nginx.publication", instance, intent, review });
        return review with { ReviewId = Convert.ToHexStringLower(HMACSHA256.HashData(key, input)) };
    }

    internal static bool Valid(NginxPublicationIntent intent)
    {
        if (intent.ExpectedRevision is not { Length: 64 } revision || !revision.All(char.IsAsciiHexDigitLower)) return false;
        if (intent.Definition is not { } definition)
            return !string.IsNullOrWhiteSpace(intent.WithdrawId) && intent.WithdrawUpdatedAt.HasValue;
        return intent.WithdrawId == null && intent.WithdrawUpdatedAt == null
            && definition.Bindings is { Count: > 0 and <= 20 }
            && definition.Bindings.All(b => b != null && !string.IsNullOrWhiteSpace(b.Domain))
            && definition.Routes?.Any(r => r == null) != true;
    }

    private async Task<IResult> ChangeAsync(string id, NginxPublicationIntent? intent, NginxPublicationCommit? commit,
        ClaimsPrincipal user, CancellationToken ct)
    {
        if (intent == null || commit is { Confirmed: false } or { Review: null }) return Results.BadRequest();
        if (intent.ExpectedRevision == null) return Results.StatusCode(428);
        if (!Valid(intent)) return Results.BadRequest();
        var scope = await reads.CaptureAsync(user, ct);
        async Task<bool> Current(CancellationToken token) => scope != null
            && await reads.CanManageAsync(user)
            && scope == await reads.CaptureAsync(user, token);
        if (scope == null || !await Current(ct)) return Results.Forbid();
        var key = presenter.Session(scope);
        if (commit == null)
        {
            var target = await nginx.ValidatePublicationAsync(id, intent, ct);
            if (!await Current(ct)) return Results.Forbid();
            return target is not { } site ? Results.NotFound() :
                Results.Ok(Sign(key, Guid.NewGuid(), id, intent, site.Id, site.Name, DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds()));
        }

        var review = commit.Review;
        bool Live() => review.ExpiresAtUnixSeconds > DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (review.OperationId == Guid.Empty || !Live() || review != Sign(key, review.OperationId, id, intent, review.SiteId, review.Name, review.ExpiresAtUnixSeconds))
            return Results.Conflict(new { problemCode = "webserver.site_changed" });
        bool Granted() => elevations.IsGranted(user, HostElevationCapability.NginxConfigurationWrite, id);
        if (!Granted()) return Results.Json(new { problemCode = "webserver.elevation_required" }, statusCode: 403);
        using var work = await operations.AdmitPublicationAsync(ct);
        var began = false;
        async Task<bool> Authorized(CancellationToken token) => await Current(token) && Granted() && Live();
        async Task Begin(CancellationToken token)
        {
            ct.ThrowIfCancellationRequested();
            if (!await Authorized(token)) throw new UnauthorizedAccessException();
            await operations.BeginPublicationAsync(id, NginxApplySession.Actor(scope), review, token);
            began = true;
            if (!await Authorized(token)) throw new UnauthorizedAccessException();
        }

        // After admission a lost HTTP connection must not cancel metadata or receipt persistence.
        var fence = new NginxWebServerManager.PublicationFence(intent.ExpectedRevision, Authorized, Begin, review.OperationId);
        NginxPublicationResult? result = null;
        try
        {
            if (intent.Definition is { } definition)
            {
                var record = await nginx.UpsertSiteAsync(id, definition with { Id = review.SiteId }, null, work.Token, fence: fence);
                if (record == null) return Results.UnprocessableEntity(new { problemCode = "webserver.site_save_failed" });
                result = new(review.OperationId, record.Id, record, false);
            }
            else
            {
                if (await nginx.DeleteSiteAsync(id, review.SiteId, new(intent.WithdrawUpdatedAt!.Value), work.Token, fence) != true)
                    return Results.UnprocessableEntity(new { problemCode = "webserver.site_delete_failed" });
                result = new(review.OperationId, review.SiteId, null, true);
            }
        }
        finally
        {
            if (began) await operations.FinishPublicationAsync(review.OperationId, result);
        }
        return await Current(ct) ? Results.Ok(result) : Results.Forbid();
    }
}
