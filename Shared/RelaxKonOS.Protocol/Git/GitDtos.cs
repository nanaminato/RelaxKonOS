using System.Text.Json.Serialization;

namespace RelaxKonOS.Protocol.Git;

/// <summary>Working tree status aggregate.</summary>
public sealed record GitStatusDto(
    [property: JsonPropertyName("statusRevision"), JsonRequired] string StatusRevision,
    [property: JsonPropertyName("branch")] string Branch,
    [property: JsonPropertyName("staged")] IReadOnlyList<GitFileChangeDto> Staged,
    [property: JsonPropertyName("unstaged")] IReadOnlyList<GitFileChangeDto> Unstaged,
    [property: JsonPropertyName("untracked")] IReadOnlyList<GitFileChangeDto> Untracked,
    [property: JsonPropertyName("conflicts")] IReadOnlyList<GitFileChangeDto> Conflicts,
    [property: JsonPropertyName("configVersion"), JsonRequired] string ConfigVersion,
    [property: JsonPropertyName("upstream")] string? Upstream = null,
    [property: JsonPropertyName("ahead")] int Ahead = 0,
    [property: JsonPropertyName("behind")] int Behind = 0,
    [property: JsonPropertyName("isDetached")] bool IsDetached = false)
{
    [JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? WorkspaceRevision { get; init; }

    public GitOperationPreconditions? Review(IReadOnlyList<string> paths)
    {
        var observed = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var change in Staged.Concat(Unstaged).Concat(Untracked).Concat(Conflicts))
            observed[change.Path] = change.ContentRevision;
        var versions = new List<string>(paths.Count);
        foreach (var path in paths)
        {
            if (!observed.TryGetValue(path, out var version) || version == null) return null;
            versions.Add(version);
        }
        return new(StatusRevision, versions);
    }
}

public sealed record GitOperationPreconditions(string StatusRevision, IReadOnlyList<string> ContentRevisions)
{
    public static bool IsRevision(string? value) => value is { Length: 64 }
        && value.AsSpan().IndexOfAnyExcept("0123456789abcdef") < 0;

    public bool ValidFor(IReadOnlyList<string>? paths) => paths != null && IsRevision(StatusRevision)
        && ContentRevisions != null && ContentRevisions.Count == paths.Count
        && ContentRevisions.All(v => v == "absent" || IsRevision(v))
        && paths.All(UserExecution.GitDirectoryIdentity.ValidTextPath)
        && paths.Distinct(StringComparer.Ordinal).Count() == paths.Count;
}

/// <summary>Single file change entry.</summary>
public sealed record GitFileChangeDto(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("oldPath")] string? OldPath = null,
    [property: JsonPropertyName("status")] string Status = "modified",
    [property: JsonPropertyName("staged")] bool Staged = false,
    [property: JsonPropertyName("contentRevision")] string? ContentRevision = null);

/// <summary>Branch item.</summary>
public sealed record GitBranchDto(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("sha"), JsonRequired] string Sha,
    [property: JsonPropertyName("isRemote")] bool IsRemote = false,
    [property: JsonPropertyName("isCurrent")] bool IsCurrent = false,
    [property: JsonPropertyName("isDefault")] bool IsDefault = false,
    [property: JsonPropertyName("tracking")] string? Tracking = null,
    [property: JsonPropertyName("ahead")] int Ahead = 0,
    [property: JsonPropertyName("behind")] int Behind = 0);

/// <summary>File-level comparison between a selected branch and the current working tree.</summary>
public sealed record GitBranchComparisonDto(
    [property: JsonPropertyName("branch")] string Branch,
    [property: JsonPropertyName("changedFiles")] IReadOnlyList<GitFileChangeDto> ChangedFiles);

/// <summary>Commit item (history list).</summary>
public sealed record GitCommitDto(
    [property: JsonPropertyName("sha")] string Sha,
    [property: JsonPropertyName("shortSha")] string ShortSha,
    [property: JsonPropertyName("author")] string Author,
    [property: JsonPropertyName("authorEmail")] string AuthorEmail,
    [property: JsonPropertyName("authorDate")] string AuthorDate,
    [property: JsonPropertyName("subject")] string Subject,
    [property: JsonPropertyName("body")] string? Body = null);

