using RelaxKonOS.AppSDK;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Git;

namespace RelaxKonOS.Client.Apps.Git;

/// <summary>Typed JWT client for the server's Git repository facade. Uses absolute URIs per request (no BaseAddress mutation).
/// Routes use <see cref="GitApiRoutes"/> constants; {id}/{name} are escaped via <see cref="Uri.EscapeDataString"/>.</summary>
public sealed class RemoteGitClient(HttpClient http, IAuthSession session) : IServerGit
{
    public Task<IReadOnlyList<GitGraphCommitDto>> GetGraphAsync(string id, string? reference = null, CancellationToken cancellationToken = default)
        => SendAsync<IReadOnlyList<GitGraphCommitDto>>(HttpMethod.Get, GitApiRoutes.Graph.Replace("{id}", Uri.EscapeDataString(id)) + (string.IsNullOrEmpty(reference) ? "" : "?reference=" + Uri.EscapeDataString(reference)), null, cancellationToken);
    public Task<IReadOnlyList<GitConsoleEntryDto>> GetConsoleAsync(string id, long after = 0, CancellationToken cancellationToken = default)
        => SendAsync<IReadOnlyList<GitConsoleEntryDto>>(HttpMethod.Get, GitApiRoutes.Console.Replace("{id}", Uri.EscapeDataString(id)) + "?after=" + Math.Max(0, after).ToString(System.Globalization.CultureInfo.InvariantCulture), null, cancellationToken);

    public Task<IReadOnlyList<GitTagDto>> ListTagsAsync(string id, CancellationToken cancellationToken = default)
        => SendAsync<IReadOnlyList<GitTagDto>>(HttpMethod.Get, GitApiRoutes.ListTags.Replace("{id}", Uri.EscapeDataString(id)), null, cancellationToken);

    public Task<GitOperationResult> CreateTagAsync(string id, GitTagCreateRequest request, string expectedRevision, CancellationToken cancellationToken = default)
        => SendWorkspaceAsync(expectedRevision, HttpMethod.Post, GitApiRoutes.CreateTag.Replace("{id}", Uri.EscapeDataString(id)), request, cancellationToken);

    public Task<GitOperationResult> RebaseAsync(string id, GitReferenceRequest request, string expectedRevision, CancellationToken cancellationToken = default)
        => SendWorkspaceAsync(expectedRevision, HttpMethod.Post, GitApiRoutes.Rebase.Replace("{id}", Uri.EscapeDataString(id)), request, cancellationToken);

    public Task<GitOperationResult> CherryPickAsync(string id, GitReferenceRequest request, string expectedRevision, CancellationToken cancellationToken = default)
        => SendWorkspaceAsync(expectedRevision, HttpMethod.Post, GitApiRoutes.CherryPick.Replace("{id}", Uri.EscapeDataString(id)), request, cancellationToken);

    public Task<IReadOnlyList<GitStashDto>> ListStashesAsync(string id, CancellationToken cancellationToken = default)
        => SendAsync<IReadOnlyList<GitStashDto>>(HttpMethod.Get, GitApiRoutes.ListStashes.Replace("{id}", Uri.EscapeDataString(id)), null, cancellationToken);

    public Task<GitOperationResult> StashAsync(string id, GitStashRequest request, string expectedRevision, CancellationToken cancellationToken = default)
        => SendWorkspaceAsync(expectedRevision, HttpMethod.Post, GitApiRoutes.Stash.Replace("{id}", Uri.EscapeDataString(id)), request, cancellationToken);

    public Task<IReadOnlyList<GitWorktreeDto>> ListWorktreesAsync(string id, CancellationToken cancellationToken = default)
        => SendAsync<IReadOnlyList<GitWorktreeDto>>(HttpMethod.Get, GitApiRoutes.ListWorktrees.Replace("{id}", Uri.EscapeDataString(id)), null, cancellationToken);

    public Task<GitOperationResult> CreateWorktreeAsync(string id, GitWorktreeCreateRequest request, CancellationToken cancellationToken = default)
        => SendReviewedAsync(GitApiRoutes.CreateWorktree, id, request, cancellationToken);

