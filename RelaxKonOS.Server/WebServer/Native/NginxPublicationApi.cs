using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Privileged;

namespace RelaxKonOS.Server.WebServer.Native;

internal sealed class NginxPublicationApi(NginxReadSession reads, NginxSiteObservation presenter,
    IAuthorizationService authorization, IHostElevationSessionStore elevations, NginxWebServerManager nginx)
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
        group.MapPost("/preview", (string id, NginxPublicationIntent intent, [FromServices] NginxPublicationApi api,
            ClaimsPrincipal user, CancellationToken ct) => api.ChangeAsync(id, intent, null, user, ct));
        group.MapPost("/commit", (string id, NginxPublicationCommit commit, [FromServices] NginxPublicationApi api,
            ClaimsPrincipal user, CancellationToken ct) => api.ChangeAsync(id, commit.Intent, commit, user, ct));
    }

    private async Task<IResult> ListAsync(string id, ClaimsPrincipal user, CancellationToken ct)
    {
        var scope = await reads.CaptureAsync(user, ct);
        if (scope == null) return Results.Forbid();
        var records = await nginx.PublicationsAsync(id, ct);
        if (scope != await reads.CaptureAsync(user, ct)) return Results.Forbid();
        return records == null ? Results.NotFound() : Results.Ok(records);
    }

    internal static NginxPublicationReview Sign(byte[] key, string instance, NginxPublicationIntent intent,
        string siteId, string name, long expiry)
    {
        var review = new NginxPublicationReview("", expiry, intent.ExpectedRevision!, siteId, name,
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
            && (await authorization.AuthorizeAsync(user, FileAuthorizationPolicies.Write)).Succeeded
            && scope == await reads.CaptureAsync(user, token);
        if (scope == null || !await Current(ct)) return Results.Forbid();
        var key = presenter.Session(scope);
        if (commit == null)
        {
            var target = await nginx.ValidatePublicationAsync(id, intent, ct);
            if (!await Current(ct)) return Results.Forbid();
            return target is not { } site ? Results.NotFound() :
                Results.Ok(Sign(key, id, intent, site.Id, site.Name, DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds()));
        }

        var review = commit.Review;
        bool Live() => review.ExpiresAtUnixSeconds > DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (!Live() || review != Sign(key, id, intent, review.SiteId, review.Name, review.ExpiresAtUnixSeconds))
            return Results.Conflict(new { problemCode = "webserver.site_changed" });
        bool Granted() => elevations.IsGranted(user, HostElevationCapability.NginxConfigurationWrite, id);
        if (!Granted()) return Results.Json(new { problemCode = "webserver.elevation_required" }, statusCode: 403);
        var fence = new NginxWebServerManager.PublicationFence(intent.ExpectedRevision,
            async token => await Current(token) && Granted() && Live());
        NginxPublicationResult result;
        if (intent.Definition is { } definition)
        {
            var record = await nginx.UpsertSiteAsync(id, definition with { Id = review.SiteId }, null, ct, fence: fence);
            if (record == null) return Results.UnprocessableEntity(new { problemCode = "webserver.site_save_failed" });
            result = new(record.Id, record, false);
        }
        else
        {
            if (await nginx.DeleteSiteAsync(id, review.SiteId, new(intent.WithdrawUpdatedAt!.Value), ct, fence) != true)
                return Results.UnprocessableEntity(new { problemCode = "webserver.site_delete_failed" });
            result = new(review.SiteId, null, true);
        }
        return await Current(ct) ? Results.Ok(result) : Results.Forbid();
    }
}
