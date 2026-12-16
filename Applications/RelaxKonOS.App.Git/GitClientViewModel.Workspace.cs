using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Git;

namespace RelaxKonOS.App.Git;

public sealed record GitInputField(string LabelKey, string Value = "", bool Required = true);

public sealed partial class GitClientViewModel
{
    public ObservableCollection<GitTagDto> Tags { get; } = [];
    public ObservableCollection<GitStashDto> Stashes { get; } = [];
    public ObservableCollection<GitWorktreeDto> Worktrees { get; } = [];
    public Func<Task<(string Reference, bool KeepIndex)?>>? ShowResetDialogAsync { get; set; }
    public Func<string, IReadOnlyList<GitInputField>, Task<string[]?>>? ShowWorkspaceInputAsync { get; set; }
    public Func<Uri, Task>? RequestOpenHostingUriAsync { get; set; }
    public Func<string, Task>? CreatePlainProjectAsync { get; set; }
    public Func<string, Task>? OpenPatchAsync { get; set; }

    partial void OnSelectedRepositoryChanged(GitProjectItem? value)
    {
        Interlocked.Increment(ref _graphRequestVersion);
        GraphCommits.Clear(); Tags.Clear(); Stashes.Clear(); Worktrees.Clear(); SelectedBranch = null;
        Status = null; Branches.Clear(); ResetRemotes();
        ResetPushPreview();
        SelectedCommit = null; Commits.Clear(); CommitChangedFiles.Clear();
        StagedFiles.Clear(); UnstagedFiles.Clear(); UntrackedFiles.Clear(); ConflictFiles.Clear();
        SelectedConflictPath = null;
        HasConflicts = false; ConflictOperation = null; ConflictPaths.Clear();
        RebuildChangesList();
        Interlocked.Increment(ref _logFilterRequestVersion);
        _logFilterTimer?.Stop();
        _updatingLogFilterOptions = true;
        try
        {
            LogPathFilter = ""; CommitSearchText = "";
            SelectedLogBranch = null; SelectedLogAuthor = null; SelectedLogDate = LogDateOptions.FirstOrDefault();
        }
        finally { _updatingLogFilterOptions = false; }
    }

    private Task<string[]?> InputAsync(string key, params GitInputField[] fields)
        => ShowWorkspaceInputAsync?.Invoke(key, fields) ?? Task.FromResult<string[]?>(null);

    public async Task RefreshWorkspaceReferencesAsync()
    {
        if (SelectedRepository is not { } repo) return;
        try
        {
            var tags = client.ListTagsAsync(repo.Id);
            var stashes = client.ListStashesAsync(repo.Id);
            var trees = client.ListWorktreesAsync(repo.Id);
            await Task.WhenAll(tags, stashes, trees);
            if (SelectedRepository?.Id != repo.Id) return;
            Tags.Clear(); foreach (var tag in await tags) Tags.Add(tag);
            Stashes.Clear(); foreach (var stash in await stashes) Stashes.Add(stash);
            Worktrees.Clear(); foreach (var tree in await trees) Worktrees.Add(tree);
        }
        catch (Exception ex) { await NotifyAsync(FormatLabel("git.status.error_format", ex.Message)); }
    }

