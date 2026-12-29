using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ProxyServer;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.ProxyServer;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Storage.Sqlite;

namespace RelaxKonOS.Server.Endpoints;

internal static class InboundRemovalEndpoints
{
    private static readonly byte[] Key = RandomNumberGenerator.GetBytes(32);

    private static byte[] Proof(BusinessRemovalScope scope, InboundCredentialReview review) =>
        HMACSHA256.HashData(Key, JsonSerializer.SerializeToUtf8Bytes(new { scope.Binding, Review = review with { Proof = "" } }));

    internal static InboundCredentialReview? Review(BusinessRemovalScope scope, ProxyServerState state, Guid id)
    {
        if (InboundRecordTransition.Eligible(state, id) is not { } credential) return null;
        var revision = ProxyServerService.RemovalRevision(state, credential, state.Subscriptions.Where(s => s.CredentialId == id));
        var review = new InboundCredentialReview($"uplan-{Guid.NewGuid():N}", id, credential.Name, revision,
            DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds(), "");
        return review with { Proof = Convert.ToHexString(Proof(scope, review)) };
    }

    internal static bool Verified(BusinessRemovalScope scope, Guid id, AuthorizeInboundCredential? request)
    {
        if (request is not { Confirmed: true, Review: { Proof.Length: 64 } review } || id == Guid.Empty ||
            id != review.CredentialId || !BrowserApiRoutes.IsRemovalPlanId(review.PlanId) ||
            review.ExpiresUnixSeconds <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() ||
            !review.Proof.All(char.IsAsciiHexDigitUpper)) return false;
        return CryptographicOperations.FixedTimeEquals(Proof(scope, review), Convert.FromHexString(review.Proof));
    }

    private static byte[] Proof(BusinessRemovalScope scope, InboundPrincipalReview review) =>
        HMACSHA256.HashData(Key, JsonSerializer.SerializeToUtf8Bytes(new { Kind = "principal", scope.Binding, Review = review with { Proof = "" } }));

    internal static InboundPrincipalReview? ReviewPrincipal(BusinessRemovalScope scope, ProxyServerState state, Guid id)
    {
        if (InboundRecordTransition.EligiblePrincipal(state, id) is not { } principal) return null;
        var revision = ProxyServerService.PrincipalRevision(principal, []);
        var review = new InboundPrincipalReview($"uplan-{Guid.NewGuid():N}", id, principal.DisplayName, principal.RelaxKonOSUserId, revision,
            DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds(), "");
        return review with { Proof = Convert.ToHexString(Proof(scope, review)) };
    }

    internal static bool VerifiedPrincipal(BusinessRemovalScope scope, Guid id, AuthorizeInboundPrincipal? request)
    {
        if (request is not { Confirmed: true, Review: { Proof.Length: 64 } review } || id == Guid.Empty ||
            id != review.PrincipalId || !BrowserApiRoutes.IsRemovalPlanId(review.PlanId) ||
            review.ExpiresUnixSeconds <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() ||
            !review.Proof.All(char.IsAsciiHexDigitUpper)) return false;
        return CryptographicOperations.FixedTimeEquals(Proof(scope, review), Convert.FromHexString(review.Proof));
    }

    private static byte[] Proof(BusinessRemovalScope scope, InboundSubscriptionReview review) =>
        HMACSHA256.HashData(Key, JsonSerializer.SerializeToUtf8Bytes(new { Kind = "subscription", scope.Binding, Review = review with { Proof = "" } }));

    internal static InboundSubscriptionReview? ReviewSubscription(BusinessRemovalScope scope, ProxyServerState state, Guid id)
    {
        if (InboundRecordTransition.EligibleSubscription(state, id) is not { } subscription) return null;
        var revision = ProxyServerService.SubscriptionRevision(subscription);
        var review = new InboundSubscriptionReview($"uplan-{Guid.NewGuid():N}", id, subscription.CredentialId, revision,
            DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds(), "");
        return review with { Proof = Convert.ToHexString(Proof(scope, review)) };
    }

