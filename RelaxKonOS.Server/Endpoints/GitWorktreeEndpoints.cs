using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.ServerModule.Git.Contracts;
using RelaxKonOS.Server.Files;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Server.Git;

namespace RelaxKonOS.Server.Endpoints;

internal static class GitWorktreeEndpoints
{
    internal sealed record WriteGuard(Func<Task<bool>> IsCurrent);

    internal static RouteGroupBuilder MapGitScope(this IEndpointRouteBuilder routes) =>
        GuardWorktree(routes, null);

    internal static RouteGroupBuilder MapWorktreeWrites(this IEndpointRouteBuilder routes, bool manage = false) =>
        GuardWorktree(routes, manage ? FileAuthorizationPolicies.Manage : FileAuthorizationPolicies.Write);

    private static RouteGroupBuilder GuardWorktree(IEndpointRouteBuilder routes, string? writePolicy) =>
        routes.MapGroup("").AddEndpointFilter(async (invocation, next) =>
        {
            var http = invocation.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            var auth = http.RequestServices.GetRequiredService<GitWorktreeAuthorization>();
            var ct = http.RequestAborted;
            var scope = await auth.CaptureAsync(http.User, ct);
            async Task<bool> AllowedAsync() => writePolicy is null ||
                (await http.RequestServices.GetRequiredService<IAuthorizationService>()
                    .AuthorizeAsync(http.User, null, writePolicy)).Succeeded;
            async Task<bool> CurrentAsync() => await AllowedAsync() && await auth.CaptureAsync(http.User, ct) == scope;
            if (scope is null || !await AllowedAsync()) return Results.StatusCode(StatusCodes.Status403Forbidden);
            http.Features.Set(new GitConsoleScope(Convert.ToHexStringLower(
                SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(scope)))));
            if (writePolicy != null) http.Features.Set(new WriteGuard(CurrentAsync));
            var result = await next(invocation);
            ct.ThrowIfCancellationRequested();
            if (!await CurrentAsync()) return Results.StatusCode(StatusCodes.Status403Forbidden);
            // Reinspect the native identities, never replay a mutation to obtain its result.
            var reference = http.Request.RouteValues["id"] ?? http.Request.RouteValues["worktreeRef"];
            if (reference is string key && result is not IStatusCodeHttpResult { StatusCode: 404 })
            {
                var resolver = http.RequestServices.GetRequiredService<GitWorktreeResolver>();
                var tree = await resolver.ResolveForOperationAsync(http.User, key, ct);
                if (!await CurrentAsync()) return Results.StatusCode(StatusCodes.Status403Forbidden);
                if (tree is null) return Results.NotFound();
            }
            return result;
        });

    internal static async Task<IResult> ResolveAsync(GitResolveWorktreeRequest request, ClaimsPrincipal principal,
        [FromServices] GitWorktreeResolver resolver, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Path) || request.Path.Length > 4096 || !Path.IsPathFullyQualified(request.Path))
            return Results.BadRequest();
        var (tree, problem) = await resolver.ResolveAsync(principal, request.Path, ct);
        if (problem == "git.access_denied") return Results.Forbid();
        var directory = problem == "git.discovery_failed" ? await resolver.PlainAsync(principal, request.Path, ct) : null;
        if (directory != null) problem = null;
        var kind = directory != null ? GitResolveKind.PlainDirectory : tree != null ? GitResolveKind.Worktree :
            problem == "git.bare_repository" ? GitResolveKind.BareRepository : GitResolveKind.Unavailable;
        const string source = "git.native";
        var observation = ObservationSummary.Create(DateTimeOffset.UtcNow, [kind == GitResolveKind.Unavailable
            ? new(source, ObservationSourceStatus.Failed, [new(source, problem ?? "git.discovery_failed", true)])
            : new(source, ObservationSourceStatus.Succeeded, [])]);
        return Results.Ok(new GitResolveResult(kind, observation, tree == null ? null : Snapshot(tree), problem, directory?.Revision));
    }

    internal static async Task<IResult> InitializeAsync(GitInitRequest request, ClaimsPrincipal principal,
        [FromServices] GitWorktreeResolver resolver,
        [FromServices] RelaxKonOS.ServerModule.Git.Contracts.IGitRepositoryService repositories, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.ExpectedDirectoryRevision)) return Results.StatusCode(428);
        if (request.ExpectedDirectoryRevision.Length != 64 || !request.ExpectedDirectoryRevision.All(char.IsAsciiHexDigit)
            || string.IsNullOrWhiteSpace(request.Path) || request.Path.Length > 4096 || !Path.IsPathFullyQualified(request.Path))
            return Results.BadRequest();
        var verified = await resolver.PlainAsync(principal, request.Path, ct);
        if (verified is not { } plain || plain.Revision != request.ExpectedDirectoryRevision) return Results.Conflict();
        try
        {
            var result = await repositories.InitRepositoryAsync(new(request.Path, plain.Native), plain.User, ct);
            return result.Operation is "busy" or "directory_changed" ? Results.Conflict() : Results.Ok(result);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ArgumentException)
        {
            ct.ThrowIfCancellationRequested();
            return Results.Conflict();
        }
    }

    internal static async Task<IResult> DetailsAsync(string worktreeRef, ClaimsPrincipal principal,
        [FromServices] GitWorktreeResolver resolver, CancellationToken ct)
    {
        var tree = await resolver.ResolveForOperationAsync(principal, worktreeRef, ct);
        return tree is null ? Results.NotFound() : Results.Ok(Snapshot(tree));
    }

    private static GitWorktreeSnapshot Snapshot(GitResolvedWorktree tree)
    {
        var native = tree.Native;
        var kind = native.Commit is null ? GitHeadKind.Unborn :
            native.Branch is null ? GitHeadKind.Detached : GitHeadKind.Branch;
        var name = Path.GetFileName(native.Root);
        var revision = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[]
        {
            tree.Target.RootId, tree.Target.AdminId, tree.Target.CommonId, native.Branch, native.Commit,
            native.Upstream, native.ConfigVersion
        })));
        return new(tree.Reference, native.Root, string.IsNullOrWhiteSpace(name) ? native.Root : name,
            kind, native.Branch, native.Commit, native.Upstream, native.ConfigVersion, revision,
            [new("read", ActionAvailability.Allowed, null)]);
    }
}
