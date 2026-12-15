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
    private void ReplaceBranches(IReadOnlyList<GitBranchDto> branches)
    {
        // A bound DataGrid clears SelectedBranch synchronously on collection reset.
        var selected = SelectedBranch;
        Branches.Clear();
        foreach (var branch in branches) Branches.Add(branch);
        SelectedBranch = branches.FirstOrDefault(branch => branch.Name == selected?.Name && branch.IsRemote == selected.IsRemote)
            ?? branches.FirstOrDefault(branch => branch.IsCurrent);
    }

    private bool CanCheckout(GitBranchDto? branch) => CanManage && branch is { IsCurrent: false } && Branches.Contains(branch);
    private bool CanEditLocalBranch(GitBranchDto? branch) => CanManage && branch is { IsRemote: false } && Branches.Contains(branch);
    private bool CanDeleteBranch(GitBranchDto? branch) => CanCheckout(branch) && branch is { IsRemote: false };

    // ── 分支右键菜单命令 ──

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task CheckoutBranchAsync(GitBranchDto? branch)
    {
        if (branch is null) branch = SelectedBranch;
        if (branch is null) return;
        await CheckoutAsync(branch);
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task CheckoutAndUpdateBranchAsync(GitBranchDto? branch)
    {
        branch ??= SelectedBranch;
        if (branch is null || branch.IsRemote || !CanManage || !Branches.Contains(branch)) return;
        var repository = SelectedRepository;
        if (!branch.IsCurrent) await CheckoutAsync(branch);
        // CheckoutAsync refreshes Status only after a successful checkout. Avoid
        // pulling the old branch when checkout was rejected by local changes.
        if (ReferenceEquals(repository, SelectedRepository) && CanManage && string.Equals(Status?.Branch, branch.Name, StringComparison.Ordinal))
            await PullAsync();
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private Task CreateBranchFromHereAsync(GitBranchDto? baseBranch) => CreateBranchCoreAsync(baseBranch, null);

    private async Task CreateBranchCoreAsync(GitBranchDto? baseBranch, GitCommitDto? commit)
    {
        if (ShowCreateBranchDialogAsync is null || SelectedRepository is not { } repository) return;
        bool Current() => CanManage && ReferenceEquals(SelectedRepository, repository) &&
            (baseBranch is null || Branches.Contains(baseBranch));
        if (!Current()) return;
        var original = Branches.Where(branch => !branch.IsRemote).ToArray();
        var request = await ShowCreateBranchDialogAsync(baseBranch);
        if (request is null) return;
        var target = original.FirstOrDefault(branch => branch.Name == request.Name);
        bool CanSubmit() => Current() && (!request.ResetExisting ||
            target is { IsCurrent: false } && Branches.Contains(target));
        if (!CanSubmit() || !await PrepareEditorAsync() || !CanSubmit()) return;
        var startPoint = string.IsNullOrWhiteSpace(request.StartPoint) ? baseBranch?.Name ?? commit?.Sha : request.StartPoint;
        IsBusy = true;
        try
        {
            var result = await client.CreateBranchAsync(repository.Id,
                request with { StartPoint = startPoint });
            if (!ReferenceEquals(repository, SelectedRepository)) return;
            if (result.Success && commit is not null)
                SetStatus("git.vm.branch_created_at_format", request.Name, commit.ShortSha);
            else if (result.Success)
                SetStatus("git.vm.branch_created_format", request.Name);
            else
                await NotifyAsync(FormatLabel("git.vm.create_failed_format", result.Message));
            await RefreshAllAsync();
        }
        catch (Exception ex) { await NotifyAsync(FormatLabel("git.vm.create_failed_format", ex.Message)); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task DeleteBranchContextAsync(GitBranchDto? branch)
    {
        if (branch is null) branch = SelectedBranch;
        if (branch is null) return;
        await DeleteBranchAsync(branch);
    }

    [RelayCommand(CanExecute = nameof(CanEditLocalBranch))]
    private async Task RenameBranchAsync(GitBranchDto? branch)
    {
        branch ??= SelectedBranch;
        if (branch is null || SelectedRepository is not { } repository) return;
        if (branch.IsRemote) { await NotifyAsync(localize("git.vm.rename_remote_branch")); return; }
        bool Current() => CanManage && ReferenceEquals(SelectedRepository, repository) && Branches.Contains(branch);
        if (ShowRenameBranchDialogAsync is null || !Current()) return;
        var newName = (await ShowRenameBranchDialogAsync(branch))?.Trim();
        if (string.IsNullOrEmpty(newName) || newName == branch.Name || !GitClientDialogs.IsValidBranchName(newName) ||
            Branches.Any(b => !b.IsRemote && b.Name == newName)) return;
        if (!Current()) return;
        IsBusy = true;
        try
        {
            var result = await client.RenameBranchAsync(repository.Id, branch.Name,
                new GitBranchRenameRequest(newName));
            if (result.Success)
            {
                SetStatus("git.vm.renamed_format", branch.Name, newName);
                await RefreshAllAsync();
            }
            else
            {
                await NotifyAsync(FormatLabel("git.vm.rename_failed_format", result.Message));
            }
        }
        catch (Exception ex) { await NotifyAsync(FormatLabel("git.vm.rename_failed_format", ex.Message)); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task MergeBranchAsync(GitBranchDto? branch)
    {
        branch ??= SelectedBranch;
        if (branch is null || branch.IsCurrent || SelectedRepository is not { } repository ||
            ShowMergeDialogAsync is null || Branches.FirstOrDefault(b => b.IsCurrent) is not { } target) return;

        bool Current() => CanManage && ReferenceEquals(SelectedRepository, repository) && Branches.Contains(target) &&
            (Status?.Branch is null || Status.Branch == target.Name) &&
            (Branches.Contains(branch) || Tags.Any(tag => branch.Name == "refs/tags/" + tag.Name && tag.Sha == branch.Sha));
        if (!Current()) return;
        var request = await ShowMergeDialogAsync(branch);
        if (request is null || request.Source != branch.Name || !Current() ||
            !await PrepareEditorAsync() || !Current()) return;

        IsBusy = true;
        try
        {
            var result = await client.MergeBranchAsync(repository.Id, request);
            if (result.Conflicts is not null && result.Conflicts.Count > 0)
            {
                SetStatus("git.vm.merge_conflicts_format", result.Conflicts.Count);
                HasConflicts = true;
                await RefreshAllAsync();
                await PresentConflictResolutionAsync();
            }
            else if (result.Success)
            {
                SetStatus("git.vm.merged_format", request.Source);
                await RefreshAllAsync();
            }
            else
            {
                await NotifyAsync(FormatLabel("git.vm.merge_failed_format", result.Message));
            }
        }
        catch (Exception ex) { await NotifyAsync(FormatLabel("git.vm.merge_failed_format", ex.Message)); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task CompareBranchAsync(GitBranchDto? branch)
    {
        branch ??= SelectedBranch;
        if (branch is null || SelectedRepository is null) return;
        IsBusy = true;
        try
        {
            var comparison = await client.CompareBranchAsync(SelectedRepository.Id, branch.Name);
            // Reuse the log view's changed-files pane for the branch-vs-working-tree
            // result.  Clearing the selected commit first prevents its async detail
            // loader from overwriting the comparison file list.
            SelectedCommit = null;
            CommitChangedFiles.Clear();
            foreach (var file in comparison.ChangedFiles) CommitChangedFiles.Add(file);
            CommitDetail = new GitCommitDetailDto(
                string.Empty,
                string.Empty,
                string.Empty,
                FormatLabel("git.vm.branch_comparison_title_format", comparison.Branch),
                [],
                comparison.ChangedFiles);
            SetStatus("git.vm.branch_comparison_loaded_format", comparison.Branch, comparison.ChangedFiles.Count);
        }
        catch (Exception ex) { await NotifyAsync(FormatLabel("git.vm.branch_comparison_failed_format", ex.Message)); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task RebaseBranchAsync(GitBranchDto? branch)
    {
        branch ??= SelectedBranch;
        if (branch is null) return;
        await RebaseReferenceAsync(SelectedRepository, branch.Name);
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task PushBranchAsync(GitBranchDto? branch)
    {
        branch ??= SelectedBranch;
        if (branch is null) return;
        if (branch.IsRemote) { await NotifyAsync(localize("git.vm.cannot_push_remote")); return; }
        IsBusy = true;
        try
        {
            await OpenPushPreviewAsync(branch.Name);
        }
        catch (Exception ex) { await NotifyAsync(FormatLabel("git.status.error_format", ex.Message)); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task PullBranchAsync(GitBranchDto? branch)
    {
        branch ??= SelectedBranch;
        if (branch is null) return;
        if (!branch.IsRemote)
        {
            GitPullRequest? branchRequest = new();
            if (ShowPullDialogAsync is not null)
                branchRequest = await ShowPullDialogAsync();
            if (branchRequest is null || SelectedRepository is null) return;

            if (!await PrepareEditorAsync()) return;

            IsBusy = true;
            try
            {
                var result = await PullWithCredentialsAsync(branchRequest with { Branch = branch.Name });
                if (result.Conflicts is { Count: > 0 })
                {
                    await RefreshAllAsync();
                    await PresentConflictResolutionAsync();
                }
                else if (result.Success)
                {
                    SetStatus("git.vm.pulled");
                    await RefreshAllAsync();
                }
                else
                {
                    await NotifyAsync(FormatLabel("git.vm.pull_failed_format", result.Message));
                }
            }
            catch (Exception ex) { await NotifyAsync(FormatLabel("git.vm.pull_failed_format", ex.Message)); }
            finally { IsBusy = false; }
            return;
        }

        var slash = branch.Name.IndexOf('/');
        if (slash <= 0 || slash == branch.Name.Length - 1)
        {
            await NotifyAsync(localize("git.vm.invalid_remote_branch"));
            return;
        }

        GitPullRequest? request = new();
        if (ShowPullDialogAsync is not null)
            request = await ShowPullDialogAsync();
        if (request is null || SelectedRepository is null) return;

        if (!await PrepareEditorAsync()) return;

        IsBusy = true;
        try
        {
            var result = await PullWithCredentialsAsync(
                request with { Remote = branch.Name[..slash], Refspec = branch.Name[(slash + 1)..] });
            if (result.Success)
            {
                SetStatus("git.vm.pulled");
                await RefreshAllAsync();
            }
            else if (result.Conflicts is not null && result.Conflicts.Count > 0)
            {
                HasConflicts = true;
                await RefreshAllAsync();
                await PresentConflictResolutionAsync();
            }
            else
            {
                await NotifyAsync(FormatLabel("git.vm.pull_failed_format", result.Message));
            }
        }
        catch (Exception ex) { await NotifyAsync(FormatLabel("git.vm.pull_failed_format", ex.Message)); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task FetchBranchAsync(GitBranchDto? _) => await FetchAsync();

    [RelayCommand(CanExecute = nameof(CanEditLocalBranch))]
    private async Task SetUpstreamBranchAsync(GitBranchDto? branch)
    {
        branch ??= SelectedBranch;
        if (branch is null || SelectedRepository is not { } repository) return;
        if (branch.IsRemote) { await NotifyAsync(localize("git.vm.cannot_set_tracking_remote")); return; }
        bool Current() => CanManage && ReferenceEquals(SelectedRepository, repository) && Branches.Contains(branch);
        if (ShowSetTrackingDialogAsync is null || !Current()) return;
        var request = await ShowSetTrackingDialogAsync(branch);
        if (request is null) return;
        if (!Current()) return;
        IsBusy = true;
        try
        {
            var result = await client.SetBranchTrackingAsync(repository.Id, branch.Name, request);
            if (result.Success)
            {
                var unset = string.IsNullOrWhiteSpace(request.Upstream)
                            && string.IsNullOrWhiteSpace(request.Remote)
                            && string.IsNullOrWhiteSpace(request.Branch);
                StatusText = unset
                    ? FormatLabel("git.vm.tracking_unset_format", branch.Name)
                    : FormatLabel("git.vm.tracking_set_format", branch.Name,
                        string.IsNullOrWhiteSpace(request.Upstream) ? $"{request.Remote}/{request.Branch}" : request.Upstream);
                await RefreshAllAsync();
            }
            else
            {
                await NotifyAsync(FormatLabel("git.vm.set_tracking_failed_format", result.Message));
            }
        }
        catch (Exception ex) { await NotifyAsync(FormatLabel("git.vm.set_tracking_failed_format", ex.Message)); }
        finally { IsBusy = false; }
    }

    // ── 提交右键菜单命令 ──

}
