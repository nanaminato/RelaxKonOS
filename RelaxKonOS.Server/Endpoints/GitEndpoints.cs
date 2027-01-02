using RelaxKonOS.Server.Git;
using Microsoft.AspNetCore.Mvc;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.UserExecution;
using RelaxKonOS.ServerModule.Git.Contracts;

namespace RelaxKonOS.Server.Endpoints;

public static class GitEndpoints
{
    private const string ProblemBase = "https://relaxkonos.app/problems/git-";

    public static IEndpointRouteBuilder MapGitEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup($"/{RelaxKonOS.Protocol.Common.RelaxKonOsEndpoints.ApiVersionPrefix}/git").RequireAuthorization().WithTags("Git");

        var scoped = group.MapGitScope();
        var writes = group.MapWorktreeWrites();
        var nativeReads = app.MapGitScope();
        app.MapGitWorkspaceEndpoints();
        app.MapGitFavorites();
        app.MapGitScope(search: true).MapPost(GitApiRoutes.DiscoverWorktrees, (GitDiscoverRequest request, ClaimsPrincipal principal,
            [FromServices] GitWorktreeSearch search, [FromServices] GitWorktreeAuthorization auth,
            [FromServices] IGitRepositoryHost host, [FromServices] IGitRepositoryService git, CancellationToken ct) =>
            search.RunAsync(request, principal, auth, host, git, ct)).RequireAuthorization().WithTags("Git");

        // Engine probes use the effective identity, including Helper execution.
        scoped.MapGet("/engine/status", (IGitRepositoryService service, CancellationToken ct) =>
            service.GetEngineStatusAsync(ct));