/// <summary>Optional server-side constraints for the commit history.  Keeping these
/// on the log request avoids downloading an entire repository history just to filter
/// it in the desktop client.</summary>
public sealed record GitLogQuery(
    [property: JsonPropertyName("reference")] string? Reference = null,
    [property: JsonPropertyName("search")] string? Search = null,
    [property: JsonPropertyName("author")] string? Author = null,
    [property: JsonPropertyName("path")] string? Path = null,
    [property: JsonPropertyName("dateRange")] string? DateRange = null,
    [property: JsonPropertyName("caseSensitive")] bool CaseSensitive = false,
    [property: JsonPropertyName("useRegex")] bool UseRegex = false);

/// <summary>Single commit detail.</summary>
public sealed record GitCommitDetailDto(
    [property: JsonPropertyName("sha")] string Sha,
    [property: JsonPropertyName("author")] string Author,
    [property: JsonPropertyName("date")] string Date,
    [property: JsonPropertyName("subject")] string Subject,
    [property: JsonPropertyName("parents")] IReadOnlyList<string> Parents,
    [property: JsonPropertyName("changedFiles")] IReadOnlyList<GitFileChangeDto> ChangedFiles,
    [property: JsonPropertyName("body")] string? Body = null);

/// <summary>Single file diff text and stats.</summary>
public sealed record GitDiffDto(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("version"), JsonRequired] string Version,
    [property: JsonPropertyName("oldPath")] string? OldPath = null,
    [property: JsonPropertyName("patch")] string Patch = "",
    [property: JsonPropertyName("additions")] int Additions = 0,
    [property: JsonPropertyName("deletions")] int Deletions = 0,
    [property: JsonPropertyName("binary")] bool Binary = false,
    [property: JsonPropertyName("truncated")] bool Truncated = false);

/// <summary>Generic operation result for pull/push/merge/revert/checkout.</summary>
public sealed record GitOperationResult(
    [property: JsonPropertyName("success")] bool Success,
    [property: JsonPropertyName("operation")] string Operation = "",
    [property: JsonPropertyName("conflicts")] IReadOnlyList<string>? Conflicts = null,
    [property: JsonPropertyName("message")] string? Message = null,
    [property: JsonPropertyName("requiresCredentials")] bool RequiresCredentials = false,
    [property: JsonPropertyName("credentialHost")] string? CredentialHost = null);

/// <summary>Conflict file item.</summary>
public sealed record GitConflictFileDto(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("revision")] string Revision,
    [property: JsonPropertyName("baseVersion")] string? BaseVersion,
    [property: JsonPropertyName("oursVersion")] string? OursVersion,
    [property: JsonPropertyName("theirsVersion")] string? TheirsVersion,
    [property: JsonPropertyName("result")] string? Result,
    [property: JsonPropertyName("canEdit")] bool CanEdit);

public sealed record GitConflictStateDto(
    [property: JsonPropertyName("operation")] string? Operation,
    [property: JsonPropertyName("paths")] IReadOnlyList<string> Paths);

/// <summary>Single Git remote entry (origin/upstream/...).</summary>
public sealed record GitRemoteDto(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("fetchUrl")] string FetchUrl,
    [property: JsonPropertyName("pushUrl")] string? PushUrl = null);

public sealed record GitRemoteSnapshot(
    [property: JsonRequired] string ConfigVersion,
    [property: JsonRequired] IReadOnlyList<GitRemoteDto> Items);

/// <summary>Add or update a Git remote. <c>Name</c> is the remote name (origin/upstream/...);
/// <c>Url</c> is the fetch URL; <c>PushUrl</c> overrides the push URL if non-null.</summary>
public sealed record GitRemoteRequest(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("url")] string Url,
    [property: JsonPropertyName("pushUrl")] string? PushUrl = null);

// ── Request bodies ──

/// <summary>Commit request.</summary>
public sealed record GitCommitRequest(
    [property: JsonPropertyName("expected")] GitOperationPreconditions? Expected,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("paths")] IReadOnlyList<string> Paths,
    [property: JsonPropertyName("amend")] bool Amend = false);