    public Task<GitOperationResult> RemoveWorktreeAsync(string id, GitWorktreeRemoveRequest request, CancellationToken cancellationToken = default)
        => SendReviewedAsync(GitApiRoutes.RemoveWorktree, id, request, cancellationToken);

    public Task<GitPatchDto> ExportPatchAsync(string id, GitPatchRequest request, CancellationToken cancellationToken = default)
        => SendAsync<GitPatchDto>(HttpMethod.Post, GitApiRoutes.ExportPatch.Replace("{id}", Uri.EscapeDataString(id)), request, cancellationToken);

    public Task<GitOperationResult> ApplyPatchAsync(string id, GitPatchApplyRequest request, string expectedRevision, CancellationToken cancellationToken = default)
        => SendWorkspaceAsync(expectedRevision, HttpMethod.Post, GitApiRoutes.ApplyPatch.Replace("{id}", Uri.EscapeDataString(id)), request, cancellationToken);

    public Task<GitCloneResult> CloneAsync(GitCloneRequest request, CancellationToken cancellationToken = default)
        => SendAsync<GitCloneResult>(HttpMethod.Post, GitApiRoutes.Clone, request, cancellationToken);

    public Task<IReadOnlyList<GitBuildCredentialDto>> ListBuildCredentialsAsync(CancellationToken cancellationToken = default) =>
        SendAsync<IReadOnlyList<GitBuildCredentialDto>>(HttpMethod.Get, GitApiRoutes.BuildCredentials, null, cancellationToken);

    public Task<GitBuildUninstallReview> ReviewBuildUninstallAsync(GitBuildUninstallTarget target, CancellationToken cancellationToken = default) =>
        SendAsync<GitBuildUninstallReview>(HttpMethod.Post, GitApiRoutes.BuildUninstallReview, target, cancellationToken);

