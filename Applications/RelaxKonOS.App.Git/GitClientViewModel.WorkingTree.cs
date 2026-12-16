using System.Collections.ObjectModel;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.Git;

public sealed partial class GitClientViewModel
{
    [RelayCommand(CanExecute = nameof(CanCheckout))]
    private async Task CheckoutAsync(GitBranchDto branch)
    {
        if (await CaptureWorkspaceReviewAsync() is not { } review) return;
        if (SelectedRepository is not { } repository || !CanCheckout(branch)) return;
        if (!await PrepareEditorAsync() || !ReferenceEquals(repository, SelectedRepository) || !CanCheckout(branch)) return;
        IsBusy = true;
        SetStatus("git.vm.checkout_progress_format", branch.Name);
        try
        {
            var result = await RunReviewedAsync(review, revision => client.CheckoutAsync(repository.Id, new GitCheckoutRequest(branch.Name), revision));
            if (!ReferenceEquals(repository, SelectedRepository)) return;
            if (result.Success)
            {
                SetStatus("git.vm.switched_to_format", branch.Name);
                await RefreshAllAsync();
            }
            else
            {
                await NotifyAsync(FormatLabel("git.vm.checkout_failed_format", result.Message));
                if (result.Conflicts is not null && result.Conflicts.Count > 0)
                {
                    await RefreshAllAsync();
                    await PresentConflictResolutionAsync();
                }
            }
        }
        catch (Exception ex) { await NotifyAsync(FormatLabel("git.status.error_format", ex.Message)); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private Task CreateBranchAsync() => CreateBranchFromHereAsync(null);

    [RelayCommand(CanExecute = nameof(CanDeleteBranch))]
    private async Task DeleteBranchAsync(GitBranchDto branch)
    {
        if (await CaptureWorkspaceReviewAsync() is not { } review) return;
        if (SelectedRepository is not { } repository || !CanDeleteBranch(branch) || ShowConfirmAsync is null) return;
        if (!await ShowConfirmAsync(FormatLabel("git.vm.delete_confirm_format", branch.Name)) ||
            !ReferenceEquals(repository, SelectedRepository) || !CanDeleteBranch(branch)) return;
        IsBusy = true;
        try
        {
            var result = await RunReviewedAsync(review, revision => client.DeleteBranchAsync(repository.Id, branch.Name, revision));
            if (!ReferenceEquals(repository, SelectedRepository)) return;
            if (result.Success)
                SetStatus("git.vm.branch_deleted_format", branch.Name);
            else
                await NotifyAsync(FormatLabel("git.vm.failed_format", result.Message));
            await RefreshAllAsync();
        }
        catch (Exception ex) { await NotifyAsync(FormatLabel("git.status.error_format", ex.Message)); }
        finally { IsBusy = false; }
    }

    private readonly Dictionary<string, string> _commitDrafts = new(StringComparer.Ordinal);
    private int _commitProjectVersion;

    partial void OnSelectedRepositoryChanging(GitProjectItem? oldValue, GitProjectItem? newValue)
    {
        _commitProjectVersion++;
        ChangesReadError = null;
        if (oldValue is not null)
        {
            if (string.IsNullOrEmpty(CommitMessage)) _commitDrafts.Remove(oldValue.Id);
            else _commitDrafts[oldValue.Id] = CommitMessage;
        }
        CommitMessage = newValue is not null && _commitDrafts.Remove(newValue.Id, out var draft) ? draft : "";
        AmendCommit = false;
    }

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(CommitCommand), nameof(CommitAndPushCommand))]
    private bool _preparingCommit;

    private bool CanSubmitCommit => CanManage && ChangesReadError is null && !PreparingCommit && SelectedCount > 0 && !string.IsNullOrWhiteSpace(CommitMessage);

    [RelayCommand(CanExecute = nameof(CanSubmitCommit))]
    private Task CommitAsync() => SubmitCommitAsync(push: false);

    [RelayCommand(CanExecute = nameof(CanSubmitCommit))]
    private Task CommitAndPushAsync() => SubmitCommitAsync(push: true);