/// <summary>Create branch request.</summary>
public sealed record GitBranchCreateRequest(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("startPoint")] string? StartPoint = null,
    [property: JsonPropertyName("track")] bool Track = false,
    [property: JsonPropertyName("checkout")] bool Checkout = true,
    [property: JsonPropertyName("resetExisting")] bool ResetExisting = false);

/// <summary>Pull strategy request.</summary>
/// <remarks>
/// <para>
/// <c>Branch</c> — Optional local branch to update without checking it out. When supplied and it is not HEAD, the
/// server fetches its upstream then advances it only when the update is fast-forward.
/// </para>
/// </remarks>
public sealed record GitPullRequest(
    [property: JsonPropertyName("expectedRevision")] string? ExpectedRevision,
    [property: JsonPropertyName("strategy")] string Strategy = "merge",
    [property: JsonPropertyName("remote")] string? Remote = null,
    [property: JsonPropertyName("refspec")] string? Refspec = null,
    [property: JsonPropertyName("branch")] string? Branch = null,
    [property: JsonPropertyName("credentials")] GitCredentialRequest? Credentials = null);

/// <summary>HTTPS credentials supplied only for the current Git operation. The server may retain them
/// in its protected per-user credential store when <see cref="SaveCredentials"/> is set.</summary>
public sealed record GitCredentialRequest(
    [property: JsonPropertyName("username")] string Username,
    [property: JsonPropertyName("password")] string Password,
    [property: JsonPropertyName("saveCredentials")] bool SaveCredentials = true);

/// <summary>Push options. Credentials are used through a temporary askpass helper rather than command-line arguments.</summary>
/// <remarks>
/// <para>
/// <c>LocalBranch</c> — Local branch to push. Defaults to the checked-out branch.
/// </para>
/// <para>
/// <c>Remote</c> — Remote to push to. Defaults to the selected local branch's push remote/upstream remote.
/// </para>
/// <para>
/// <c>RemoteBranch</c> — Destination branch on <c>Remote</c>. Defaults to the local branch's upstream name, then
/// its own name.
/// </para>
/// </remarks>
public sealed record GitPushRequest(
    [property: JsonPropertyName("expectedRevision")] string? ExpectedRevision,
    [property: JsonPropertyName("credentials")] GitCredentialRequest? Credentials = null,
    [property: JsonPropertyName("saveCredentials")] bool SaveCredentials = true,
    [property: JsonPropertyName("localBranch")] string? LocalBranch = null,
    [property: JsonPropertyName("remote")] string? Remote = null,
    [property: JsonPropertyName("remoteBranch")] string? RemoteBranch = null);

/// <summary>What a push of <see cref="LocalBranch"/> to <see cref="Remote"/>/<see cref="RemoteBranch"/>
/// would transfer right now.
/// <para>Ahead commits are computed against the exact destination ref when it exists. When the
/// destination does not exist yet — a brand-new remote branch, or a local branch that was never
/// pushed and has no upstream — the count comes from the commits this remote is not known to
/// contain instead. Both cases push successfully, so the dialog must not report "nothing to push"
/// merely because <c>refs/remotes/&lt;remote&gt;/&lt;branch&gt;</c> is missing.</para>
/// <para><c>AheadCount</c> is the total; <c>Commits</c> is capped for display.</para></summary>
public sealed record GitPushPreviewDto(
    [property: JsonPropertyName("revision"), JsonRequired] string? Revision,
    [property: JsonPropertyName("localBranch")] string LocalBranch,
    [property: JsonPropertyName("remote")] string Remote,
    [property: JsonPropertyName("remoteBranch")] string RemoteBranch,
    [property: JsonPropertyName("remoteBranchExists")] bool RemoteBranchExists,
    [property: JsonPropertyName("aheadCount")] int AheadCount,
    [property: JsonPropertyName("commits")] IReadOnlyList<GitCommitDto> Commits);

/// <summary>Checkout request.</summary>
public sealed record GitCheckoutRequest(
    [property: JsonPropertyName("branch")] string Branch,
    [property: JsonPropertyName("createIfMissing")] bool CreateIfMissing = false);

/// <summary>Revert request.</summary>
public sealed record GitRevertRequest(
    [property: JsonPropertyName("sha")] string Sha,
    [property: JsonPropertyName("noCommit")] bool NoCommit = false);