    public Task<GitBuildUninstallAuthorization> AuthorizeBuildUninstallAsync(GitBuildUninstallRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<GitBuildUninstallAuthorization>(HttpMethod.Post, GitApiRoutes.BuildUninstallAuthorize, request, cancellationToken);

    public async Task RevokeBuildUninstallAsync(string authorizationId, CancellationToken cancellationToken = default)
    {
        if (!GitApiRoutes.IsBuildAuthorization(authorizationId)) throw new ArgumentException("Invalid Git authorization.");
        using var response = await SendRawAsync(HttpMethod.Post, GitApiRoutes.BuildUninstallRevoke,
            new GitBuildUninstallRevoke(authorizationId), cancellationToken);
        if (response.StatusCode != System.Net.HttpStatusCode.NoContent)
            throw new InvalidOperationException("Git revocation was not confirmed.");
    }

    public Task<GitCredentialRemovalReview> ReviewBuildCredentialRemovalAsync(Guid credentialId, CancellationToken cancellationToken = default) =>
        SendAsync<GitCredentialRemovalReview>(HttpMethod.Post, GitApiRoutes.BuildCredentialRemovalReview.Replace("{credentialId:guid}", credentialId.ToString("D")), null, cancellationToken);

    public Task<GitCredentialRemovalReceipt> ApplyBuildCredentialRemovalAsync(GitCredentialRemovalRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<GitCredentialRemovalReceipt>(HttpMethod.Post, GitApiRoutes.BuildCredentialRemovalApply.Replace("{credentialId:guid}", request.ConfirmedCredentialId.ToString("D")), request, cancellationToken);

    public Task<GitCredentialRemovalReceipt?> GetBuildCredentialRemovalReceiptAsync(string planId, CancellationToken cancellationToken = default) =>
        GitApiRoutes.IsBuildRemovalPlan(planId)
            ? TrySendAsync<GitCredentialRemovalReceipt>(GitApiRoutes.BuildCredentialRemovalReceipt.Replace("{planId}", planId), cancellationToken)
            : throw new ArgumentException("Invalid removal plan.", nameof(planId));

    public Task<IReadOnlyList<GitBuildOperationDto>> ListBuildHistoryAsync(CancellationToken cancellationToken = default) =>
        SendAsync<IReadOnlyList<GitBuildOperationDto>>(HttpMethod.Get, GitApiRoutes.Builds, null, cancellationToken);

    public Task<GitBuildOperationDto?> GetBuildOperationAsync(Guid operationId, CancellationToken cancellationToken = default) =>
        TrySendAsync<GitBuildOperationDto>(GitApiRoutes.BuildOperation.Replace("{id:guid}", operationId.ToString("D")), cancellationToken);

    public Task<GitHistoryRemovalReview> ReviewBuildHistoryRemovalAsync(Guid operationId, CancellationToken cancellationToken = default) =>
        SendAsync<GitHistoryRemovalReview>(HttpMethod.Post, GitApiRoutes.BuildHistoryRemovalReview.Replace("{operationId:guid}", operationId.ToString("D")), null, cancellationToken);

    public Task<GitHistoryRemovalReceipt> ApplyBuildHistoryRemovalAsync(GitHistoryRemovalRequest request, CancellationToken cancellationToken = default) =>
        SendAsync<GitHistoryRemovalReceipt>(HttpMethod.Post, GitApiRoutes.BuildHistoryRemovalApply.Replace("{operationId:guid}", request.ConfirmedOperationId.ToString("D")), request, cancellationToken);

    public Task<GitHistoryRemovalReceipt?> GetBuildHistoryRemovalReceiptAsync(string planId, CancellationToken cancellationToken = default) =>
        GitApiRoutes.IsBuildRemovalPlan(planId)
            ? TrySendAsync<GitHistoryRemovalReceipt>(GitApiRoutes.BuildHistoryRemovalReceipt.Replace("{planId}", planId), cancellationToken)
            : throw new ArgumentException("Invalid removal plan.", nameof(planId));

    public Task<IReadOnlyList<GitCredentialAccountDto>> ListCredentialAccountsAsync(CancellationToken cancellationToken = default)
        => SendAsync<IReadOnlyList<GitCredentialAccountDto>>(HttpMethod.Get, GitApiRoutes.CredentialAccounts, null, cancellationToken);
    public Task<GitCredentialAccountDto> SaveCredentialAccountAsync(GitCredentialAccountRequest request, CancellationToken cancellationToken = default)
        => SendAsync<GitCredentialAccountDto>(HttpMethod.Put, GitApiRoutes.CredentialAccounts, request, cancellationToken);
    public async Task<bool> DeleteCredentialAccountAsync(string accountId, CancellationToken cancellationToken = default)
    {
        using var response = await SendRawAsync(HttpMethod.Delete, GitApiRoutes.CredentialAccount.Replace("{accountId}", Uri.EscapeDataString(accountId)), null, cancellationToken);
        response.EnsureSuccessStatusCode();
        return true;
    }

    // ── Host Git engine probe & install ──
    public Task<GitEngineStatusDto> GetEngineStatusAsync(CancellationToken cancellationToken = default)
        => SendAsync<GitEngineStatusDto>(HttpMethod.Get, GitApiRoutes.EngineStatus, null, cancellationToken);

    public Task<IReadOnlyList<GitFavoriteDto>> ListFavoritesAsync(CancellationToken cancellationToken = default)
        => SendAsync<IReadOnlyList<GitFavoriteDto>>(HttpMethod.Get, GitApiRoutes.Favorites, null, cancellationToken);

    public Task<GitFavoriteDto> AddFavoriteAsync(AddGitFavoriteRequest request, CancellationToken cancellationToken = default)
        => SendAsync<GitFavoriteDto>(HttpMethod.Post, GitApiRoutes.Favorites, request, cancellationToken);

    public async Task RemoveFavoriteAsync(string favoriteId, string revision, CancellationToken cancellationToken = default)
    {
        var route = GitApiRoutes.Favorite.Replace("{favoriteId}", Uri.EscapeDataString(favoriteId))
            + "?revision=" + Uri.EscapeDataString(revision);
        using var response = await SendRawAsync(HttpMethod.Delete, route, null, cancellationToken);
        await ThrowIfFailedAsync(response, cancellationToken);
    }

    public Task<GitStatusDto> GetStatusAsync(string id, CancellationToken cancellationToken = default)
        => SendAsync<GitStatusDto>(HttpMethod.Get, GitApiRoutes.Status.Replace("{id}", Uri.EscapeDataString(id)), null, cancellationToken);

    public Task<IReadOnlyList<GitBranchDto>> ListBranchesAsync(string id, CancellationToken cancellationToken = default)
        => SendAsync<IReadOnlyList<GitBranchDto>>(HttpMethod.Get, GitApiRoutes.Branches.Replace("{id}", Uri.EscapeDataString(id)), null, cancellationToken);

    public Task<GitBranchComparisonDto> CompareBranchAsync(string id, string name, CancellationToken cancellationToken = default)
        => SendAsync<GitBranchComparisonDto>(HttpMethod.Get,
            GitApiRoutes.BranchComparison.Replace("{id}", Uri.EscapeDataString(id)).Replace("{name}", Uri.EscapeDataString(name)),
            null, cancellationToken);

    public Task<GitOperationResult> CreateBranchAsync(string id, GitBranchCreateRequest request, string expectedRevision, CancellationToken cancellationToken = default)
        => SendWorkspaceAsync(expectedRevision, HttpMethod.Post, GitApiRoutes.Branches.Replace("{id}", Uri.EscapeDataString(id)), request, cancellationToken);

    public Task<GitOperationResult> DeleteBranchAsync(string id, string name, string expectedRevision, CancellationToken cancellationToken = default)
        => SendWorkspaceAsync(expectedRevision, HttpMethod.Delete, GitApiRoutes.BranchByName.Replace("{id}", Uri.EscapeDataString(id)).Replace("{name}", Uri.EscapeDataString(name)), null, cancellationToken);

    public Task<GitOperationResult> RenameBranchAsync(string id, string name, GitBranchRenameRequest request, string expectedRevision, CancellationToken cancellationToken = default)
        => SendWorkspaceAsync(expectedRevision, HttpMethod.Post,
            GitApiRoutes.RenameBranch.Replace("{id}", Uri.EscapeDataString(id)).Replace("{name}", Uri.EscapeDataString(name)),
            request, cancellationToken);

    public Task<GitOperationResult> SetBranchTrackingAsync(string id, string name, GitBranchTrackingRequest request, string expectedRevision, CancellationToken cancellationToken = default)
        => SendWorkspaceAsync(expectedRevision, HttpMethod.Put,
            GitApiRoutes.BranchTracking.Replace("{id}", Uri.EscapeDataString(id)).Replace("{name}", Uri.EscapeDataString(name)),
            request, cancellationToken);

    public Task<GitOperationResult> CheckoutAsync(string id, GitCheckoutRequest request, string expectedRevision, CancellationToken cancellationToken = default)
        => SendWorkspaceAsync(expectedRevision, HttpMethod.Post, GitApiRoutes.Checkout.Replace("{id}", Uri.EscapeDataString(id)), request, cancellationToken);

    public Task<GitOperationResult> CommitAsync(string id, GitCommitRequest request, CancellationToken cancellationToken = default)
        => SendReviewedAsync(GitApiRoutes.Commit, id, request, cancellationToken);

    public Task<GitOperationResult> MergeBranchAsync(string id, GitMergeRequest request, string expectedRevision, CancellationToken cancellationToken = default)
        => SendWorkspaceAsync(expectedRevision, HttpMethod.Post, GitApiRoutes.Merge.Replace("{id}", Uri.EscapeDataString(id)), request, cancellationToken);

    public Task<GitOperationResult> FetchAsync(string id, GitFetchRequest request, CancellationToken cancellationToken = default)
        => SendReviewedAsync(GitApiRoutes.Fetch, id, request, cancellationToken);

    public Task<GitOperationResult> PullAsync(string id, GitPullRequest request, CancellationToken cancellationToken = default)
        => SendReviewedAsync(GitApiRoutes.Pull, id, request, cancellationToken);

    public Task<GitOperationResult> PushAsync(string id, GitPushRequest request, CancellationToken cancellationToken = default)
        => SendReviewedAsync(GitApiRoutes.Push, id, request, cancellationToken);

    public Task<GitPushPreviewDto> GetPushPreviewAsync(string id, string? localBranch = null, string? remote = null,
        string? remoteBranch = null, CancellationToken cancellationToken = default)
    {
        var route = GitApiRoutes.PushPreview.Replace("{id}", Uri.EscapeDataString(id));
        static string Add(string route, string key, string? value)
            => string.IsNullOrWhiteSpace(value) ? route : $"{route}{(route.Contains('?') ? '&' : '?')}{key}={Uri.EscapeDataString(value)}";
        route = Add(route, "localBranch", localBranch);
        route = Add(route, "remote", remote);
        route = Add(route, "remoteBranch", remoteBranch);
        return SendAsync<GitPushPreviewDto>(HttpMethod.Get, route, null, cancellationToken);
    }

    public async Task<IReadOnlyList<GitCommitDto>> GetLogAsync(string id, int limit = 200, int skip = 0,
        GitLogQuery? query = null, CancellationToken cancellationToken = default)
    {
        var route = $"{GitApiRoutes.Log.Replace("{id}", Uri.EscapeDataString(id))}?limit={limit}&skip={skip}";
        if (query is not null)
        {
            static string Add(string route, string key, string? value)
                => string.IsNullOrWhiteSpace(value) ? route : $"{route}&{key}={Uri.EscapeDataString(value)}";
            route = Add(route, "reference", query.Reference);
            route = Add(route, "search", query.Search);
            route = Add(route, "author", query.Author);
            route = Add(route, "path", query.Path);
            route = Add(route, "dateRange", query.DateRange);
            if (query.CaseSensitive) route += "&caseSensitive=true";
            if (query.UseRegex) route += "&useRegex=true";
        }
        return await SendAsync<IReadOnlyList<GitCommitDto>>(HttpMethod.Get, route, null, cancellationToken);
    }

    public Task<GitCommitDetailDto> GetCommitDetailAsync(string id, string sha, CancellationToken cancellationToken = default)
    {
        var route = GitApiRoutes.CommitDetail
            .Replace("{id}", Uri.EscapeDataString(id))
            .Replace("{sha}", Uri.EscapeDataString(sha));
        return SendAsync<GitCommitDetailDto>(HttpMethod.Get, route, null, cancellationToken);
    }

    public async Task<GitDiffDto> GetDiffAsync(string id, string path, bool staged = false, string? @ref = null, CancellationToken cancellationToken = default)
    {
        var route = $"{GitApiRoutes.Diff.Replace("{id}", Uri.EscapeDataString(id))}?path={Uri.EscapeDataString(path)}";
        if (staged) route += "&staged=true";
        if (!string.IsNullOrEmpty(@ref)) route += $"&ref={Uri.EscapeDataString(@ref)}";
        return await SendAsync<GitDiffDto>(HttpMethod.Get, route, null, cancellationToken);
    }

    public Task<GitOperationResult> RevertAsync(string id, GitRevertRequest request, string expectedRevision, CancellationToken cancellationToken = default)
        => SendWorkspaceAsync(expectedRevision, HttpMethod.Post, GitApiRoutes.Revert.Replace("{id}", Uri.EscapeDataString(id)), request, cancellationToken);

    public Task<GitConflictStateDto> GetConflictStateAsync(string id, CancellationToken cancellationToken = default)
        => SendAsync<GitConflictStateDto>(HttpMethod.Get, GitApiRoutes.Conflicts.Replace("{id}", Uri.EscapeDataString(id)), null, cancellationToken);
    public Task<GitConflictFileDto> GetConflictAsync(string id, string path, CancellationToken cancellationToken = default)
        => SendAsync<GitConflictFileDto>(HttpMethod.Get, GitApiRoutes.Conflict.Replace("{id}", Uri.EscapeDataString(id)) + "?path=" + Uri.EscapeDataString(path), null, cancellationToken);
    public Task<GitOperationResult> ConflictOperationAsync(string id, GitConflictOperationRequest request, CancellationToken cancellationToken = default)
        => SendAsync<GitOperationResult>(HttpMethod.Post, GitApiRoutes.ConflictOperation.Replace("{id}", Uri.EscapeDataString(id)), request, cancellationToken);

    public Task<GitOperationResult> ResolveConflictsAsync(string id, GitResolveRequest request, CancellationToken cancellationToken = default)
        => SendAsync<GitOperationResult>(HttpMethod.Post, GitApiRoutes.Resolve.Replace("{id}", Uri.EscapeDataString(id)), request, cancellationToken);

    public Task<GitOperationResult> ResetAsync(string id, GitResetRequest request, string expectedRevision, CancellationToken cancellationToken = default)
        => SendWorkspaceAsync(expectedRevision, HttpMethod.Post, GitApiRoutes.Reset.Replace("{id}", Uri.EscapeDataString(id)), request, cancellationToken);

    public Task<GitOperationResult> RestoreAsync(string id, GitRestoreRequest request, CancellationToken cancellationToken = default)
        => SendReviewedAsync(GitApiRoutes.Restore, id, request, cancellationToken);

    public Task<GitOperationResult> StageAsync(string id, GitStageRequest request, CancellationToken cancellationToken = default)
        => SendReviewedAsync(GitApiRoutes.Stage, id, request, cancellationToken);

    public Task<GitOperationResult> UnstageAsync(string id, GitUnstageRequest request, CancellationToken cancellationToken = default)
        => SendReviewedAsync(GitApiRoutes.Unstage, id, request, cancellationToken);

    private async Task<GitOperationResult> SendWorkspaceAsync(string revision, HttpMethod method, string route,
        object? request, CancellationToken cancellationToken)
    {
        try
        {
            return await SendAsync<GitOperationResult>(method,
                route + "?expectedRevision=" + Uri.EscapeDataString(revision), request, cancellationToken);
        }
        catch (RelaxKonOsAuthException error) when (error.Status == 409 && error.Type == "https://relaxkonos.app/problems/git-workspace-changed")
        {
            return new(false, "status_changed");
        }
    }

    private async Task<GitOperationResult> SendReviewedAsync(string route, string id, object request, CancellationToken cancellationToken)
    {
        try
        {
            return await SendAsync<GitOperationResult>(HttpMethod.Post,
                route.Replace("{id}", Uri.EscapeDataString(id)), request, cancellationToken);
        }
        catch (RelaxKonOsAuthException error) when (error.Status == 409)
        {
            return new(false, "status_changed");
        }
    }

    public Task<GitDiscoveryPage> DiscoverWorktreesAsync(GitDiscoverRequest request, CancellationToken cancellationToken = default)
        => SendAsync<GitDiscoveryPage>(HttpMethod.Post, GitApiRoutes.DiscoverWorktrees, request, cancellationToken);

    public Task<GitResolveResult> ResolveWorktreeAsync(GitResolveWorktreeRequest request, CancellationToken cancellationToken = default)
        => SendAsync<GitResolveResult>(HttpMethod.Post, GitApiRoutes.ResolveWorktree, request, cancellationToken);

    public Task<GitWorktreeSnapshot> GetWorktreeAsync(string worktreeRef, CancellationToken cancellationToken = default)
        => SendAsync<GitWorktreeSnapshot>(HttpMethod.Get,
            GitApiRoutes.Worktree.Replace("{worktreeRef}", Uri.EscapeDataString(worktreeRef)), null, cancellationToken);

    public Task<GitOperationResult> InitRepositoryAsync(GitInitRequest request, CancellationToken cancellationToken = default)
        => SendAsync<GitOperationResult>(HttpMethod.Post, GitApiRoutes.Init, request, cancellationToken);

    public Task<GitRemoteSnapshot> ListRemotesAsync(string id, CancellationToken cancellationToken = default)
        => SendAsync<GitRemoteSnapshot>(HttpMethod.Get, GitApiRoutes.Remotes.Replace("{id}", Uri.EscapeDataString(id)), null, cancellationToken);

    public Task<GitOperationResult> AddRemoteAsync(string id, GitRemoteRequest request, string expectedConfigVersion, CancellationToken cancellationToken = default)
        => WriteRemoteAsync(HttpMethod.Post, GitApiRoutes.Remotes, id, null, request, expectedConfigVersion, cancellationToken);

    public Task<GitOperationResult> UpdateRemoteAsync(string id, string name, GitRemoteRequest request, string expectedConfigVersion, CancellationToken cancellationToken = default)
        => WriteRemoteAsync(HttpMethod.Put, GitApiRoutes.RemoteByName, id, name, request, expectedConfigVersion, cancellationToken);

    public Task<GitOperationResult> RemoveRemoteAsync(string id, string name, string expectedConfigVersion, CancellationToken cancellationToken = default)
        => WriteRemoteAsync(HttpMethod.Delete, GitApiRoutes.RemoteByName, id, name, null, expectedConfigVersion, cancellationToken);

    private async Task<GitOperationResult> WriteRemoteAsync(HttpMethod method, string route, string id, string? name,
        GitRemoteRequest? request, string version, CancellationToken ct)
    {
        route = route.Replace("{id}", Uri.EscapeDataString(id));
        if (name != null) route = route.Replace("{name}", Uri.EscapeDataString(name));
        try
        {
            return await SendAsync<GitOperationResult>(method,
                route + "?expectedConfigVersion=" + Uri.EscapeDataString(version), request, ct);
        }
        catch (RelaxKonOsAuthException error) when (error.Status == 409)
        {
            return new(false, "config_changed");
        }
    }

    // ── HTTP helpers (same pattern as RemoteDockerClient / RemoteFirewallClient) ──

    private async Task<T?> TrySendAsync<T>(string route, CancellationToken cancellationToken) where T : class
    {
        if (session.State != AuthSessionState.Authenticated || session.Tokens is null || session.EffectiveBaseUrl is null)
            throw new InvalidOperationException("RelaxKonOS session is not authenticated.");
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(session.EffectiveBaseUrl), route.TrimStart('/')));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Tokens.AccessToken);
        using var response = await http.SendAsync(request, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        await ThrowIfFailedAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<T>(RelaxKonOsJsonOptions.Default, cancellationToken);
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string route, object? body, CancellationToken cancellationToken)
    {
        using var response = await SendRawAsync(method, route, body, cancellationToken);
        await ThrowIfFailedAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<T>(RelaxKonOsJsonOptions.Default, cancellationToken)
            ?? throw new InvalidOperationException("RelaxKonOS returned an empty response.");
    }

