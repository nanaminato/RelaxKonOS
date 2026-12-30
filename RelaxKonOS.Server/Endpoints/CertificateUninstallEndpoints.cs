using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Certificate;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Storage.Sqlite;

namespace RelaxKonOS.Server.Endpoints;

public static partial class CertificateEndpoints
{
    private static readonly byte[] ReviewKey = RandomNumberGenerator.GetBytes(32);

    private static byte[] Proof(BusinessRemovalScope scope, CertificateUninstallReview review) =>
        HMACSHA256.HashData(ReviewKey, JsonSerializer.SerializeToUtf8Bytes(new
        {
            scope.Binding, Purpose = "certificate-uninstall", Review = review with { Proof = "" }
        }));

    private static bool CanHandoff(HttpContext http, out BusinessRemovalScope scope)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
        scope = default;
        if (http.Request.QueryString.HasValue || BusinessRemovalScope.From(http.User) is not { } owner ||
            http.RequestServices.GetService<IServerModeResolver>()?.Supports(ServerHostFeature.Certificates) != true ||
            http.RequestServices.GetService<BusinessUninstall>() == null ||
            http.RequestServices.GetService<SessionValidityService>()?.HasWorkspaceAccess(http.User, true) != true) return false;
        scope = owner;
        return true;
    }

    private static void MapCertificateUninstall(RouteGroupBuilder group)
    {
        group.MapPost(CertificateApiRoutes.UninstallReviewPattern, async (Guid id, HttpContext http,
            ICertificateManager manager, CancellationToken ct) =>
        {
            if (!CanHandoff(http, out var scope)) return Results.Forbid();
            if (await manager.GetAsync(id, ct) is not { } detail) return Results.NotFound();
            if (detail is not { DeletionReview: { } material, FingerprintSha256: { Length: > 0 } fingerprint })
                return Results.Conflict();
            var plan = new CertificateUninstallReview($"uplan-{Guid.NewGuid():N}", id, detail.PrimaryDomain,
                fingerprint, material, DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds(), "");
            return Results.Ok(plan with { Proof = Convert.ToHexString(Proof(scope, plan)) });
        });

        group.MapPost(CertificateApiRoutes.UninstallAuthorizePattern,
            async (Guid id, CertificateUninstallRequest request, HttpContext http, IHostElevationSessionStore elevations,
                CancellationToken ct) =>
        {
            if (!CanHandoff(http, out var scope)) return Results.Forbid();
            if (!request.Confirmed || request.Review is not { Material: { } material, Proof.Length: 64 } review ||
                review.CertificateId != id || !BrowserApiRoutes.IsRemovalPlanId(review.PlanId) ||
                !review.Proof.All(char.IsAsciiHexDigitUpper)) return Results.BadRequest();
            if (review.ExpiresUnixSeconds <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() ||
                !CryptographicOperations.FixedTimeEquals(Convert.FromHexString(review.Proof), Proof(scope, review)))
                return Results.Conflict();

            var target = review.ElevationTarget();
            if (!elevations.IsGranted(http.User, HostElevationCapability.CertificateDelete, target))
                return Results.Problem(statusCode: StatusCodes.Status403Forbidden,
                    extensions: new Dictionary<string, object?> { ["problemCode"] = "elevation-required" });
            if (http.RequestServices.GetService<ICertificateStore>() is not FileCertificateStore store) return Results.Conflict();
            var registry = http.RequestServices.GetRequiredService<KestrelCertificateRegistry>();
            using var lease = await http.RequestServices.GetRequiredService<CertificateInboundGuard>()
                .AcquireAsync(id, reviewOnly: false, ct, uninstall: true);
            if (lease is not { Paths: { } paths, Generation: { } generation }) return Results.Conflict();
            var selection = new CertificateUninstallSelection(review.PlanId, id, material.Revision,
                CertificateUninstallSelection.Digest(store.MaterialDirectory), FileCertificateStore.SelectorRevision(registry.Snapshot(id)), generation,
                DateTimeOffset.FromUnixTimeSeconds(review.ExpiresUnixSeconds));

            // The request scope is gone when Kestrel drains. Only retain the claims
            // principal, not the HTTP context, bearer token or scoped elevation store.
            var principal = new ClaimsPrincipal(http.User.Identities.Select(identity => new ClaimsIdentity(identity)));
            var scopes = http.RequestServices.GetRequiredService<IServiceScopeFactory>();
            bool Current()
            {
                using var services = scopes.CreateScope();
                return FileCertificateStore.SelectorRevision(registry.Snapshot(id)) == selection.SelectorDigest &&
                    services.ServiceProvider.GetRequiredService<IHostElevationSessionStore>()
                        .IsGranted(principal, HostElevationCapability.CertificateDelete, target);
            }
            var grant = http.RequestServices.GetRequiredService<BusinessUninstall>()
                .AuthorizeCertificate(principal, selection, paths, Current, ct);
            return grant == null ? Results.Conflict() : Results.Ok(grant);
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(4096));

        group.MapPost(CertificateApiRoutes.UninstallRevokePattern,
            (RevokeCertificateUninstallRequest request, HttpContext http) =>
        {
            if (!CanHandoff(http, out var scope)) return Results.Forbid();
            if (!CertificateApiRoutes.IsUninstallAuthorization(request.AuthorizationId)) return Results.BadRequest();
            return http.RequestServices.GetRequiredService<BusinessUninstall>().Revoke(scope, http.User, request.AuthorizationId)
                ? Results.NoContent() : Results.NotFound();
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(1024));

        group.MapGet(CertificateApiRoutes.UninstallReceiptPattern, (string planId, HttpContext http) =>
        {
            if (!CanHandoff(http, out var scope)) return Results.Forbid();
            if (!BrowserApiRoutes.IsRemovalPlanId(planId)) return Results.BadRequest();
            using var db = http.RequestServices.GetRequiredService<IDbContextFactory<RelaxKonOsDbContext>>().CreateDbContext();
            return CertificateUninstallSelection.FindReceipt(db, scope, planId) is { } receipt
                ? Results.Ok(receipt) : Results.NotFound();
        });
    }
}
