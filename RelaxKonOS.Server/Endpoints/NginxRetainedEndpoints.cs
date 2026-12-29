using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Storage.Sqlite;
using RelaxKonOS.Server.WebServer;

namespace RelaxKonOS.Server.Endpoints;

internal static class NginxRetainedEndpoints
{
    private static readonly byte[] Key = RandomNumberGenerator.GetBytes(32);

    internal static void Map(RouteGroupBuilder manage)
    {
        manage.MapGet(WebServerApiRoutes.Retained, (HttpContext http) => Access(http, (db, _, _) =>
        {
            if (!OperatingSystem.IsWindows() || !NginxRetainedSelection.Detached(db)) return Results.Conflict();
            var parent = NginxRetainedSelection.Parent;
            var results = new List<NginxRetainedInventory>();
            try { if (!File.GetAttributes(parent).HasFlag(FileAttributes.Directory)) return Results.Conflict(); }
            catch (FileNotFoundException) { return Results.Ok(results); }
            catch (DirectoryNotFoundException) { return Results.Ok(results); }
            var reader = new NginxRetainedTree(parent);
            var stamp = reader.IdentifyDirectory(parent);
            NginxRetainedTree.RequireProtected(parent, true);
            foreach (var path in Directory.EnumerateFileSystemEntries(parent, NginxRetainedTree.Prefix + "*"))
            {
                if (results.Count >= 128 || !Guid.TryParseExact(Path.GetFileName(path)[NginxRetainedTree.Prefix.Length..], "N", out var id)
                    || reader.RetainedPath(id) != path) return Results.Conflict();
                results.Add(NginxRetainedSelection.Inventory(id));
            }
            return reader.IdentifyDirectory(parent) == stamp ? Results.Ok(results.OrderBy(i => i.Id)) : Results.Conflict();
        }));
        manage.MapPost(WebServerApiRoutes.RetainedReview, (Guid id, HttpContext http) => Access(http, (db, scope, _) =>
            id != Guid.Empty && NginxRetainedSelection.Detached(db)
                ? Results.Ok(Review(scope, NginxRetainedSelection.Inventory(id))) : Results.Conflict()));
        manage.MapPost(WebServerApiRoutes.RetainedAuthorize, (Guid id, AuthorizeNginxRetention request, HttpContext http) =>
            Access(http, (_, scope, business) =>
            {
                if (!Verified(scope, id, request)) return Results.BadRequest();
                var review = request.Review;
                var grant = business.AuthorizeNginx(http.User, new(review.PlanId, review.Target,
                    DateTimeOffset.FromUnixTimeSeconds(review.ExpiresUnixSeconds)), http.RequestAborted);
                return grant == null ? Results.Conflict() : Results.Ok(grant);
            })).WithMetadata(new RequestSizeLimitAttribute(4096));
        manage.MapPost(WebServerApiRoutes.RetainedRevoke, (RevokeNginxRetention request, HttpContext http) =>
            Access(http, (_, scope, business) => WebServerApiRoutes.IsRetainedAuthorization(request.AuthorizationId) &&
                business.Revoke(scope, http.User, request.AuthorizationId) ? Results.NoContent() : Results.NotFound()))
            .WithMetadata(new RequestSizeLimitAttribute(1024));
        manage.MapGet(WebServerApiRoutes.RetainedReceipt, (string plan, HttpContext http) =>
            Access(http, (db, scope, _) => BrowserApiRoutes.IsRemovalPlanId(plan) &&
                NginxRetainedSelection.Find(db, scope, plan) is { } receipt ? Results.Ok(receipt) : Results.NotFound()));
    }

    private static IResult Access(HttpContext http, Func<RelaxKonOsDbContext, BusinessRemovalScope, BusinessUninstall, IResult> execute)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
        var services = http.RequestServices;
        if (!OperatingSystem.IsWindows() || services.GetService<IServerModeResolver>()?.Mode != ServerMode.System ||
            BusinessRemovalScope.From(http.User) is not { } scope ||
            services.GetService<BusinessUninstall>() is not { } business ||
            !services.GetRequiredService<SessionValidityService>().HasWorkspaceAccess(http.User, true)) return Results.Forbid();
        try { return execute(services.GetRequiredService<RelaxKonOsDbContext>(), scope, business); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or SqliteException or JsonException
            or ArgumentException or UnauthorizedAccessException or InvalidOperationException)
        { return Results.Conflict(); }
    }

    private static byte[] Proof(BusinessRemovalScope scope, NginxRetainedReview review) =>
        HMACSHA256.HashData(Key, JsonSerializer.SerializeToUtf8Bytes(new { scope.Binding, Review = review with { Proof = "" } }));

    internal static NginxRetainedReview Review(BusinessRemovalScope scope, NginxRetainedInventory target)
    {
        var review = new NginxRetainedReview($"uplan-{Guid.NewGuid():N}", target, DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds(), "");
        return review with { Proof = Convert.ToHexString(Proof(scope, review)) };
    }

    internal static bool Verified(BusinessRemovalScope scope, Guid id, AuthorizeNginxRetention request) =>
        request is { Confirmed: true, Review: { Proof.Length: 64, Target: not null } review } &&
        id != Guid.Empty && review.Target.Id == id && BrowserApiRoutes.IsRemovalPlanId(review.PlanId) &&
        review.ExpiresUnixSeconds > DateTimeOffset.UtcNow.ToUnixTimeSeconds() && review.Proof.All(char.IsAsciiHexDigitUpper) &&
        CryptographicOperations.FixedTimeEquals(Proof(scope, review), Convert.FromHexString(review.Proof));
}
