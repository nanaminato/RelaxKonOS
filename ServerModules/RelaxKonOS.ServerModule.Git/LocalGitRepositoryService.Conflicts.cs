using RelaxKonOS.ServerModule.Git.Contracts;
using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Protocol.UserExecution;

namespace RelaxKonOS.ServerModule.Git;

public sealed partial class LocalGitRepositoryService
{
    public async Task<GitConflictStateDto> GetConflictStateAsync(GitWorktreeTarget target, Guid userId, CancellationToken cancellationToken = default)
    {
        var repo = RequireTarget(target, userId, cancellationToken);
        var git = ResolveGitPathOrThrow();
        return new GitConflictStateDto(await ConflictOperationNameAsync(git, repo.Root, cancellationToken),
            await TryGetConflictPathsAsync(git, repo.Root, cancellationToken) ?? []);
    }

    private async Task<string?> ConflictOperationNameAsync(string git, string root, CancellationToken ct)
    {
        foreach (var (marker, operation) in new[] { ("rebase-merge", "rebase"), ("rebase-apply", "rebase"),
                     ("MERGE_HEAD", "merge"), ("CHERRY_PICK_HEAD", "cherry-pick"), ("REVERT_HEAD", "revert") })
        {
            var result = await RunGitAsync(git, root, ["rev-parse", "--git-path", marker], ct);
            if (!result.Success) throw new InvalidOperationException(result.Error);
            var path = Path.GetFullPath(result.Output.Trim(), root);
            if (await ConflictFileCallAsync<FileSystemEntryDto?>(UserExecutionOperationKind.FileGetInfo, path, null, null, null, ct) is not null) return operation;
        }
        return null;
    }

