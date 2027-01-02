using RelaxKonOS.ServerModule.Git.Contracts;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using System.Diagnostics;
using System.Text;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Protocol.UserExecution;

namespace RelaxKonOS.ServerModule.Git;

public sealed partial class LocalGitRepositoryService
{
    /// <summary>Returned by <see cref="RunGitAsync"/> when the effective identity could not enter the
    /// working directory at all, so callers can say "this path does not exist" without running their
    /// own <c>Directory.Exists</c> check as the Server account.</summary>
    private const string PathNotFoundCode = "path_not_found";

    /// <summary>First meaningful line of Git's own stderr. Git names the real reason a work tree was
    /// refused — dubious ownership, a missing directory, a corrupt <c>.git</c> — and it is localized on
    /// the host, so it is passed through rather than flattened into one generic phrase.</summary>
    private static string DescribeGitFailure(CommandResult result)
    {
        if (string.IsNullOrWhiteSpace(result.Error)) return "git_failed";
        foreach (var line in result.Error.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0) continue;
            return trimmed.Length <= 300 ? trimmed : string.Concat(trimmed.AsSpan(0, 300), "…");
        }
        return "git_failed";
    }

    private bool IsPathSafe(string repoRoot, string path)
    {
        if (!Path.IsPathRooted(path))
            path = Path.Combine(repoRoot, path);
        return host.IsPathWithin(repoRoot, path);
    }

    private static bool ArePathsSafe(IReadOnlyList<string>? paths, out string? error)
    {
        if (paths is null || paths.Count == 0)
        {
            error = "At least one path is required.";
            return false;
        }
        if (paths.Any(string.IsNullOrWhiteSpace))
        {
            error = "Paths must not be empty.";
            return false;
        }
        error = null;
        return true;
    }

    private static bool IsCredentialError(string error) =>
        error.Contains("Authentication failed", StringComparison.OrdinalIgnoreCase) ||
        error.Contains("could not read Username", StringComparison.OrdinalIgnoreCase) ||
        error.Contains("Permission denied", StringComparison.OrdinalIgnoreCase) ||
        error.Contains("fatal: could not read", StringComparison.OrdinalIgnoreCase) ||
        HasInteractiveCredentialPrompt(error);

    private static bool HasInteractiveCredentialPrompt(string error) =>
        error.Contains("Username for '", StringComparison.OrdinalIgnoreCase) ||
        error.Contains("Password for '", StringComparison.OrdinalIgnoreCase);

    private async Task<IReadOnlyList<string>?> TryGetConflictPathsAsync(string gitPath, string repoPath, CancellationToken cancellationToken)
    {
        var result = await RunGitAsync(gitPath, repoPath, ["diff", "--name-only", "--diff-filter=U", "-z"], cancellationToken);
        if (!result.Success) throw new InvalidOperationException(result.Error);
        var paths = result.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        return paths.Length == 0 ? null : paths;
    }

    private sealed record WriteTarget(string Common, string Root, string Admin, string Selected);

    private async Task<WriteTarget?> ResolveWriteTargetAsync(string path, Guid user, CancellationToken ct)
    {
        if (user == Guid.Empty || host.CurrentUserId != user || !ValidNativePath(path)) return null;
        try
        {
            var selected = await host.DirectoryIdentityAsync(path, ct);
            var layout = await RunGitAsync(ResolveGitPathOrThrow(), path,
                ["rev-parse", "--path-format=absolute", "--show-toplevel", "--absolute-git-dir", "--git-common-dir"], ct);
            ct.ThrowIfCancellationRequested();
            if (!layout.Success || Lines(layout.Output) is not [var root, var admin, var common]
                || !ValidNativePath(root) || !ValidNativePath(admin) || !ValidNativePath(common)) return null;
            root = Path.GetFullPath(root);
            admin = Path.GetFullPath(admin);
            common = Path.GetFullPath(common);
            var rootKey = root == path ? selected : await host.DirectoryIdentityAsync(root, ct);
            var adminKey = await host.DirectoryIdentityAsync(admin, ct);
            var commonKey = common == admin ? adminKey : await host.DirectoryIdentityAsync(common, ct);
            if (host.CurrentUserId != user || string.IsNullOrEmpty(selected) || string.IsNullOrEmpty(rootKey)
                || string.IsNullOrEmpty(adminKey) || string.IsNullOrEmpty(commonKey)) return null;
            return new(commonKey, rootKey, adminKey, selected);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
            or NotSupportedException or ArgumentException or JsonException or FormatException)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    private Task<GitOperationResult> WithWorkspaceRevisionAsync(GitWorktreeTarget expected, string revision,
        Guid user, CancellationToken ct, Func<Task<GitOperationResult>> operation) =>
        WithWriteLockAsync(expected, user, ct, async () =>
        {
            if (!GitOperationPreconditions.IsRevision(revision)
                || (await GetStatusAsync(expected, user, ct)).WorkspaceRevision != revision)
                return new GitOperationResult(false, "status_changed");
            ct.ThrowIfCancellationRequested();
            return await operation();
        });

    private async Task<GitOperationResult> WithWriteLockAsync(GitWorktreeTarget expected, Guid user, CancellationToken ct,
        Func<Task<GitOperationResult>> operation)
    {
        var path = expected.Root;
        var target = await ResolveWriteTargetAsync(path, user, ct);
        if (target is null) return new GitOperationResult(false, "worktree_unavailable");
        if (target.Root != expected.RootId || target.Admin != expected.AdminId || target.Common != expected.CommonId
            || target.Selected != expected.RootId) return new GitOperationResult(false, "worktree_changed");
        using var lease = await host.AcquireWriteAsync(target.Common, target.Root, target.Admin, ct);
        if (lease is null) return new GitOperationResult(false, "busy", Message: "Repository is busy, another operation is in progress.");
        if (target != await ResolveWriteTargetAsync(path, user, ct))
            return new GitOperationResult(false, "worktree_changed");
        ct.ThrowIfCancellationRequested();
        return await operation();
    }

    private async Task<CommandResult> RunGitCoreAsync(
        string gitPath,
        string workingDir,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken,
        GitCredentialRequest? credentials = null)
    {
        var operation = arguments.FirstOrDefault() ?? "unknown";
        if (!UserExecutionGitPolicy.IsAllowed(arguments))
            return new CommandResult(false, "", "git_domain_arguments_rejected");
        // Only the Helper can run Git as another account. Under the local-identity backend the
        // process already is the effective user, so the ordinary in-process path below is used
        // instead of borrowing the Helper contract — which also keeps credentialed operations
        // available to a developer working as themselves.
        if (UsesHelper)
        {
            var result = await host.ExecuteHelperAsync(workingDir, arguments, credentials, cancellationToken);
            return new CommandResult(result.Success, result.Output, result.Error, result.ExitCode);
        }
        try
        {
            logger.LogDebug("Starting git operation {GitOperation}.", operation);
            using var askPass = GitAskPassScope.Create(credentials?.Username, credentials?.Password);
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo(gitPath)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = workingDir
                }
            };
            // A remote server has no interactive terminal to hand over to the desktop client.
            // Fail promptly when no saved/supplied credential exists; when one is available,
            // Git obtains it from the temporary askpass process below.
            UserExecutionGitPolicy.ApplySafeEnvironment(process.StartInfo, arguments);
            askPass?.ApplyTo(process.StartInfo);
            foreach (var arg in arguments) process.StartInfo.ArgumentList.Add(arg);
            await host.RequireCurrentAsync(cancellationToken);
            if (!process.Start())
                return new CommandResult(false, "", "start_failed");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(30));
            // Do not cancel the pipe reads with the operation timeout: after killing a
            // timed-out process we still need its final stderr to diagnose an interactive
            // credential prompt. Never write stderr itself to logs because it can contain
            // a username or a remote URL.
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            try
            {
                await process.WaitForExitAsync(cts.Token);
                var output = await outputTask;
                var error = await errorTask;
                var success = process.ExitCode == 0;
                if (!success)
                {
                    logger.LogWarning(
                        "Git operation {GitOperation} failed with exit code {ExitCode}. InteractiveCredentialPrompt={InteractiveCredentialPrompt}",
                        operation, process.ExitCode, HasInteractiveCredentialPrompt(error));
                }
                return new CommandResult(success, output, error, process.ExitCode);
            }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
                try { await process.WaitForExitAsync(CancellationToken.None); } catch { }
                var error = await errorTask;
                _ = await outputTask;
                logger.LogWarning(
                    "Git operation {GitOperation} was canceled or timed out. InteractiveCredentialPrompt={InteractiveCredentialPrompt}",
                    operation, HasInteractiveCredentialPrompt(error));
                return new CommandResult(false, "", "timeout");
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            return new CommandResult(false, "", "git_not_found");
        }
    }

    private sealed record CommandResult(bool Success, string Output, string Error, int ExitCode = -1);
}
