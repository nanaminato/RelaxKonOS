using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.Git;

/// <summary>Routes for the server-side Git repository integration. Shared by server endpoint registration and client URL composition.</summary>
public static class GitApiRoutes
{
    public const string CapabilityContractVersion = "2.0";

    private const string V1 = RelaxKonOsEndpoints.ApiVersionPrefix;
    public const string Favorites = $"/{V1}/git/favorites";
    public const string Favorite = Favorites + "/{favoriteId}";
    public const string Graph = $"/{V1}/git/repositories/{{id}}/graph";
    public const string Console = $"/{V1}/git/repositories/{{id}}/console";
    public const string ListTags = $"/{V1}/git/repositories/{{id}}/tags";
    public const string CreateTag = $"/{V1}/git/repositories/{{id}}/tags";
    public const string Rebase = $"/{V1}/git/repositories/{{id}}/rebase";
    public const string CherryPick = $"/{V1}/git/repositories/{{id}}/cherry-pick";
    public const string ListStashes = $"/{V1}/git/repositories/{{id}}/stashes";
    public const string Stash = $"/{V1}/git/repositories/{{id}}/stashes";
    public const string ListWorktrees = $"/{V1}/git/repositories/{{id}}/worktrees";
    public const string CreateWorktree = $"/{V1}/git/repositories/{{id}}/worktrees";
    public const string RemoveWorktree = $"/{V1}/git/repositories/{{id}}/worktrees/remove";
    public const string ExportPatch = $"/{V1}/git/repositories/{{id}}/patch";
    public const string ApplyPatch = $"/{V1}/git/repositories/{{id}}/patch/apply";
    public const string Clone = $"/{V1}/git/clone";
    public const string CredentialAccounts = $"/{V1}/git/credential-accounts";
    public const string CredentialAccount = CredentialAccounts + "/{accountId}";
    public const string EngineStatus = $"/{V1}/git/engine/status";
    public const string Repositories = $"/{V1}/git/repositories";
    public const string RepositoryById = $"/{V1}/git/repositories/{{id}}";
    public const string Status = $"/{V1}/git/repositories/{{id}}/status";
    public const string Branches = $"/{V1}/git/repositories/{{id}}/branches";
    public const string BranchByName = $"/{V1}/git/repositories/{{id}}/branches/{{name}}";
    public const string RenameBranch = $"/{V1}/git/repositories/{{id}}/branches/{{name}}/rename";
    public const string BranchTracking = $"/{V1}/git/repositories/{{id}}/branches/{{name}}/tracking";
    public const string BranchComparison = $"/{V1}/git/repositories/{{id}}/branches/{{name}}/comparison";
    public const string Checkout = $"/{V1}/git/repositories/{{id}}/checkout";
    public const string Commit = $"/{V1}/git/repositories/{{id}}/commit";
    public const string Merge = $"/{V1}/git/repositories/{{id}}/merge";
    public const string Pull = $"/{V1}/git/repositories/{{id}}/pull";
    public const string Push = $"/{V1}/git/repositories/{{id}}/push";
    public const string PushPreview = $"/{V1}/git/repositories/{{id}}/push/preview";
    public const string Log = $"/{V1}/git/repositories/{{id}}/log";
    public const string CommitDetail = $"/{V1}/git/repositories/{{id}}/commits/{{sha}}";
    public const string Diff = $"/{V1}/git/repositories/{{id}}/diff";
    public const string TextFile = $"/{V1}/git/repositories/{{id}}/text-file";
    public const string Revert = $"/{V1}/git/repositories/{{id}}/revert";
    public const string Conflicts = $"/{V1}/git/repositories/{{id}}/conflicts";
    public const string Conflict = Conflicts + "/file";
    public const string ConflictOperation = Conflicts + "/operation";
    public const string Resolve = $"/{V1}/git/repositories/{{id}}/resolve";
    public const string Fetch = $"/{V1}/git/repositories/{{id}}/fetch";
    public const string Reset = $"/{V1}/git/repositories/{{id}}/reset";
    public const string Restore = $"/{V1}/git/repositories/{{id}}/restore";
    public const string Stage = $"/{V1}/git/repositories/{{id}}/stage";
    public const string Unstage = $"/{V1}/git/repositories/{{id}}/unstage";
    public const string Builds = $"/{V1}/git/builds";
    public const string BuildCredentials = Builds + "/credentials";
    public const string BuildResolve = Builds + "/resolve";
    public const string BuildRefs = Builds + "/refs";

    // ── 路径探测与初始化（不依赖已注册仓库）──
    public const string ResolveWorktree = $"/{V1}/git/worktrees/resolve";
    public const string Worktree = $"/{V1}/git/worktrees/{{worktreeRef}}";
    public const string Init = $"/{V1}/git/init";

    // ── 远程仓库（remote）管理 ──
    public const string Remotes = $"/{V1}/git/repositories/{{id}}/remotes";
    public const string RemoteByName = $"/{V1}/git/repositories/{{id}}/remotes/{{name}}";
}