    private string ConflictTarget(string root, string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) || !IsPathSafe(root, path) ||
            path.Split('/', '\\').Any(p => p is ".git" or ".."))
            throw new ArgumentException("Invalid conflict path.");
        var target = Path.GetFullPath(path, root);
        return target;
    }

    public async Task<GitConflictFileDto> GetConflictAsync(GitWorktreeTarget target, Guid userId, string path, CancellationToken cancellationToken = default)
    {
        var repo = RequireTarget(target, userId, cancellationToken);
        return await ReadConflictAsync(ResolveGitPathOrThrow(), repo.Root, path, cancellationToken);
    }

    private async Task<GitConflictFileDto> ReadConflictAsync(string git, string root, string path, CancellationToken ct)
    {
        var target = ConflictTarget(root, path);
        var entries = await RunGitAsync(git, root, ["--literal-pathspecs", "ls-files", "-u", "-z", "--", path], ct);
        if (!entries.Success) throw new InvalidOperationException(entries.Error);
        if (entries.Output.Length == 0) throw new InvalidOperationException("This file is no longer conflicted. Refresh the repository.");
        var versions = new string?[4];
        bool editable = true;
        foreach (var entry in entries.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = entry[..entry.IndexOf('\t')].Split(' ');
            if (fields[0] is not ("100644" or "100755")) throw new InvalidOperationException("Resolve symbolic links and submodules with an external Git tool.");
            var size = await RunGitAsync(git, root, ["cat-file", "-s", fields[1]], ct);
            if (!size.Success || !long.TryParse(size.Output.Trim(), out var length)) throw new InvalidOperationException("Cannot read conflict object.");
            if (length > MaxDiffPatchSize) { editable = false; continue; }
            var blob = await RunGitAsync(git, root, ["cat-file", "blob", fields[1]], ct);
            if (!blob.Success) throw new InvalidOperationException(blob.Error);
            if (blob.Output.Contains('\0') || blob.Output.Contains('\uFFFD')) editable = false;
            else versions[int.Parse(fields[2])] = blob.Output;
        }
        var snapshot = await ConflictFileCallAsync<GitConflictSnapshot>(UserExecutionOperationKind.GitConflictSnapshot,
            root, path, null, null, ct);
        var working = snapshot.Content;
        var workHash = snapshot.Hash;
        editable &= snapshot.CanEdit;
        var head = await RunGitAsync(git, root, ["rev-parse", "HEAD"], ct);
        if (!head.Success) throw new InvalidOperationException("Cannot read conflict HEAD.");
        var revision = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(entries.Output + workHash + head.Output)));
        return new GitConflictFileDto(path, revision, editable ? versions[1] : null, editable ? versions[2] : null,
            editable ? versions[3] : null, editable ? working : null, editable);
    }

    public async Task<GitOperationResult> ResolveConflictsAsync(GitWorktreeTarget target, Guid userId, GitResolveRequest request, CancellationToken cancellationToken = default)
    {
        var repo = RequireTarget(target, userId, cancellationToken);
        var git = ResolveGitPathOrThrow();
        return await WithWriteLockAsync(repo, userId, cancellationToken, async () =>
        {
            try
            {
                if (request.Choice is not ("ours" or "theirs" or "edited" or "delete"))
                    return new GitOperationResult(false, "resolve", Message: "Unknown resolution choice.");
                var current = await ReadConflictAsync(git, repo.Root, request.Path, cancellationToken);
                if (current.Revision != request.Revision) return new GitOperationResult(false, "resolve", Message: "File changed. Reload before resolving.");
                var target = ConflictTarget(repo.Root, request.Path);
                switch (request.Choice)
                {
                    case "edited":
                    {
                        if (!current.CanEdit || request.Content is null || Encoding.UTF8.GetByteCount(request.Content) > MaxDiffPatchSize)
                            return new GitOperationResult(false, "resolve", Message: "Only UTF-8 text up to 200 KiB can be edited.");
                        if (request.Content.Split('\n').Any(line => line.StartsWith("<<<<<<<") || line.StartsWith("=======") || line.StartsWith(">>>>>>>") || line.StartsWith("|||||||")))
                            return new GitOperationResult(false, "resolve", Message: "Remove conflict markers before saving.");
                        var snapshot = await ConflictFileCallAsync<GitConflictSnapshot>(UserExecutionOperationKind.GitConflictSnapshot,
                            repo.Root, request.Path, null, null, cancellationToken);
                        // Recheck the revision before an ordinary-identity, conditional file write.
                        if ((await ReadConflictAsync(git, repo.Root, request.Path, cancellationToken)).Revision != current.Revision)
                            return new GitOperationResult(false, "resolve", Message: "File changed. Reload before resolving.");
                        var bytes = new UTF8Encoding(false, true).GetBytes(request.Content);
                        if (!await ConflictFileCallAsync<bool>(UserExecutionOperationKind.GitConflictWrite, repo.Root, request.Path,
                                Convert.ToBase64String(bytes), snapshot.Hash, cancellationToken))
                            return new GitOperationResult(false, "resolve", Message: "File changed. Reload before resolving.");
                        break;
                    }
                    case "delete":
                    {
                        var delete = await RunGitAsync(git, repo.Root, ["--literal-pathspecs", "rm", "-f", "--", request.Path], cancellationToken);
                        return new GitOperationResult(delete.Success, "resolve", Message: delete.Success ? null : delete.Error);
                    }
                    default:
                    {
                        var stage = request.Choice == "ours" ? "2" : "3";
                        var exists = await RunGitAsync(git, repo.Root, ["cat-file", "-e", $":{stage}:{request.Path}"], cancellationToken);
                        if (!exists.Success) return new GitOperationResult(false, "resolve", Message: "This side deleted the file. Choose Delete explicitly.");
                        var checkout = await RunGitAsync(git, repo.Root, ["--literal-pathspecs", "checkout", "--" + request.Choice, "--", request.Path], cancellationToken);
                        if (!checkout.Success) return new GitOperationResult(false, "resolve", Message: checkout.Error);
                        break;
                    }
                }
                var add = await RunGitAsync(git, repo.Root, ["--literal-pathspecs", "add", "-A", "--", request.Path], cancellationToken);
                return new GitOperationResult(add.Success, "resolve", Message: add.Success ? null : add.Error);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException)
            { return new GitOperationResult(false, "resolve", Message: ex.Message); }
        });
    }

    public async Task<GitOperationResult> ConflictOperationAsync(GitWorktreeTarget target, Guid userId, GitConflictOperationRequest request, CancellationToken cancellationToken = default)
    {
        var repo = RequireTarget(target, userId, cancellationToken);
        var git = ResolveGitPathOrThrow();
        return await WithWriteLockAsync(repo, userId, cancellationToken, async () =>
        {
            var operation = await ConflictOperationNameAsync(git, repo.Root, cancellationToken);
            if (operation is null || operation != request.Operation || request.Action is not ("continue" or "abort"))
                return new GitOperationResult(false, "resolve", Message: "Operation changed. Refresh the repository.");
            var conflicts = await TryGetConflictPathsAsync(git, repo.Root, cancellationToken);
            if (request.Action == "continue" && conflicts is not null)
                return new GitOperationResult(false, operation, conflicts, "Resolve every conflict before continuing.");
            var result = await RunGitAsync(git, repo.Root, [operation, "--" + request.Action], cancellationToken);
            return new GitOperationResult(result.Success, operation, await TryGetConflictPathsAsync(git, repo.Root, cancellationToken), result.Success ? null : result.Error);
        });
    }
    private async Task<T> ConflictFileCallAsync<T>(UserExecutionOperationKind operation, string root, string? relative,
        string? content, string? expectedHash, CancellationToken ct)
    {
        object? value = operation switch
        {
            UserExecutionOperationKind.FileGetInfo => await host.GetInfoAsync(root, ct),
            UserExecutionOperationKind.GitConflictSnapshot => await host.ReadConflictAsync(root, relative!, ct),
            UserExecutionOperationKind.GitConflictWrite => await host.WriteConflictAsync(root, relative!, content!, expectedHash!, ct),
            _ => throw new ArgumentException("Invalid conflict I/O operation."),
        };
        return (T)value!;
    }
}
