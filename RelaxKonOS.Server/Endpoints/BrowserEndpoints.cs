using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Registry;
using RelaxKonOS.Server.Storage;

namespace RelaxKonOS.Server.Endpoints;

/// <summary>浏览器书签/历史记录 REST 端点。路由常量见 <see cref="BrowserApiRoutes"/>。所有端点需 JWT（[Authorize]）。
/// 数据按 JWT sub claim 限定到当前用户。错误统一返回 RFC 7807 ProblemDetails（type URI 作错误码）。</summary>
public static class BrowserEndpoints
{
    internal const string ReadPolicy = "BrowserRead";
    internal const string ManagePolicy = "BrowserManage";
    private const string ProblemBase = "https://relaxkonos.app/problems/";
    private static readonly Lock[] HistoryLocks = Enumerable.Range(0, 64).Select(_ => new Lock()).ToArray();
    private static Lock HistoryLock(Guid user) => HistoryLocks[user.GetHashCode() & 63];

    public static IEndpointRouteBuilder MapBrowserEndpoints(this IEndpointRouteBuilder app)
    {
        static async ValueTask<object?> ReadCurrent(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
        {
            var context = invocation.HttpContext;
            context.Response.Headers.CacheControl = "no-store";
            var result = await next(invocation);
            var authorization = context.RequestServices.GetRequiredService<IAuthorizationService>();
            return (await authorization.AuthorizeAsync(context.User, null, ReadPolicy)).Succeeded ? result : Results.Forbid();
        }

        app.MapGet(BrowserApiRoutes.Settings, (ClaimsPrincipal principal, IWorkspaceRepository workspaces, IRegistryRepository registry) =>
        {
            var workspace = workspaces.FindByUserId(GetUserId(principal));
            if (workspace is null) return Results.NotFound();
            try { return Results.Ok(ReadSettings(registry, workspace)); }
            catch (InvalidDataException) { return Results.Problem(statusCode: 409, title: "settings.invalid_document"); }
        })
        .RequireAuthorization(ReadPolicy).AddEndpointFilter(ReadCurrent)
        .WithTags("Browser");

        app.MapPut(BrowserApiRoutes.Settings, (BrowserSettingsDto request, ClaimsPrincipal principal, IWorkspaceRepository workspaces, IRegistryRepository registry) =>
        {
            var workspace = workspaces.FindByUserId(GetUserId(principal));
            if (workspace is null)
                return Results.NotFound();

            var settings = request.Normalize();
            lock (HistoryLock(workspace.UserId))
                WorkspaceConfigurationRegistry.Write(registry, workspace, WorkspaceConfigurationRegistry.BrowserPath, settings, workspace.UserId.ToString("D"));
            return Results.Ok(settings);
        })
        .RequireAuthorization(ManagePolicy)
        .WithTags("Browser");

        // ── bookmarks ──

        app.MapPost(BrowserApiRoutes.Backup, async (HttpContext context, IBrowserRepository repo, IAuthorizationService authorization,
            IUserRepository users, IConfiguration config) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var id = GetUserId(context.User);
            using var scope = BusinessRecovery.Open(config, users.FindById(id));
            if (scope is null) return Results.Problem(statusCode: 409, title: "KeyUnavailable");
            var rows = repo.SnapshotBookmarks(id);
            if (rows.Count > BrowserBackup.MaximumBookmarks)
                return Results.Problem(statusCode: 413, title: "TooManyBookmarks");
            var payload = BrowserStateBoundary.SanitizeImport(new(rows.Select(b => new BrowserBookmark(b.Title, b.Url)).ToArray()));
            if (payload.Bookmarks.Count != rows.Count)
                return Results.Problem(statusCode: 409, title: "InvalidBookmark");
            var data = EncryptedBusinessStateVault.Encode(EncryptedBusinessStateVault.Export(
                BrowserStateBoundary.BookmarkDomain, scope.HostId, scope.SubjectId, 0, scope.Key, payload));
            if (!(await authorization.AuthorizeAsync(context.User, null, ManagePolicy)).Succeeded) return Results.Forbid();
            if (!scope.StillBound(config, users.FindById(id))) return Results.Problem(statusCode: 409, title: "KeyUnavailable");
            return data.Length <= BrowserBackup.MaximumBytes ? Results.Ok(new BrowserBackup(data))
                : Results.Problem(statusCode: 413, title: "BackupTooLarge");
        }).RequireAuthorization(ManagePolicy).WithTags("Browser");

        app.MapPost(BrowserApiRoutes.Restore, (BrowserBackup request, HttpContext context, IAuthorizationService authorization,
            IBrowserRepository repo, IUserRepository users, IConfiguration config) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (request.Data is not { Length: > 0 and <= BrowserBackup.MaximumBytes })
                return Results.Problem(statusCode: 400, title: "InvalidBackup");
            var id = GetUserId(context.User);
            using var scope = BusinessRecovery.Open(config, users.FindById(id));
            if (scope is null) return Results.Problem(statusCode: 409, title: "KeyUnavailable");
            StateRestoreResult<BrowserExportBundle> result;
            try
            {
                result = EncryptedBusinessStateVault.Restore<BrowserExportBundle>(
                    EncryptedBusinessStateVault.Decode(request.Data), BrowserStateBoundary.BookmarkDomain,
                    scope.HostId, scope.SubjectId, 0, scope.Key);
            }
            catch (JsonException) { return Results.Problem(statusCode: 400, title: "InvalidBackup"); }
            if (result.Outcome != StateRestoreOutcome.Restored)
                return Results.Problem(statusCode: 409, title: result.Outcome.ToString());
            if (result.Value is not { } payload || !BrowserStateBoundary.ValidBackup(payload))
                return Results.Problem(statusCode: 400, title: "InvalidBookmark");
            var entries = payload.Bookmarks;
            var authorized = false;
            bool MayCommit()
            {
                authorized = authorization.AuthorizeAsync(context.User, null, ManagePolicy).GetAwaiter().GetResult().Succeeded;
                var bound = authorized && scope.StillBound(config, users.FindById(id));
                context.RequestAborted.ThrowIfCancellationRequested();
                return bound;
            }
            var added = repo.MergeBookmarks(id, entries.Select(b => new CreateBookmarkRequest(b.Title, b.Url)).ToArray(), MayCommit);
            if (added is not int count)
                return authorized ? Results.Problem(statusCode: 409, title: "KeyUnavailable") : Results.Forbid();
            return Results.Ok(new BrowserRestoreResult(count, entries.Count - count));
        }).WithMetadata(new RequestSizeLimitAttribute(6 * 1024 * 1024)).RequireAuthorization(ManagePolicy).WithTags("Browser");

