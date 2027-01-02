using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Git;
using CoreAppPermissions = RelaxKonOS.Core.Applications.AppPermissions;

namespace RelaxKonOS.Client.Services.AppPermissions;

internal sealed class ServerGitCapability(AppId appId, IAppPermissionManager permissions,
    ExternalServerConnection connection, IServerGit? client, CancellationToken lifetime) : IServerGit
{
    private IServerGit Client => client ?? throw new InvalidOperationException("The Git client is unavailable.");

    public Task<IReadOnlyList<GitFavoriteDto>> ListFavoritesAsync(CancellationToken cancellationToken) =>
        ReadAsync(token => Client.ListFavoritesAsync(token), cancellationToken);

    public Task<GitFavoriteDto> AddFavoriteAsync(AddGitFavoriteRequest request, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.AddFavoriteAsync(request, token), cancellationToken);

    public Task RemoveFavoriteAsync(string favoriteId, string revision, CancellationToken cancellationToken) =>
        ManageAsync(async token => { await Client.RemoveFavoriteAsync(favoriteId, revision, token); return true; }, cancellationToken);

    public Task<IReadOnlyList<GitGraphCommitDto>> GetGraphAsync(string id, string? reference, CancellationToken cancellationToken) =>
        ReadAsync(token => Client.GetGraphAsync(id, reference, token), cancellationToken);

    public Task<IReadOnlyList<GitConsoleEntryDto>> GetConsoleAsync(string id, long after, CancellationToken cancellationToken) =>
        ReadAsync(token => Client.GetConsoleAsync(id, after, token), cancellationToken);

    public Task<IReadOnlyList<GitTagDto>> ListTagsAsync(string id, CancellationToken cancellationToken) =>
        ReadAsync(token => Client.ListTagsAsync(id, token), cancellationToken);

    public Task<GitOperationResult> CreateTagAsync(string id, GitTagCreateRequest request, string expectedRevision, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.CreateTagAsync(id, request, expectedRevision, token), cancellationToken);

    public Task<GitOperationResult> RebaseAsync(string id, GitReferenceRequest request, string expectedRevision, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.RebaseAsync(id, request, expectedRevision, token), cancellationToken);

    public Task<GitOperationResult> CherryPickAsync(string id, GitReferenceRequest request, string expectedRevision, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.CherryPickAsync(id, request, expectedRevision, token), cancellationToken);

    public Task<IReadOnlyList<GitStashDto>> ListStashesAsync(string id, CancellationToken cancellationToken) =>
        ReadAsync(token => Client.ListStashesAsync(id, token), cancellationToken);

    public Task<GitOperationResult> StashAsync(string id, GitStashRequest request, string expectedRevision, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.StashAsync(id, request, expectedRevision, token), cancellationToken);

    public Task<IReadOnlyList<GitWorktreeDto>> ListWorktreesAsync(string id, CancellationToken cancellationToken) =>
        ReadAsync(token => Client.ListWorktreesAsync(id, token), cancellationToken);

    public Task<GitOperationResult> CreateWorktreeAsync(string id, GitWorktreeCreateRequest request, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.CreateWorktreeAsync(id, request, token), cancellationToken);

    public Task<GitOperationResult> RemoveWorktreeAsync(string id, GitWorktreeRemoveRequest request, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.RemoveWorktreeAsync(id, request, token), cancellationToken);

    public Task<GitPatchDto> ExportPatchAsync(string id, GitPatchRequest request, CancellationToken cancellationToken) =>
        ReadAsync(token => Client.ExportPatchAsync(id, request, token), cancellationToken);

    public Task<GitOperationResult> ApplyPatchAsync(string id, GitPatchApplyRequest request, string expectedRevision, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.ApplyPatchAsync(id, request, expectedRevision, token), cancellationToken);

    public Task<GitCloneResult> CloneAsync(GitCloneRequest request, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.CloneAsync(request, token), cancellationToken);

    public Task<IReadOnlyList<GitBuildCredentialDto>> ListBuildCredentialsAsync(CancellationToken cancellationToken) =>
        ManageAsync(token => Client.ListBuildCredentialsAsync(token), cancellationToken);

    public Task<GitBuildUninstallReview> ReviewBuildUninstallAsync(GitBuildUninstallTarget target, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.ReviewBuildUninstallAsync(target, token), cancellationToken);

    public Task<GitBuildUninstallAuthorization> AuthorizeBuildUninstallAsync(GitBuildUninstallRequest request, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.AuthorizeBuildUninstallAsync(request, token), cancellationToken);

    public Task RevokeBuildUninstallAsync(string authorizationId, CancellationToken cancellationToken) =>
        ManageAsync(async token => { await Client.RevokeBuildUninstallAsync(authorizationId, token); return true; }, cancellationToken);

    public Task<GitCredentialRemovalReview> ReviewBuildCredentialRemovalAsync(Guid credentialId, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.ReviewBuildCredentialRemovalAsync(credentialId, token), cancellationToken);

    public Task<GitCredentialRemovalReceipt> ApplyBuildCredentialRemovalAsync(GitCredentialRemovalRequest request, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.ApplyBuildCredentialRemovalAsync(request, token), cancellationToken);

    public Task<GitCredentialRemovalReceipt?> GetBuildCredentialRemovalReceiptAsync(string planId, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.GetBuildCredentialRemovalReceiptAsync(planId, token), cancellationToken);

    public Task<IReadOnlyList<GitBuildOperationDto>> ListBuildHistoryAsync(CancellationToken cancellationToken) =>
        ManageAsync(token => Client.ListBuildHistoryAsync(token), cancellationToken);

    public Task<GitBuildOperationDto?> GetBuildOperationAsync(Guid operationId, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.GetBuildOperationAsync(operationId, token), cancellationToken);

    public Task<GitHistoryRemovalReview> ReviewBuildHistoryRemovalAsync(Guid operationId, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.ReviewBuildHistoryRemovalAsync(operationId, token), cancellationToken);

    public Task<GitHistoryRemovalReceipt> ApplyBuildHistoryRemovalAsync(GitHistoryRemovalRequest request, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.ApplyBuildHistoryRemovalAsync(request, token), cancellationToken);

    public Task<GitHistoryRemovalReceipt?> GetBuildHistoryRemovalReceiptAsync(string planId, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.GetBuildHistoryRemovalReceiptAsync(planId, token), cancellationToken);

    public Task<IReadOnlyList<GitCredentialAccountDto>> ListCredentialAccountsAsync(CancellationToken cancellationToken) =>
        ManageAsync(token => Client.ListCredentialAccountsAsync(token), cancellationToken);

    public Task<GitCredentialAccountDto> SaveCredentialAccountAsync(GitCredentialAccountRequest request, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.SaveCredentialAccountAsync(request, token), cancellationToken);

    public Task<bool> DeleteCredentialAccountAsync(string accountId, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.DeleteCredentialAccountAsync(accountId, token), cancellationToken);

    public Task<GitEngineStatusDto> GetEngineStatusAsync(CancellationToken cancellationToken) =>
        ReadAsync(token => Client.GetEngineStatusAsync(token), cancellationToken);

    public Task<GitStatusDto> GetStatusAsync(string id, CancellationToken cancellationToken) =>
        ReadAsync(token => Client.GetStatusAsync(id, token), cancellationToken);

    public Task<IReadOnlyList<GitBranchDto>> ListBranchesAsync(string id, CancellationToken cancellationToken) =>
        ReadAsync(token => Client.ListBranchesAsync(id, token), cancellationToken);

    public Task<GitBranchComparisonDto> CompareBranchAsync(string id, string name, CancellationToken cancellationToken) =>
        ReadAsync(token => Client.CompareBranchAsync(id, name, token), cancellationToken);

    public Task<GitOperationResult> CreateBranchAsync(string id, GitBranchCreateRequest request, string expectedRevision, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.CreateBranchAsync(id, request, expectedRevision, token), cancellationToken);

    public Task<GitOperationResult> DeleteBranchAsync(string id, string name, string expectedRevision, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.DeleteBranchAsync(id, name, expectedRevision, token), cancellationToken);

    public Task<GitOperationResult> RenameBranchAsync(string id, string name, GitBranchRenameRequest request, string expectedRevision, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.RenameBranchAsync(id, name, request, expectedRevision, token), cancellationToken);

    public Task<GitOperationResult> SetBranchTrackingAsync(string id, string name, GitBranchTrackingRequest request, string expectedRevision, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.SetBranchTrackingAsync(id, name, request, expectedRevision, token), cancellationToken);

    public Task<GitOperationResult> CheckoutAsync(string id, GitCheckoutRequest request, string expectedRevision, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.CheckoutAsync(id, request, expectedRevision, token), cancellationToken);

    public Task<GitOperationResult> CommitAsync(string id, GitCommitRequest request, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.CommitAsync(id, request, token), cancellationToken);

    public Task<GitOperationResult> MergeBranchAsync(string id, GitMergeRequest request, string expectedRevision, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.MergeBranchAsync(id, request, expectedRevision, token), cancellationToken);

    public Task<GitOperationResult> FetchAsync(string id, GitFetchRequest request, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.FetchAsync(id, request, token), cancellationToken);

    public Task<GitOperationResult> PullAsync(string id, GitPullRequest request, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.PullAsync(id, request, token), cancellationToken);

    public Task<GitOperationResult> PushAsync(string id, GitPushRequest request, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.PushAsync(id, request, token), cancellationToken);

    public Task<GitPushPreviewDto> GetPushPreviewAsync(string id, string? localBranch, string? remote, string? remoteBranch, CancellationToken cancellationToken) =>
        ReadAsync(token => Client.GetPushPreviewAsync(id, localBranch, remote, remoteBranch, token), cancellationToken);

    public Task<IReadOnlyList<GitCommitDto>> GetLogAsync(string id, int limit, int skip, GitLogQuery? query, CancellationToken cancellationToken) =>
        ReadAsync(token => Client.GetLogAsync(id, limit, skip, query, token), cancellationToken);

    public Task<GitCommitDetailDto> GetCommitDetailAsync(string id, string sha, CancellationToken cancellationToken) =>
        ReadAsync(token => Client.GetCommitDetailAsync(id, sha, token), cancellationToken);

    public Task<GitDiffDto> GetDiffAsync(string id, string path, bool staged, string? @ref, CancellationToken cancellationToken) =>
        ReadAsync(token => Client.GetDiffAsync(id, path, staged, @ref, token), cancellationToken);

    public Task<GitOperationResult> RevertAsync(string id, GitRevertRequest request, string expectedRevision, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.RevertAsync(id, request, expectedRevision, token), cancellationToken);

    public Task<GitConflictStateDto> GetConflictStateAsync(string id, CancellationToken cancellationToken) =>
        ReadAsync(token => Client.GetConflictStateAsync(id, token), cancellationToken);

    public Task<GitConflictFileDto> GetConflictAsync(string id, string path, CancellationToken cancellationToken) =>
        ReadAsync(token => Client.GetConflictAsync(id, path, token), cancellationToken);

    public Task<GitOperationResult> ConflictOperationAsync(string id, GitConflictOperationRequest request, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.ConflictOperationAsync(id, request, token), cancellationToken);

    public Task<GitOperationResult> ResolveConflictsAsync(string id, GitResolveRequest request, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.ResolveConflictsAsync(id, request, token), cancellationToken);

    public Task<GitOperationResult> ResetAsync(string id, GitResetRequest request, string expectedRevision, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.ResetAsync(id, request, expectedRevision, token), cancellationToken);

    public Task<GitOperationResult> RestoreAsync(string id, GitRestoreRequest request, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.RestoreAsync(id, request, token), cancellationToken);

    public Task<GitOperationResult> StageAsync(string id, GitStageRequest request, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.StageAsync(id, request, token), cancellationToken);

    public Task<GitOperationResult> UnstageAsync(string id, GitUnstageRequest request, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.UnstageAsync(id, request, token), cancellationToken);

    public Task<GitDiscoveryPage> DiscoverWorktreesAsync(GitDiscoverRequest request, CancellationToken cancellationToken) =>
        ReadAsync(token => Client.DiscoverWorktreesAsync(request, token), cancellationToken);

    public Task<GitResolveResult> ResolveWorktreeAsync(GitResolveWorktreeRequest request, CancellationToken cancellationToken) =>
        ReadAsync(token => Client.ResolveWorktreeAsync(request, token), cancellationToken);

    public Task<GitWorktreeSnapshot> GetWorktreeAsync(string worktreeRef, CancellationToken cancellationToken) =>
        ReadAsync(token => Client.GetWorktreeAsync(worktreeRef, token), cancellationToken);

    public Task<GitOperationResult> InitRepositoryAsync(GitInitRequest request, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.InitRepositoryAsync(request, token), cancellationToken);

    public Task<GitRemoteSnapshot> ListRemotesAsync(string id, CancellationToken cancellationToken) =>
        ReadAsync(token => Client.ListRemotesAsync(id, token), cancellationToken);

    public Task<GitOperationResult> AddRemoteAsync(string id, GitRemoteRequest request, string expectedConfigVersion, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.AddRemoteAsync(id, request, expectedConfigVersion, token), cancellationToken);

    public Task<GitOperationResult> UpdateRemoteAsync(string id, string name, GitRemoteRequest request, string expectedConfigVersion, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.UpdateRemoteAsync(id, name, request, expectedConfigVersion, token), cancellationToken);

    public Task<GitOperationResult> RemoveRemoteAsync(string id, string name, string expectedConfigVersion, CancellationToken cancellationToken) =>
        ManageAsync(token => Client.RemoveRemoteAsync(id, name, expectedConfigVersion, token), cancellationToken);

    private Task<T> ReadAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken) =>
        RunAsync(operation, manage: false, cancellationToken);

    private Task<T> ManageAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken) =>
        RunAsync(operation, manage: true, cancellationToken);

    private async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> operation, bool manage, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime, cancellationToken);
        var token = linked.Token;
        var revision = Revisions();
        (long, long) Revisions() => (permissions.GetRevision(appId, CoreAppPermissions.ServerGitRead),
            manage ? permissions.GetRevision(appId, CoreAppPermissions.ServerGitManage) : 0);
        CheckAccess(manage, token);
        // A connection can disappear and return to the same address before a slow read completes.
        // Cancel observations immediately. Writes retain their existing receipt/cancellation semantics.
        using var observation = manage ? null : connection.ObserveInvalidation(() =>
        {
            try { linked.Cancel(); }
            catch (ObjectDisposedException) { } // Concurrent request completion.
        });
        void Check()
        {
            CheckAccess(manage, token);
            if (Revisions() != revision) throw new UnauthorizedAccessException();
        }
        return await Auth.WorkspaceRequest.WithAccessCheckAsync(Check, () => operation(token));
    }

    private void CheckAccess(bool manage, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (manage && !connection.IsController) throw new UnauthorizedAccessException();
        if (!permissions.IsGranted(appId, CoreAppPermissions.ServerGitRead)
            || manage && !permissions.IsGranted(appId, CoreAppPermissions.ServerGitManage))
            throw new UnauthorizedAccessException();
        if (!connection.IsCurrent)
            throw new InvalidOperationException("The application's Git connection has changed.");
    }
}
