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
    // ── Push dialog state management ──

    /// <summary>Total commits the pending push would upload. The preview list itself is capped by the
    /// server, so the header must not report the materialized row count.</summary>
    private int _pushAheadCount;
    private int _pushPreviewVersion;
    private GitPushPreviewDto? _preview;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConfirmPush))]
    private bool _pushInProgress;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanConfirmPush))] private bool _pushPreviewFailed;

    public bool CanConfirmPush => !PushInProgress && !PushPreviewFailed && !PushIsLoading && _preview is { } preview &&
        (preview.AheadCount > 0 || !preview.RemoteBranchExists) && MatchesTarget(preview);

    private bool MatchesTarget(GitPushPreviewDto preview) => preview.LocalBranch == PushLocalBranchName &&
        preview.Remote == PushSelectedRemote && preview.RemoteBranch == PushSelectedBranch;

    private void ResetPushPreview()
    {
        _pushPreviewVersion++;
        BeginPushSelection();
        _preview = null;
        _pushAheadCount = 0;
        PushCommits.Clear();
        PushSelectedCommit = null;
        ClearPushFilePreview();
        PushPreviewFailed = false;
        PushIsLoading = false;
        PushStatusMessage = "";
        NotifyPushSummary();
    }

    private void NotifyPushSummary()
    {
        OnPropertyChanged(nameof(PushBranchLineText));
        OnPropertyChanged(nameof(PushCommitCount));
        OnPropertyChanged(nameof(PushCommitCountLabel));
        OnPropertyChanged(nameof(PushScopeLabel));
        OnPropertyChanged(nameof(PushHasCommits));
        OnPropertyChanged(nameof(CanConfirmPush));
    }

    private async Task OpenPushPreviewAsync(string? branch = null)
    {
        if (ShowPushDialogAsync is null || SelectedRepository is null) return;
        var projectVersion = _remoteProjectVersion;
        if (Status is null) await RefreshAllAsync();
        if (Status is null || projectVersion != _remoteProjectVersion) return;
        _ = PreparePushPreviewAsync(branch);
        try { await ShowPushDialogAsync(); }
        finally { ResetPushPreview(); }
    }

    /// <summary>Prepares the push dialog state by resolving the default destination from the branch's
    /// upstream (when it has one) and then loading the preview. Called before showing the push dialog.</summary>
    public async Task PreparePushPreviewAsync(string? localBranch = null)
    {
        if (SelectedRepository is null || Status is null) return;

        PushLocalBranchName = localBranch ?? Status.Branch;
        var branch = Branches.FirstOrDefault(candidate =>
            !candidate.IsRemote && string.Equals(candidate.Name, PushLocalBranchName, StringComparison.Ordinal));

        var upstream = branch?.Tracking ?? (PushLocalBranchName == Status.Branch ? Status.Upstream : null);
        if (!string.IsNullOrWhiteSpace(upstream))
        {
            var parts = upstream.Split('/');
            if (parts.Length >= 2)
            {
                PushSelectedRemote = parts[0];
                PushSelectedBranch = string.Join("/", parts.Skip(1));
            }
            else
            {
                PushSelectedRemote = "origin";
                PushSelectedBranch = upstream;
            }
        }
        else
        {
            // No upstream is not "nothing to push": the destination is simply a branch this remote
            // does not have yet, and the push creates it. Let the server decide what that transfers.
            PushSelectedRemote = Remotes.Count > 0 ? Remotes[0].Name : "origin";
            PushSelectedBranch = PushLocalBranchName;
        }

        await LoadPushPreviewAsync();
    }

    /// <summary>Loads the commits and changed files for the destination currently selected in the dialog.
    /// The count comes from the server so an unpushed branch without an upstream still previews its
    /// commits instead of reporting zero.</summary>
    public async Task LoadPushPreviewAsync()
    {
        if (SelectedRepository is not { } repo) return;
        ResetPushPreview();
        var version = _pushPreviewVersion;
        PushIsLoading = true;
        PushStatusMessage = localize("git.dialog.push.loading_commits");
        try
        {
            var preview = await client.GetPushPreviewAsync(repo.Id, PushLocalBranchName,
                PushSelectedRemote, PushSelectedBranch);
            if (version != _pushPreviewVersion) return;
            if (!MatchesTarget(preview))
            {
                PushPreviewFailed = true;
                PushStatusMessage = localize("git.dialog.push.target_changed");
                return;
            }
            _pushAheadCount = preview.AheadCount;
            foreach (var commit in preview.Commits) PushCommits.Add(commit);
            NotifyPushSummary();
            await LoadAllPushChangesAsync(BeginPushSelection());
            if (version != _pushPreviewVersion) return;
            _preview = preview;
            PushStatusMessage = !preview.RemoteBranchExists
                ? FormatLabel("git.dialog.push.new_remote_branch_format", $"{preview.Remote}/{preview.RemoteBranch}")
                : preview.AheadCount == 0 ? localize("git.dialog.push.no_commits_ahead") : "";
        }
        catch (Exception ex)
        {
            if (version != _pushPreviewVersion) return;
            PushPreviewFailed = true;
            PushStatusMessage = FormatLabel("git.vm.push_dialog_prepare_failed", ex.Message);
        }
        finally
        {
            if (version == _pushPreviewVersion) PushIsLoading = false;
        }
    }

    /// <summary>Loads changed files for a single commit to display in the push dialog.</summary>
    private async Task LoadPushCommitFilesAsync(GitCommitDto? commit, int selectionVersion)
    {
        if (commit is null || SelectedRepository is null) return;
        try
        {
            var detail = await client.GetCommitDetailAsync(SelectedRepository.Id, commit.Sha);
            if (selectionVersion != Volatile.Read(ref _pushSelectionVersion)) return;
            SetPushFilePreview(detail.ChangedFiles);
        }
        catch (Exception ex)
        {
            ReportPushFileFailure(selectionVersion, ex);
        }
    }

    /// <summary>Loads combined file changes for all ahead commits (when user clicks the branch line).</summary>
    private async Task LoadAllPushChangesAsync(int selectionVersion)
    {
        if (SelectedRepository is null || PushCommits.Count == 0) return;

        var allPaths = new HashSet<string>();
        var fileCommitReferences = new Dictionary<string, string>(StringComparer.Ordinal);
        var firstCommitFiles = new List<GitFileChangeDto>();

        foreach (var commit in PushCommits.ToArray())
        {
            var detail = await client.GetCommitDetailAsync(SelectedRepository.Id, commit.Sha);
            if (selectionVersion != _pushSelectionVersion) return;
            foreach (var f in detail.ChangedFiles)
            {
                if (allPaths.Add(f.Path))
                {
                    firstCommitFiles.Add(f);
                    // In aggregate mode, show the first listed (most recent) commit
                    // which changed the file instead of comparing an already-committed
                    // change to the current worktree.
                    fileCommitReferences[f.Path] = commit.Sha;
                }
            }
        }

        if (selectionVersion != Volatile.Read(ref _pushSelectionVersion)) return;
        SetPushFilePreview(firstCommitFiles, fileCommitReferences);
    }

    /// <summary>Called when user selects a commit in the push dialog's left panel.</summary>
    [RelayCommand]
    private async Task SelectPushCommitAsync(GitCommitDto? commit)
    {
        if (commit is null) return;
        PushSelectedCommit = commit;
        var selectionVersion = BeginPushSelection();
        ClearPushFilePreview();
        await LoadPushCommitFilesAsync(commit, selectionVersion);
    }

    /// <summary>Called when user clicks the branch line to view all changes combined.</summary>
    [RelayCommand]
    private async Task SelectAllPushCommitsAsync()
    {
        PushSelectedCommit = null;
        var selectionVersion = BeginPushSelection();
        ClearPushFilePreview();
        try { await LoadAllPushChangesAsync(selectionVersion); }
        catch (Exception ex) { ReportPushFileFailure(selectionVersion, ex); }
    }

    private void ReportPushFileFailure(int selectionVersion, Exception ex)
    {
        if (selectionVersion != _pushSelectionVersion) return;
        PushPreviewFailed = true;
        PushStatusMessage = FormatLabel("git.vm.push_dialog_prepare_failed", ex.Message);
    }

    partial void OnPushSelectedCommitChanged(GitCommitDto? value)
    {
        OnPropertyChanged(nameof(PushHasSelectedCommit));
        OnPropertyChanged(nameof(PushAllCommitsActive));
    }

    private int BeginPushSelection() => Interlocked.Increment(ref _pushSelectionVersion);

    private void ClearPushFilePreview()
    {
        PushChangedFiles.Clear();
        PushFileTree.Clear();
        OnPropertyChanged(nameof(PushFileCount));
        OnPropertyChanged(nameof(PushFileCountLabel));
    }

    private void SetPushFilePreview(IEnumerable<GitFileChangeDto> files, IReadOnlyDictionary<string, string>? fileCommitReferences = null)
    {
        PushChangedFiles.Clear();
        foreach (var file in files) PushChangedFiles.Add(file);

        PushFileTree.Clear();
        foreach (var file in PushChangedFiles)
        {
            var parts = file.Path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) continue;

            var current = PushFileTree;
            for (var index = 0; index < parts.Length; index++)
            {
                var isFile = index == parts.Length - 1;
                var node = current.FirstOrDefault(candidate =>
                    candidate.Name == parts[index] && candidate.IsFile == isFile);
                if (node is null)
                {
                    node = new PushFileTreeNode(parts[index], isFile, isFile ? file.Status : null, isFile ? file : null,
                        isFile && fileCommitReferences?.TryGetValue(file.Path, out var commitSha) == true ? commitSha : null);
                    current.Add(node);
                }
                current = node.Children;
            }
        }

        SortPushFileTree(PushFileTree);
        OnPropertyChanged(nameof(PushFileCount));
        OnPropertyChanged(nameof(PushFileCountLabel));
    }

    private static void SortPushFileTree(ObservableCollection<PushFileTreeNode> nodes)
    {
        var ordered = nodes.OrderBy(node => node.IsFile).ThenBy(node => node.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        nodes.Clear();
        foreach (var node in ordered)
        {
            SortPushFileTree(node.Children);
            nodes.Add(node);
        }
    }

    /// <summary>Opens the remote/branch picker dialog for the push target.</summary>
    [RelayCommand]
    private async Task SelectPushRemoteBranch(ManagedWindow? owner)
    {
        if (ShowRemoteBranchPickerDialogAsync is null || SelectedRepository is null) return;
        var version = _pushPreviewVersion;
        var result = await ShowRemoteBranchPickerDialogAsync(owner, PushSelectedRemote, PushSelectedBranch);
        if (version == _pushPreviewVersion && result.HasValue &&
            (result.Value.Remote != PushSelectedRemote || result.Value.Branch != PushSelectedBranch))
        {
            PushSelectedRemote = result.Value.Remote;
            PushSelectedBranch = result.Value.Branch;
            OnPropertyChanged(nameof(PushBranchLineText));
            // A different destination has a different ahead set: a branch the remote does not have
            // yet transfers commits that the previous destination already contained.
            await LoadPushPreviewAsync();
        }
    }

    /// <summary>Commits with the intention of pushing afterwards.
    /// Same as CommitAsync but auto-opens the push dialog on success.</summary>
    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task CommitAndPushAsync()
    {
        if (SelectedRepository is null) return;
        if (SelectedCount == 0)
        {
            await NotifyAsync(localize("git.status.no_files_selected"));
            return;
        }
        if (string.IsNullOrWhiteSpace(CommitMessage))
        {
            await NotifyAsync(localize("git.status.commit_message_required"));
            return;
        }

        if (!await PrepareEditorAsync()) return;

        IsBusy = true;
        try
        {
            var request = new GitCommitRequest(CommitMessage, SelectedFilePaths.ToArray(), false);
            var result = await client.CommitAsync(SelectedRepository.Id, request);
            if (result.Success)
            {
                SetStatus("git.status.committed");
                CommitMessage = string.Empty;
                await RefreshAllAsync();

                await OpenPushPreviewAsync();
            }
            else
            {
                await NotifyAsync(FormatLabel("git.status.commit_failed_format", result.Message));
                await RefreshAllAsync();
            }
        }
        catch (Exception ex) { await NotifyAsync(FormatLabel("git.status.error_format", ex.Message)); }
        finally { IsBusy = false; }
    }

    /// <summary>Shows the push dialog for preview/confirmation after a regular commit.
    /// Called from CommitAsync after successful commit.</summary>
    public Task ShowPushDialogAfterCommitAsync() => OpenPushPreviewAsync();

    /// <summary>Executes the push from the preview dialog. If Git reports missing HTTPS credentials,
    /// prompts within that dialog and retries once with the supplied credentials.</summary>
    public async Task<bool> ExecutePushFromDialogAsync(ManagedWindow? owner)
    {
        if (!CanConfirmPush || SelectedRepository is not { } repo) return false;
        var version = _pushPreviewVersion;
        PushInProgress = true;
        SetStatus("git.vm.push_progress");
        PushStatusMessage = localize("git.dialog.push.pushing");
        try
        {
            var pushRequest = new GitPushRequest(
                SaveCredentials: false,
                LocalBranch: PushLocalBranchName,
                Remote: PushSelectedRemote,
                RemoteBranch: PushSelectedBranch);
            var result = await client.PushAsync(repo.Id, pushRequest);
            if (version != _pushPreviewVersion) return false;
            if (result.RequiresCredentials)
            {
                if (ShowGitCredentialsDialogAsync is null)
                {
                    PushStatusMessage = localize("git.dialog.credentials.failed");
                    return false;
                }
                var credentials = await ShowGitCredentialsDialogAsync(owner, result.CredentialHost);
                if (version != _pushPreviewVersion) return false;
                if (credentials is null)
                {
                    PushStatusMessage = localize("git.dialog.credentials.canceled");
                    return false;
                }
                result = await client.PushAsync(repo.Id, pushRequest with
                {
                    Credentials = credentials,
                    SaveCredentials = credentials.SaveCredentials,
                });
            }

            if (version != _pushPreviewVersion) return false;
            if (result.Success)
            {
                _preview = null;
                SetStatus("git.vm.pushed");
                PushStatusMessage = localize("git.vm.pushed");
                await RefreshAllAsync();
                return true;
            }

            if (IsNonFastForwardPushRejection(result) &&
                string.Equals(PushLocalBranchName, Status?.Branch, StringComparison.Ordinal))
            {
                var integration = ShowPushRejectedDialogAsync is null
                    ? null
                    : await ShowPushRejectedDialogAsync(owner);
                if (integration is not null)
                {
                    if (version != _pushPreviewVersion || !await PrepareEditorAsync() || version != _pushPreviewVersion) return false;
                    PushStatusMessage = localize("git.dialog.push_rejected.updating");
                    var pull = await PullWithCredentialsAsync(integration with
                    {
                        Remote = pushRequest.Remote,
                        Refspec = pushRequest.RemoteBranch,
                    }, owner);
                    if (version != _pushPreviewVersion) return false;
                    await RefreshAllAsync();
                    if (version != _pushPreviewVersion) return false;
                    if (pull.Conflicts is { Count: > 0 })
                    {
                        _preview = null;
                        PushPreviewFailed = true;
                        PushStatusMessage = localize("git.dialog.push_rejected.resolve_conflicts");
                        await PresentConflictResolutionAsync(owner);
                    }
                    else if (pull.Success)
                    {
                        await LoadPushPreviewAsync();
                        if (_preview is { AheadCount: > 0 })
                            PushStatusMessage = localize("git.dialog.push_rejected.ready_to_retry");
                    }
                    else
                    {
                        PushStatusMessage = FormatLabel("git.vm.pull_failed_format", pull.Message);
                    }
                    return false;
                }
            }

            PushStatusMessage = result.RequiresCredentials
                ? localize("git.dialog.credentials.failed")
                : FormatLabel("git.vm.push_failed_format", result.Message);
            return false;
        }
        catch (Exception ex)
        {
            if (version == _pushPreviewVersion) PushStatusMessage = FormatLabel("git.status.error_format", ex.Message);
            return false;
        }
        finally { PushInProgress = false; }
    }

    private static bool IsNonFastForwardPushRejection(GitOperationResult result)
    {
        var message = result.Message ?? string.Empty;
        return !result.Success && !result.RequiresCredentials &&
            (message.Contains("non-fast-forward", StringComparison.OrdinalIgnoreCase) ||
             message.Contains("fetch first", StringComparison.OrdinalIgnoreCase) ||
             message.Contains("[rejected]", StringComparison.OrdinalIgnoreCase));
    }

    internal async Task<IReadOnlyList<GitBranchDto>> ReadPushBranchesAsync()
    {
        if (SelectedRepository is not { } repo) return [];
        return Branches.Count > 0 ? Branches.ToArray() : await client.ListBranchesAsync(repo.Id);
    }
}