/// <summary>Resolve conflicts request.</summary>
public sealed record GitResolveRequest(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("revision")] string Revision,
    [property: JsonPropertyName("choice")] string Choice,
    [property: JsonPropertyName("content")] string? Content = null);

public sealed record GitConflictOperationRequest(
    [property: JsonPropertyName("operation")] string Operation,
    [property: JsonPropertyName("action")] string Action);

/// <summary>Move the current branch and index to a commit. Only <c>soft</c> and <c>mixed</c>
/// modes are exposed: this API deliberately never performs <c>git reset --hard</c>.</summary>
public sealed record GitResetRequest(
    [property: JsonPropertyName("sha"), JsonRequired] string Sha,
    [property: JsonPropertyName("mode"), JsonRequired] string Mode,
    [property: JsonPropertyName("expectedHead"), JsonRequired] string ExpectedHead,
    [property: JsonPropertyName("expectedBranch"), JsonRequired] string ExpectedBranch);

/// <summary>Restore tracked paths from a commit into the working tree. The default source is HEAD.</summary>
public sealed record GitRestoreRequest(
    [property: JsonPropertyName("expected")] GitOperationPreconditions? Expected,
    [property: JsonPropertyName("paths")] IReadOnlyList<string> Paths,
    [property: JsonPropertyName("source")] string? Source = null);

/// <summary>Paths to add to the Git index without creating a commit.</summary>
public sealed record GitStageRequest(
    [property: JsonPropertyName("expected")] GitOperationPreconditions? Expected,
    [property: JsonPropertyName("paths")] IReadOnlyList<string> Paths);

/// <summary>Paths whose index entries should be restored from HEAD while leaving their working-tree contents intact.</summary>
public sealed record GitUnstageRequest(
    [property: JsonPropertyName("expectedStatusRevision")] string? ExpectedStatusRevision,
    [property: JsonPropertyName("paths")] IReadOnlyList<string> Paths);

/// <summary>Merge a source branch into the current branch. <c>Strategy</c> values:
/// <c>merge</c> (default, respects repo config merge.ff), <c>no-ff</c> (always create merge commit),
/// <c>ff-only</c> (refuse to create merge commit), <c>squash</c> (squash changes into worktree, no commit).</summary>
public sealed record GitMergeRequest(
    [property: JsonPropertyName("source")] string Source,
    [property: JsonPropertyName("strategy")] string Strategy = "merge",
    [property: JsonPropertyName("noCommit")] bool NoCommit = false,
    [property: JsonPropertyName("message")] string? Message = null);

/// <summary>Rename a branch. Equivalent to <c>git branch -m &lt;old&gt; &lt;newName&gt;</c>.
/// If renaming the current branch, the repository's current branch record is refreshed automatically.</summary>
public sealed record GitBranchRenameRequest(
    [property: JsonPropertyName("newName")] string NewName);

/// <summary>Set or unset the upstream tracking branch for a local branch.
/// Pass <c>Upstream = null</c> to remove the upstream (same as <c>git branch --unset-upstream &lt;name&gt;</c>).
/// Non-null <c>Upstream</c> accepts both <c>origin/foo</c> short form and <c>refs/remotes/origin/foo</c> full ref;
/// if <c>Remote</c> is provided a new upstream association will be built as <c>Remote/Branch</c> if that format is missing.</summary>
public sealed record GitBranchTrackingRequest(
    [property: JsonPropertyName("upstream")] string? Upstream = null,
    [property: JsonPropertyName("remote")] string? Remote = null,
    [property: JsonPropertyName("branch")] string? Branch = null);

// ── Git engine (host CLI) status & install ──

/// <summary>Host Git CLI availability probe result, analogous to <c>DockerStatusDto</c>.</summary>
public sealed record GitEngineStatusDto(
    [property: JsonPropertyName("isAvailable")] bool IsAvailable,
    [property: JsonPropertyName("problemCode")] string ProblemCode,
    [property: JsonPropertyName("version")] string? Version = null,
    [property: JsonPropertyName("executablePath")] string? ExecutablePath = null,
    [property: JsonPropertyName("canAutoInstall")] bool CanAutoInstall = false);
