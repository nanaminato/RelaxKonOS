using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;
using System.IdentityModel.Tokens.Jwt;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Server.Git;
using RelaxKonOS.ServerModule.Git.Contracts;

namespace RelaxKonOS.Server.Endpoints;

public static class GitWorkspaceEndpoints
{
    internal static async Task<IResult> ReviewedAsync(string? expectedRevision, Func<string, Task<GitOperationResult>> run)
    {
        if (expectedRevision == null) return Results.StatusCode(428);
        if (!GitOperationPreconditions.IsRevision(expectedRevision)) return Results.BadRequest();
        var result = await run(expectedRevision);
        return result.Operation == "status_changed"
            ? Results.Problem(statusCode: 409, title: "Review the changed workspace",
                type: "https://relaxkonos.app/problems/git-workspace-changed")
            : Results.Ok(result);
    }

    public static void MapGitWorkspaceEndpoints(this IEndpointRouteBuilder app)
    {
        var reads = app.MapGitScope();
        var writes = app.MapWorktreeWrites();
        var management = app.MapWorktreeWrites(manage: true);
        reads.MapGet(GitApiRoutes.Graph, async (string id, [FromServices] GitWorktreeResolver resolver, string? reference, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            try { return Results.Ok(await service.GetGraphAsync(repoId, UserId(principal), reference, ct)); }
            catch (ArgumentException ex) { return Results.Problem(statusCode: 400, title: "Invalid Git reference", detail: ex.Message); }
            catch (InvalidOperationException ex) { return Results.Problem(statusCode: 409, title: "Git read failed", detail: ex.Message); }
        }).RequireAuthorization().WithTags("Git");
        reads.MapGet(GitApiRoutes.Console, async (string id, [FromServices] GitWorktreeResolver resolver, long? after, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            try { return Results.Ok(await service.GetConsoleAsync(repoId, UserId(principal), after ?? 0, ct)); }
            catch (InvalidOperationException ex) { return Results.Problem(statusCode: 409, title: "Git read failed", detail: ex.Message); }
        }).RequireAuthorization().WithTags("Git");
        reads.MapGet(GitApiRoutes.ListTags, async (string id, [FromServices] GitWorktreeResolver resolver, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            try { return Results.Ok(await service.ListTagsAsync(repoId, UserId(principal), ct)); }
            catch (ArgumentException ex) { return Results.Problem(statusCode: 400, title: "Invalid Git request", type: "https://relaxkonos.app/problems/git-workspace-invalid", detail: ex.Message); }
            catch (InvalidOperationException ex) { return Results.Problem(statusCode: 409, title: "Git operation failed", type: "https://relaxkonos.app/problems/git-workspace-failed", detail: ex.Message); }
        }).RequireAuthorization().WithTags("Git");
        writes.MapPost(GitApiRoutes.CreateTag, async (string id, [FromServices] GitWorktreeResolver resolver, GitTagCreateRequest request, string? expectedRevision, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            try { return await GitWorkspaceEndpoints.ReviewedAsync(expectedRevision, revision => service.CreateTagAsync(repoId, revision, UserId(principal), request, ct)); }
            catch (ArgumentException ex) { return Results.Problem(statusCode: 400, title: "Invalid Git request", type: "https://relaxkonos.app/problems/git-workspace-invalid", detail: ex.Message); }
            catch (InvalidOperationException ex) { return Results.Problem(statusCode: 409, title: "Git operation failed", type: "https://relaxkonos.app/problems/git-workspace-failed", detail: ex.Message); }
        }).RequireAuthorization().WithTags("Git");
        writes.MapPost(GitApiRoutes.Rebase, async (string id, [FromServices] GitWorktreeResolver resolver, GitReferenceRequest request, string? expectedRevision, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            try { return await GitWorkspaceEndpoints.ReviewedAsync(expectedRevision, revision => service.RebaseAsync(repoId, revision, UserId(principal), request, ct)); }
            catch (ArgumentException ex) { return Results.Problem(statusCode: 400, title: "Invalid Git request", type: "https://relaxkonos.app/problems/git-workspace-invalid", detail: ex.Message); }
            catch (InvalidOperationException ex) { return Results.Problem(statusCode: 409, title: "Git operation failed", type: "https://relaxkonos.app/problems/git-workspace-failed", detail: ex.Message); }
        }).RequireAuthorization().WithTags("Git");
        writes.MapPost(GitApiRoutes.CherryPick, async (string id, [FromServices] GitWorktreeResolver resolver, GitReferenceRequest request, string? expectedRevision, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            try { return await GitWorkspaceEndpoints.ReviewedAsync(expectedRevision, revision => service.CherryPickAsync(repoId, revision, UserId(principal), request, ct)); }
            catch (ArgumentException ex) { return Results.Problem(statusCode: 400, title: "Invalid Git request", type: "https://relaxkonos.app/problems/git-workspace-invalid", detail: ex.Message); }
            catch (InvalidOperationException ex) { return Results.Problem(statusCode: 409, title: "Git operation failed", type: "https://relaxkonos.app/problems/git-workspace-failed", detail: ex.Message); }
        }).RequireAuthorization().WithTags("Git");
        reads.MapGet(GitApiRoutes.ListStashes, async (string id, [FromServices] GitWorktreeResolver resolver, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            try { return Results.Ok(await service.ListStashesAsync(repoId, UserId(principal), ct)); }
            catch (ArgumentException ex) { return Results.Problem(statusCode: 400, title: "Invalid Git request", type: "https://relaxkonos.app/problems/git-workspace-invalid", detail: ex.Message); }
            catch (InvalidOperationException ex) { return Results.Problem(statusCode: 409, title: "Git operation failed", type: "https://relaxkonos.app/problems/git-workspace-failed", detail: ex.Message); }
        }).RequireAuthorization().WithTags("Git");
        writes.MapPost(GitApiRoutes.Stash, async (string id, [FromServices] GitWorktreeResolver resolver, GitStashRequest request, string? expectedRevision, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            try { return await GitWorkspaceEndpoints.ReviewedAsync(expectedRevision, revision => service.StashAsync(repoId, revision, UserId(principal), request, ct)); }
            catch (ArgumentException ex) { return Results.Problem(statusCode: 400, title: "Invalid Git request", type: "https://relaxkonos.app/problems/git-workspace-invalid", detail: ex.Message); }
            catch (InvalidOperationException ex) { return Results.Problem(statusCode: 409, title: "Git operation failed", type: "https://relaxkonos.app/problems/git-workspace-failed", detail: ex.Message); }
        }).RequireAuthorization().WithTags("Git");
        reads.MapGet(GitApiRoutes.ListWorktrees, async (string id, [FromServices] GitWorktreeResolver resolver, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            try { return Results.Ok(await service.ListWorktreesAsync(repoId, UserId(principal), ct)); }
            catch (ArgumentException ex) { return Results.Problem(statusCode: 400, title: "Invalid Git request", type: "https://relaxkonos.app/problems/git-workspace-invalid", detail: ex.Message); }
            catch (InvalidOperationException ex) { return Results.Problem(statusCode: 409, title: "Git operation failed", type: "https://relaxkonos.app/problems/git-workspace-failed", detail: ex.Message); }
        }).RequireAuthorization().WithTags("Git");
        management.MapPost(GitApiRoutes.CreateWorktree, async (string id, [FromServices] GitWorktreeResolver resolver, GitWorktreeCreateRequest request, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            try { return await ReviewedAsync(request.ExpectedRevision,
                _ => service.CreateWorktreeAsync(repoId, UserId(principal), request, ct)); }
            catch (ArgumentException ex) { return Results.Problem(statusCode: 400, title: "Invalid Git request", type: "https://relaxkonos.app/problems/git-workspace-invalid", detail: ex.Message); }
            catch (InvalidOperationException ex) { return Results.Problem(statusCode: 409, title: "Git operation failed", type: "https://relaxkonos.app/problems/git-workspace-failed", detail: ex.Message); }
        }).RequireAuthorization().WithTags("Git");
        management.MapPost(GitApiRoutes.RemoveWorktree, async (string id, [FromServices] GitWorktreeResolver resolver, GitWorktreeRemoveRequest request, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            try { return await ReviewedAsync(request.ExpectedRevision,
                _ => service.RemoveWorktreeAsync(repoId, UserId(principal), request, ct)); }
            catch (ArgumentException ex) { return Results.Problem(statusCode: 400, title: "Invalid Git request", type: "https://relaxkonos.app/problems/git-workspace-invalid", detail: ex.Message); }
            catch (InvalidOperationException ex) { return Results.Problem(statusCode: 409, title: "Git operation failed", type: "https://relaxkonos.app/problems/git-workspace-failed", detail: ex.Message); }
        }).RequireAuthorization().WithTags("Git");
        reads.MapPost(GitApiRoutes.ExportPatch, async (string id, [FromServices] GitWorktreeResolver resolver, GitPatchRequest request, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            try { return Results.Ok(await service.ExportPatchAsync(repoId, UserId(principal), request, ct)); }
            catch (ArgumentException ex) { return Results.Problem(statusCode: 400, title: "Invalid Git request", type: "https://relaxkonos.app/problems/git-workspace-invalid", detail: ex.Message); }
            catch (InvalidOperationException ex) { return Results.Problem(statusCode: 409, title: "Git operation failed", type: "https://relaxkonos.app/problems/git-workspace-failed", detail: ex.Message); }
        }).RequireAuthorization().WithTags("Git");
        writes.MapPost(GitApiRoutes.ApplyPatch, async (string id, [FromServices] GitWorktreeResolver resolver, GitPatchApplyRequest request, string? expectedRevision, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            try { return await GitWorkspaceEndpoints.ReviewedAsync(expectedRevision, revision => service.ApplyPatchAsync(repoId, revision, UserId(principal), request, ct)); }
            catch (ArgumentException ex) { return Results.Problem(statusCode: 400, title: "Invalid Git request", type: "https://relaxkonos.app/problems/git-workspace-invalid", detail: ex.Message); }
            catch (InvalidOperationException ex) { return Results.Problem(statusCode: 409, title: "Git operation failed", type: "https://relaxkonos.app/problems/git-workspace-failed", detail: ex.Message); }
        }).RequireAuthorization().WithTags("Git");
        management.MapPost(GitApiRoutes.Clone, async (GitCloneRequest request, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            try { return Results.Ok(await service.CloneAsync(request, UserId(principal), ct)); }
            catch (ArgumentException ex) { return Results.Problem(statusCode: 400, title: "Invalid Git request", type: "https://relaxkonos.app/problems/git-workspace-invalid", detail: ex.Message); }
            catch (InvalidOperationException ex) { return Results.Problem(statusCode: 409, title: "Git operation failed", type: "https://relaxkonos.app/problems/git-workspace-failed", detail: ex.Message); }
        }).RequireAuthorization().WithTags("Git");
    }
    private static Guid UserId(ClaimsPrincipal principal)
        => Guid.Parse(principal.FindFirstValue(JwtRegisteredClaimNames.Sub) ?? principal.FindFirstValue(ClaimTypes.NameIdentifier)!);
}
