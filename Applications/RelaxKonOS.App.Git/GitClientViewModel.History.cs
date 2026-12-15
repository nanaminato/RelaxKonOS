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
    internal async Task CopyRevisionAsync(GitCommitDto commit, bool abbreviated, IClipboard? clipboard)
    {
        if (clipboard is null)
        {
            SetStatus("git.vm.clipboard_unavailable");
            return;
        }
        try
        {
            await clipboard.SetTextAsync(abbreviated ? commit.ShortSha : commit.Sha);
            SetStatus(abbreviated ? "git.vm.copied_short_sha_format" : "git.vm.copy_sha_format", commit.ShortSha);
        }
        catch (Exception)
        {
            SetStatus("git.vm.clipboard_unavailable");
        }
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task CheckoutCommitAsync(GitCommitDto? commit)
    {
        commit ??= SelectedCommit;
        if (commit is null || SelectedRepository is null) return;
        if (ShowConfirmAsync is not null && !await ShowConfirmAsync(FormatLabel("git.vm.checkout_commit_confirm_format", commit.ShortSha)))
            return;
        if (!await PrepareEditorAsync()) return;
        IsBusy = true;
        try
        {
            var result = await client.CheckoutAsync(SelectedRepository.Id, new GitCheckoutRequest(commit.Sha));
            if (result.Success)
                SetStatus("git.vm.checked_out_format", commit.ShortSha);
            else
                await NotifyAsync(FormatLabel("git.vm.checkout_failed_format", result.Message));
            await RefreshAllAsync();
        }
        catch (Exception ex) { await NotifyAsync(FormatLabel("git.vm.checkout_failed_format", ex.Message)); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task ResetToCommitAsync(GitCommitDto? commit)
    {
        commit ??= SelectedCommit;
        if (commit is null || SelectedRepository is null) return;
        if (ShowConfirmAsync is not null && !await ShowConfirmAsync(FormatLabel("git.vm.reset_confirm_format", commit.ShortSha)))
            return;
        if (!await PrepareEditorAsync()) return;
        IsBusy = true;
        try
        {
            // Mixed reset retains working-tree content and is the safest useful reset mode for this UI.
            var result = await client.ResetAsync(SelectedRepository.Id, new GitResetRequest(commit.Sha, "mixed"));
            if (result.Success)
                SetStatus("git.vm.reset_success_format", commit.ShortSha);
            else
                await NotifyAsync(FormatLabel("git.vm.reset_failed_format", result.Message));
            await RefreshAllAsync();
        }
        catch (Exception ex) { await NotifyAsync(FormatLabel("git.vm.reset_failed_format", ex.Message)); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task UndoCommitAsync(GitCommitDto? commit)
    {
        commit ??= SelectedCommit;
        if (commit is null || SelectedRepository is null) return;
        var head = Commits.FirstOrDefault();
        if (head is null || !string.Equals(head.Sha, commit.Sha, StringComparison.OrdinalIgnoreCase))
        {
            await NotifyAsync(localize("git.vm.undo_only_head"));
            return;
        }
        if (ShowConfirmAsync is not null && !await ShowConfirmAsync(FormatLabel("git.vm.undo_confirm_format", commit.ShortSha)))
            return;
        if (!await PrepareEditorAsync()) return;
        IsBusy = true;
        try
        {
            // Soft reset removes only HEAD while preserving every file and its staged state.
            var result = await client.ResetAsync(SelectedRepository.Id, new GitResetRequest("HEAD^", "soft"));
            if (result.Success)
                SetStatus("git.vm.undo_success_format", commit.ShortSha);
            else
                await NotifyAsync(FormatLabel("git.vm.undo_failed_format", result.Message));
            await RefreshAllAsync();
        }
        catch (Exception ex) { await NotifyAsync(FormatLabel("git.vm.undo_failed_format", ex.Message)); }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task CreatePatchFromCommitAsync(GitCommitDto? commit)
    {
        commit ??= SelectedCommit;
        if (commit is null) return;
        await ExportPatchAsync(new GitPatchRequest(Reference: commit.Sha));
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task CherryPickCommitAsync(GitCommitDto? commit)
    {
        commit ??= SelectedCommit;
        if (commit is null) return;
        if (ShowConfirmAsync is null || !await ShowConfirmAsync(FormatLabel("git.workspace.cherry_pick_confirm", commit.ShortSha))) return;
        await ExecuteWorkspaceOperationAsync(SelectedRepository, id => client.CherryPickAsync(id, new GitReferenceRequest(commit.Sha)));
    }

    [RelayCommand]
    private async Task RebaseInteractiveFromHereAsync(GitCommitDto? commit)
    {
        commit ??= SelectedCommit;
        if (commit is null) return;
        await NotifyAsync(FormatLabel("git.vm.rebase_interactive_unimplemented_format", commit.ShortSha));
    }

    [RelayCommand]
    private async Task SquashFromHereAsync(GitCommitDto? commit)
    {
        commit ??= SelectedCommit;
        if (commit is null) return;
        await NotifyAsync(FormatLabel("git.vm.squash_unimplemented_format", commit.ShortSha));
    }

    [RelayCommand]
    private async Task EditCommitMessageAsync(GitCommitDto? commit)
    {
        commit ??= SelectedCommit;
        if (commit is null) return;
        await NotifyAsync(FormatLabel("git.vm.edit_message_unimplemented_format", commit.ShortSha));
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task PushAllBeforeAsync(GitCommitDto? commit)
    {
        commit ??= SelectedCommit;
        if (commit is null) return;
        await NotifyAsync(FormatLabel("git.vm.push_before_unimplemented_format", commit.ShortSha));
    }

    [RelayCommand]
    private async Task CreateTagFromCommitAsync(GitCommitDto? commit)
    {
        commit ??= SelectedCommit;
        if (commit is null) return;
        var repo = SelectedRepository;
        var values = await InputAsync("git.workspace.new_tag", new GitInputField("git.workspace.name"), new GitInputField("git.workspace.reference", commit.Sha));
        if (values is not null) await ExecuteWorkspaceOperationAsync(repo, id => client.CreateTagAsync(id, new GitTagCreateRequest(values[0], values[1])), false);
    }

    [RelayCommand]
    private async Task CreateBranchAtCommitAsync(GitCommitDto? commit)
    {
        commit ??= SelectedCommit;
        if (commit is not null) await CreateBranchCoreAsync(null, commit);
    }

    // ── 文件（工作区/提交详情）右键菜单命令 ──

}