    public async Task RefreshBranchReferencesAsync()
    {
        if (SelectedRepository is not { } repo) return;
        try
        {
            var branches = client.ListBranchesAsync(repo.Id);
            var tags = client.ListTagsAsync(repo.Id);
            await Task.WhenAll(branches, tags);
            if (!ReferenceEquals(SelectedRepository, repo)) return;
            ReplaceBranches(await branches);
            Tags.Clear(); foreach (var tag in await tags) Tags.Add(tag);
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(SelectedRepository, repo))
                await NotifyAsync(FormatLabel("git.status.error_format", ex.Message));
        }
    }

    private sealed record WorkspaceReview(int Project, string Revision);

    private async Task<WorkspaceReview?> CaptureWorkspaceReviewAsync()
    {
        if (SelectedRepository != null && Status?.WorkspaceRevision is { } revision)
            return new(_remoteProjectVersion, revision);
        await NotifyAsync(localize("git.vm.no_revision"));
        return null;
    }

    private async Task<GitOperationResult> RunReviewedAsync(WorkspaceReview review,
        Func<string, Task<GitOperationResult>> action)
    {
        if (review.Project != _remoteProjectVersion)
            return new(false, "project_changed", Message: localize("git.vm.status_changed"));
        var result = await action(review.Revision);
        if (result.Operation != "status_changed") return result;
        if (review.Project == _remoteProjectVersion) await RefreshAllAsync();
        return result with { Message = localize("git.vm.status_changed") };
    }

    private async Task ExecuteWorkspaceOperationAsync(GitProjectItem? repo, Func<string, Task<GitOperationResult>> action, bool prepare = true)
    {
        if (repo is null || SelectedRepository?.Id != repo.Id || !CanManage) return;
        if (prepare && !await PrepareEditorAsync()) return;
        if (SelectedRepository?.Id != repo.Id || !CanManage) return;
        IsBusy = true;
        try
        {
            var result = await action(repo.Id);
            if (!result.Success) await NotifyAsync(FormatLabel("git.vm.failed_format", result.Message));
            else SetStatus("git.workspace.completed");
            await RefreshAllAsync();
            await RefreshWorkspaceReferencesAsync();
            if (result.Conflicts is { Count: > 0 }) await PresentConflictResolutionAsync();
        }
        catch (Exception ex) { await NotifyAsync(FormatLabel("git.status.error_format", ex.Message)); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task CheckoutReferenceAsync()
    {
        if (await CaptureWorkspaceReviewAsync() is not { } review) return;
        var repo = SelectedRepository;
        var values = await InputAsync("git.workspace.checkout_revision", new GitInputField("git.workspace.reference", "HEAD"));
        if (values is not null) await ExecuteWorkspaceOperationAsync(repo, id => RunReviewedAsync(review, revision => client.CheckoutAsync(id, new GitCheckoutRequest(values[0]), revision)));
    }
    [RelayCommand(CanExecute = nameof(CanOpenProject))]
    private async Task OpenWorktreeAsync(GitWorktreeDto? tree)
    {
        if (tree is not null && await PrepareEditorAsync()) await ProbeAndOpenAsync(tree.Path);
    }
    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task NewTagAsync()
    {
        if (await CaptureWorkspaceReviewAsync() is not { } review) return;
        var repo = SelectedRepository;
        var values = await InputAsync("git.workspace.new_tag", new GitInputField("git.workspace.name"), new GitInputField("git.workspace.reference", "HEAD"));
        if (values is not null) await ExecuteWorkspaceOperationAsync(repo, id => RunReviewedAsync(review, revision => client.CreateTagAsync(id, new GitTagCreateRequest(values[0], values[1]), revision)), false);
    }
    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task RebaseOntoAsync()
    {
        var repo = SelectedRepository;
        var values = await InputAsync("git.workspace.rebase", new GitInputField("git.workspace.reference", SelectedBranch?.Name ?? ""));
        if (values is not null) await RebaseReferenceAsync(repo, values[0]);
    }
    private async Task RebaseReferenceAsync(GitProjectItem? repo, string reference)
    {
        if (await CaptureWorkspaceReviewAsync() is not { } review) return;
        if (ShowConfirmAsync is null || !await ShowConfirmAsync(FormatLabel("git.workspace.rebase_confirm", reference))) return;
        await ExecuteWorkspaceOperationAsync(repo, id => RunReviewedAsync(review, revision => client.RebaseAsync(id, new GitReferenceRequest(reference), revision)));
    }
    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task MergeIntoHeadAsync()
    {
        if (SelectedRepository is not { } repo || ShowMergeDialogAsync is null) return;
        var target = Branches.FirstOrDefault(item => item.IsCurrent);
        if (target is null) { await NotifyAsync(localize("git.vm.merge_no_branch")); return; }
        bool Current() => ReferenceEquals(SelectedRepository, repo) && CanManage && Branches.Contains(target);
        var suggestion = SelectedBranch is { IsCurrent: false } selected ? selected.Name : "";
        var values = await InputAsync("git.workspace.merge", new GitInputField("git.workspace.reference", suggestion));
        if (values is null || !Current()) return;
        var reference = values[0].Trim();
        var branch = Branches.FirstOrDefault(item => item.Name == reference ||
            (item.IsRemote ? "refs/remotes/" : "refs/heads/") + item.Name == reference);
        if (branch is not null)
        {
            if (branch.IsCurrent) SetStatus("git.vm.merge_same_branch");
            else await MergeBranchAsync(branch);
            return;
        }
        var tag = Tags.FirstOrDefault(item => item.Name == reference || "refs/tags/" + item.Name == reference);
        if (tag is not null)
        {
            await MergeBranchAsync(new GitBranchDto("refs/tags/" + tag.Name, tag.Sha));
            return;
        }

        // Resolve free-form revisions once so a relative expression cannot move during confirmation.
        if (reference.Length == 0 || reference.StartsWith('-') || reference.Contains("..", StringComparison.Ordinal))
        {
            await NotifyAsync(localize("git.vm.merge_unknown_revision"));
            return;
        }
        GitCommitDetailDto detail;
        try { detail = await client.GetCommitDetailAsync(repo.Id, reference); }
        catch (Exception)
        {
            if (Current()) await NotifyAsync(localize("git.vm.merge_unknown_revision"));
            return;
        }
        if (!Current()) return;
        if (detail.Sha == target.Sha) { SetStatus("git.vm.merge_same_branch"); return; }
        var revision = new GitBranchDto(detail.Sha, detail.Sha);
        await ConfirmMergeAsync(revision, Current);
    }
    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task ResetHeadAsync()
    {
        if (SelectedRepository is not { } repo || ShowResetDialogAsync is null || ShowConfirmAsync is null) return;
        if (CurrentRevision() is not { } head)
        {
            await NotifyAsync(localize("git.vm.refresh_head"));
            return;
        }
        if (await ShowResetDialogAsync() is not { } choice || !ReferenceEquals(SelectedRepository, repo) ||
            CurrentRevision() != head) return;
        await ConfirmResetAsync(choice.Reference, choice.KeepIndex ? "soft" : "mixed");
    }
    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task NewWorktreeAsync()
    {
        if (await CaptureWorkspaceReviewAsync() is not { } review) return;
        var repo = SelectedRepository;
        var values = await InputAsync("git.workspace.new_worktree", new GitInputField("git.workspace.destination"), new GitInputField("git.workspace.reference", "HEAD"), new GitInputField("git.workspace.new_branch_optional", "", false));
        if (values is not null)
            await ExecuteWorkspaceOperationAsync(repo, id => RunReviewedAsync(review, revision =>
                client.CreateWorktreeAsync(id, new GitWorktreeCreateRequest(revision, values[0], values[1],
                    string.IsNullOrWhiteSpace(values[2]) ? null : values[2]))), false);
    }
    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task RemoveWorktreeAsync(GitWorktreeDto? tree)
    {
        var repo = SelectedRepository;
        if (tree?.RemovalRevision is not { } revision || !Worktrees.Contains(tree)) return;
        var review = new WorkspaceReview(_remoteProjectVersion, revision);
        if (ShowConfirmAsync is null || !await ShowConfirmAsync(FormatLabel("git.workspace.remove_worktree_confirm", tree.Path))) return;
        if (!Worktrees.Contains(tree)) return;
        await ExecuteWorkspaceOperationAsync(repo, id => RunReviewedAsync(review, expected =>
            client.RemoveWorktreeAsync(id, new GitWorktreeRemoveRequest(expected, tree.Path))), false);
    }
    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task SaveStashAsync()
    {
        if (await CaptureWorkspaceReviewAsync() is not { } review) return;
        var repo = SelectedRepository;
        var values = await InputAsync("git.workspace.stash_save", new GitInputField("git.workspace.message", "", false));
        if (values is not null) await ExecuteWorkspaceOperationAsync(repo, id => RunReviewedAsync(review, revision => client.StashAsync(id, new GitStashRequest("save", Message: values[0]), revision)));
    }
    [RelayCommand(CanExecute = nameof(CanManage))]
    private Task ApplyStashAsync(GitStashDto? stash) => ChangeStashAsync(stash, "apply");
    [RelayCommand(CanExecute = nameof(CanManage))]
    private Task PopStashAsync(GitStashDto? stash) => ChangeStashAsync(stash, "pop");
    [RelayCommand(CanExecute = nameof(CanManage))]
    private Task DropStashAsync(GitStashDto? stash) => ChangeStashAsync(stash, "drop");
    private async Task ChangeStashAsync(GitStashDto? stash, string action)
    {
        if (await CaptureWorkspaceReviewAsync() is not { } review) return;
        var repo = SelectedRepository;
        if (stash is null) return;
        if (action == "drop" && (ShowConfirmAsync is null || !await ShowConfirmAsync(FormatLabel("git.workspace.stash_drop_confirm", stash.Message)))) return;
        await ExecuteWorkspaceOperationAsync(repo, id => RunReviewedAsync(review, revision => client.StashAsync(id, new GitStashRequest(action, stash.Sha), revision)), action != "drop");
    }
    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task ApplyPatchFileAsync()
    {
        if (await CaptureWorkspaceReviewAsync() is not { } review) return;
        var repo = SelectedRepository;
        var values = await InputAsync("git.workspace.patch_apply", new GitInputField("git.workspace.patch_server_path"));
        if (values is not null) await ExecuteWorkspaceOperationAsync(repo, id => RunReviewedAsync(review, revision => client.ApplyPatchAsync(id, new GitPatchApplyRequest(values[0]), revision)));
    }
    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task ExportWorkingPatchAsync(bool staged)
        => await ExportPatchAsync(new GitPatchRequest(Staged: staged));
    private async Task ExportPatchAsync(GitPatchRequest request)
    {
        if (SelectedRepository is not { } repo || OpenPatchAsync is null || !CanManage) return;
        if (!await PrepareEditorAsync()) return;
        IsBusy = true;
        try
        {
            var patch = await client.ExportPatchAsync(repo.Id, request);
            if (string.IsNullOrEmpty(patch.Patch)) { await NotifyAsync(localize("git.workspace.no_patch")); return; }
            await OpenPatchAsync(patch.Patch);
        }
        catch (Exception ex) { await NotifyAsync(FormatLabel("git.status.error_format", ex.Message)); }
        finally { IsBusy = false; }
    }
    [RelayCommand(CanExecute = nameof(CanOpenProject))]
    private async Task NewProjectAsync()
    {
        if (CreatePlainProjectAsync is null) return;
        var values = await InputAsync("git.workspace.new_project", new GitInputField("git.workspace.destination"));
        if (values is null || !CanOpenProject || !await PrepareEditorAsync()) return;
        IsBusy = true;
        try { await CreatePlainProjectAsync(values[0]); }
        catch (Exception ex) { await NotifyAsync(FormatLabel("git.status.error_format", ex.Message)); }
        finally { IsBusy = false; }
    }
    [RelayCommand(CanExecute = nameof(CanOpenProject))]
    private async Task CloneRepositoryAsync()
    {
        var values = await InputAsync("git.workspace.clone", new GitInputField("git.workspace.url"), new GitInputField("git.workspace.destination"));
        if (values is null || !CanOpenProject || !await PrepareEditorAsync()) return;
        IsBusy = true;
        string? destination = null;
        try
        {
            var result = await client.CloneAsync(new GitCloneRequest(values[0], values[1]));
            if (result.Result.RequiresCredentials && ShowGitCredentialsDialogAsync is not null)
            {
                var credentials = await ShowGitCredentialsDialogAsync(null, result.Result.CredentialHost);
                if (credentials is null) return;
                result = await client.CloneAsync(new GitCloneRequest(values[0], values[1], credentials));
            }
            if (!result.Result.Success || result.DestinationPath is null)
            {
                await NotifyAsync(FormatLabel("git.vm.failed_format", result.Result.Message));
                return;
            }
            destination = result.DestinationPath;
        }
        catch (Exception ex) { await NotifyAsync(FormatLabel("git.status.error_format", ex.Message)); }
        finally { IsBusy = false; }
        if (destination is not null) await ProbeAndOpenAsync(destination);
    }
}
