using RelaxKonOS.ServerModule.Git.Contracts;

namespace RelaxKonOS.ServerModule.Git;

public sealed partial class LocalGitRepositoryService
{
    public async Task<string?> FindWorktreeRootAsync(string path, Guid userId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (userId == Guid.Empty || host.CurrentUserId != userId || !ValidNativePath(path)) return null;
        var result = await RunGitAsync(ResolveGitPathOrThrow(), path,
            ["rev-parse", "--is-inside-work-tree", "--is-bare-repository", "--show-toplevel"], ct);
        ct.ThrowIfCancellationRequested();
        return result.Success && host.CurrentUserId == userId
            && Lines(result.Output) is ["true", "false", var root] && ValidNativePath(root)
            ? Path.GetFullPath(root) : null;
    }

    public async Task<(GitNativeWorktree? Tree, string? Problem)> DiscoverAsync(
        string path, Guid userId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (userId == Guid.Empty || host.CurrentUserId != userId) return (null, "git.identity_mismatch");
        if (!ValidNativePath(path)) return (null, "git.invalid_path");
        var git = ResolveGitPath();
        if (string.IsNullOrEmpty(git)) return (null, "git_not_found");

        async Task<CommandResult> Query(params string[] args)
        {
            ct.ThrowIfCancellationRequested();
            if (host.CurrentUserId != userId) throw new UnauthorizedAccessException();
            var result = await RunGitAsync(git, path, args, ct);
            ct.ThrowIfCancellationRequested();
            if (host.CurrentUserId != userId) throw new UnauthorizedAccessException();
            return result;
        }

        static string Failure(CommandResult result) => result.Error switch
        {
            PathNotFoundCode or "timeout" or "git_not_found" => result.Error,
            _ => "git.discovery_failed"
        };

        var kind = await Query("rev-parse", "--is-inside-work-tree", "--is-bare-repository");
        if (!kind.Success) return (null, Failure(kind));
        var flags = Lines(kind.Output);
        if (flags is ["false", "true"]) return (null, "git.bare_repository");
        if (flags is not ["true", "false"]) return (null, "git.outside_worktree");

        var layout = await Query("rev-parse", "--path-format=absolute", "--show-toplevel",
            "--absolute-git-dir", "--git-common-dir");
        if (!layout.Success) return (null, Failure(layout));
        if (Lines(layout.Output) is not [var root, var admin, var common]
            || !ValidNativePath(root) || !ValidNativePath(admin) || !ValidNativePath(common))
            return (null, "git.invalid_layout");

        var symbolic = await Query("symbolic-ref", "--quiet", "HEAD");
        string? branch = null;
        const string prefix = "refs/heads/";
        if (symbolic.Success)
        {
            if (Lines(symbolic.Output) is not [var name] || !name.StartsWith(prefix, StringComparison.Ordinal)
                || name.Length == prefix.Length) return (null, "git.invalid_head");
            branch = name[prefix.Length..];
        }
        else if (symbolic.ExitCode != 1) return (null, Failure(symbolic));

        var head = await Query("rev-parse", "--verify", "--quiet", "HEAD^{commit}");
        string? commit = null;
        if (head.Success)
        {
            if (Lines(head.Output) is not [var hash] || hash.Length is not (40 or 64) || !hash.All(char.IsAsciiHexDigit))
                return (null, "git.invalid_head");
            commit = hash;
        }
        else
        {
            if (head.ExitCode != 1 || branch is null) return (null, "git.invalid_head");
            var existing = await Query("show-ref", "--verify", "--quiet", prefix + branch);
            if (existing.Success || existing.ExitCode != 1 || !string.IsNullOrEmpty(existing.Error))
                return (null, "git.invalid_head");
        }
        string? upstream = null;
        if (branch != null && commit != null)
        {
            var tracking = await Query("for-each-ref", "--format=%(upstream:short)", prefix + branch);
            if (!tracking.Success || Lines(tracking.Output) is not [var value])
                return (null, "git.tracking_unavailable");
            if (value.Length != 0) upstream = value;
        }
        var config = await Query("config", "--list", "--null");
        if (!config.Success || config.Output.Length > 1024 * 1024) return (null, "git.config_unavailable");
        var version = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(config.Output)));
        return (new(Path.GetFullPath(root), Path.GetFullPath(admin), Path.GetFullPath(common),
            branch, commit, upstream, version), null);
    }

    private static bool ValidNativePath(string path) => !string.IsNullOrWhiteSpace(path)
        && Path.IsPathFullyQualified(path) && path.IndexOfAny(['\0', '\r', '\n', '\uFFFD']) < 0;

    private static string[] Lines(string value)
    {
        var text = value.Replace("\r\n", "\n", StringComparison.Ordinal);
        return (text.EndsWith('\n') ? text[..^1] : text).Split('\n');
    }
}