    internal static bool VerifiedSubscription(BusinessRemovalScope scope, Guid id, AuthorizeInboundSubscription? request)
    {
        if (request is not { Confirmed: true, Review: { Proof.Length: 64 } review } || id == Guid.Empty ||
            id != review.SubscriptionId || !BrowserApiRoutes.IsRemovalPlanId(review.PlanId) ||
            review.ExpiresUnixSeconds <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() ||
            !review.Proof.All(char.IsAsciiHexDigitUpper)) return false;
        return CryptographicOperations.FixedTimeEquals(Proof(scope, review), Convert.FromHexString(review.Proof));
    }

    private static byte[] Proof(BusinessRemovalScope scope, InboundDraftReview review) =>
        HMACSHA256.HashData(Key, JsonSerializer.SerializeToUtf8Bytes(new { Kind = "draft", scope.Binding, Review = review with { Proof = "" } }));

    internal static InboundDraftReview? ReviewDraft(BusinessRemovalScope scope, ProxyServerState state, Guid id)
    {
        if (InboundRecordTransition.EligibleDraft(state, id) is not { } draft) return null;
        var review = new InboundDraftReview($"uplan-{Guid.NewGuid():N}", id, draft.Inbound.Name, state.Configuration.Revision,
            draft.Inbound.CertificateId, draft.RemovesKey, draft.Revision,
            DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds(), "");
        return review with { Proof = Convert.ToHexString(Proof(scope, review)) };
    }

    internal static bool VerifiedDraft(BusinessRemovalScope scope, Guid id, AuthorizeInboundDraft? request)
    {
        if (request is not { Confirmed: true, Review: { Proof.Length: 64 } review } || id == Guid.Empty ||
            id != review.DraftId || !BrowserApiRoutes.IsRemovalPlanId(review.PlanId) ||
            review.ExpiresUnixSeconds <= DateTimeOffset.UtcNow.ToUnixTimeSeconds() ||
            !review.Proof.All(char.IsAsciiHexDigitUpper)) return false;
        return CryptographicOperations.FixedTimeEquals(Proof(scope, review), Convert.FromHexString(review.Proof));
    }

