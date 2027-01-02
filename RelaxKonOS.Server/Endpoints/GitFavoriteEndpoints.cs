using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Server.Git;

namespace RelaxKonOS.Server.Endpoints;

internal static class GitFavoriteEndpoints
{
    internal static void MapGitFavorites(this IEndpointRouteBuilder app)
    {
        var scoped = app.MapGitScope();
        scoped.MapGet(GitApiRoutes.Favorites, ListAsync).RequireAuthorization().WithTags("Git");
        var writes = app.MapWorktreeWrites();
        writes.MapPost(GitApiRoutes.Favorites, AddAsync).RequireAuthorization().WithTags("Git");
        writes.MapDelete(GitApiRoutes.Favorite, RemoveAsync).RequireAuthorization().WithTags("Git");
    }

    internal static async Task<IResult> ListAsync(ClaimsPrincipal principal, [FromServices] GitWorktreeAuthorization auth,
        [FromServices] IGitFavoriteStore store, CancellationToken ct)
    {
        var scope = await auth.CaptureAsync(principal, ct);
        if (scope is null) return Results.Forbid();
        var favorites = await store.ListAsync(scope.SubjectId, ct);
        return await auth.CaptureAsync(principal, ct) == scope ? Results.Ok(favorites) : Results.Forbid();
    }

    internal static async Task<IResult> AddAsync(AddGitFavoriteRequest request, ClaimsPrincipal principal,
        [FromServices] GitWorktreeResolver resolver, [FromServices] GitWorktreeAuthorization auth,
        [FromServices] IGitFavoriteStore store, CancellationToken ct)
    {
        var scope = await auth.CaptureAsync(principal, ct);
        if (scope is null) return Results.Forbid();
        var tree = await resolver.ResolveForOperationAsync(principal, request.WorktreeRef, ct);
        if (tree is null) return Results.NotFound();
        try
        {
            var favorite = await store.AddAsync(scope.SubjectId, tree, request.DisplayName, ct);
            return await auth.CaptureAsync(principal, ct) == scope ? Results.Ok(favorite) : Results.Forbid();
        }
        catch (ArgumentException) { return Results.BadRequest(); }
    }

    internal static async Task<IResult> RemoveAsync(string favoriteId, [FromQuery] string? revision,
        ClaimsPrincipal principal, [FromServices] GitWorktreeAuthorization auth,
        [FromServices] IGitFavoriteStore store, CancellationToken ct)
    {
        var scope = await auth.CaptureAsync(principal, ct);
        if (scope is null) return Results.Forbid();
        if (string.IsNullOrWhiteSpace(revision)) return Results.StatusCode(StatusCodes.Status428PreconditionRequired);
        if (!favoriteId.StartsWith("fav_", StringComparison.Ordinal) || !Guid.TryParseExact(favoriteId[4..], "N", out _)
            || !Guid.TryParseExact(revision, "N", out _)) return Results.BadRequest();
        return await store.RemoveAsync(scope.SubjectId, favoriteId, revision, ct)
            ? Results.NoContent() : Results.Conflict();
    }
}