        // GET bookmarks — bounded, ordered pages; optional exact URL lookup
        app.MapGet(BrowserApiRoutes.Bookmarks, (int? offset, int? limit, string? url, ClaimsPrincipal principal, IBrowserRepository repo) =>
            Results.Ok(repo.ListBookmarks(GetUserId(principal), offset ?? 0, limit ?? BrowserQueryLimits.DefaultPageSize, url).Select(b => b.ToDto())))
           .RequireAuthorization(ReadPolicy).AddEndpointFilter(ReadCurrent)
           .WithTags("Browser");

        // POST bookmarks — 新增（同 URL 则更新 Title）
        app.MapPost(BrowserApiRoutes.BookmarksCreate, (CreateBookmarkRequest req, ClaimsPrincipal principal, IBrowserRepository repo) =>
        {
            if (!BrowserStateBoundary.IsSafe(req.Url) || req.Title is not { Length: <= 8192 })
                return Problem(400, "invalid-input", "Expected an HTTP(S) bookmark without user information.");
            var bm = repo.UpsertBookmark(GetUserId(principal), req.Title, req.Url);
            return Results.Created($"/{RelaxKonOS.Protocol.Common.RelaxKonOsEndpoints.ApiVersionPrefix}/browser/bookmarks/{bm.Id}", bm.ToDto());
        })
        .RequireAuthorization(ManagePolicy)
        .WithTags("Browser");