    /// <summary>Every Git failure is reported to the user through the exception message, so a bare
    /// status code is not an answer. The server already explains itself in a ProblemDetails body
    /// ("Repository path does not exist.", "The path is not a Git repository: fatal: detected dubious
    /// ownership …"); losing it turned every refusal into "400 (Bad Request)" and left the user with
    /// nothing to act on. Same shape as <c>BrowserClient</c> / <c>ExplorerClient</c>.</summary>
    private static async Task ThrowIfFailedAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode) return;
        ProblemDetails? problem = null;
        try
        {
            problem = await response.Content.ReadFromJsonAsync<ProblemDetails>(RelaxKonOsJsonOptions.Default, cancellationToken);
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException or InvalidOperationException)
        {
            // A proxy page or an empty body: fall back to the status code below.
        }
        throw problem is null
            ? new RelaxKonOsAuthException(new ProblemDetails(
                "https://relaxkonos.app/problems/http-error", $"HTTP {(int)response.StatusCode}",
                (int)response.StatusCode, response.ReasonPhrase, null))
            : new RelaxKonOsAuthException(problem);
    }

    private async Task<HttpResponseMessage> SendRawAsync(HttpMethod method, string route, object? body, CancellationToken cancellationToken)
    {
        if (session.State != AuthSessionState.Authenticated || session.Tokens is null || session.EffectiveBaseUrl is null)
            throw new InvalidOperationException("RelaxKonOS session is not authenticated.");
        using var request = new HttpRequestMessage(method, new Uri(new Uri(session.EffectiveBaseUrl), route.TrimStart('/')))
        {
            Content = body is null ? null : JsonContent.Create(body, options: RelaxKonOsJsonOptions.Default),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Tokens.AccessToken);
        return await http.SendAsync(request, cancellationToken);
    }
}
