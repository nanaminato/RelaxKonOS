using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.Git;

/// <summary>Routes for the server-side Git repository integration. Shared by server endpoint registration and client URL composition.</summary>
public static class GitApiRoutes
{
    public const string CapabilityContractVersion = "2.3";

    private const string V1 = RelaxKonOsEndpoints.ApiVersionPrefix;
    public const string Favorites = $"/{V1}/git/favorites";
    public const string Favorite = Favorites + "/{favoriteId}";
    public const string Graph = $"/{V1}/git/worktrees/{{id}}/graph";
    public const string Console = $"/{V1}/git/worktrees/{{id}}/console";
    public const string ListTags = $"/{V1}/git/worktrees/{{id}}/tags";
    public const string CreateTag = $"/{V1}/git/worktrees/{{id}}/tags";
    public const string Rebase = $"/{V1}/git/worktrees/{{id}}/rebase";
    public const string CherryPick = $"/{V1}/git/worktrees/{{id}}/cherry-pick";
    public const string ListStashes = $"/{V1}/git/worktrees/{{id}}/stashes";
    public const string Stash = $"/{V1}/git/worktrees/{{id}}/stashes";
    public const string ListWorktrees = $"/{V1}/git/worktrees/{{id}}/linked-worktrees";
    public const string CreateWorktree = $"/{V1}/git/worktrees/{{id}}/linked-worktrees";
    public const string RemoveWorktree = $"/{V1}/git/worktrees/{{id}}/linked-worktrees/remove";
    public const string ExportPatch = $"/{V1}/git/worktrees/{{id}}/patch";
    public const string ApplyPatch = $"/{V1}/git/worktrees/{{id}}/patch/apply";
    public const string Clone = $"/{V1}/git/clone";
    public const string CredentialAccounts = $"/{V1}/git/credential-accounts";
    public const string CredentialAccount = CredentialAccounts + "/{accountId}";
    public const string EngineStatus = $"/{V1}/git/engine/status";
    public const string Status = $"/{V1}/git/worktrees/{{id}}/status";
    public const string Branches = $"/{V1}/git/worktrees/{{id}}/branches";
    public const string BranchByName = $"/{V1}/git/worktrees/{{id}}/branches/{{name}}";
    public const string RenameBranch = $"/{V1}/git/worktrees/{{id}}/branches/{{name}}/rename";
    public const string BranchTracking = $"/{V1}/git/worktrees/{{id}}/branches/{{name}}/tracking";
    public const string BranchComparison = $"/{V1}/git/worktrees/{{id}}/branches/{{name}}/comparison";
    public const string Checkout = $"/{V1}/git/worktrees/{{id}}/checkout";
    public const string Commit = $"/{V1}/git/worktrees/{{id}}/commit";
    public const string Merge = $"/{V1}/git/worktrees/{{id}}/merge";
    public const string Pull = $"/{V1}/git/worktrees/{{id}}/pull";
    public const string Push = $"/{V1}/git/worktrees/{{id}}/push";
    public const string PushPreview = $"/{V1}/git/worktrees/{{id}}/push/preview";
    public const string Log = $"/{V1}/git/worktrees/{{id}}/log";
    public const string CommitDetail = $"/{V1}/git/worktrees/{{id}}/commits/{{sha}}";
    public const string Diff = $"/{V1}/git/worktrees/{{id}}/diff";
    public const string TextFile = $"/{V1}/git/worktrees/{{id}}/text-file";
    public const string Revert = $"/{V1}/git/worktrees/{{id}}/revert";
    public const string Conflicts = $"/{V1}/git/worktrees/{{id}}/conflicts";
    public const string Conflict = Conflicts + "/file";
    public const string ConflictOperation = Conflicts + "/operation";
    public const string Resolve = $"/{V1}/git/worktrees/{{id}}/resolve";
    public const string Fetch = $"/{V1}/git/worktrees/{{id}}/fetch";
    public const string Reset = $"/{V1}/git/worktrees/{{id}}/reset";
    public const string Restore = $"/{V1}/git/worktrees/{{id}}/restore";
    public const string Stage = $"/{V1}/git/worktrees/{{id}}/stage";
    public const string Unstage = $"/{V1}/git/worktrees/{{id}}/unstage";
    public const string Builds = $"/{V1}/git/builds";
    public const string BuildOperation = Builds + "/{id:guid}";
    public const string BuildCredentials = Builds + "/credentials";
    public const string BuildCredentialRemovalReview = BuildCredentials + "/{credentialId:guid}/removal/review";
    public const string BuildCredentialRemovalApply = BuildCredentials + "/{credentialId:guid}/removal/apply";
    public const string BuildCredentialRemovalReceipt = BuildCredentials + "/removal/receipts/{planId}";

    public const string BuildHistoryRemovalReview = Builds + "/{operationId:guid}/removal/review";
    public const string BuildHistoryRemovalApply = Builds + "/{operationId:guid}/removal/apply";
    public const string BuildHistoryRemovalReceipt = Builds + "/history/removal/receipts/{planId}";

    public const string BuildUninstallReview = Builds + "/uninstall/review";
    public const string BuildUninstallAuthorize = Builds + "/uninstall/authorize";
    public const string BuildUninstallRevoke = Builds + "/uninstall/revoke";

    public static bool IsBuildAuthorization(string? id) =>
        id is { Length: 101 } && id[..4] is "gcr-" or "ghr-" && id[36] == '-' &&
        Guid.TryParseExact(id.AsSpan(4, 32), "N", out var record) && record != Guid.Empty &&
        id.AsSpan(4, 32).SequenceEqual(record.ToString("N")) && id[37..].All(char.IsAsciiHexDigitLower);

    public static bool IsBuildRemovalPlan(string? id) =>
        id is { Length: 38 } && id.StartsWith("uplan-", StringComparison.Ordinal) &&
        Guid.TryParseExact(id.AsSpan(6), "N", out var value) && value != Guid.Empty && id == $"uplan-{value:N}";

    public const string BuildResolve = Builds + "/resolve";
    public const string BuildRefs = Builds + "/refs";

    // ── 路径探测与初始化（不依赖已注册仓库）──
    public const string DiscoverWorktrees = $"/{V1}/git/worktrees/discover";
    public const string ResolveWorktree = $"/{V1}/git/worktrees/resolve";
    public const string Worktree = $"/{V1}/git/worktrees/{{worktreeRef}}";
    public const string Init = $"/{V1}/git/init";

    // ── 远程仓库（remote）管理 ──
    public const string Remotes = $"/{V1}/git/worktrees/{{id}}/remotes";
    public const string RemoteByName = $"/{V1}/git/worktrees/{{id}}/remotes/{{name}}";
}