        // DELETE bookmarks/{id} — 删除单条
        app.MapDelete(BrowserApiRoutes.BookmarksDelete, (Guid id, ClaimsPrincipal principal, IBrowserRepository repo) =>
        {
            return repo.DeleteBookmark(GetUserId(principal), id)
                ? Results.NoContent()
                : Problem(404, "not-found", $"No bookmark with id={id} (or it belongs to another user).");
        })
        .RequireAuthorization(ManagePolicy)
        .WithTags("Browser");

        app.MapPost(BrowserApiRoutes.UninstallReview, (HttpContext context, IBrowserRepository repo) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            if (context.Request.QueryString.HasValue) return Results.BadRequest();
            if (BusinessRemovalScope.From(context.User) is not { } scope) return Results.Forbid();
            if (context.RequestServices.GetService<BusinessUninstall>() == null) return Results.Conflict();
            return Results.Ok(BookmarkRemoval.Review(scope, repo.InspectBookmarks(scope.UserId), uninstall: true));
        }).RequireAuthorization(ManagePolicy).WithTags("Browser");

        app.MapPost(BrowserApiRoutes.UninstallAuthorize, (HttpContext context, BookmarkRemovalRequest request) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            if (context.Request.QueryString.HasValue) return Results.BadRequest();
            if (BusinessRemovalScope.From(context.User) is not { } scope) return Results.Forbid();
            var result = context.RequestServices.GetService<BusinessUninstall>()?
                .Authorize(scope, context.User, request, context.RequestAborted);
            return result == null ? Results.Conflict() : Results.Ok(result);
        }).WithMetadata(new RequestSizeLimitAttribute(8192)).RequireAuthorization(ManagePolicy).WithTags("Browser");

        app.MapPost(BrowserApiRoutes.UninstallRevoke, (HttpContext context, RelaxKonOS.Protocol.Common.RevokeUninstallRequest request) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            if (context.Request.QueryString.HasValue) return Results.BadRequest();
            if (BusinessRemovalScope.From(context.User) is not { } scope) return Results.Forbid();
            if (!BrowserApiRoutes.IsUninstallAuthorizationId(request.AuthorizationId)) return Results.BadRequest();
            return context.RequestServices.GetService<BusinessUninstall>()?.Revoke(scope, context.User, request.AuthorizationId) == true
                ? Results.NoContent() : Results.NotFound();
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(1024)).RequireAuthorization(ManagePolicy).WithTags("Browser");

        app.MapPost(BrowserApiRoutes.RemovalReview, (HttpContext context, IBrowserRepository repo) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (BusinessRemovalScope.From(context.User) is not { } scope) return Results.Forbid();
            var state = repo.InspectBookmarks(GetUserId(context.User));
            return Results.Ok(BookmarkRemoval.Review(scope, state));
        }).RequireAuthorization(ManagePolicy).WithTags("Browser");

        app.MapPost(BrowserApiRoutes.RemovalApply, (HttpContext context, BookmarkRemovalRequest request,
            IBrowserRepository repo, IAuthorizationService authorization) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (BusinessRemovalScope.From(context.User) is not { } scope) return Results.Forbid();
            bool Current() => authorization.AuthorizeAsync(context.User, null, ManagePolicy)
                .GetAwaiter().GetResult().Succeeded;
            var receipt = BookmarkRemoval.Apply(scope, repo, request, Current, context.RequestAborted);
            return receipt == null ? Results.Conflict() : Results.Ok(receipt);
        }).WithMetadata(new RequestSizeLimitAttribute(8192)).RequireAuthorization(ManagePolicy).WithTags("Browser");

        app.MapGet(BrowserApiRoutes.RemovalReceipt, async (HttpContext context, string planId,
            IBrowserRepository repo, IAuthorizationService authorization) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (BusinessRemovalScope.From(context.User) is not { } scope) return Results.Forbid();
            if (!BrowserApiRoutes.IsRemovalPlanId(planId)) return Results.NotFound();
            var receipt = repo.FindBookmarkRemoval(scope.UserId, scope.WorkspaceId, planId);
            if (!(await authorization.AuthorizeAsync(context.User, null, ManagePolicy)).Succeeded) return Results.Forbid();
            return receipt == null ? Results.NotFound() : Results.Ok(receipt);
        }).RequireAuthorization(ManagePolicy).WithTags("Browser");

        // ── history ──

        // GET history — bounded pages ordered by LastVisitedAt and ID
        app.MapGet(BrowserApiRoutes.History, (int? offset, int? limit, ClaimsPrincipal principal, IBrowserRepository repo) =>
        {
            return Results.Ok(repo.ListHistory(GetUserId(principal), offset ?? 0, limit ?? BrowserQueryLimits.DefaultPageSize).Select(h => h.ToDto()));
        })
        .RequireAuthorization(ReadPolicy).AddEndpointFilter(ReadCurrent)
        .WithTags("Browser");

        // POST history — 记录一次访问（同 URL 则 VisitCount++）
        app.MapPost(BrowserApiRoutes.HistoryCreate, (CreateHistoryEntryRequest req, ClaimsPrincipal principal,
            IBrowserRepository repo, IWorkspaceRepository workspaces, IRegistryRepository registry) =>
        {
            if (string.IsNullOrWhiteSpace(req.Url))
                return Problem(400, "invalid-input", "url is required");
            var id = GetUserId(principal);
            lock (HistoryLock(id))
            {
                var workspace = workspaces.FindByUserId(id);
                if (workspace is null) return Results.NotFound();
                try
                {
                    if (!ReadSettings(registry, workspace).HistoryEnabled)
                        return Results.Problem(statusCode: 409, title: "HistoryDisabled");
                }
                catch (InvalidDataException) { return Results.Problem(statusCode: 409, title: "settings.invalid_document"); }
                var h = repo.UpsertHistory(id, req.Title, req.Url);
                return Results.Created($"/{RelaxKonOS.Protocol.Common.RelaxKonOsEndpoints.ApiVersionPrefix}/browser/history/{h.Id}", h.ToDto());
            }
        })
        .RequireAuthorization(ManagePolicy)
        .WithTags("Browser");

        // DELETE history/{id} — 删除单条
        app.MapDelete(BrowserApiRoutes.HistoryDelete, (Guid id, ClaimsPrincipal principal, IBrowserRepository repo) =>
        {
            return repo.DeleteHistory(GetUserId(principal), id)
                ? Results.NoContent()
                : Problem(404, "not-found", $"No history entry with id={id} (or it belongs to another user).");
        })
        .RequireAuthorization(ManagePolicy)
        .WithTags("Browser");

        app.MapPost(BrowserApiRoutes.HistoryUninstallReview, (HttpContext context, IBrowserRepository repo) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            if (context.Request.QueryString.HasValue) return Results.BadRequest();
            if (BusinessRemovalScope.From(context.User) is not { } scope) return Results.Forbid();
            if (context.RequestServices.GetService<BusinessUninstall>() == null) return Results.Conflict();
            return Results.Ok(HistoryRemoval.Review(scope, repo.InspectHistory(scope.UserId), uninstall: true));
        }).RequireAuthorization(ManagePolicy).WithTags("Browser");

        app.MapPost(BrowserApiRoutes.HistoryUninstallAuthorize, (HttpContext context, HistoryRemovalRequest request) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            if (context.Request.QueryString.HasValue) return Results.BadRequest();
            if (BusinessRemovalScope.From(context.User) is not { } scope) return Results.Forbid();
            var result = context.RequestServices.GetService<BusinessUninstall>()?
                .AuthorizeHistory(scope, context.User, request, context.RequestAborted);
            return result == null ? Results.Conflict() : Results.Ok(result);
        }).WithMetadata(new RequestSizeLimitAttribute(8192)).RequireAuthorization(ManagePolicy).WithTags("Browser");

        app.MapPost(BrowserApiRoutes.HistoryUninstallRevoke, (HttpContext context, RelaxKonOS.Protocol.Common.RevokeUninstallRequest request) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            if (context.Request.QueryString.HasValue) return Results.BadRequest();
            if (BusinessRemovalScope.From(context.User) is not { } scope) return Results.Forbid();
            if (!BrowserApiRoutes.IsHistoryUninstallAuthorizationId(request.AuthorizationId)) return Results.BadRequest();
            return context.RequestServices.GetService<BusinessUninstall>()?.Revoke(scope, context.User, request.AuthorizationId) == true
                ? Results.NoContent() : Results.NotFound();
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(1024)).RequireAuthorization(ManagePolicy).WithTags("Browser");

        app.MapPost(BrowserApiRoutes.HistoryRemovalReview, async (HttpContext context, IBrowserRepository repo, IAuthorizationService authorization) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            if (context.Request.QueryString.HasValue) return Results.BadRequest();
            if (BusinessRemovalScope.From(context.User) is not { } scope) return Results.Forbid();
            var state = repo.InspectHistory(scope.UserId);
            if (!(await authorization.AuthorizeAsync(context.User, null, ManagePolicy)).Succeeded) return Results.Forbid();
            return Results.Ok(HistoryRemoval.Review(scope, state));
        }).RequireAuthorization(ManagePolicy).WithTags("Browser");

        app.MapPost(BrowserApiRoutes.HistoryRemovalApply, (HttpContext context, HistoryRemovalRequest request,
            IBrowserRepository repo, IAuthorizationService authorization) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            if (context.Request.QueryString.HasValue) return Results.BadRequest();
            if (BusinessRemovalScope.From(context.User) is not { } scope) return Results.Forbid();
            bool Current() => authorization.AuthorizeAsync(context.User, null, ManagePolicy)
                .GetAwaiter().GetResult().Succeeded;
            var receipt = HistoryRemoval.Apply(scope, repo, request, Current, context.RequestAborted);
            return receipt == null ? Results.Conflict() : Results.Ok(receipt);
        }).WithMetadata(new RequestSizeLimitAttribute(8192)).RequireAuthorization(ManagePolicy).WithTags("Browser");

        app.MapGet(BrowserApiRoutes.HistoryRemovalReceipt, async (HttpContext context, string planId,
            IBrowserRepository repo, IAuthorizationService authorization) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            if (context.Request.QueryString.HasValue) return Results.BadRequest();
            if (BusinessRemovalScope.From(context.User) is not { } scope) return Results.Forbid();
            if (!BrowserApiRoutes.IsRemovalPlanId(planId)) return Results.NotFound();
            var receipt = repo.FindHistoryRemoval(scope.UserId, scope.WorkspaceId, planId);
            if (!(await authorization.AuthorizeAsync(context.User, null, ManagePolicy)).Succeeded) return Results.Forbid();
            return receipt == null ? Results.NotFound() : Results.Ok(receipt);
        }).RequireAuthorization(ManagePolicy).WithTags("Browser");

        return app;
    }

    private static Guid GetUserId(ClaimsPrincipal principal)
    {
        var sub = principal.FindFirst(JwtRegisteredClaimNames.Sub)?.Value
                  ?? principal.FindFirst(ClaimTypes.NameIdentifier)?.Value
                  ?? throw new InvalidOperationException("The JWT has no sub claim.");
        return Guid.Parse(sub);
    }

    private static BrowserSettingsDto ReadSettings(IRegistryRepository registry, RelaxKonOS.Server.Domain.Workspace workspace) =>
        WorkspaceConfigurationRegistry.Read<BrowserSettingsDto>(registry, workspace, WorkspaceConfigurationRegistry.BrowserPath).Normalize();

    /// <summary>The stable code doubles as the title; clients localize it (see FileEndpoints for why).</summary>
    private static IResult Problem(int status, string typeSuffix, string detail)
        => Results.Problem(detail: detail, statusCode: status, title: typeSuffix, type: ProblemBase + typeSuffix);
}
