using RelaxKonOS.ServerModule.Git.Contracts;
using System.Text;
using System.Security.Cryptography;
using System.Text.Json;
using RelaxKonOS.Protocol.Git;

namespace RelaxKonOS.ServerModule.Git;

public sealed partial class LocalGitRepositoryService
{
    private static string CheckedReference(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.StartsWith('-') || value.Length > 1024 || value.Any(char.IsControl))
            throw new ArgumentException("A valid Git reference is required.");
        return value;
    }

    private async Task<string> CommitShaAsync(string git, string root, string reference, CancellationToken ct)
    {
        var result = await RunGitAsync(git, root, ["rev-parse", "--verify", "--end-of-options", CheckedReference(reference) + "^{commit}"], ct);
        if (!result.Success || result.Output.Trim() is not { Length: 40 or 64 } sha || !sha.All(Uri.IsHexDigit))
            throw new ArgumentException("The selected revision is not a commit.");
        return sha;
    }

    public async Task<IReadOnlyList<GitTagDto>> ListTagsAsync(GitWorktreeTarget target, Guid userId, CancellationToken cancellationToken = default)
    {
        var repo = RequireTarget(target, userId, cancellationToken);
        var result = await RunGitAsync(ResolveGitPathOrThrow(), repo.Root, ["for-each-ref", "--format=%(refname:strip=2)%09%(objectname)%09%(*objectname)", "refs/tags"], cancellationToken);
        if (!result.Success) throw new InvalidOperationException(result.Error);
        return result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r').Split('\t'))
            .Where(parts => parts.Length == 3).Select(parts => new GitTagDto(parts[0], string.IsNullOrEmpty(parts[2]) ? parts[1] : parts[2])).ToArray();
    }

    public async Task<GitOperationResult> CreateTagAsync(GitWorktreeTarget target, string expectedRevision, Guid userId, GitTagCreateRequest request, CancellationToken cancellationToken = default)
    {
        var repo = RequireTarget(target, userId, cancellationToken);
        var git = ResolveGitPathOrThrow();
        return await WithWorkspaceRevisionAsync(repo, expectedRevision, userId, cancellationToken, async () =>
        {
            var name = CheckedReference(request.Name);
            var valid = await RunGitAsync(git, repo.Root, ["check-ref-format", "refs/tags/" + name], cancellationToken);
            if (!valid.Success) return new GitOperationResult(false, "tag", Message: "Invalid tag name.");
            var sha = await CommitShaAsync(git, repo.Root, request.Reference, cancellationToken);
            var result = await RunGitAsync(git, repo.Root, ["tag", "--", name, sha], cancellationToken);
            return new GitOperationResult(result.Success, "tag", Message: result.Success ? null : result.Error);
        });
    }

    public Task<GitOperationResult> RebaseAsync(GitWorktreeTarget target, string expectedRevision, Guid userId, GitReferenceRequest request, CancellationToken cancellationToken = default)
        => IntegrateReferenceAsync(target, expectedRevision, userId, request, "rebase", cancellationToken);
    public Task<GitOperationResult> CherryPickAsync(GitWorktreeTarget target, string expectedRevision, Guid userId, GitReferenceRequest request, CancellationToken cancellationToken = default)
        => IntegrateReferenceAsync(target, expectedRevision, userId, request, "cherry-pick", cancellationToken);

    private async Task<GitOperationResult> IntegrateReferenceAsync(GitWorktreeTarget target, string expectedRevision, Guid userId, GitReferenceRequest request, string operation, CancellationToken ct)
    {
        var repo = RequireTarget(target, userId, ct);
        var git = ResolveGitPathOrThrow();
        return await WithWorkspaceRevisionAsync(repo, expectedRevision, userId, ct, async () =>
        {
            if (await ConflictOperationNameAsync(git, repo.Root, ct) is not null)
                return new GitOperationResult(false, operation, Message: "Finish or abort the operation already in progress first.");
            var sha = await CommitShaAsync(git, repo.Root, request.Reference, ct);
            var result = await RunGitAsync(git, repo.Root, [operation, sha], ct);
            return new GitOperationResult(result.Success, operation, Conflicts: await TryGetConflictPathsAsync(git, repo.Root, ct), Message: result.Success ? null : result.Error);
        });
    }

    public async Task<IReadOnlyList<GitStashDto>> ListStashesAsync(GitWorktreeTarget target, Guid userId, CancellationToken cancellationToken = default)
    {
        var repo = RequireTarget(target, userId, cancellationToken);
        return await ReadStashesAsync(ResolveGitPathOrThrow(), repo.Root, cancellationToken);
    }
    private async Task<IReadOnlyList<GitStashDto>> ReadStashesAsync(string git, string root, CancellationToken ct)
    {
        var result = await RunGitAsync(git, root, ["stash", "list", "--format=%gd%x09%H%x09%gs"], ct);
        if (!result.Success) throw new InvalidOperationException(result.Error);
        return result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r').Split('\t', 3))
            .Where(parts => parts.Length == 3).Select(parts => new GitStashDto(parts[0], parts[1], parts[2])).ToArray();
    }
    public async Task<GitOperationResult> StashAsync(GitWorktreeTarget target, string expectedRevision, Guid userId, GitStashRequest request, CancellationToken cancellationToken = default)
    {
        if (request.Action is not ("save" or "apply" or "pop" or "drop")) throw new ArgumentException("Invalid stash action.");
        if (request.Message is { Length: > 1024 } || request.Message?.Any(char.IsControl) == true) throw new ArgumentException("Invalid stash message.");
        var repo = RequireTarget(target, userId, cancellationToken);
        var git = ResolveGitPathOrThrow();
        return await WithWorkspaceRevisionAsync(repo, expectedRevision, userId, cancellationToken, async () =>
        {
            if (await ConflictOperationNameAsync(git, repo.Root, cancellationToken) is not null
                || await TryGetConflictPathsAsync(git, repo.Root, cancellationToken) is { Count: > 0 })
                return new GitOperationResult(false, "stash", Message: "Resolve the current Git operation first.");
            CommandResult result;
            if (request.Action == "save")
                result = await RunGitAsync(git, repo.Root, ["stash", "push", "--include-untracked", "--message", request.Message ?? "RelaxKonOS"], cancellationToken);
            else
            {
                var stash = (await ReadStashesAsync(git, repo.Root, cancellationToken)).FirstOrDefault(item => item.Sha == request.Sha);
                if (stash is null) return new GitOperationResult(false, "stash", Message: "This stash no longer exists. Refresh the list.");
                if (request.Action == "drop") result = await RunGitAsync(git, repo.Root, ["stash", "drop", stash.Reference], cancellationToken);
                else
                {
                    result = await RunGitAsync(git, repo.Root, ["stash", "apply", stash.Sha], cancellationToken);
                    // Never drop the saved content when applying it failed or conflicted.
                    if (result.Success && request.Action == "pop")
                    {
                        var fresh = (await ReadStashesAsync(git, repo.Root, cancellationToken)).FirstOrDefault(item => item.Sha == stash.Sha);
                        if (fresh is not null) result = await RunGitAsync(git, repo.Root, ["stash", "drop", fresh.Reference], cancellationToken);
                    }
                }
            }
            return new GitOperationResult(result.Success, "stash", Conflicts: await TryGetConflictPathsAsync(git, repo.Root, cancellationToken), Message: result.Success ? result.Output : result.Error);
        });
    }

    public async Task<IReadOnlyList<GitWorktreeDto>> ListWorktreesAsync(GitWorktreeTarget target, Guid userId, CancellationToken cancellationToken = default)
    {
        var repo = RequireTarget(target, userId, cancellationToken);
        var result = await RunGitAsync(ResolveGitPathOrThrow(), repo.Root, ["worktree", "list", "--porcelain", "-z"], cancellationToken);
        if (!result.Success) throw new InvalidOperationException(result.Error);
        var trees = new List<GitWorktreeDto>();
        string? path = null, branch = null, head = null; bool locked = false;
        foreach (var field in result.Output.Split('\0'))
        {
            if (field.StartsWith("worktree ", StringComparison.Ordinal)) { path = field[9..]; branch = head = null; locked = false; }
            else if (field.StartsWith("HEAD ", StringComparison.Ordinal)) head = field[5..];
            else if (field.StartsWith("branch ", StringComparison.Ordinal)) branch = field.StartsWith("branch refs/heads/", StringComparison.Ordinal) ? field[18..] : field[7..];
            else if (field == "locked" || field.StartsWith("locked ", StringComparison.Ordinal)) locked = true;
            else if (field.Length == 0 && path is not null)
            {
                var selected = path;
                path = null;
                if (!ValidNativePath(selected)) continue;
                var root = Path.GetFullPath(selected);
                var actual = await ResolveWriteTargetAsync(root, userId, cancellationToken);
                if (actual == null || actual.Common != repo.CommonId || actual.Root != actual.Selected) continue;
                string? revision = null;
                if (!locked && actual.Root != repo.RootId && actual.Admin != actual.Common
                    && head is { Length: 40 or 64 } && head.All(Uri.IsHexDigit))
                {
                    revision = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
                        new[] { repo.RootId, actual.Common, actual.Admin, actual.Root, root, head, branch })));
                }
                trees.Add(new GitWorktreeDto(revision, root, branch, locked));
            }
        }
        return trees;
    }
    private static string CheckedAbsolutePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Any(char.IsControl) || !Path.IsPathFullyQualified(path)
            || path.Replace('\\', '/').Split('/').Any(part => part == ".." || string.Equals(part, ".git", StringComparison.OrdinalIgnoreCase))) throw new ArgumentException("An absolute destination outside .git is required.");
        return Path.GetFullPath(path);
    }
    public async Task<GitOperationResult> CreateWorktreeAsync(GitWorktreeTarget target, Guid userId, GitWorktreeCreateRequest request, CancellationToken cancellationToken = default)
    {
        var path = CheckedAbsolutePath(request.Path);
        var repo = RequireTarget(target, userId, cancellationToken);
        var git = ResolveGitPathOrThrow();
        var parent = Path.GetDirectoryName(path) ?? throw new ArgumentException("A parent directory is required.");
        var parentId = await host.DirectoryIdentityAsync(parent, cancellationToken);
        return await WithWorkspaceRevisionAsync(repo, request.ExpectedRevision!, userId, cancellationToken, async () =>
        {
            var sha = await CommitShaAsync(git, repo.Root, request.Reference, cancellationToken);
            List<string> args = ["worktree", "add"];
            if (!string.IsNullOrWhiteSpace(request.NewBranch))
            {
                var branch = CheckedReference(request.NewBranch);
                var valid = await RunGitAsync(git, repo.Root, ["check-ref-format", "refs/heads/" + branch], cancellationToken);
                if (!valid.Success) return new GitOperationResult(false, "worktree", Message: "Invalid branch name.");
                args.AddRange(["-b", branch]);
            }
            else args.Add("--detach");
            if (await host.DirectoryIdentityAsync(parent, cancellationToken) != parentId
                || await host.GetInfoAsync(path, cancellationToken) != null)
                return new GitOperationResult(false, "status_changed");
            args.AddRange(["--", path, sha]);
            var result = await RunGitAsync(git, repo.Root, args, cancellationToken);
            return new GitOperationResult(result.Success, "worktree", Message: result.Success ? null : result.Error);
        });
    }
    public async Task<GitOperationResult> RemoveWorktreeAsync(GitWorktreeTarget target, Guid userId, GitWorktreeRemoveRequest request, CancellationToken cancellationToken = default)
    {
        var path = CheckedAbsolutePath(request.Path);
        var repo = RequireTarget(target, userId, cancellationToken);
        return await WithWriteLockAsync(repo, userId, cancellationToken, async () =>
        {
            async Task<bool> MatchesAsync() =>
                (await ListWorktreesAsync(repo, userId, cancellationToken)).Any(item =>
                    item.Path == path && item.RemovalRevision != null && item.RemovalRevision == request.ExpectedRevision);
            if (!await MatchesAsync()) return new GitOperationResult(false, "status_changed");
            // Git may delete ignored files even without --force. Treat those as user data too.
            var status = await RunGitAsync(ResolveGitPathOrThrow(), path,
                ["status", "--porcelain=v2", "-z", "-uall", "--ignored=matching", "--ignore-submodules=none"], cancellationToken);
            if (!status.Success || status.Output.Length != 0
                || await ConflictOperationNameAsync(ResolveGitPathOrThrow(), path, cancellationToken) != null)
                return new GitOperationResult(false, "worktree", Message: "Worktree is not verified clean.");
            if (!await MatchesAsync()) return new GitOperationResult(false, "status_changed");
            // Git refuses the main, dirty and locked worktrees; never bypass it with --force.
            var result = await RunGitAsync(ResolveGitPathOrThrow(), repo.Root, ["worktree", "remove", "--", path], cancellationToken);
            return new GitOperationResult(result.Success, "worktree", Message: result.Success ? null : result.Error);
        });
    }
    public async Task<GitPatchDto> ExportPatchAsync(GitWorktreeTarget target, Guid userId, GitPatchRequest request, CancellationToken cancellationToken = default)
    {
        var repo = RequireTarget(target, userId, cancellationToken);
        var git = ResolveGitPathOrThrow();
        List<string> args;
        if (request.Reference is { Length: > 0 })
            args = ["show", "--format=", "--no-ext-diff", "--no-textconv", await CommitShaAsync(git, repo.Root, request.Reference, cancellationToken), "--"];
        else { args = ["diff", "--no-ext-diff", "--no-textconv"]; if (request.Staged) args.Add("--cached"); args.Add("--"); }
        var result = await RunGitAsync(git, repo.Root, args, cancellationToken);
        if (!result.Success) throw new InvalidOperationException(result.Error);
        if (Encoding.UTF8.GetByteCount(result.Output) > MaxDiffPatchSize || result.Output.Contains("Binary files ", StringComparison.Ordinal) || result.Output.Contains('\uFFFD'))
            throw new InvalidOperationException("This patch is too large or contains binary/non-UTF-8 content. Export it using a local Git tool.");
        return new GitPatchDto(result.Output);
    }
    public async Task<GitOperationResult> ApplyPatchAsync(GitWorktreeTarget target, string expectedRevision, Guid userId, GitPatchApplyRequest request, CancellationToken cancellationToken = default)
    {
        var path = CheckedAbsolutePath(request.Path);
        var repo = RequireTarget(target, userId, cancellationToken);
        var git = ResolveGitPathOrThrow();
        return await WithWorkspaceRevisionAsync(repo, expectedRevision, userId, cancellationToken, async () =>
        {
            if (await ConflictOperationNameAsync(git, repo.Root, cancellationToken) is not null
                || await TryGetConflictPathsAsync(git, repo.Root, cancellationToken) is { Count: > 0 })
                return new GitOperationResult(false, "apply-patch", Message: "Resolve the current Git operation first.");
            List<string> check = ["apply", "--check"];
            if (request.Stage) check.Add("--index");
            check.AddRange(["--", path]);
            var result = await RunGitAsync(git, repo.Root, check, cancellationToken);
            if (!result.Success) return new GitOperationResult(false, "apply-patch", Message: result.Error);
            List<string> apply = ["apply"];
            if (request.Stage) apply.Add("--index");
            apply.AddRange(["--", path]);
            result = await RunGitAsync(git, repo.Root, apply, cancellationToken);
            return new GitOperationResult(result.Success, "apply-patch", Message: result.Success ? null : result.Error);
        });
    }
    public async Task<GitCloneResult> CloneAsync(GitCloneRequest request, Guid userId, CancellationToken cancellationToken = default)
    {
        var path = CheckedAbsolutePath(request.Path);
        var parent = Path.GetDirectoryName(path) ?? throw new ArgumentException("A destination folder is required.");
        if (string.IsNullOrWhiteSpace(request.Url) || request.Url.StartsWith('-') || IsExternalGitTransport(request.Url)
            || request.Url.Any(char.IsControl) || request.Url.Length > 4096) throw new ArgumentException("Invalid clone URL.");
        // Run in an existing parent as the effective user; Git owns destination creation and rejects nonempty destinations.
        var gitPath = ResolveGitPathOrThrow();
        var remote = await GetFetchRemoteUriAsync(gitPath, parent, request.Url, null, cancellationToken);
        if (!ValidCredentials(request.Credentials)) return new GitCloneResult(InvalidCredentials("clone"));
        var credentials = remote is null ? null : request.Credentials ?? await GetStoredCredentialsAsync(userId, remote, cancellationToken);
        var result = await RunGitAsync(ResolveGitPathOrThrow(), parent, ["clone", "--", request.Url, path], cancellationToken, credentials);
        if (!result.Success) return new GitCloneResult(new GitOperationResult(false, "clone", Message: result.Error, RequiresCredentials: remote is not null && IsCredentialError(result.Error), CredentialHost: remote?.Authority));
        if (remote is not null && request.Credentials is { SaveCredentials: true }) await SaveCredentialsAsync(userId, remote, request.Credentials, cancellationToken);
        return new GitCloneResult(new GitOperationResult(true, "clone"), path);
    }
}
