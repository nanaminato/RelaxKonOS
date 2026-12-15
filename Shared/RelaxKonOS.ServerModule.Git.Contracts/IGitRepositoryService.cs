using RelaxKonOS.Protocol.Git;

namespace RelaxKonOS.ServerModule.Git.Contracts;

/// <summary>Host internal discovery facts. Directory names are neither grants nor client data.</summary>
public sealed record GitNativeWorktree(string Root, string GitDirectory, string CommonDirectory,
    string? Branch, string? Commit, string? Upstream, string ConfigVersion);

/// <summary>The only server boundary allowed to invoke the host's git CLI for validated worktrees.</summary>
public interface IGitRepositoryService
{
    Task<string?> FindWorktreeRootAsync(string path, Guid userId, CancellationToken ct);
    Task<(GitNativeWorktree? Tree, string? Problem)> DiscoverAsync(string path, Guid userId, CancellationToken ct);
    Task<IReadOnlyList<GitGraphCommitDto>> GetGraphAsync(GitWorktreeTarget target, Guid userId, string? reference = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<GitConsoleEntryDto>> GetConsoleAsync(GitWorktreeTarget target, Guid userId, long after = 0, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<GitTagDto>> ListTagsAsync(GitWorktreeTarget target, Guid userId, CancellationToken cancellationToken = default);
    Task<GitOperationResult> CreateTagAsync(GitWorktreeTarget target, string expectedRevision, Guid userId, GitTagCreateRequest request, CancellationToken cancellationToken = default);
    Task<GitOperationResult> RebaseAsync(GitWorktreeTarget target, string expectedRevision, Guid userId, GitReferenceRequest request, CancellationToken cancellationToken = default);
    Task<GitOperationResult> CherryPickAsync(GitWorktreeTarget target, string expectedRevision, Guid userId, GitReferenceRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<GitStashDto>> ListStashesAsync(GitWorktreeTarget target, Guid userId, CancellationToken cancellationToken = default);
    Task<GitOperationResult> StashAsync(GitWorktreeTarget target, string expectedRevision, Guid userId, GitStashRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<GitWorktreeDto>> ListWorktreesAsync(GitWorktreeTarget target, Guid userId, CancellationToken cancellationToken = default);
    Task<GitOperationResult> CreateWorktreeAsync(GitWorktreeTarget target, Guid userId, GitWorktreeCreateRequest request, CancellationToken cancellationToken = default);
    Task<GitOperationResult> RemoveWorktreeAsync(GitWorktreeTarget target, Guid userId, GitWorktreeRemoveRequest request, CancellationToken cancellationToken = default);
    Task<GitPatchDto> ExportPatchAsync(GitWorktreeTarget target, Guid userId, GitPatchRequest request, CancellationToken cancellationToken = default);
    Task<GitOperationResult> ApplyPatchAsync(GitWorktreeTarget target, string expectedRevision, Guid userId, GitPatchApplyRequest request, CancellationToken cancellationToken = default);
    Task<GitCloneResult> CloneAsync(GitCloneRequest request, Guid userId, CancellationToken cancellationToken = default);

    // ── Host Git engine probe & install ──
    Task<IReadOnlyList<GitCredentialAccountDto>> ListCredentialAccountsAsync(Guid userId, CancellationToken cancellationToken = default);
    Task<GitCredentialAccountDto> SaveCredentialAccountAsync(Guid userId, GitCredentialAccountRequest request, CancellationToken cancellationToken = default);
    Task<bool> DeleteCredentialAccountAsync(Guid userId, string accountId, CancellationToken cancellationToken = default);

    Task<GitEngineStatusDto> GetEngineStatusAsync(CancellationToken cancellationToken = default);

    // ── Real-time git operations (not persisted) ──
    Task<GitStatusDto> GetStatusAsync(GitWorktreeTarget target, Guid userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<GitBranchDto>> ListBranchesAsync(GitWorktreeTarget target, Guid userId, CancellationToken cancellationToken = default);
    Task<GitBranchComparisonDto> CompareBranchAsync(GitWorktreeTarget target, Guid userId, string name, CancellationToken cancellationToken = default);
    Task<GitOperationResult> CreateBranchAsync(GitWorktreeTarget target, string expectedRevision, Guid userId, GitBranchCreateRequest request, CancellationToken cancellationToken = default);
    Task<GitOperationResult> DeleteBranchAsync(GitWorktreeTarget target, string expectedRevision, Guid userId, string name, CancellationToken cancellationToken = default);
    Task<GitOperationResult> RenameBranchAsync(GitWorktreeTarget target, string expectedRevision, Guid userId, string name, GitBranchRenameRequest request, CancellationToken cancellationToken = default);
    Task<GitOperationResult> SetBranchTrackingAsync(GitWorktreeTarget target, string expectedRevision, Guid userId, string name, GitBranchTrackingRequest request, CancellationToken cancellationToken = default);
    Task<GitOperationResult> CheckoutAsync(GitWorktreeTarget target, string expectedRevision, Guid userId, GitCheckoutRequest request, CancellationToken cancellationToken = default);
    Task<GitOperationResult> CommitAsync(GitWorktreeTarget target, Guid userId, GitCommitRequest request, CancellationToken cancellationToken = default);
    Task<GitOperationResult> MergeBranchAsync(GitWorktreeTarget target, string expectedRevision, Guid userId, GitMergeRequest request, CancellationToken cancellationToken = default);
    Task<GitOperationResult> FetchAsync(GitWorktreeTarget target, Guid userId, GitFetchRequest request, CancellationToken cancellationToken = default);
    Task<GitOperationResult> PullAsync(GitWorktreeTarget target, Guid userId, GitPullRequest request, CancellationToken cancellationToken = default);
    Task<GitOperationResult> PushAsync(GitWorktreeTarget target, Guid userId, GitPushRequest request, CancellationToken cancellationToken = default);
    /// <summary>Commits a push to the given destination would actually upload. Works for a destination
    /// ref that does not exist yet, so "the remote has never seen this branch" is previewable and pushable.</summary>
    Task<GitPushPreviewDto> GetPushPreviewAsync(GitWorktreeTarget target, Guid userId, string? localBranch = null,
        string? remote = null, string? remoteBranch = null, int limit = 200, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<GitCommitDto>> GetLogAsync(GitWorktreeTarget target, Guid userId, int limit = 200, int skip = 0,
        GitLogQuery? query = null, CancellationToken cancellationToken = default);
    Task<GitCommitDetailDto> GetCommitDetailAsync(GitWorktreeTarget target, Guid userId, string sha, CancellationToken cancellationToken = default);
    Task<GitDiffDto> GetDiffAsync(GitWorktreeTarget target, Guid userId, string path, bool staged = false, string? @ref = null, CancellationToken cancellationToken = default);
    Task<GitOperationResult> RevertAsync(GitWorktreeTarget target, string expectedRevision, Guid userId, GitRevertRequest request, CancellationToken cancellationToken = default);
    Task<GitConflictStateDto> GetConflictStateAsync(GitWorktreeTarget target, Guid userId, CancellationToken cancellationToken = default);
    Task<GitConflictFileDto> GetConflictAsync(GitWorktreeTarget target, Guid userId, string path, CancellationToken cancellationToken = default);
    Task<GitOperationResult> ConflictOperationAsync(GitWorktreeTarget target, Guid userId, GitConflictOperationRequest request, CancellationToken cancellationToken = default);
    Task<GitOperationResult> ResolveConflictsAsync(GitWorktreeTarget target, Guid userId, GitResolveRequest request, CancellationToken cancellationToken = default);
    Task<GitOperationResult> ResetAsync(GitWorktreeTarget target, string expectedRevision, Guid userId, GitResetRequest request, CancellationToken cancellationToken = default);
    Task<GitOperationResult> RestoreAsync(GitWorktreeTarget target, Guid userId, GitRestoreRequest request, CancellationToken cancellationToken = default);
    Task<GitOperationResult> StageAsync(GitWorktreeTarget target, Guid userId, GitStageRequest request, CancellationToken cancellationToken = default);
    Task<GitOperationResult> UnstageAsync(GitWorktreeTarget target, Guid userId, GitUnstageRequest request, CancellationToken cancellationToken = default);

    // ── 路径探测与初始化（不依赖已注册仓库；用于"打开文件夹作为项目"流程）──
    Task<string?> InspectPlainAsync(string path, Guid userId, CancellationToken cancellationToken);
    Task<GitOperationResult> InitRepositoryAsync(GitInitRequest request, Guid userId, CancellationToken cancellationToken = default);

    // ── 远程（remote）管理 ──
    Task<GitRemoteSnapshot> ListRemotesAsync(GitWorktreeTarget target, Guid userId, CancellationToken cancellationToken = default);
    Task<GitOperationResult> AddRemoteAsync(GitWorktreeTarget target, Guid userId, GitRemoteRequest request, string expectedConfigVersion, CancellationToken cancellationToken = default);
    Task<GitOperationResult> UpdateRemoteAsync(GitWorktreeTarget target, Guid userId, string name, GitRemoteRequest request, string expectedConfigVersion, CancellationToken cancellationToken = default);
    Task<GitOperationResult> RemoveRemoteAsync(GitWorktreeTarget target, Guid userId, string name, string expectedConfigVersion, CancellationToken cancellationToken = default);
}