        writes.MapGet("/credential-accounts", (ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
            service.ListCredentialAccountsAsync(GetUserId(principal), ct));
        writes.MapPut("/credential-accounts", async (GitCredentialAccountRequest request, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            try { return Results.Ok(await service.SaveCredentialAccountAsync(GetUserId(principal), request, ct)); }
            catch (ArgumentException ex) { return Results.Problem(detail: ex.Message, statusCode: 400, title: "Invalid Git account"); }
        });
        writes.MapDelete("/credential-accounts/{accountId}", async (string accountId, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
            await service.DeleteCredentialAccountAsync(GetUserId(principal), accountId, ct) ? Results.NoContent() : Results.NotFound());

        // ── Real-time git operations ──
        scoped.MapGet("/worktrees/{id}/status", async (string id, [FromServices] GitWorktreeResolver resolver, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            try { return Results.Ok(await service.GetStatusAsync(repoId, GetUserId(principal), ct)); }
            catch (InvalidOperationException ex) { return Results.Problem(detail: ex.Message, statusCode: 500, title: "Git error", type: ProblemBase + "status-failed"); }
        });

        scoped.MapGet("/worktrees/{id}/branches", async (string id, [FromServices] GitWorktreeResolver resolver, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            try { return Results.Ok(await service.ListBranchesAsync(repoId, GetUserId(principal), ct)); }
            catch (InvalidOperationException ex) { return Results.Problem(detail: ex.Message, statusCode: 500, title: "Git error", type: ProblemBase + "branches-failed"); }
        });

        scoped.MapGet("/worktrees/{id}/branches/{name}/comparison", async (string id, [FromServices] GitWorktreeResolver resolver, string name, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            try { return Results.Ok(await service.CompareBranchAsync(repoId, GetUserId(principal), name, ct)); }
            catch (ArgumentException ex) { return Results.Problem(detail: ex.Message, statusCode: 400, title: "Invalid branch", type: ProblemBase + "invalid-branch"); }
            catch (InvalidOperationException ex) { return Results.Problem(detail: ex.Message, statusCode: 500, title: "Git error", type: ProblemBase + "branch-comparison-failed"); }
        });

        writes.MapPost("/worktrees/{id}/branches", async (string id, [FromServices] GitWorktreeResolver resolver, GitBranchCreateRequest request, string? expectedRevision, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            return await GitWorkspaceEndpoints.ReviewedAsync(expectedRevision, revision => service.CreateBranchAsync(repoId, revision, GetUserId(principal), request, ct));
        });

        writes.MapDelete("/worktrees/{id}/branches/{name}", async (string id, [FromServices] GitWorktreeResolver resolver, string name, string? expectedRevision, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            return await GitWorkspaceEndpoints.ReviewedAsync(expectedRevision, revision => service.DeleteBranchAsync(repoId, revision, GetUserId(principal), name, ct));
        });

        writes.MapPost("/worktrees/{id}/branches/{name}/rename", async (string id, [FromServices] GitWorktreeResolver resolver, string name, GitBranchRenameRequest request, string? expectedRevision, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            return await GitWorkspaceEndpoints.ReviewedAsync(expectedRevision, revision => service.RenameBranchAsync(repoId, revision, GetUserId(principal), name, request, ct));
        });

        writes.MapPut("/worktrees/{id}/branches/{name}/tracking", async (string id, [FromServices] GitWorktreeResolver resolver, string name, GitBranchTrackingRequest request, string? expectedRevision, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            return await GitWorkspaceEndpoints.ReviewedAsync(expectedRevision, revision => service.SetBranchTrackingAsync(repoId, revision, GetUserId(principal), name, request, ct));
        });

        writes.MapPost("/worktrees/{id}/checkout", async (string id, [FromServices] GitWorktreeResolver resolver, GitCheckoutRequest request, string? expectedRevision, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            return await GitWorkspaceEndpoints.ReviewedAsync(expectedRevision, revision => service.CheckoutAsync(repoId, revision, GetUserId(principal), request, ct));
        });

        writes.MapPost("/worktrees/{id}/commit", async (string id, [FromServices] GitWorktreeResolver resolver, GitCommitRequest request, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            if (request.Expected == null) return Results.StatusCode(428);
            if (!request.Expected.ValidFor(request.Paths)) return Results.BadRequest();
            var result = await service.CommitAsync(repoId, GetUserId(principal), request, ct);
            return result.Operation == "status_changed" ? Results.Conflict() : Results.Ok(result);
        });

        writes.MapPost("/worktrees/{id}/merge", async (string id, [FromServices] GitWorktreeResolver resolver, GitMergeRequest request, string? expectedRevision, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            return await GitWorkspaceEndpoints.ReviewedAsync(expectedRevision, revision => service.MergeBranchAsync(repoId, revision, GetUserId(principal), request, ct));
        });

        writes.MapPost("/worktrees/{id}/fetch", async (string id, [FromServices] GitWorktreeResolver resolver, GitFetchRequest request, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            if (request.ExpectedConfigVersion == null) return Results.StatusCode(428);
            if (!GitOperationPreconditions.IsRevision(request.ExpectedConfigVersion)) return Results.BadRequest();
            var result = await service.FetchAsync(repoId, GetUserId(principal), request, ct);
            return result.Operation == "config_changed" ? Results.Conflict() : Results.Ok(result);
        });

        writes.MapPost("/worktrees/{id}/pull", async (string id, [FromServices] GitWorktreeResolver resolver, GitPullRequest request, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            if (request.ExpectedRevision == null) return Results.StatusCode(428);
            if (!GitOperationPreconditions.IsRevision(request.ExpectedRevision)) return Results.BadRequest();
            var result = await service.PullAsync(repoId, GetUserId(principal), request, ct);
            return result.Operation == "status_changed" ? Results.Conflict() : Results.Ok(result);
        });

        writes.MapPost("/worktrees/{id}/push", async (string id, [FromServices] GitWorktreeResolver resolver, GitPushRequest? request, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            if (request?.ExpectedRevision == null) return Results.StatusCode(428);
            if (!GitOperationPreconditions.IsRevision(request.ExpectedRevision)) return Results.BadRequest();
            var result = await service.PushAsync(repoId, GetUserId(principal), request, ct);
            return result.Operation == "push_changed" ? Results.Conflict() : Results.Ok(result);
        });

        // Preview answers "what would this push upload" for the destination the user selected,
        // including a destination branch that does not exist on the remote yet.
        scoped.MapGet("/worktrees/{id}/push/preview", async (string id, [FromServices] GitWorktreeResolver resolver, string? localBranch, string? remote, string? remoteBranch,
            int? limit, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            try
            {
                return Results.Ok(await service.GetPushPreviewAsync(repoId, GetUserId(principal), localBranch, remote, remoteBranch, limit ?? 200, ct));
            }
            catch (ArgumentException ex)
            {
                return Results.Problem(detail: ex.Message, statusCode: 400, title: "Invalid push destination", type: ProblemBase + "invalid-push-destination");
            }
            catch (InvalidOperationException ex)
            {
                return Results.Problem(detail: ex.Message, statusCode: 500, title: "Git error", type: ProblemBase + "push-preview-failed");
            }
        });

        scoped.MapGet("/worktrees/{id}/log", async (string id, [FromServices] GitWorktreeResolver resolver, int? limit, int? skip, string? reference, string? search,
            string? author, string? path, string? dateRange, bool? caseSensitive, bool? useRegex,
            ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            var query = new GitLogQuery(reference, search, author, path, dateRange, caseSensitive ?? false, useRegex ?? false);
            try { return Results.Ok(await service.GetLogAsync(repoId, GetUserId(principal), limit ?? 200, skip ?? 0, query, ct)); }
            catch (ArgumentException ex) { return Results.Problem(detail: ex.Message, statusCode: 400, title: "Invalid log filter", type: ProblemBase + "invalid-log-filter"); }
            catch (InvalidOperationException ex) { return Results.Problem(detail: ex.Message, statusCode: 500, title: "Git error", type: ProblemBase + "log-failed"); }
        });

        scoped.MapGet("/worktrees/{id}/commits/{sha}", async (string id, [FromServices] GitWorktreeResolver resolver, string sha, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            try { return Results.Ok(await service.GetCommitDetailAsync(repoId, GetUserId(principal), sha, ct)); }
            catch (ArgumentException ex) { return Results.Problem(detail: ex.Message, statusCode: 400, title: "Invalid commit", type: ProblemBase + "invalid-commit"); }
            catch (InvalidOperationException ex) { return Results.Problem(detail: ex.Message, statusCode: 404, title: "Git error", type: ProblemBase + "commit-not-found"); }
        });

        scoped.MapGet("/worktrees/{id}/diff", async (string id, [FromServices] GitWorktreeResolver resolver, string path, bool? staged, string? @ref, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            try { return Results.Ok(await service.GetDiffAsync(repoId, GetUserId(principal), path, staged ?? false, @ref, ct)); }
            catch (ArgumentException ex) { return Results.Problem(detail: ex.Message, statusCode: 400, title: "Invalid path", type: ProblemBase + "invalid-path"); }
            catch (InvalidOperationException ex) { return Results.Problem(detail: ex.Message, statusCode: 500, title: "Git error", type: ProblemBase + "diff-failed"); }
        });

        scoped.MapGet("/worktrees/{id}/text-file", async (string id, [FromServices] GitWorktreeResolver resolver, string path, ClaimsPrincipal principal,
            RelaxKonOS.Server.Git.GitTextEditor editor, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            try
            {
                var text = await editor.ReadAsync(repoId, path, ct);
                return (await resolver.ResolveForOperationAsync(principal, id, ct))?.Target == repoId
                    ? Results.Ok(text) : Results.NotFound();
            }
            catch (UserExecutionException ex) { return UserExecutionProblemResult.From(ex); }
            catch (FileNotFoundException) { return Results.Problem(statusCode: 404, type: ProblemBase + "text-not-found"); }
            catch (DirectoryNotFoundException) { return Results.Problem(statusCode: 404, type: ProblemBase + "text-not-found"); }
            catch (DecoderFallbackException) { return Results.Problem(statusCode: 415, type: ProblemBase + "text-encoding"); }
            catch (ArgumentException) { return Results.Problem(statusCode: 400, type: ProblemBase + "invalid-text-path"); }
            catch (InvalidDataException) { return Results.Problem(statusCode: 413, type: ProblemBase + "text-too-large"); }
            catch (UnauthorizedAccessException) { return Results.Problem(statusCode: 403, type: ProblemBase + "text-access-denied"); }
            catch (IOException) { return Results.Problem(statusCode: 409, type: ProblemBase + "text-busy"); }
        });

        writes.MapPut("/worktrees/{id}/text-file", async (string id, [FromServices] GitWorktreeResolver resolver, string path, RelaxKonOS.Protocol.Files.SaveTextFileRequest request,
            ClaimsPrincipal principal, RelaxKonOS.Server.Git.GitTextEditor editor, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            try
            {
                if (string.IsNullOrWhiteSpace(request.ExpectedVersion)) return Results.StatusCode(428);
                var saved = await editor.SaveAsync(repoId, path, request,
                    async token => (await resolver.ResolveForOperationAsync(principal, id, token))?.Target == repoId, ct);
                return saved is null ? Results.Problem(statusCode: 409, type: ProblemBase + "text-changed") : Results.Ok(saved);
            }
            catch (UserExecutionException ex) { return UserExecutionProblemResult.From(ex); }
            catch (FileNotFoundException) { return Results.Problem(statusCode: 404, type: ProblemBase + "text-not-found"); }
            catch (DirectoryNotFoundException) { return Results.Problem(statusCode: 404, type: ProblemBase + "text-not-found"); }
            catch (EncoderFallbackException) { return Results.Problem(statusCode: 400, type: ProblemBase + "text-encoding"); }
            catch (ArgumentException) { return Results.Problem(statusCode: 400, type: ProblemBase + "invalid-text-write"); }
            catch (InvalidDataException) { return Results.Problem(statusCode: 413, type: ProblemBase + "text-too-large"); }
            catch (UnauthorizedAccessException) { return Results.Problem(statusCode: 403, type: ProblemBase + "text-access-denied"); }
            catch (IOException) { return Results.Problem(statusCode: 409, type: ProblemBase + "text-busy"); }
        }).RequireAuthorization(RelaxKonOS.Server.Files.FileAuthorizationPolicies.Write);

        writes.MapPost("/worktrees/{id}/revert", async (string id, [FromServices] GitWorktreeResolver resolver, GitRevertRequest request, string? expectedRevision, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            return await GitWorkspaceEndpoints.ReviewedAsync(expectedRevision, revision => service.RevertAsync(repoId, revision, GetUserId(principal), request, ct));
        });

        scoped.MapGet("/worktrees/{id}/conflicts", async (string id, [FromServices] GitWorktreeResolver resolver, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            return Results.Ok(await service.GetConflictStateAsync(repoId, GetUserId(principal), ct));
        });
        scoped.MapGet("/worktrees/{id}/conflicts/file", async (string id, [FromServices] GitWorktreeResolver resolver, string path, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            try { return Results.Ok(await service.GetConflictAsync(repoId, GetUserId(principal), path, ct)); }
            catch (ArgumentException ex) { return Results.BadRequest(ex.Message); }
            catch (InvalidOperationException ex) { return Results.Conflict(ex.Message); }
        });
        writes.MapPost("/worktrees/{id}/conflicts/operation", async (string id, [FromServices] GitWorktreeResolver resolver, GitConflictOperationRequest request, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            return Results.Ok(await service.ConflictOperationAsync(repoId, GetUserId(principal), request, ct));
        });

        writes.MapPost("/worktrees/{id}/resolve", async (string id, [FromServices] GitWorktreeResolver resolver, GitResolveRequest request, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            return Results.Ok(await service.ResolveConflictsAsync(repoId, GetUserId(principal), request, ct));
        });

        writes.MapPost("/worktrees/{id}/reset", async (string id, [FromServices] GitWorktreeResolver resolver, GitResetRequest request, string? expectedRevision, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            return await GitWorkspaceEndpoints.ReviewedAsync(expectedRevision, revision => service.ResetAsync(repoId, revision, GetUserId(principal), request, ct));
        });

        writes.MapPost("/worktrees/{id}/restore", async (string id, [FromServices] GitWorktreeResolver resolver, GitRestoreRequest request, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            if (request.Expected == null) return Results.StatusCode(428);
            if (!request.Expected.ValidFor(request.Paths)) return Results.BadRequest();
            var result = await service.RestoreAsync(repoId, GetUserId(principal), request, ct);
            return result.Operation == "status_changed" ? Results.Conflict() : Results.Ok(result);
        });

        writes.MapPost("/worktrees/{id}/stage", async (string id, [FromServices] GitWorktreeResolver resolver, GitStageRequest request, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            if (request.Expected == null) return Results.StatusCode(428);
            if (!request.Expected.ValidFor(request.Paths)) return Results.BadRequest();
            var result = await service.StageAsync(repoId, GetUserId(principal), request, ct);
            return result.Operation == "status_changed" ? Results.Conflict() : Results.Ok(result);
        });

        writes.MapPost("/worktrees/{id}/unstage", async (string id, [FromServices] GitWorktreeResolver resolver, GitUnstageRequest request, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            if (request.ExpectedStatusRevision is null) return Results.StatusCode(428);
            if (!GitOperationPreconditions.IsRevision(request.ExpectedStatusRevision)) return Results.BadRequest();
            var result = await service.UnstageAsync(repoId, GetUserId(principal), request, ct);
            return result.Operation == "status_changed" ? Results.Conflict() : Results.Ok(result);
        });

        // ── 路径探测与初始化（不依赖已注册仓库）──
        nativeReads.MapPost(GitApiRoutes.ResolveWorktree, GitWorktreeEndpoints.ResolveAsync).RequireAuthorization().WithTags("Git");
        nativeReads.MapGet(GitApiRoutes.Worktree, GitWorktreeEndpoints.DetailsAsync).RequireAuthorization().WithTags("Git");

        group.MapWorktreeWrites(manage: true).MapPost("/init", GitWorktreeEndpoints.InitializeAsync)
            .RequireAuthorization(RelaxKonOS.Server.Files.FileAuthorizationPolicies.Manage);

        // ── 远程（remote）管理 ──
        scoped.MapGet("/worktrees/{id}/remotes", async (string id, [FromServices] GitWorktreeResolver resolver, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            try { return Results.Ok(await service.ListRemotesAsync(repoId, GetUserId(principal), ct)); }
            catch (InvalidOperationException ex) { return Results.Problem(detail: ex.Message, statusCode: 500, title: "Git error", type: ProblemBase + "remotes-failed"); }
        });

        writes.MapPost("/worktrees/{id}/remotes", async (string id, [FromServices] GitWorktreeResolver resolver, GitRemoteRequest request, string? expectedConfigVersion, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            if (expectedConfigVersion == null) return Results.StatusCode(428);
            if (!GitOperationPreconditions.IsRevision(expectedConfigVersion)) return Results.BadRequest();
            var result = await service.AddRemoteAsync(repoId, GetUserId(principal), request, expectedConfigVersion, ct);
            return result.Operation == "config_changed" ? Results.Conflict() : Results.Ok(result);
        });

        writes.MapPut("/worktrees/{id}/remotes/{name}", async (string id, [FromServices] GitWorktreeResolver resolver, string name, GitRemoteRequest request, string? expectedConfigVersion, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            if (expectedConfigVersion == null) return Results.StatusCode(428);
            if (!GitOperationPreconditions.IsRevision(expectedConfigVersion)) return Results.BadRequest();
            var result = await service.UpdateRemoteAsync(repoId, GetUserId(principal), name, request, expectedConfigVersion, ct);
            return result.Operation == "config_changed" ? Results.Conflict() : Results.Ok(result);
        });

        writes.MapDelete("/worktrees/{id}/remotes/{name}", async (string id, [FromServices] GitWorktreeResolver resolver, string name, string? expectedConfigVersion, ClaimsPrincipal principal, IGitRepositoryService service, CancellationToken ct) =>
        {
            var resolved = await resolver.ResolveForOperationAsync(principal, id, ct);
            if (resolved is null) return Results.NotFound();
            var repoId = resolved.Target;
            if (expectedConfigVersion == null) return Results.StatusCode(428);
            if (!GitOperationPreconditions.IsRevision(expectedConfigVersion)) return Results.BadRequest();
            var result = await service.RemoveRemoteAsync(repoId, GetUserId(principal), name, expectedConfigVersion, ct);
            return result.Operation == "config_changed" ? Results.Conflict() : Results.Ok(result);
        });

        return app;
    }

    private static Guid GetUserId(ClaimsPrincipal principal)
    {
        var sub = principal.FindFirst(JwtRegisteredClaimNames.Sub)?.Value
                  ?? principal.FindFirst(ClaimTypes.NameIdentifier)?.Value
                  ?? throw new InvalidOperationException("JWT missing sub claim.");
        return Guid.Parse(sub);
    }
}
