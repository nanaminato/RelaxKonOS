using System.Diagnostics;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.ServerModule.Git.Contracts;

namespace RelaxKonOS.ServerModule.Git;

/// <summary>Singleton service that invokes the host git CLI for host-validated worktrees.
/// Write operations are serialized by host-owned common and worktree directory identities.
/// Runtime state (status/branches/log/diff) is never persisted—favorites are managed by the host.</summary>
public sealed partial class LocalGitRepositoryService(
    Lazy<IGitCredentialStore> credentialStore,
    IHostGitCli gitCli,
    IDataProtectionProvider dataProtection,
    ILogger<LocalGitRepositoryService> logger,
    IGitRepositoryHost host) : IGitRepositoryService, IDisposable
{
    private const int MaxDiffPatchSize = 200 * 1024; // 200KB

    private readonly IDataProtector _credentialProtector = dataProtection.CreateProtector("RelaxKonOS.GitCredentials.v2");

    // ── Host Git engine probe & install ──

    public async Task<GitEngineStatusDto> GetEngineStatusAsync(CancellationToken cancellationToken = default)
    {
        var path = ResolveGitPath();
        if (string.IsNullOrEmpty(path))
            return new GitEngineStatusDto(false, ProblemCode: "not_installed", CanAutoInstall: CanAutoInstallGit());
        var version = await GetGitVersionAsync(path, cancellationToken);
        return new GitEngineStatusDto(version is not null, ProblemCode: version is null ? "git.probe_failed" : "", Version: version,
            ExecutablePath: UsesHelper ? null : path);
    }

    private async Task<string?> GetGitVersionAsync(string gitPath, CancellationToken cancellationToken)
    {
        var directory = Environment.CurrentDirectory;
        if (UsesHelper) directory = host.UserHomeDirectory;
        var r = await RunGitAsync(gitPath, directory, ["--version"], cancellationToken);
        if (!r.Success) return null;
        var line = r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
        if (string.IsNullOrWhiteSpace(line)) return null;
        const string prefix = "git version";
        return line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? line.Substring(prefix.Length).Trim()
            : line;
    }

    private static bool CanAutoInstallGit()
    {
        return OperatingSystem.IsLinux() && File.Exists("/usr/bin/apt-get");
    }

    // ── Real-time git operations ──

    public async Task<GitStatusDto> GetStatusAsync(GitWorktreeTarget target, Guid userId, CancellationToken cancellationToken = default)
    {
        var repo = RequireTarget(target, userId, cancellationToken);
        var gitPath = ResolveGitPathOrThrow();
        var result = await RunGitAsync(gitPath, repo.Root, ["status", "--porcelain=v2", "--branch", "-uall"], cancellationToken);
        if (!result.Success)
            throw new InvalidOperationException($"git status failed: {result.Error}");
        return ParseStatus(result.Output, await ReadConfigVersionAsync(gitPath, repo.Root, cancellationToken));
    }

    public async Task<GitOperationResult> CommitAsync(GitWorktreeTarget target, Guid userId, GitCommitRequest request, CancellationToken cancellationToken = default)
    {
        var repo = RequireTarget(target, userId, cancellationToken);
        var gitPath = ResolveGitPathOrThrow();
        return await WithWriteLockAsync(repo, userId, cancellationToken, async () =>
        {
            if (request.Paths.Count > 0)
            {
                foreach (var path in request.Paths)
                    if (!IsPathSafe(repo.Root, path))
                        return new GitOperationResult(false, "commit", Message: $"Path outside repository: {path}");
                var add = await RunGitAsync(gitPath, repo.Root, ["add", "--", .. request.Paths], cancellationToken);
                if (!add.Success) return new GitOperationResult(false, "commit", Message: add.Error);
            }
            var args = new List<string> { "commit", "-m", request.Message };
            if (request.Amend) args.Add("--amend");
            // --only commits the requested paths without sweeping unrelated staged work into a
            // mobile one-file commit. Git itself rejects unresolved conflicts on these paths.
            if (request.Paths.Count > 0)
            {
                args.Add("--only");
                args.Add("--");
                args.AddRange(request.Paths);
            }
            var result = await RunGitAsync(gitPath, repo.Root, [.. args], cancellationToken);
            return new GitOperationResult(result.Success, "commit", Message: result.Success ? null : result.Error);
        });
    }

    public async Task<GitOperationResult> MergeBranchAsync(GitWorktreeTarget target, Guid userId, GitMergeRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Source))
            return new GitOperationResult(false, "merge", Message: "Source branch is required.");
        var repo = RequireTarget(target, userId, cancellationToken);
        var gitPath = ResolveGitPathOrThrow();
        return await WithWriteLockAsync(repo, userId, cancellationToken, async () =>
        {
            var args = new List<string> { "merge" };
            switch ((request.Strategy ?? "merge").Trim().ToLowerInvariant())
            {
                case "no-ff":
                    args.Add("--no-ff");
                    break;
                case "ff-only":
                    args.Add("--ff-only");
                    break;
                case "squash":
                    args.Add("--squash");
                    break;
                // "merge" (default) 不附加策略参数，让 git 尊重仓库 merge.ff 配置
            }
            if (request.NoCommit) args.Add("--no-commit");
            if (!string.IsNullOrWhiteSpace(request.Message))
            {
                args.Add("-m");
                args.Add(request.Message);
            }
            args.Add(request.Source);

            var result = await RunGitAsync(gitPath, repo.Root, [.. args], cancellationToken);
            var conflicts = await TryGetConflictPathsAsync(gitPath, repo.Root, cancellationToken);
            // 与 pull/revert 同语义：即使 git exit != 0，只要检测到冲突文件就仍然返回 Success=false 但带 Conflicts 负载
            return new GitOperationResult(result.Success, "merge",
                Conflicts: conflicts,
                Message: result.Success ? null : result.Error);
        });
    }

    // ── 路径探测与初始化 ──

    public async Task<GitOperationResult> InitRepositoryAsync(string path, Guid userId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Repository path must not be empty.", nameof(path));
        if (!Path.IsPathRooted(path))
            throw new ArgumentException("Repository path must be absolute.", nameof(path));
        // No Directory.Exists here on purpose: that check would run as the Server account, and a path
        // the effective user can open is routinely invisible to it (a 0700 home directory is the
        // normal case). Git decides existence and permission under the identity that will use the
        // repository, exactly as registration and probing do; only a missing path is reported as one.
        var gitPath = ResolveGitPathOrThrow();

        var initResult = await RunGitAsync(gitPath, path, ["init"], cancellationToken);
        if (initResult.Error == PathNotFoundCode)
            throw new ArgumentException("Repository path does not exist.", nameof(path));
        if (!initResult.Success)
            return new GitOperationResult(false, "init", Message: DescribeGitFailure(initResult));
        // git init 输出形如 "Initialized empty Git repository in /path/.git/"；不解析也行。
        return new GitOperationResult(true, "init");
    }

    // ── Helpers ──

    private bool UsesHelper => host.UsesHelper;
    // The label is never launched locally in Helper mode: the Helper resolves the executable
    // under the effective user's environment. The service's PATH must not gate that execution.
    private string ResolveGitPath() => UsesHelper ? "git" : gitCli.ResolveGitPath() ?? "";
    private string ResolveGitPathOrThrow() => ResolveGitPath() is { Length: > 0 } path ? path
        : throw new InvalidOperationException("Git executable not found on the host.");

    private GitWorktreeTarget RequireTarget(GitWorktreeTarget target, Guid user, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (user == Guid.Empty || target.SubjectId != user || host.CurrentUserId != user)
            throw new InvalidOperationException("Worktree is unavailable.");
        return target;
    }

    private async Task<string> ReadConfigVersionAsync(string gitPath, string root, CancellationToken ct)
    {
        var config = await RunGitAsync(gitPath, root, ["config", "--list", "--null"], ct);
        if (!config.Success || config.Output.Length > 1024 * 1024) throw new InvalidOperationException("Git configuration could not be read.");
        // Includes all fetch/push URLs, branch mappings and refspecs. Raw config can contain credentials;
        // only an opaque digest leaves the ordinary execution boundary through the HTTP status DTO.
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(config.Output))).ToLowerInvariant();
    }

    public void Dispose()
    {
        _consoleRecords.Clear();
    }

}
