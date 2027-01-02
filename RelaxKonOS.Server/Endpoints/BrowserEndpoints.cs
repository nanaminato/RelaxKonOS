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

    private sealed class AccessEnded : Exception;

    private sealed class BrowserAccess(HttpContext context, ClaimsPrincipal principal, BusinessRemovalScope login,
        IAuthorizationService authorization)
    {
        public BusinessRemovalScope Login { get; } = login;
        private readonly string? _app = principal.FindFirstValue("app_id");

        public bool Matches() => ReferenceEquals(context.User, principal) &&
            BusinessRemovalScope.From(principal) == Login && principal.FindFirstValue("app_id") == _app &&
            principal.Claims.Where(c => c.Type is "sub" or ClaimTypes.NameIdentifier)
                .All(c => Guid.TryParse(c.Value, out var id) && id == Login.UserId);

        public async Task<bool> CurrentAsync(string policy)
        {
            context.RequestAborted.ThrowIfCancellationRequested();
            if (!Matches() || !(await authorization.AuthorizeAsync(principal, null, policy).ConfigureAwait(false)).Succeeded)
                return false;
            context.RequestAborted.ThrowIfCancellationRequested();
            return Matches();
        }

        public void RequireControl()
        {
            if (!CurrentAsync(ManagePolicy).GetAwaiter().GetResult()) throw new AccessEnded();
        }
    }

    private static BrowserAccess Access(HttpContext context) =>
        context.Features.Get<BrowserAccess>() ?? throw new AccessEnded();

    private static async ValueTask<object?> CheckCurrent(EndpointFilterInvocationContext invocation,
        EndpointFilterDelegate next, string policy)
    {
        var context = invocation.HttpContext;
        context.Response.Headers.CacheControl = "no-store";
        var principal = context.User;
        if (BusinessRemovalScope.From(principal) is not { } login) return Results.Forbid();
        var access = new BrowserAccess(context, principal, login,
            context.RequestServices.GetRequiredService<IAuthorizationService>());
        if (!access.Matches()) return Results.Forbid();
        context.Features.Set(access);
        try
        {
            var result = await next(invocation);
            return await access.CurrentAsync(policy) ? result : Results.Forbid();
        }
        catch (AccessEnded) { return Results.Forbid(); }
    }

    public static IEndpointRouteBuilder MapBrowserEndpoints(this IEndpointRouteBuilder app)
    {
        static ValueTask<object?> ReadCurrent(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
            => CheckCurrent(invocation, next, ReadPolicy);
        static ValueTask<object?> ManageCurrent(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next)
            => CheckCurrent(invocation, next, ManagePolicy);

        app.MapGet(BrowserApiRoutes.Settings, (HttpContext context, IWorkspaceRepository workspaces, IRegistryRepository registry) =>
        {
            var workspace = workspaces.FindByUserId(Access(context).Login.UserId);
            if (workspace is null) return Results.NotFound();
            if (workspace.Id != Access(context).Login.WorkspaceId) return Results.Forbid();
            try { return Results.Ok(ReadSettings(registry, workspace)); }
            catch (InvalidDataException) { return Results.Problem(statusCode: 409, title: "settings.invalid_document"); }
        })
        .RequireAuthorization(ReadPolicy).AddEndpointFilter(ReadCurrent)
        .WithTags("Browser");

        app.MapPut(BrowserApiRoutes.Settings, (BrowserSettingsDto request, HttpContext context, IWorkspaceRepository workspaces, IRegistryRepository registry) =>
        {
            var workspace = workspaces.FindByUserId(Access(context).Login.UserId);
            if (workspace is null) return Results.NotFound();
            if (workspace.Id != Access(context).Login.WorkspaceId) return Results.Forbid();

            if (request.HomePage is { Length: > 0 } home && !BrowserAddress.CanSync(home))
                return Problem(400, "invalid-input", "Expected an HTTP(S) homepage without user information.");
            var settings = request.Normalize();
            lock (HistoryLock(workspace.UserId))
            {
                WorkspaceConfigurationRegistry.Write(Access(context).RequireControl, registry, workspace, WorkspaceConfigurationRegistry.BrowserPath, settings, workspace.UserId.ToString("D"));
            }
            return Results.Ok(settings);
        })
        .RequireAuthorization(ManagePolicy).AddEndpointFilter(ManageCurrent)
        .WithTags("Browser");

        // ── bookmarks ──

        app.MapPost(BrowserApiRoutes.Backup, (HttpContext context, IBrowserRepository repo,
            IUserRepository users, IConfiguration config) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var id = Access(context).Login.UserId;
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
            if (!scope.StillBound(config, users.FindById(id))) return Results.Problem(statusCode: 409, title: "KeyUnavailable");
            return data.Length <= BrowserBackup.MaximumBytes ? Results.Ok(new BrowserBackup(data))
                : Results.Problem(statusCode: 413, title: "BackupTooLarge");
        }).RequireAuthorization(ManagePolicy).AddEndpointFilter(ManageCurrent).WithTags("Browser");

        app.MapPost(BrowserApiRoutes.Restore, (BrowserBackup request, HttpContext context,
            IBrowserRepository repo, IUserRepository users, IConfiguration config) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            if (request.Data is not { Length: > 0 and <= BrowserBackup.MaximumBytes })
                return Results.Problem(statusCode: 400, title: "InvalidBackup");
            var id = Access(context).Login.UserId;
            using var scope = BusinessRecovery.Open(config, users.FindById(id));
            if (scope is null) return Results.Problem(statusCode: 409, title: "KeyUnavailable");
            StateRestoreResult<BrowserExportBundle> result;
            try
            {
                result = scope.RestoreDefinition<BrowserExportBundle>(request.Data, BrowserStateBoundary.BookmarkDomain);
            }
            catch (JsonException) { return Results.Problem(statusCode: 400, title: "InvalidBackup"); }
            if (result.Outcome != StateRestoreOutcome.Restored)
                return Results.Problem(statusCode: 409, title: result.Outcome.ToString());
            if (result.Value is not { } payload || !BrowserStateBoundary.ValidBackup(payload))
                return Results.Problem(statusCode: 400, title: "InvalidBookmark");
            var entries = payload.Bookmarks;
            bool MayCommit()
            {
                Access(context).RequireControl();
                var bound = scope.StillBound(config, users.FindById(id));
                context.RequestAborted.ThrowIfCancellationRequested();
                return bound;
            }
            var added = repo.MergeBookmarks(id, entries.Select(b => new CreateBookmarkRequest(b.Title, b.Url)).ToArray(), MayCommit);
            if (added is not int count)
                return Results.Problem(statusCode: 409, title: "KeyUnavailable");
            return Results.Ok(new BrowserRestoreResult(count, entries.Count - count));
        }).WithMetadata(new RequestSizeLimitAttribute(6 * 1024 * 1024)).RequireAuthorization(ManagePolicy).AddEndpointFilter(ManageCurrent).WithTags("Browser");

        app.MapGet(BrowserApiRoutes.Bookmarks, (int? offset, int? limit, HttpContext context, IBrowserRepository repo) =>
        {
            if (context.Request.Query.Any(p => p.Key is not ("offset" or "limit") || p.Value.Count != 1))
                return Problem(400, "invalid-input", "Only offset and limit are supported.");
            return Results.Ok(repo.ListBookmarks(Access(context).Login.UserId, offset ?? 0,
                limit ?? BrowserQueryLimits.DefaultPageSize).Select(b => b.ToDto()));
        }).RequireAuthorization(ReadPolicy).AddEndpointFilter(ReadCurrent).WithTags("Browser");

        // Keep the visited URL out of request paths and access logs.
        app.MapPost(BrowserApiRoutes.BookmarkLookup, (BookmarkLookupRequest request, HttpContext context, IBrowserRepository repo) =>
        {
            if (context.Request.QueryString.HasValue || !BrowserAddress.CanSync(request.Url))
                return Problem(400, "invalid-input", "Expected an HTTP(S) address without user information.");
            var found = repo.ListBookmarks(Access(context).Login.UserId, 0, 1, request.Url).SingleOrDefault();
            return Results.Ok(new BookmarkLookupResult(found?.ToDto()));
        }).WithMetadata(new RequestSizeLimitAttribute(64 * 1024))
            .RequireAuthorization(ReadPolicy).AddEndpointFilter(ReadCurrent).WithTags("Browser");

        // POST bookmarks — 新增（同 URL 则更新 Title）
        app.MapPost(BrowserApiRoutes.BookmarksCreate, (CreateBookmarkRequest req, HttpContext context, IBrowserRepository repo) =>
        {
            if (!BrowserAddress.CanSync(req.Url) || req.Title is not { Length: <= 8192 })
                return Problem(400, "invalid-input", "Expected an HTTP(S) bookmark without user information.");
            var bm = repo.UpsertBookmark(Access(context).RequireControl, Access(context).Login.UserId, req.Title, req.Url);
            return Results.Created($"/{RelaxKonOS.Protocol.Common.RelaxKonOsEndpoints.ApiVersionPrefix}/browser/bookmarks/{bm.Id}", bm.ToDto());
        })
        .RequireAuthorization(ManagePolicy).AddEndpointFilter(ManageCurrent)
        .WithTags("Browser");

        // DELETE bookmarks/{id} — 删除单条
        app.MapDelete(BrowserApiRoutes.BookmarksDelete, (Guid id, HttpContext context, IBrowserRepository repo) =>
        {
            return repo.DeleteBookmark(Access(context).RequireControl, Access(context).Login.UserId, id)
                ? Results.NoContent()
                : Problem(404, "not-found", $"No bookmark with id={id} (or it belongs to another user).");
        })
        .RequireAuthorization(ManagePolicy).AddEndpointFilter(ManageCurrent)
        .WithTags("Browser");

        app.MapPost(BrowserApiRoutes.UninstallReview, (HttpContext context, IBrowserRepository repo) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            if (context.Request.QueryString.HasValue) return Results.BadRequest();
            var scope = Access(context).Login;
            if (context.RequestServices.GetService<BusinessUninstall>() == null) return Results.Conflict();
            return Results.Ok(BookmarkRemoval.Review(scope, repo.InspectBookmarks(scope.UserId), uninstall: true));
        }).RequireAuthorization(ManagePolicy).AddEndpointFilter(ManageCurrent).WithTags("Browser");

        app.MapPost(BrowserApiRoutes.UninstallAuthorize, (HttpContext context, BookmarkRemovalRequest request) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            if (context.Request.QueryString.HasValue) return Results.BadRequest();
            var scope = Access(context).Login;
            var result = context.RequestServices.GetService<BusinessUninstall>()?
                .Authorize(scope, context.User, request, context.RequestAborted);
            return result == null ? Results.Conflict() : Results.Ok(result);
        }).WithMetadata(new RequestSizeLimitAttribute(8192)).RequireAuthorization(ManagePolicy).AddEndpointFilter(ManageCurrent).WithTags("Browser");

        app.MapPost(BrowserApiRoutes.UninstallRevoke, (HttpContext context, RelaxKonOS.Protocol.Common.RevokeUninstallRequest request) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            if (context.Request.QueryString.HasValue) return Results.BadRequest();
            var scope = Access(context).Login;
            if (!BrowserApiRoutes.IsUninstallAuthorizationId(request.AuthorizationId)) return Results.BadRequest();
            return context.RequestServices.GetService<BusinessUninstall>()?.Revoke(scope, context.User, request.AuthorizationId) == true
                ? Results.NoContent() : Results.NotFound();
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(1024)).RequireAuthorization(ManagePolicy).AddEndpointFilter(ManageCurrent).WithTags("Browser");

        app.MapPost(BrowserApiRoutes.RemovalReview, (HttpContext context, IBrowserRepository repo) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var scope = Access(context).Login;
            var state = repo.InspectBookmarks(Access(context).Login.UserId);
            return Results.Ok(BookmarkRemoval.Review(scope, state));
        }).RequireAuthorization(ManagePolicy).AddEndpointFilter(ManageCurrent).WithTags("Browser");

        app.MapPost(BrowserApiRoutes.RemovalApply, (HttpContext context, BookmarkRemovalRequest request,
            IBrowserRepository repo) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var scope = Access(context).Login;
            bool Current() => Access(context).CurrentAsync(ManagePolicy).GetAwaiter().GetResult();
            var receipt = BookmarkRemoval.Apply(scope, repo, request, Current, context.RequestAborted);
            return receipt == null ? Results.Conflict() : Results.Ok(receipt);
        }).WithMetadata(new RequestSizeLimitAttribute(8192)).RequireAuthorization(ManagePolicy).AddEndpointFilter(ManageCurrent).WithTags("Browser");

        app.MapGet(BrowserApiRoutes.RemovalReceipt, (HttpContext context, string planId,
            IBrowserRepository repo) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var scope = Access(context).Login;
            if (!BrowserApiRoutes.IsRemovalPlanId(planId)) return Results.NotFound();
            var receipt = repo.FindBookmarkRemoval(scope.UserId, scope.WorkspaceId, planId);
            return receipt == null ? Results.NotFound() : Results.Ok(receipt);
        }).RequireAuthorization(ManagePolicy).AddEndpointFilter(ManageCurrent).WithTags("Browser");

        // ── history ──

        // GET history — bounded pages ordered by LastVisitedAt and ID
        app.MapGet(BrowserApiRoutes.History, (int? offset, int? limit, HttpContext context, IBrowserRepository repo) =>
        {
            return Results.Ok(repo.ListHistory(Access(context).Login.UserId, offset ?? 0, limit ?? BrowserQueryLimits.DefaultPageSize).Select(h => h.ToDto()));
        })
        .RequireAuthorization(ReadPolicy).AddEndpointFilter(ReadCurrent)
        .WithTags("Browser");

        // POST history — 记录一次访问（同 URL 则 VisitCount++）
        app.MapPost(BrowserApiRoutes.HistoryCreate, (CreateHistoryEntryRequest req, HttpContext context,
            IBrowserRepository repo, IWorkspaceRepository workspaces, IRegistryRepository registry) =>
        {
            if (!BrowserAddress.CanSync(req.Url) || req.Title is not { Length: <= 8192 })
                return Problem(400, "invalid-input", "Expected an HTTP(S) address without user information.");
            var id = Access(context).Login.UserId;
            lock (HistoryLock(id))
            {
                var workspace = workspaces.FindByUserId(id);
                if (workspace is null) return Results.NotFound();
                if (workspace.Id != Access(context).Login.WorkspaceId) return Results.Forbid();
                try
                {
                    if (!ReadSettings(registry, workspace).HistoryEnabled)
                        return Results.Problem(statusCode: 409, title: "HistoryDisabled");
                }
                catch (InvalidDataException) { return Results.Problem(statusCode: 409, title: "settings.invalid_document"); }
                var h = repo.UpsertHistory(Access(context).RequireControl, id, req.Title, req.Url);
                return Results.Created($"/{RelaxKonOS.Protocol.Common.RelaxKonOsEndpoints.ApiVersionPrefix}/browser/history/{h.Id}", h.ToDto());
            }
        })
        .RequireAuthorization(ManagePolicy).AddEndpointFilter(ManageCurrent)
        .WithTags("Browser");

        // DELETE history/{id} — 删除单条
        app.MapDelete(BrowserApiRoutes.HistoryDelete, (Guid id, HttpContext context, IBrowserRepository repo) =>
        {
            return repo.DeleteHistory(Access(context).RequireControl, Access(context).Login.UserId, id)
                ? Results.NoContent()
                : Problem(404, "not-found", $"No history entry with id={id} (or it belongs to another user).");
        })
        .RequireAuthorization(ManagePolicy).AddEndpointFilter(ManageCurrent)
        .WithTags("Browser");

        app.MapPost(BrowserApiRoutes.HistoryUninstallReview, (HttpContext context, IBrowserRepository repo) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            if (context.Request.QueryString.HasValue) return Results.BadRequest();
            var scope = Access(context).Login;
            if (context.RequestServices.GetService<BusinessUninstall>() == null) return Results.Conflict();
            return Results.Ok(HistoryRemoval.Review(scope, repo.InspectHistory(scope.UserId), uninstall: true));
        }).RequireAuthorization(ManagePolicy).AddEndpointFilter(ManageCurrent).WithTags("Browser");

        app.MapPost(BrowserApiRoutes.HistoryUninstallAuthorize, (HttpContext context, HistoryRemovalRequest request) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            if (context.Request.QueryString.HasValue) return Results.BadRequest();
            var scope = Access(context).Login;
            var result = context.RequestServices.GetService<BusinessUninstall>()?
                .AuthorizeHistory(scope, context.User, request, context.RequestAborted);
            return result == null ? Results.Conflict() : Results.Ok(result);
        }).WithMetadata(new RequestSizeLimitAttribute(8192)).RequireAuthorization(ManagePolicy).AddEndpointFilter(ManageCurrent).WithTags("Browser");

        app.MapPost(BrowserApiRoutes.HistoryUninstallRevoke, (HttpContext context, RelaxKonOS.Protocol.Common.RevokeUninstallRequest request) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            if (context.Request.QueryString.HasValue) return Results.BadRequest();
            var scope = Access(context).Login;
            if (!BrowserApiRoutes.IsHistoryUninstallAuthorizationId(request.AuthorizationId)) return Results.BadRequest();
            return context.RequestServices.GetService<BusinessUninstall>()?.Revoke(scope, context.User, request.AuthorizationId) == true
                ? Results.NoContent() : Results.NotFound();
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(1024)).RequireAuthorization(ManagePolicy).AddEndpointFilter(ManageCurrent).WithTags("Browser");

        app.MapPost(BrowserApiRoutes.HistoryRemovalReview, (HttpContext context, IBrowserRepository repo) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            if (context.Request.QueryString.HasValue) return Results.BadRequest();
            var scope = Access(context).Login;
            var state = repo.InspectHistory(scope.UserId);
            return Results.Ok(HistoryRemoval.Review(scope, state));
        }).RequireAuthorization(ManagePolicy).AddEndpointFilter(ManageCurrent).WithTags("Browser");

        app.MapPost(BrowserApiRoutes.HistoryRemovalApply, (HttpContext context, HistoryRemovalRequest request,
            IBrowserRepository repo) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            if (context.Request.QueryString.HasValue) return Results.BadRequest();
            var scope = Access(context).Login;
            bool Current() => Access(context).CurrentAsync(ManagePolicy).GetAwaiter().GetResult();
            var receipt = HistoryRemoval.Apply(scope, repo, request, Current, context.RequestAborted);
            return receipt == null ? Results.Conflict() : Results.Ok(receipt);
        }).WithMetadata(new RequestSizeLimitAttribute(8192)).RequireAuthorization(ManagePolicy).AddEndpointFilter(ManageCurrent).WithTags("Browser");

        app.MapGet(BrowserApiRoutes.HistoryRemovalReceipt, (HttpContext context, string planId,
            IBrowserRepository repo) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            if (context.Request.QueryString.HasValue) return Results.BadRequest();
            var scope = Access(context).Login;
            if (!BrowserApiRoutes.IsRemovalPlanId(planId)) return Results.NotFound();
            var receipt = repo.FindHistoryRemoval(scope.UserId, scope.WorkspaceId, planId);
            return receipt == null ? Results.NotFound() : Results.Ok(receipt);
        }).RequireAuthorization(ManagePolicy).AddEndpointFilter(ManageCurrent).WithTags("Browser");

        return app;
    }

    private static BrowserSettingsDto ReadSettings(IRegistryRepository registry, RelaxKonOS.Server.Domain.Workspace workspace) =>
        WorkspaceConfigurationRegistry.Read<BrowserSettingsDto>(registry, workspace, WorkspaceConfigurationRegistry.BrowserPath).Normalize();

    /// <summary>The stable code doubles as the title; clients localize it (see FileEndpoints for why).</summary>
    private static IResult Problem(int status, string typeSuffix, string detail)
        => Results.Problem(detail: detail, statusCode: status, title: typeSuffix, type: ProblemBase + typeSuffix);
}
