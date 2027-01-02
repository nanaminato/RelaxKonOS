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
    internal sealed class DispatchDeniedException : Exception;

    internal sealed class RequestGuard(Func<Task<bool>> current)
    {
        private int _revoked;
        internal bool Revoked => Volatile.Read(ref _revoked) != 0;

        internal async Task<bool> IsCurrentAsync()
        {
            if (Revoked) return false;
            if (!await current()) Interlocked.Exchange(ref _revoked, 1);
            return !Revoked;
        }
    }

    internal static async Task RequireCurrentAsync(HttpContext? context, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var guard = context?.Features.Get<RequestGuard>();
        if (guard is null ? context?.GetEndpoint() is not null : !await guard.IsCurrentAsync())
            throw new DispatchDeniedException();
        ct.ThrowIfCancellationRequested();
    }

    internal static RouteGroupBuilder MapGitScope(this IEndpointRouteBuilder routes, bool search = false) =>
        GuardWorktree(routes, null, search);

    internal static RouteGroupBuilder MapWorktreeWrites(this IEndpointRouteBuilder routes, bool manage = false) =>
        GuardWorktree(routes, manage ? FileAuthorizationPolicies.Manage : FileAuthorizationPolicies.Write);

    private static RouteGroupBuilder GuardWorktree(IEndpointRouteBuilder routes, string? writePolicy, bool search = false) =>
        routes.MapGroup("").AddEndpointFilter(async (invocation, next) =>
        {
            var http = invocation.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            var principal = http.User;
            var auth = http.RequestServices.GetRequiredService<GitWorktreeAuthorization>();
            var ct = http.RequestAborted;
            Task<Observations.ObservationScope?> CaptureAsync() =>
                search ? auth.CaptureSearchAsync(http.User, ct) : auth.CaptureAsync(http.User, ct);
            var scope = await CaptureAsync();
            var policies = http.RequestServices.GetRequiredService<IAuthorizationService>();
            var workspace = writePolicy is null ? WorkspaceEndpoints.ReadPolicy : WorkspaceEndpoints.ManagePolicy;
            async Task<bool> AllowedAsync() => ReferenceEquals(principal, http.User)
                && (writePolicy is null || (await policies.AuthorizeAsync(principal, null, writePolicy)).Succeeded)
                && (await policies.AuthorizeAsync(principal, null, workspace)).Succeeded
                && ReferenceEquals(principal, http.User);
            async Task<bool> CurrentAsync() => await AllowedAsync() && await CaptureAsync() == scope;
            if (scope is null || !await AllowedAsync()) return Results.StatusCode(StatusCodes.Status403Forbidden);
            http.Features.Set(new GitConsoleScope(Convert.ToHexStringLower(
                SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(scope)))));
            var guard = new RequestGuard(CurrentAsync);
            http.Features.Set(guard);
            try
            {
                var result = await next(invocation);
                ct.ThrowIfCancellationRequested();
                if (!await guard.IsCurrentAsync()) return Results.StatusCode(StatusCodes.Status403Forbidden);
                // Reinspect the native identities, never replay a mutation to obtain its result.
                var reference = http.Request.RouteValues["id"] ?? http.Request.RouteValues["worktreeRef"];
                if (reference is string key && result is not IStatusCodeHttpResult { StatusCode: 404 })
                {
                    var resolver = http.RequestServices.GetRequiredService<GitWorktreeResolver>();
                    var tree = await resolver.ResolveForOperationAsync(http.User, key, ct);
                    if (!await guard.IsCurrentAsync()) return Results.StatusCode(StatusCodes.Status403Forbidden);
                    if (tree is null) return Results.NotFound();
                }
                return result;
            }
            catch (DispatchDeniedException)
            {
                ct.ThrowIfCancellationRequested();
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }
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