    private async Task SubmitCommitAsync(bool push)
    {
        if (!CanSubmitCommit || SelectedRepository is not { } repository) return;
        var version = _commitProjectVersion;
        var branch = Status?.Branch;
        var paths = SelectedFilePaths;
        var expected = Status?.Review(paths);
        if (expected == null) { await NotifyAsync(localize("git.vm.no_revision")); return; }
        var request = new GitCommitRequest(expected, CommitMessage, paths, AmendCommit);
        bool Current() => version == _commitProjectVersion && branch == Status?.Branch;
        PreparingCommit = true;
        var writing = false;
        try
        {
            if (request.Amend && (ShowConfirmAsync is null ||
                !await ShowConfirmAsync(localize("git.dialog.commit.confirm_amend")))) return;
            if (!Current() || !CanManage || !await PrepareEditorAsync() || !Current() || !CanManage) return;
            if (ChangesReadError is not null || request.Message != CommitMessage || request.Amend != AmendCommit ||
                !request.Paths.ToHashSet(StringComparer.Ordinal).SetEquals(SelectedFilePaths)) return;

            writing = true;
            IsBusy = true;
            var result = await client.CommitAsync(repository.Id, request);
            if (!Current()) return;
            if (!result.Success)
            {
                if (result.Operation == "status_changed")
                {
                    await NotifyAsync(localize("git.vm.status_changed"));
                    await RefreshAllAsync();
                }
                else await NotifyAsync(FormatLabel("git.status.commit_failed_format", result.Message));
                return;
            }
            if (CommitMessage == request.Message) CommitMessage = string.Empty;
            AmendCommit = false;
            ClearSelection();
            await RefreshAllAsync();
            if (!Current()) return;
            SetStatus("git.status.committed");
            if (push) await OpenPushPreviewAsync(branch);
        }
        catch (Exception ex)
        {
            if (Current()) await NotifyAsync(FormatLabel("git.status.error_format", ex.Message));
        }
        finally
        {
            if (writing) IsBusy = false;
            PreparingCommit = false;
        }
    }

