using RelaxKonOS.Protocol.Git;

namespace RelaxKonOS.AppSDK;

/// <summary>Typed contract for the server's Git repository service.</summary>
public interface IServerGit
{
    Task<IReadOnlyList<GitFavoriteDto>> ListFavoritesAsync(CancellationToken cancellationToken = default);
    Task<GitFavoriteDto> AddFavoriteAsync(AddGitFavoriteRequest request, CancellationToken cancellationToken = default);
    Task RemoveFavoriteAsync(string favoriteId, string revision, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<GitGraphCommitDto>> GetGraphAsync(string id, string? reference = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<GitConsoleEntryDto>> GetConsoleAsync(string id, long after = 0, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<GitTagDto>> ListTagsAsync(string id, CancellationToken cancellationToken = default);
    Task<GitOperationResult> CreateTagAsync(string id, GitTagCreateRequest request, string expectedRevision, CancellationToken cancellationToken = default);
    Task<GitOperationResult> RebaseAsync(string id, GitReferenceRequest request, string expectedRevision, CancellationToken cancellationToken = default);
    Task<GitOperationResult> CherryPickAsync(string id, GitReferenceRequest request, string expectedRevision, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<GitStashDto>> ListStashesAsync(string id, CancellationToken cancellationToken = default);
    Task<GitOperationResult> StashAsync(string id, GitStashRequest request, string expectedRevision, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<GitWorktreeDto>> ListWorktreesAsync(string id, CancellationToken cancellationToken = default);
    Task<GitOperationResult> CreateWorktreeAsync(string id, GitWorktreeCreateRequest request, CancellationToken cancellationToken = default);
    Task<GitOperationResult> RemoveWorktreeAsync(string id, GitWorktreeRemoveRequest request, CancellationToken cancellationToken = default);
    Task<GitPatchDto> ExportPatchAsync(string id, GitPatchRequest request, CancellationToken cancellationToken = default);
    Task<GitOperationResult> ApplyPatchAsync(string id, GitPatchApplyRequest request, string expectedRevision, CancellationToken cancellationToken = default);
    Task<GitCloneResult> CloneAsync(GitCloneRequest request, CancellationToken cancellationToken = default);

    // ── Host Git engine probe & install ──
    Task<IReadOnlyList<GitBuildCredentialDto>> ListBuildCredentialsAsync(CancellationToken cancellationToken = default);
    Task<GitBuildUninstallReview> ReviewBuildUninstallAsync(GitBuildUninstallTarget target, CancellationToken cancellationToken = default);
    Task<GitBuildUninstallAuthorization> AuthorizeBuildUninstallAsync(GitBuildUninstallRequest request, CancellationToken cancellationToken = default);
    Task RevokeBuildUninstallAsync(string authorizationId, CancellationToken cancellationToken = default);
    Task<GitCredentialRemovalReview> ReviewBuildCredentialRemovalAsync(Guid credentialId, CancellationToken cancellationToken = default);
    Task<GitCredentialRemovalReceipt> ApplyBuildCredentialRemovalAsync(GitCredentialRemovalRequest request, CancellationToken cancellationToken = default);
    Task<GitCredentialRemovalReceipt?> GetBuildCredentialRemovalReceiptAsync(string planId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<GitBuildOperationDto>> ListBuildHistoryAsync(CancellationToken cancellationToken = default);
    Task<GitBuildOperationDto?> GetBuildOperationAsync(Guid operationId, CancellationToken cancellationToken = default);
    Task<GitHistoryRemovalReview> ReviewBuildHistoryRemovalAsync(Guid operationId, CancellationToken cancellationToken = default);
    Task<GitHistoryRemovalReceipt> ApplyBuildHistoryRemovalAsync(GitHistoryRemovalRequest request, CancellationToken cancellationToken = default);
    Task<GitHistoryRemovalReceipt?> GetBuildHistoryRemovalReceiptAsync(string planId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<GitCredentialAccountDto>> ListCredentialAccountsAsync(CancellationToken cancellationToken = default);
    Task<GitCredentialAccountDto> SaveCredentialAccountAsync(GitCredentialAccountRequest request, CancellationToken cancellationToken = default);
    Task<bool> DeleteCredentialAccountAsync(string accountId, CancellationToken cancellationToken = default);

    Task<GitEngineStatusDto> GetEngineStatusAsync(CancellationToken cancellationToken = default);

    Task<GitStatusDto> GetStatusAsync(string id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<GitBranchDto>> ListBranchesAsync(string id, CancellationToken cancellationToken = default);
    Task<GitBranchComparisonDto> CompareBranchAsync(string id, string name, CancellationToken cancellationToken = default);
    Task<GitOperationResult> CreateBranchAsync(string id, GitBranchCreateRequest request, string expectedRevision, CancellationToken cancellationToken = default);
    Task<GitOperationResult> DeleteBranchAsync(string id, string name, string expectedRevision, CancellationToken cancellationToken = default);
    Task<GitOperationResult> RenameBranchAsync(string id, string name, GitBranchRenameRequest request, string expectedRevision, CancellationToken cancellationToken = default);
    Task<GitOperationResult> SetBranchTrackingAsync(string id, string name, GitBranchTrackingRequest request, string expectedRevision, CancellationToken cancellationToken = default);
    Task<GitOperationResult> CheckoutAsync(string id, GitCheckoutRequest request, string expectedRevision, CancellationToken cancellationToken = default);
    Task<GitOperationResult> CommitAsync(string id, GitCommitRequest request, CancellationToken cancellationToken = default);
    Task<GitOperationResult> MergeBranchAsync(string id, GitMergeRequest request, string expectedRevision, CancellationToken cancellationToken = default);
    Task<GitOperationResult> FetchAsync(string id, GitFetchRequest request, CancellationToken cancellationToken = default);
    Task<GitOperationResult> PullAsync(string id, GitPullRequest request, CancellationToken cancellationToken = default);
    Task<GitOperationResult> PushAsync(string id, GitPushRequest request, CancellationToken cancellationToken = default);
    /// <summary>Commits the push to <paramref name="remote"/>/<paramref name="remoteBranch"/> would upload,
    /// including when that remote branch does not exist yet (it is then created by the push).</summary>
    Task<GitPushPreviewDto> GetPushPreviewAsync(string id, string? localBranch = null, string? remote = null,
        string? remoteBranch = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<GitCommitDto>> GetLogAsync(string id, int limit = 200, int skip = 0,
        GitLogQuery? query = null, CancellationToken cancellationToken = default);
    Task<GitCommitDetailDto> GetCommitDetailAsync(string id, string sha, CancellationToken cancellationToken = default);
    Task<GitDiffDto> GetDiffAsync(string id, string path, bool staged = false, string? @ref = null, CancellationToken cancellationToken = default);
    Task<GitOperationResult> RevertAsync(string id, GitRevertRequest request, string expectedRevision, CancellationToken cancellationToken = default);
    Task<GitConflictStateDto> GetConflictStateAsync(string id, CancellationToken cancellationToken = default);
    Task<GitConflictFileDto> GetConflictAsync(string id, string path, CancellationToken cancellationToken = default);
    Task<GitOperationResult> ConflictOperationAsync(string id, GitConflictOperationRequest request, CancellationToken cancellationToken = default);
    Task<GitOperationResult> ResolveConflictsAsync(string id, GitResolveRequest request, CancellationToken cancellationToken = default);
    Task<GitOperationResult> ResetAsync(string id, GitResetRequest request, string expectedRevision, CancellationToken cancellationToken = default);
    Task<GitOperationResult> RestoreAsync(string id, GitRestoreRequest request, CancellationToken cancellationToken = default);
    Task<GitOperationResult> StageAsync(string id, GitStageRequest request, CancellationToken cancellationToken = default);
    Task<GitOperationResult> UnstageAsync(string id, GitUnstageRequest request, CancellationToken cancellationToken = default);

    // ── 路径探测与初始化（不依赖已注册仓库）──
    Task<GitDiscoveryPage> DiscoverWorktreesAsync(GitDiscoverRequest request, CancellationToken cancellationToken = default);
    Task<GitResolveResult> ResolveWorktreeAsync(GitResolveWorktreeRequest request, CancellationToken cancellationToken = default);
    Task<GitWorktreeSnapshot> GetWorktreeAsync(string worktreeRef, CancellationToken cancellationToken = default);
    Task<GitOperationResult> InitRepositoryAsync(GitInitRequest request, CancellationToken cancellationToken = default);

    // ── 远程（remote）管理 ──
    Task<GitRemoteSnapshot> ListRemotesAsync(string id, CancellationToken cancellationToken = default);
    Task<GitOperationResult> AddRemoteAsync(string id, GitRemoteRequest request, string expectedConfigVersion, CancellationToken cancellationToken = default);
    Task<GitOperationResult> UpdateRemoteAsync(string id, string name, GitRemoteRequest request, string expectedConfigVersion, CancellationToken cancellationToken = default);
    Task<GitOperationResult> RemoveRemoteAsync(string id, string name, string expectedConfigVersion, CancellationToken cancellationToken = default);
}
