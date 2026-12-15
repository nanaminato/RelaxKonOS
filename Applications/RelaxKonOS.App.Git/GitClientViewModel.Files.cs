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
    [RelayCommand]
    private async Task ShowFileDiffContextAsync(GitFileChangeDto? file)
    {
        file ??= SelectedCommitFile ?? SelectedFile;
        if (file is null) return;
        await ViewDiffAsync(file);
    }

    [RelayCommand]
    private async Task ShowCommitFileDiffAsync(GitFileChangeDto? file)
    {
        file ??= SelectedCommitFile;
        if (file is null) return;
        // The log page has room for the diff beside the commit list, so this path does not open a
        // window; the worktree page still uses the modal shell for its own file list.
        await ShowInlineCommitFileDiffAsync(file);
    }

    /// <summary>Opens the selected push commit's file diff, or the originating commit for an aggregate preview entry.</summary>
    public async Task ShowPushFileDiffAsync(GitFileChangeDto file, ManagedWindow? owner, string? commitSha)
    {
        commitSha ??= PushSelectedCommit?.Sha;
        if (commitSha is null)
        {
            await ShowWorkingTreeFileDiffAsync(file, owner);
            return;
        }

        if (SelectedRepository is null) return;
        try
        {
            FileDiff = await client.GetDiffAsync(SelectedRepository.Id, file.Path, staged: false, @ref: commitSha);
            if (ShowFileDiffAsync is not null)
                await ShowFileDiffAsync(owner, FileDiff);
        }
        catch (Exception ex) { await NotifyAsync(FormatLabel("git.vm.diff_failed_format", ex.Message)); }
    }

    [RelayCommand]
    private async Task OpenFileInEditorAsync(GitFileChangeDto? file)
    {
        file ??= SelectedCommitFile ?? SelectedFile;
        if (file is null) return;
        if (OpenEditorFileAsync is not null) await OpenEditorFileAsync(file);
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task RevertFileChangeAsync(GitFileChangeDto? file)
    {
        file ??= SelectedFile;
        if (file is null || SelectedRepository is not { } repository) return;
        var expected = Status?.Review([file.Path]);
        if (expected == null) { await NotifyAsync(localize("git.vm.no_revision")); return; }
        if (ShowConfirmAsync is null || !await ShowConfirmAsync(FormatLabel("git.vm.revert_file_confirm_format", file.Path)))
            return;
        if (!await PrepareEditorAsync() || SelectedRepository != repository) return;
        IsBusy = true;
        try
        {
            var result = await client.RestoreAsync(repository.Id, new GitRestoreRequest(expected, [file.Path]));
            if (result.Success)
                SetStatus("git.vm.revert_file_success_format", file.Path);
            else if (result.Operation == "status_changed")
                await NotifyAsync(localize("git.vm.status_changed"));
            else
                await NotifyAsync(FormatLabel("git.vm.revert_file_failed_format", result.Message));
            await RefreshAllAsync();
        }
        catch (Exception ex) { await NotifyAsync(FormatLabel("git.vm.revert_file_failed_format", ex.Message)); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task StageFileContextAsync(GitFileChangeDto? file)
    {
        file ??= SelectedFile;
        if (file is null) return;
        await StageFileAsync(file);
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task UnstageFileAsync(GitFileChangeDto? file)
    {
        file ??= SelectedFile;
        if (file is null || SelectedRepository is not { } repository || Status is not { } status
            || !status.Staged.Contains(file)) return;
        if (!await PrepareEditorAsync() || SelectedRepository != repository || Status != status) return;
        IsBusy = true;
        try
        {
            var result = await client.UnstageAsync(repository.Id, new GitUnstageRequest(status.StatusRevision, [file.Path]));
            if (result.Success)
                SetStatus("git.vm.unstaged_format", file.Path);
            else if (result.Operation == "status_changed")
                await NotifyAsync(localize("git.vm.status_changed"));
            else
                await NotifyAsync(FormatLabel("git.vm.unstage_failed_format", result.Message));
            await RefreshAllAsync();
        }
        catch (Exception ex) { await NotifyAsync(FormatLabel("git.vm.unstage_failed_format", ex.Message)); }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private async Task ShowFileHistoryAsync(GitFileChangeDto? file)
    {
        file ??= SelectedCommitFile ?? SelectedFile;
        if (file is null) return;
        if (!CanManage) return;
        if (OpenFileHistoryTabAsync is not null) { await OpenFileHistoryTabAsync(file.Path); return; }
        LogPathFilter = file.Path;
        ActivePage = GitClientPage.Log;
        await ApplyLogFiltersAsync();
    }

    [RelayCommand]
    private async Task CreatePatchFromFileAsync(GitFileChangeDto? file)
    {
        file ??= SelectedCommitFile ?? SelectedFile;
        if (file is null) return;
        if (SelectedRepository is not { } repo || OpenPatchAsync is null || !CanManage || !await PrepareEditorAsync()) return;
        IsBusy = true;
        try
        {
            var diff = await client.GetDiffAsync(repo.Id, file.Path, file.Staged, SelectedCommit?.Sha);
            if (diff.Binary || diff.Truncated) { await NotifyAsync(localize("git.editor.readonly_large")); return; }
            if (string.IsNullOrEmpty(diff.Patch)) { await NotifyAsync(localize("git.workspace.no_patch")); return; }
            await OpenPatchAsync(diff.Patch);
        }
        catch (Exception ex) { await NotifyAsync(FormatLabel("git.status.error_format", ex.Message)); }
        finally { IsBusy = false; }
    }
}
