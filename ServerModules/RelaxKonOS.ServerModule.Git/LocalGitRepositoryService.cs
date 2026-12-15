using System.Diagnostics;
using RelaxKonOS.Protocol.UserExecution;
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
        return await ReadStatusAsync(target, userId, null, cancellationToken);
    }

    private async Task<GitStatusDto> ReadStatusAsync(GitWorktreeTarget target, Guid userId,
        IReadOnlyList<string>? selection, CancellationToken cancellationToken)
    {
        var repo = RequireTarget(target, userId, cancellationToken);
        var gitPath = ResolveGitPathOrThrow();
        var result = await RunGitAsync(gitPath, repo.Root, ["status", "--porcelain=v2", "--branch", "-uall"], cancellationToken);
        if (!result.Success)
            throw new InvalidOperationException($"git status failed: {result.Error}");
        // Porcelain v2 carries branch.oid, branch.head, staged blob IDs, modes and conflict stages.
        // This binds index actions only. It cannot prove the bytes of an unstaged file.
        var revision = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new[] { repo.RootId, repo.AdminId, repo.CommonId, result.Output })));
        var status = ParseStatus(result.Output, await ReadConfigVersionAsync(gitPath, repo.Root, cancellationToken), revision);
        if (selection is { Count: 0 }) return status;
        var selected = selection?.ToHashSet(StringComparer.Ordinal);
        var paths = status.Staged.Concat(status.Unstaged).Concat(status.Untracked).Concat(status.Conflicts)
            .Select(change => change.Path).Distinct(StringComparer.Ordinal)
            .Where(path => (selected == null || selected.Contains(path)) && GitDirectoryIdentity.ValidTextPath(path));
        var versions = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var batch in paths.Chunk(GitDirectoryIdentity.RevisionBatchSize))
        {
            var hashes = await host.FileRevisionsAsync(repo, batch, cancellationToken);
            if (hashes.Length != batch.Length) throw new InvalidOperationException("Invalid Git revision batch.");
            for (var i = 0; i < batch.Length; i++) versions.Add(batch[i], hashes[i]);
        }
        GitFileChangeDto Attach(GitFileChangeDto change) =>
            change with { ContentRevision = versions.GetValueOrDefault(change.Path) };
        string? workspace = null;
        if (selection == null && status.Staged.Concat(status.Unstaged).Concat(status.Untracked).Concat(status.Conflicts)
            .All(file => versions.GetValueOrDefault(file.Path) != null))
        {
            var refs = await RunGitAsync(gitPath, repo.Root,
                ["for-each-ref", "--format=%(refname) %(objectname) %(symref)"], cancellationToken);
            if (refs.Success && refs.Output.Length <= 4 * 1024 * 1024)
            {
                var evidence = new List<string> { status.StatusRevision, status.ConfigVersion, refs.Output };
                foreach (var (path, value) in versions.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                {
                    evidence.Add(path);
                    evidence.Add(value!);
                }
                workspace = Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(evidence)));
            }
        }
        return status with
        {
            WorkspaceRevision = workspace,
            Staged = status.Staged.Select(Attach).ToArray(), Unstaged = status.Unstaged.Select(Attach).ToArray(),
            Untracked = status.Untracked.Select(Attach).ToArray(), Conflicts = status.Conflicts.Select(Attach).ToArray()
        };
    }

    private async Task<bool> MatchesReviewAsync(GitWorktreeTarget target, Guid user, IReadOnlyList<string> paths,
        GitOperationPreconditions? expected, CancellationToken ct)
    {
        if (expected == null || !expected.ValidFor(paths)) return false;
        var actual = (await ReadStatusAsync(target, user, paths, ct)).Review(paths);
        return actual != null && actual.StatusRevision == expected.StatusRevision
            && actual.ContentRevisions.SequenceEqual(expected.ContentRevisions);
    }

    public async Task<GitOperationResult> CommitAsync(GitWorktreeTarget target, Guid userId, GitCommitRequest request, CancellationToken cancellationToken = default)
    {
        var repo = RequireTarget(target, userId, cancellationToken);
        var gitPath = ResolveGitPathOrThrow();
        return await WithWriteLockAsync(repo, userId, cancellationToken, async () =>
        {
            if (!await MatchesReviewAsync(repo, userId, request.Paths, request.Expected, cancellationToken))
                return new GitOperationResult(false, "status_changed");
            if (request.Paths.Count > 0)
            {
                foreach (var path in request.Paths)
                    if (!IsPathSafe(repo.Root, path))
                        return new GitOperationResult(false, "commit", Message: $"Path outside repository: {path}");
                var add = await RunGitAsync(gitPath, repo.Root, ["--literal-pathspecs", "add", "--", .. request.Paths], cancellationToken);
                if (!add.Success) return new GitOperationResult(false, "commit", Message: add.Error);
            }
            var args = new List<string> { "--literal-pathspecs", "commit", "-m", request.Message };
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

    public async Task<GitOperationResult> MergeBranchAsync(GitWorktreeTarget target, string expectedRevision, Guid userId, GitMergeRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Source))
            return new GitOperationResult(false, "merge", Message: "Source branch is required.");
        var repo = RequireTarget(target, userId, cancellationToken);
        var gitPath = ResolveGitPathOrThrow();
        return await WithWorkspaceRevisionAsync(repo, expectedRevision, userId, cancellationToken, async () =>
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

    public async Task<string?> InspectPlainAsync(string path, Guid userId, CancellationToken cancellationToken)
    {
        if (userId == Guid.Empty || host.CurrentUserId != userId || !ValidNativePath(path)) return null;
        var git = ResolveGitPathOrThrow();
        var revision = await host.PlainRevisionAsync(path, cancellationToken);
        if (revision is not { Length: 64 }) return null;
        var state = await RunGitAsync(git, path, ["rev-parse", "--is-inside-work-tree", "--is-bare-repository"], cancellationToken);
        if (state.Success || state.ExitCode != 128 || state.Output.Length != 0) return null;
        var config = await RunGitAsync(git, path, ["config", "--list", "--null"], cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!config.Success || host.CurrentUserId != userId) return null;
        return revision == await host.PlainRevisionAsync(path, cancellationToken) ? revision : null;
    }

    public async Task<GitOperationResult> InitRepositoryAsync(GitInitRequest request, Guid userId, CancellationToken cancellationToken = default)
    {
        if (userId == Guid.Empty || host.CurrentUserId != userId || !ValidNativePath(request.Path)
            || request.ExpectedDirectoryRevision is not { Length: 64 } expected || !expected.All(char.IsAsciiHexDigit))
            throw new ArgumentException("Invalid initialization request.");
        var rootId = await host.DirectoryIdentityAsync(request.Path, cancellationToken);
        using var lease = await host.AcquireWriteAsync(rootId, rootId, rootId, cancellationToken);
        if (lease is null) return new(false, "busy");
        if (await InspectPlainAsync(request.Path, userId, cancellationToken) != expected
            || rootId != await host.DirectoryIdentityAsync(request.Path, cancellationToken)
            || host.CurrentUserId != userId)
            return new(false, "directory_changed");
        cancellationToken.ThrowIfCancellationRequested();
        var result = await RunGitAsync(ResolveGitPathOrThrow(), request.Path, ["init"], cancellationToken);
        return result.Success ? new(true, "init") : new(false, "init", Message: "git.init_failed");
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
