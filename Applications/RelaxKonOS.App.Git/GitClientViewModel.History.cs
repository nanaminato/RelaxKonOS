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
        if (await CaptureWorkspaceReviewAsync() is not { } review) return;
        commit ??= SelectedCommit;
        if (commit is null || SelectedRepository is not { } repo || ShowConfirmAsync is null) return;
        var before = CurrentRevision();
        bool Current() => CanManage && ReferenceEquals(SelectedRepository, repo) && CurrentRevision() == before;
        if (!Current() || !await ShowConfirmAsync(FormatLabel("git.vm.checkout_commit_confirm_format", commit.ShortSha)) ||
            !Current() || !await PrepareEditorAsync() || !Current()) return;
        IsBusy = true;
        try
        {
            var result = await RunReviewedAsync(review, revision => client.CheckoutAsync(repo.Id, new GitCheckoutRequest(commit.Sha), revision));
            if (result.Success)
                SetStatus("git.vm.checked_out_format", commit.ShortSha);
            else
                await NotifyAsync(FormatLabel("git.vm.checkout_failed_format", result.Message));
            await RefreshAllAsync();
        }
        catch (Exception ex) { await NotifyAsync(FormatLabel("git.vm.checkout_failed_format", ex.Message)); }
        finally { IsBusy = false; }
    }

    private (string Branch, string Sha)? CurrentRevision()
    {
        if (Status?.IsDetached == true)
            return GraphCommits.FirstOrDefault(item => item.IsHead) is { } head ? ("", head.Sha) : null;
        var current = Branches.FirstOrDefault(item => item.IsCurrent);
        return current is not null && (Status is null || Status.Branch == current.Name)
            ? (current.Name, current.Sha) : null;
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private Task ResetToCommitAsync(GitCommitDto? commit) =>
        (commit ?? SelectedCommit) is { } item ? ConfirmResetAsync(item.Sha, "mixed") : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanManage))]
    private Task UndoCommitAsync(GitCommitDto? commit) =>
        (commit ?? SelectedCommit) is { } item ? ConfirmResetAsync("HEAD^", "soft", item) : Task.CompletedTask;

    private async Task ConfirmResetAsync(string reference, string mode, GitCommitDto? undo = null)
    {
        if (await CaptureWorkspaceReviewAsync() is not { } review) return;
        if (!CanManage || SelectedRepository is not { } repo || ShowConfirmAsync is null) return;
        if (CurrentRevision() is not { } head)
        {
            await NotifyAsync(localize("git.vm.refresh_head"));
            return;
        }
        if (undo is not null && undo.Sha != head.Sha)
        {
            await NotifyAsync(localize("git.vm.undo_only_head"));
            return;
        }
        bool Current() => CanManage && ReferenceEquals(SelectedRepository, repo) && CurrentRevision() == head;
        var branch = head.Branch.Length == 0 ? "HEAD" : head.Branch;
        var prompt = undo is not null ? FormatLabel("git.vm.undo_confirm_format", undo.ShortSha, branch)
            : FormatLabel(mode == "soft" ? "git.vm.reset_soft_confirm" : "git.vm.reset_confirm_format", reference, branch);
        if (!await ShowConfirmAsync(prompt) || !Current() || !await PrepareEditorAsync() || !Current()) return;
        IsBusy = true;
        var failed = undo is null ? "git.vm.reset_failed_format" : "git.vm.undo_failed_format";
        try
        {
            var result = await RunReviewedAsync(review, revision => client.ResetAsync(repo.Id, new GitResetRequest(reference, mode, head.Sha, head.Branch), revision));
            if (!ReferenceEquals(SelectedRepository, repo)) return;
            if (!result.Success) await NotifyAsync(FormatLabel(failed, result.Message));
            else if (undo is not null) SetStatus("git.vm.undo_success_format", undo.ShortSha);
            else SetStatus("git.vm.reset_success_format", reference);
            await RefreshAllAsync();
        }
        catch (Exception ex) { await NotifyAsync(FormatLabel(failed, ex.Message)); }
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
        if (await CaptureWorkspaceReviewAsync() is not { } review) return;
        commit ??= SelectedCommit;
        if (commit is null) return;
        if (ShowConfirmAsync is null || !await ShowConfirmAsync(FormatLabel("git.workspace.cherry_pick_confirm", commit.ShortSha))) return;
        await ExecuteWorkspaceOperationAsync(SelectedRepository, id => RunReviewedAsync(review, revision => client.CherryPickAsync(id, new GitReferenceRequest(commit.Sha), revision)));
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
        if (await CaptureWorkspaceReviewAsync() is not { } review) return;
        commit ??= SelectedCommit;
        if (commit is null) return;
        var repo = SelectedRepository;
        var values = await InputAsync("git.workspace.new_tag", new GitInputField("git.workspace.name"), new GitInputField("git.workspace.reference", commit.Sha));
        if (values is not null) await ExecuteWorkspaceOperationAsync(repo, id => RunReviewedAsync(review, revision => client.CreateTagAsync(id, new GitTagCreateRequest(values[0], values[1]), revision)), false);
    }

    [RelayCommand]
    private async Task CreateBranchAtCommitAsync(GitCommitDto? commit)
    {
        commit ??= SelectedCommit;
        if (commit is not null) await CreateBranchCoreAsync(null, commit);
    }

    // ── 文件（工作区/提交详情）右键菜单命令 ──

}
