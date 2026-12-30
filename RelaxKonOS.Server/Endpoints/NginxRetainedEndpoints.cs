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
        manage.MapGet(WebServerApiRoutes.Retained, (HttpContext http) => Access(http, (db, scope, _, personal) =>
            ListRetained(NginxRetainedSelection.Root(personal), () => NginxRetainedSelection.Detached(db, personal),
                id => NginxRetainedSelection.Inventory(db, scope, id, personal))));
        manage.MapPost(WebServerApiRoutes.RetainedReview, (Guid id, HttpContext http) => Access(http, (db, scope, _, personal) =>
            id != Guid.Empty && NginxRetainedSelection.Detached(db, personal)
                ? Results.Ok(Review(scope, NginxRetainedSelection.Inventory(db, scope, id, personal))) : Results.Conflict()));
        manage.MapPost(WebServerApiRoutes.RetainedAuthorize, (Guid id, AuthorizeNginxRetention request, HttpContext http) =>
            Access(http, (_, scope, business, personal) =>
            {
                if (!Verified(scope, id, request)) return Results.BadRequest();
                var review = request.Review;
                var grant = business.AuthorizeNginx(http.User, new(review.PlanId, review.Target,
                    DateTimeOffset.FromUnixTimeSeconds(review.ExpiresUnixSeconds), personal), http.RequestAborted);
                return grant == null ? Results.Conflict() : Results.Ok(grant);
            })).WithMetadata(new RequestSizeLimitAttribute(4096));
        manage.MapPost(WebServerApiRoutes.RetainedRevoke, (RevokeNginxRetention request, HttpContext http) =>
            Access(http, (_, scope, business, _) => WebServerApiRoutes.IsRetainedAuthorization(request.AuthorizationId) &&
                business.Revoke(scope, http.User, request.AuthorizationId) ? Results.NoContent() : Results.NotFound()))
            .WithMetadata(new RequestSizeLimitAttribute(1024));
        manage.MapGet(WebServerApiRoutes.RetainedReceipt, (string plan, HttpContext http) =>
            Access(http, (db, scope, _, _) => BrowserApiRoutes.IsRemovalPlanId(plan) &&
                NginxRetainedSelection.Find(db, scope, plan) is { } receipt ? Results.Ok(receipt) : Results.NotFound()));
    }

    internal static IResult ListRetained(string parent, Func<bool> detached, Func<Guid, NginxRetainedInventory> inventory)
    {
        if (OperatingSystem.IsLinux())
        {
            if (LinuxNginxRetention.Available() is not { } id)
                return Results.Ok(Array.Empty<NginxRetainedInventory>());
            return detached() ? Results.Ok(new[] { inventory(id) }) : Results.Conflict();
        }
        if (!OperatingSystem.IsWindows()) return Results.Conflict();
        // A system installation need not have installed Nginx yet. Detached
        // inspects the protected directory, so only run it when the root exists.
        FileAttributes attributes;
        try { attributes = File.GetAttributes(parent); }
        catch (FileNotFoundException) { return Results.Ok(Array.Empty<NginxRetainedInventory>()); }
        catch (DirectoryNotFoundException) { return Results.Ok(Array.Empty<NginxRetainedInventory>()); }
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory ||
            !detached()) return Results.Conflict();
        var reader = new NginxRetainedTree(parent);
        var stamp = reader.IdentifyDirectory(parent);
        var results = reader.Targets().Order().Select(inventory).ToArray();
        return reader.IdentifyDirectory(parent) == stamp ? Results.Ok(results) : Results.Conflict();
    }

    private static IResult Access(HttpContext http, Func<RelaxKonOsDbContext, BusinessRemovalScope, BusinessUninstall, bool, IResult> execute)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
        var services = http.RequestServices;
        if (services.GetService<IServerModeResolver>() is not { } resolver ||
            !OperatingSystem.IsWindows() && (!OperatingSystem.IsLinux() || resolver.Mode != ServerMode.System ||
                services.GetService<NginxManagedOptions>() is not { } options ||
                NginxManagedPaths.Root(options) != LinuxNginxRetention.DefaultRoot) ||
            resolver.Mode is not (ServerMode.System or ServerMode.User) || !resolver.Supports(ServerHostFeature.WebServer) ||
            BusinessRemovalScope.From(http.User) is not { } scope ||
            services.GetService<BusinessUninstall>() is not { } business ||
            !services.GetRequiredService<SessionValidityService>().HasWorkspaceAccess(http.User, true)) return Results.Forbid();
        try { return execute(services.GetRequiredService<RelaxKonOsDbContext>(), scope, business, resolver.Mode == ServerMode.User); }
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
