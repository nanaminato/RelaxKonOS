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
        if (await CaptureWorkspaceReviewAsync() is not { } review) return;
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
            var result = await RunReviewedAsync(review, revision => client.CreateBranchAsync(repository.Id,
                request with { StartPoint = startPoint }, revision));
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

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task RenameBranchAsync(GitBranchDto? branch)
    {
        if (await CaptureWorkspaceReviewAsync() is not { } review) return;
        branch ??= SelectedBranch;
        if (branch is null || SelectedRepository is null) return;
        if (branch.IsRemote) { await NotifyAsync(localize("git.vm.rename_remote_branch")); return; }

        // 弹输入框取新名称；对话框未接入壳时走二次确认+占位提示（服务端接口已就绪）
        string? newName = null;
        if (ShowRenameBranchDialogAsync is not null)
            newName = await ShowRenameBranchDialogAsync(branch);
        else if (ShowConfirmAsync is not null)
        {
            // 壳暂未注入重命名输入对话框时，降级为直接尝试一个合理默认行为：追加 "-2" 后缀（便于先跑通接口链路）
            if (!await ShowConfirmAsync(FormatLabel("git.vm.rename_confirm_format", branch.Name)))
                return;
            newName = $"{branch.Name}-2";
        }

        if (string.IsNullOrWhiteSpace(newName)) return;
        IsBusy = true;
        try
        {
            var result = await RunReviewedAsync(review, revision => client.RenameBranchAsync(SelectedRepository.Id, branch.Name,
                new GitBranchRenameRequest(newName), revision));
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
        if (await CaptureWorkspaceReviewAsync() is not { } review) return;
        branch ??= SelectedBranch;
        if (branch is null || SelectedRepository is null) return;

        GitMergeRequest? request;
        if (ShowMergeDialogAsync is not null)
        {
            request = await ShowMergeDialogAsync(branch);
            if (request is null) return;
        }
        else
        {
            // 默认策略：普通 merge（非 ff-only / squash），让 git 根据仓库配置决定是否生成合并提交
            request = new GitMergeRequest(branch.Name);
            if (ShowConfirmAsync is not null
                && !await ShowConfirmAsync(FormatLabel("git.vm.merge_confirm_format", branch.Name)))
                return;
        }

        if (!await PrepareEditorAsync()) return;

        IsBusy = true;
        try
        {
            var result = await RunReviewedAsync(review, revision => client.MergeBranchAsync(SelectedRepository.Id, request, revision));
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
        var version = _remoteProjectVersion;
        if (Status?.WorkspaceRevision is not { } reviewed) { await NotifyAsync(localize("git.vm.no_revision")); return; }
        if (!branch.IsRemote)
        {
            GitPullRequest? branchRequest = new(reviewed);
            if (ShowPullDialogAsync is not null)
                branchRequest = await ShowPullDialogAsync();
            if (branchRequest is null || SelectedRepository is null) return;

            if (!await PrepareEditorAsync()) return;

            IsBusy = true;
            try
            {
                if (version != _remoteProjectVersion) return;
                var result = await PullWithCredentialsAsync(branchRequest with { ExpectedRevision = reviewed, Branch = branch.Name });
                if (version != _remoteProjectVersion) return;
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

        GitPullRequest? request = new(reviewed);
        if (ShowPullDialogAsync is not null)
            request = await ShowPullDialogAsync();
        if (request is null || SelectedRepository is null) return;

        if (!await PrepareEditorAsync()) return;

        IsBusy = true;
        try
        {
            if (version != _remoteProjectVersion) return;
            var result = await PullWithCredentialsAsync(
                request with { ExpectedRevision = reviewed, Remote = branch.Name[..slash], Refspec = branch.Name[(slash + 1)..] });
            if (version != _remoteProjectVersion) return;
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

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task SetUpstreamBranchAsync(GitBranchDto? branch)
    {
        if (await CaptureWorkspaceReviewAsync() is not { } review) return;
        branch ??= SelectedBranch;
        if (branch is null || SelectedRepository is null) return;
        if (branch.IsRemote) { await NotifyAsync(localize("git.vm.cannot_set_tracking_remote")); return; }

        GitBranchTrackingRequest? request;
        if (ShowSetTrackingDialogAsync is not null)
        {
            request = await ShowSetTrackingDialogAsync(branch);
            if (request is null) return;
        }
        else
        {
            // 默认：若分支名形式为 "origin/foo" 则尝试匹配远程分支；否则自动绑定 origin/<same-name>
            if (ShowConfirmAsync is not null && !await ShowConfirmAsync(FormatLabel("git.vm.set_tracking_confirm_format", branch.Name)))
                return;
            request = new GitBranchTrackingRequest(Remote: "origin", Branch: branch.Name);
        }

        IsBusy = true;
        try
        {
            var result = await RunReviewedAsync(review, revision => client.SetBranchTrackingAsync(SelectedRepository.Id, branch.Name, request, revision));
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