    /// <summary>弹出单按钮模态消息框。优先使用注入的 <see cref="ShowMessageAsync"/>，
    /// 未注入时降级为写入 StatusText，保证逻辑链路不被打断。</summary>
    private async Task NotifyAsync(string message)
    {
        StatusText = message; // 同步写入状态栏，便于对话框关闭后用户仍能查阅
        if (ShowMessageAsync is not null)
            await ShowMessageAsync(message);
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private Task PullAsync() => PullCoreAsync(null);

    private async Task PullCoreAsync(GitBranchDto? branch)
    {
        if (SelectedRepository is not { } repository) return;
        var version = _remoteProjectVersion;
        if (Status?.WorkspaceRevision is not { } reviewed) { await NotifyAsync(localize("git.vm.no_revision")); return; }
        var current = Branches.FirstOrDefault(item => item.IsCurrent);
        var head = Status?.Branch;
        var upstream = Status?.Upstream;
        bool SameTarget() => version == _remoteProjectVersion && ReferenceEquals(SelectedRepository, repository) &&
            Status?.Branch == head && Status?.Upstream == upstream &&
            Branches.FirstOrDefault(item => item.IsCurrent) == current &&
            (branch is null || Branches.Contains(branch));
        if (!CanManage || !SameTarget()) return;
        var slash = branch?.Name.IndexOf('/') ?? -1;
        if (branch is { IsRemote: true } && (slash <= 0 || slash == branch.Name.Length - 1))
        {
            await NotifyAsync(localize("git.vm.invalid_remote_branch"));
            return;
        }
        GitPullRequest? request = ShowPullDialogAsync is null ? new(reviewed) : await ShowPullDialogAsync(branch);
        if (request is null || !CanManage || !SameTarget()) return;
        if (branch is { IsRemote: true })
            request = request with { Remote = branch.Name[..slash], Refspec = branch.Name[(slash + 1)..] };
        else if (branch is not null)
            request = request with { Branch = branch.Name, Strategy = branch.IsCurrent ? request.Strategy : "ff-only" };
        if (branch is not { IsRemote: false, IsCurrent: false } && !await PrepareEditorAsync()) return;
        if (!CanManage || !SameTarget()) return;
        IsBusy = true;
        SetStatus("git.vm.pull_progress");
        try
        {
            var result = await PullWithCredentialsAsync(request with { ExpectedRevision = reviewed }, stillCurrent: SameTarget);
            if (!SameTarget()) return;
            if (result.Conflicts is { Count: > 0 })
            {
                await RefreshAllAsync();
                SetStatus("git.vm.merge_conflicts_format", result.Conflicts.Count);
                await PresentConflictResolutionAsync();
            }
            else if (result.RequiresCredentials)
                await NotifyAsync(localize("git.vm.credentials_required"));
            else if (result.Success)
            {
                await RefreshAllAsync();
                SetStatus("git.vm.pulled");
            }
            else
                await NotifyAsync(FormatLabel("git.vm.pull_failed_format", result.Message));
        }
        catch (Exception ex) { await NotifyAsync(FormatLabel("git.status.error_format", ex.Message)); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task PushAsync()
    {
        if (SelectedRepository is null) return;
        IsBusy = true;
        try
        {
            await OpenPushPreviewAsync();
        }
        catch (Exception ex) { await NotifyAsync(FormatLabel("git.status.error_format", ex.Message)); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task FetchAsync()
    {
        if (SelectedRepository is null) return;
        IsBusy = true;
        try
        {
            var version = _remoteProjectVersion;
            var snapshot = await client.ListRemotesAsync(SelectedRepository.Id);
            if (version != _remoteProjectVersion) return;
            var remotes = snapshot.Items;
            if (remotes.Count == 0)
            {
                await NotifyAsync(localize("git.remotes.empty"));
                return;
            }
            var succeeded = true;
            foreach (var remote in remotes)
            {
                if (version != _remoteProjectVersion) return;
                var result = await FetchWithCredentialsAsync(new GitFetchRequest(snapshot.ConfigVersion, remote.Name));
                if (version != _remoteProjectVersion) return;
                if (result.Success) continue;
                succeeded = false;
                await NotifyAsync(FormatLabel("git.vm.failed_format", result.Message));
                break;
            }
            if (succeeded) SetStatus("git.vm.fetched");
            await RefreshAllAsync();
        }
        catch (Exception ex) { await NotifyAsync(FormatLabel("git.status.error_format", ex.Message)); }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task ViewDiffAsync(GitFileChangeDto file)
        => await ShowWorkingTreeFileDiffAsync(file, null);

    /// <summary>Loads a worktree/index diff and opens it relative to the supplied modal owner.</summary>
    public async Task ShowWorkingTreeFileDiffAsync(GitFileChangeDto file, ManagedWindow? owner)
    {
        if (SelectedRepository is null || file is null) return;
        if (owner is null && OpenEditorDiffAsync is not null)
        {
            await OpenEditorDiffAsync(file, null);
            return;
        }
        try
        {
            FileDiff = await client.GetDiffAsync(SelectedRepository.Id, file.Path, file.Staged);
            if (ShowFileDiffAsync is not null)
                await ShowFileDiffAsync(owner, FileDiff);
        }
        catch (Exception ex) { await NotifyAsync(FormatLabel("git.vm.diff_failed_format", ex.Message)); }
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task RevertAsync(GitCommitDto commit)
    {
        if (await CaptureWorkspaceReviewAsync() is not { } review) return;
        if (SelectedRepository is not { } repo || commit is null || ShowConfirmAsync is null) return;
        bool Current() => ReferenceEquals(SelectedRepository, repo) && Commits.Any(item => item.Sha == commit.Sha);
        if (!Current() || IsBusy || !await ShowConfirmAsync(FormatLabel("git.vm.revert_confirm_format", commit.ShortSha, commit.Subject))) return;
        if (!Current() || IsBusy || !await PrepareEditorAsync() || !Current() || IsBusy) return;
        IsBusy = true;
        try
        {
            var result = await RunReviewedAsync(review, revision => client.RevertAsync(repo.Id, new GitRevertRequest(commit.Sha), revision));
            if (!ReferenceEquals(SelectedRepository, repo)) return;
            await RefreshAllAsync();
            if (!ReferenceEquals(SelectedRepository, repo)) return;
            if (result.Conflicts is { Count: > 0 }) await PresentConflictResolutionAsync();
            else if (result.Success) SetStatus("git.vm.reverted");
            else await NotifyAsync(FormatLabel("git.vm.revert_failed_format", result.Message));
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(SelectedRepository, repo)) await NotifyAsync(FormatLabel("git.status.error_format", ex.Message));
        }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task StageFileAsync(GitFileChangeDto file)
    {
        if (SelectedRepository is not { } repository || file is null) return;
        var expected = Status?.Review([file.Path]);
        if (expected == null) { await NotifyAsync(localize("git.vm.no_revision")); return; }
        if (!await PrepareEditorAsync() || SelectedRepository != repository) return;
        IsBusy = true;
        try
        {
            var result = await client.StageAsync(repository.Id, new GitStageRequest(expected, [file.Path]));
            if (result.Success)
                SetStatus("git.vm.staged_format", file.Path);
            else if (result.Operation == "status_changed")
                await NotifyAsync(localize("git.vm.status_changed"));
            else
                await NotifyAsync(FormatLabel("git.vm.stage_failed_format", result.Message));
            await RefreshAllAsync();
        }
        catch (Exception ex) { await NotifyAsync(FormatLabel("git.vm.stage_failed_format", ex.Message)); }
        finally { IsBusy = false; }
    }

    // ── 工作区变更选择管理 ──

    /// <summary>Checks if a file path is selected for commit.</summary>
    public bool IsFileSelected(string path) => Changes.Any(c => c.Path == path && c.IsSelected);

    /// <summary>Toggles file selection for commit.</summary>
    public void ToggleFileSelection(GitFileChangeItem item)
    {
        item.IsSelected = !item.IsSelected;
        NotifySelectedCountChanged();
        OnPropertyChanged(nameof(SelectedFilePaths));
    }

    /// <summary>Sets file selection state.</summary>
    public void SetFileSelection(GitFileChangeItem item, bool isSelected)
    {
        item.IsSelected = isSelected;
        NotifySelectedCountChanged();
        OnPropertyChanged(nameof(SelectedFilePaths));
    }

    /// <summary>Selects all files in the Changes list.</summary>
    [RelayCommand]
    private void SelectAllChanges()
    {
        foreach (var c in Changes) c.IsSelected = true;
        NotifySelectedCountChanged();
        OnPropertyChanged(nameof(SelectedFilePaths));
    }

    /// <summary>Clears all selected files.</summary>
    [RelayCommand]
    private void ClearSelection()
    {
        foreach (var c in Changes) c.IsSelected = false;
        NotifySelectedCountChanged();
        OnPropertyChanged(nameof(SelectedFilePaths));
    }

    /// <summary>Refreshes changes list (re-processes .gitignore rules by re-fetching status).</summary>
    [RelayCommand(CanExecute = nameof(CanManage))]
    private Task RefreshChangesAsync() => RefreshStatusAsync(report: true);

    /// <summary>Rebuilds the Changes list from UnstagedFiles + UntrackedFiles, preserving selection state.</summary>
    private void RebuildChangesList()
    {
        // Save currently selected paths before rebuilding
        var selectedPaths = new HashSet<string>(Changes.Where(c => c.IsSelected).Select(c => c.Path));

        // Unsubscribe old items
        foreach (var item in Changes)
            item.SelectionChanged -= OnItemSelectionChanged;

        Changes.Clear();
        TrackedChanges.Clear();
        UntrackedChanges.Clear();

        // Add unstaged files (tracked files with modifications)
        foreach (var f in UnstagedFiles.Concat(StagedFiles.Where(staged => !UnstagedFiles.Any(item => item.Path == staged.Path))))
        {
            var item = new GitFileChangeItem(f, selectedPaths.Contains(f.Path));
            item.SelectionChanged += OnItemSelectionChanged;
            Changes.Add(item);
            TrackedChanges.Add(item);
        }

        // Add untracked files (new files not yet in version control)
        foreach (var f in UntrackedFiles)
        {
            if (!Changes.Any(c => c.Path == f.Path))
            {
                var item = new GitFileChangeItem(f, selectedPaths.Contains(f.Path));
                item.SelectionChanged += OnItemSelectionChanged;
                Changes.Add(item);
                UntrackedChanges.Add(item);
            }
        }

        RebuildEditorGroups();
        NotifySelectedCountChanged();
        OnPropertyChanged(nameof(SelectedFilePaths));
    }

    private void RebuildEditorGroups()
    {
        void Replace(ObservableCollection<GitEditorChangeItem> target, IEnumerable<GitFileChangeDto> files)
        {
            target.Clear();
            foreach (var file in files) target.Add(new GitEditorChangeItem(file, Changes.FirstOrDefault(item => item.Path == file.Path)));
        }
        Replace(EditorStagedFiles, StagedFiles);
        Replace(EditorUnstagedFiles, UnstagedFiles);
        Replace(EditorUntrackedFiles, UntrackedFiles);
        Replace(EditorConflictFiles, ConflictFiles);
        OnPropertyChanged(nameof(HasEditorChanges));
        OnPropertyChanged(nameof(ShowCleanWorkingTree));
    }

    private void OnItemSelectionChanged(object? sender, EventArgs e)
    {
        NotifySelectedCountChanged();
        OnPropertyChanged(nameof(SelectedFilePaths));
    }

    [RelayCommand]
    private void NavigateTo(GitClientPage page)
    {
        ActivePage = page;
        if (page == GitClientPage.Remotes)
            _ = RefreshRemotesAsync();
    }

}