    private static bool Allowed(HttpContext http, out BusinessRemovalScope scope)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
        scope = default;
        if (http.Request.QueryString.HasValue || BusinessRemovalScope.From(http.User) is not { } owner ||
            http.RequestServices.GetService<IServerModeResolver>()?.Mode != ServerMode.System ||
            http.RequestServices.GetService<BusinessUninstall>() == null ||
            http.RequestServices.GetService<SessionValidityService>()?.HasWorkspaceAccess(http.User, true) != true) return false;
        scope = owner;
        return true;
    }

    internal static void Map(IEndpointRouteBuilder app, string policy)
    {
        MapPrincipals(app, policy);
        MapSubscriptions(app, policy);
        MapDrafts(app, policy);
        MapRetirement(app, policy);
        var group = app.MapGroup(ProxyServerRoutes.Credentials).RequireAuthorization(policy).WithTags("Proxy Server")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(4096));

        group.MapPost(ProxyServerRoutes.UninstallReviewPattern, (Guid id, HttpContext http, ModuleResidencyCoordinator coordinator) =>
            WithStore(http, coordinator, async (store, scope, ct) =>
            {
                var state = await store.ReadAsync(ct);
                var review = Review(scope, state, id);
                return review == null ? Results.Conflict() : Results.Ok(review);
            }));

        group.MapPost(ProxyServerRoutes.UninstallAuthorizePattern, (Guid id, AuthorizeInboundCredential? request,
            HttpContext http, ModuleResidencyCoordinator coordinator) =>
            WithStore(http, coordinator, async (store, scope, ct) =>
            {
                if (!Verified(scope, id, request)) return Results.BadRequest();
                var review = request!.Review;
                var change = await InboundRecordTransition.PrepareAsync(store, InboundRecordKind.Credential, id, review.RemovalRevision, ct);
                if (change == null) return Results.Conflict();
                var approved = http.RequestServices.GetRequiredService<BusinessUninstall>().AuthorizeInbound(http.User,
                    review.PlanId, DateTimeOffset.FromUnixTimeSeconds(review.ExpiresUnixSeconds), change, ct);
                return approved == null ? Results.Conflict() : Results.Ok(approved);
            }));

        group.MapPost(ProxyServerRoutes.UninstallRevokePattern, (RevokeInboundCredential? request, HttpContext http) =>
        {
            if (!Allowed(http, out var scope)) return Results.Forbid();
            if (request == null || !ProxyServerRoutes.IsCredentialAuthorization(request.AuthorizationId)) return Results.BadRequest();
            return http.RequestServices.GetRequiredService<BusinessUninstall>().Revoke(scope, http.User, request.AuthorizationId)
                ? Results.NoContent() : Results.Conflict();
        });

        group.MapGet(ProxyServerRoutes.UninstallReceiptPattern, (string planId, HttpContext http) =>
        {
            if (!Allowed(http, out var scope)) return Results.Forbid();
            if (!BrowserApiRoutes.IsRemovalPlanId(planId)) return Results.BadRequest();
            var db = http.RequestServices.GetRequiredService<RelaxKonOsDbContext>();
            return InboundRemovalReceipts.Find(db, scope, planId) is { } receipt ? Results.Ok(receipt) : Results.NotFound();
        });
    }

    private static void MapPrincipals(IEndpointRouteBuilder app, string policy)
    {
        var group = app.MapGroup(ProxyServerRoutes.Principals).RequireAuthorization(policy).WithTags("Proxy Server")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(4096));

        group.MapPost(ProxyServerRoutes.UninstallReviewPattern, (Guid id, HttpContext http, ModuleResidencyCoordinator coordinator) =>
            WithStore(http, coordinator, async (store, scope, ct) =>
            {
                var state = await store.ReadAsync(ct);
                var review = ReviewPrincipal(scope, state, id);
                return review == null ? Results.Conflict() : Results.Ok(review);
            }));

        group.MapPost(ProxyServerRoutes.UninstallAuthorizePattern, (Guid id, AuthorizeInboundPrincipal? request,
            HttpContext http, ModuleResidencyCoordinator coordinator) =>
            WithStore(http, coordinator, async (store, scope, ct) =>
            {
                if (!VerifiedPrincipal(scope, id, request)) return Results.BadRequest();
                var review = request!.Review;
                var change = await InboundRecordTransition.PrepareAsync(store, InboundRecordKind.Principal, id, review.RemovalRevision, ct);
                if (change == null) return Results.Conflict();
                var approved = http.RequestServices.GetRequiredService<BusinessUninstall>().AuthorizePrincipal(http.User,
                    review.PlanId, DateTimeOffset.FromUnixTimeSeconds(review.ExpiresUnixSeconds), change, ct);
                return approved == null ? Results.Conflict() : Results.Ok(approved);
            }));

        group.MapPost(ProxyServerRoutes.UninstallRevokePattern, (RevokeInboundPrincipal? request, HttpContext http) =>
        {
            if (!Allowed(http, out var scope)) return Results.Forbid();
            if (request == null || !ProxyServerRoutes.IsPrincipalAuthorization(request.AuthorizationId)) return Results.BadRequest();
            return http.RequestServices.GetRequiredService<BusinessUninstall>().Revoke(scope, http.User, request.AuthorizationId)
                ? Results.NoContent() : Results.Conflict();
        });

        group.MapGet(ProxyServerRoutes.UninstallReceiptPattern, (string planId, HttpContext http) =>
        {
            if (!Allowed(http, out var scope)) return Results.Forbid();
            if (!BrowserApiRoutes.IsRemovalPlanId(planId)) return Results.BadRequest();
            var db = http.RequestServices.GetRequiredService<RelaxKonOsDbContext>();
            return InboundRemovalReceipts.FindPrincipal(db, scope, planId) is { } receipt ? Results.Ok(receipt) : Results.NotFound();
        });
    }

    private static void MapSubscriptions(IEndpointRouteBuilder app, string policy)
    {
        var group = app.MapGroup(ProxyServerRoutes.Subscriptions).RequireAuthorization(policy).WithTags("Proxy Server")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(4096));

        group.MapPost(ProxyServerRoutes.UninstallReviewPattern, (Guid id, HttpContext http, ModuleResidencyCoordinator coordinator) =>
            WithStore(http, coordinator, async (store, scope, ct) =>
            {
                var state = await store.ReadAsync(ct);
                var review = ReviewSubscription(scope, state, id);
                return review == null ? Results.Conflict() : Results.Ok(review);
            }));

        group.MapPost(ProxyServerRoutes.UninstallAuthorizePattern, (Guid id, AuthorizeInboundSubscription? request,
            HttpContext http, ModuleResidencyCoordinator coordinator) =>
            WithStore(http, coordinator, async (store, scope, ct) =>
            {
                if (!VerifiedSubscription(scope, id, request)) return Results.BadRequest();
                var review = request!.Review;
                var change = await InboundRecordTransition.PrepareAsync(store, InboundRecordKind.Subscription, id, review.RemovalRevision, ct);
                if (change == null) return Results.Conflict();
                var approved = http.RequestServices.GetRequiredService<BusinessUninstall>().AuthorizeSubscription(http.User,
                    review.PlanId, DateTimeOffset.FromUnixTimeSeconds(review.ExpiresUnixSeconds), change, ct);
                return approved == null ? Results.Conflict() : Results.Ok(approved);
            }));

        group.MapPost(ProxyServerRoutes.UninstallRevokePattern, (RevokeInboundSubscription? request, HttpContext http) =>
        {
            if (!Allowed(http, out var scope)) return Results.Forbid();
            if (request == null || !ProxyServerRoutes.IsSubscriptionAuthorization(request.AuthorizationId)) return Results.BadRequest();
            return http.RequestServices.GetRequiredService<BusinessUninstall>().Revoke(scope, http.User, request.AuthorizationId)
                ? Results.NoContent() : Results.Conflict();
        });

        group.MapGet(ProxyServerRoutes.UninstallReceiptPattern, (string planId, HttpContext http) =>
        {
            if (!Allowed(http, out var scope)) return Results.Forbid();
            if (!BrowserApiRoutes.IsRemovalPlanId(planId)) return Results.BadRequest();
            var db = http.RequestServices.GetRequiredService<RelaxKonOsDbContext>();
            return InboundRemovalReceipts.FindSubscription(db, scope, planId) is { } receipt ? Results.Ok(receipt) : Results.NotFound();
        });
    }

    private static void MapDrafts(IEndpointRouteBuilder app, string policy)
    {
        var group = app.MapGroup(ProxyServerRoutes.Drafts).RequireAuthorization(policy).WithTags("Proxy Server")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(4096));

        group.MapPost(ProxyServerRoutes.UninstallReviewPattern, (Guid id, HttpContext http, ModuleResidencyCoordinator coordinator) =>
            WithStore(http, coordinator, async (store, scope, ct) =>
            {
                var state = await store.ReadAsync(ct);
                var review = ReviewDraft(scope, state, id);
                return review == null ? Results.Conflict() : Results.Ok(review);
            }));

        group.MapPost(ProxyServerRoutes.UninstallAuthorizePattern, (Guid id, AuthorizeInboundDraft? request,
            HttpContext http, ModuleResidencyCoordinator coordinator) =>
            WithStore(http, coordinator, async (store, scope, ct) =>
            {
                if (!VerifiedDraft(scope, id, request)) return Results.BadRequest();
                var review = request!.Review;
                var change = await InboundRecordTransition.PrepareAsync(store, InboundRecordKind.Draft, id, review.RemovalRevision, ct);
                if (change == null) return Results.Conflict();
                var approved = http.RequestServices.GetRequiredService<BusinessUninstall>().AuthorizeDraft(http.User,
                    review.PlanId, DateTimeOffset.FromUnixTimeSeconds(review.ExpiresUnixSeconds), change, ct);
                return approved == null ? Results.Conflict() : Results.Ok(approved);
            }));

        group.MapPost(ProxyServerRoutes.UninstallRevokePattern, (RevokeInboundDraft? request, HttpContext http) =>
        {
            if (!Allowed(http, out var scope)) return Results.Forbid();
            if (request == null || !ProxyServerRoutes.IsDraftAuthorization(request.AuthorizationId)) return Results.BadRequest();
            return http.RequestServices.GetRequiredService<BusinessUninstall>().Revoke(scope, http.User, request.AuthorizationId)
                ? Results.NoContent() : Results.Conflict();
        });

        group.MapGet(ProxyServerRoutes.UninstallReceiptPattern, (string planId, HttpContext http) =>
        {
            if (!Allowed(http, out var scope)) return Results.Forbid();
            if (!BrowserApiRoutes.IsRemovalPlanId(planId)) return Results.BadRequest();
            var db = http.RequestServices.GetRequiredService<RelaxKonOsDbContext>();
            return InboundRemovalReceipts.FindDraft(db, scope, planId) is { } receipt ? Results.Ok(receipt) : Results.NotFound();
        });
    }

    private static byte[] Proof(BusinessRemovalScope scope, InboundRetirementReview review, bool uninstall) =>
        HMACSHA256.HashData(Key, JsonSerializer.SerializeToUtf8Bytes(new
        {
            Kind = uninstall ? "retirement-uninstall" : "retirement", scope.Binding, Review = review with { Proof = "" }
        }));

    internal static InboundRetirementReview ReviewRetirement(BusinessRemovalScope scope, ProxyServerStore.EmptyLedger ledger, bool uninstall = false)
    {
        var review = new InboundRetirementReview($"uplan-{Guid.NewGuid():N}", ledger.Revision, ledger.Count,
            ledger.Generation, DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds(), "");
        return review with { Proof = Convert.ToHexString(Proof(scope, review, uninstall)) };
    }

    internal static bool VerifiedRetirement(BusinessRemovalScope scope, ConfirmInboundRetirement? request, bool uninstall = false)
    {
        if (request is not { Confirmed: true, Review: { Proof.Length: 64, Generation.Length: 64 } review } ||
            !BrowserApiRoutes.IsRemovalPlanId(review.PlanId) || !review.Proof.All(char.IsAsciiHexDigitUpper) ||
            review.ExpiresUnixSeconds <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return false;
        return CryptographicOperations.FixedTimeEquals(Proof(scope, review, uninstall), Convert.FromHexString(review.Proof));
    }

    private static void MapRetirement(IEndpointRouteBuilder app, string policy)
    {
        var group = app.MapGroup("").RequireAuthorization(policy).WithTags("Proxy Server")
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(4096));

        group.MapPost(ProxyServerRoutes.RetirementReview, (HttpContext http, ModuleResidencyCoordinator coordinator) =>
            WithStore(http, coordinator, async (store, scope, ct) =>
                await store.ReviewEmptyAsync(ct) is { } ledger
                    ? Results.Ok(ReviewRetirement(scope, ledger)) : Results.Conflict()));

        group.MapPost(ProxyServerRoutes.RetirementUninstallReview, (HttpContext http, ModuleResidencyCoordinator coordinator) =>
            WithStore(http, coordinator, async (store, scope, ct) =>
                await store.ReviewEmptyAsync(ct) is { } ledger
                    ? Results.Ok(ReviewRetirement(scope, ledger, uninstall: true)) : Results.Conflict()));

        group.MapPost(ProxyServerRoutes.RetirementUninstallAuthorize, (ConfirmInboundRetirement? request, HttpContext http,
            ModuleResidencyCoordinator coordinator) => WithStore(http, coordinator, async (store, scope, ct) =>
        {
            if (!VerifiedRetirement(scope, request, uninstall: true)) return Results.BadRequest();
            var review = request!.Review;
            var change = await store.PrepareRetirementAsync(new(review.ConfigurationRevision, review.RetainedReceiptCount,
                review.Generation), new(review.PlanId, scope.UserId, scope.WorkspaceId), ct);
            if (change == null) return Results.Conflict();
            var approved = http.RequestServices.GetRequiredService<BusinessUninstall>().AuthorizeRetirement(http.User,
                review.PlanId, DateTimeOffset.FromUnixTimeSeconds(review.ExpiresUnixSeconds), change, ct);
            return approved == null ? Results.Conflict() : Results.Ok(approved);
        }));

        group.MapPost(ProxyServerRoutes.RetirementUninstallRevoke, (RevokeInboundRetirement? request, HttpContext http) =>
        {
            if (!Allowed(http, out var scope)) return Results.Forbid();
            if (request == null || !ProxyServerRoutes.IsRetirementAuthorization(request.AuthorizationId)) return Results.BadRequest();
            return http.RequestServices.GetRequiredService<BusinessUninstall>().Revoke(scope, http.User, request.AuthorizationId)
                ? Results.NoContent() : Results.Conflict();
        });

        group.MapPost(ProxyServerRoutes.RetirementConfirm, (ConfirmInboundRetirement? request, HttpContext http,
            ModuleResidencyCoordinator coordinator) => WithStore(http, coordinator, async (store, scope, ct) =>
        {
            if (!VerifiedRetirement(scope, request)) return Results.BadRequest();
            var review = request!.Review;
            if (!Allowed(http, out var current) || scope != current) return Results.Forbid();
            var owner = new ProxyServerStore.RetirementOwner(review.PlanId, scope.UserId, scope.WorkspaceId);
            if (!await store.RetireAsync(new(review.ConfigurationRevision, review.RetainedReceiptCount, review.Generation),
                    owner, ct)) return Results.Conflict();
            return Results.Ok(new InboundRetirementReceipt(review.PlanId, checked(review.ConfigurationRevision + 1),
                review.RetainedReceiptCount));
        }));

        group.MapGet(ProxyServerRoutes.RetirementReceipt, (string planId, HttpContext http,
            ModuleResidencyCoordinator coordinator) => WithStore(http, coordinator, async (store, scope, ct) =>
        {
            if (!BrowserApiRoutes.IsRemovalPlanId(planId)) return Results.BadRequest();
            return await store.RetirementReceiptAsync(new(planId, scope.UserId, scope.WorkspaceId), ct) is { } receipt
                ? Results.Ok(receipt) : Results.NotFound();
        }));
    }

    private static Task WithStore(HttpContext http, ModuleResidencyCoordinator coordinator,
        Func<ProxyServerStore, BusinessRemovalScope, CancellationToken, Task<IResult>> execute) =>
        ProxyRequestScopeOwner.ExecuteAsync(http, coordinator, async (services, ct) =>
        {
            if (!Allowed(http, out var scope)) return Results.Forbid();
            var store = services.GetRequiredService<ProxyServerStore>();
            await store.Gate.WaitAsync(ct);
            try { return await execute(store, scope, ct); }
            catch (Exception error) when (ProxyServerStore.RequiresRecovery(error) || error is IOException or InvalidDataException or CryptographicException
                or UnauthorizedAccessException or JsonException or RelaxKonOS.ManagedRuntimes.RuntimePolicyException)
            {
                return Results.Conflict();
            }
            finally { store.Gate.Release(); }
        });
}
