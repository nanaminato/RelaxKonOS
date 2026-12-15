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
    // ── 远程（remote）管理 ──

    private string? _remoteConfigVersion;
    private int _remoteReadVersion;
    private int _remoteProjectVersion;
    private bool CanManageRemotes => SelectedRepository is not null && !IsBusy && !IsWritingRemote;
    private bool CanFetchSelectedRemote => CanManageRemotes && SelectedRemote is not null && !IsReadingRemotes;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshRemotesCommand), nameof(AddRemoteCommand), nameof(EditRemoteCommand),
        nameof(RemoveRemoteCommand), nameof(FetchSelectedRemoteCommand))]
    private bool _isWritingRemote;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(FetchSelectedRemoteCommand))]
    private bool _isReadingRemotes;

    [ObservableProperty] private bool _showEmptyRemotes;
    [ObservableProperty] private string? _remoteLoadError;

    private void ResetRemotes()
    {
        _remoteConfigVersion = null;
        _remoteProjectVersion++;
        _remoteReadVersion++;
        IsReadingRemotes = ShowEmptyRemotes = false;
        RemoteLoadError = null;
        SelectedRemote = null;
        Remotes.Clear();
    }

    [RelayCommand(CanExecute = nameof(CanManageRemotes))]
    private Task RefreshRemotesAsync() => LoadRemotesAsync();

    private async Task LoadRemotesAsync(string? preferredName = null)
    {
        if (SelectedRepository is not { } repo) return;
        var version = ++_remoteReadVersion;
        IsReadingRemotes = true;
        RemoteLoadError = null;
        ShowEmptyRemotes = false;
        try
        {
            var remotes = await client.ListRemotesAsync(repo.Id);
            if (version != _remoteReadVersion) return;
            var name = preferredName ?? SelectedRemote?.Name;
            SelectedRemote = null;
            Remotes.Clear();
            _remoteConfigVersion = remotes.ConfigVersion;
            foreach (var remote in remotes.Items) Remotes.Add(remote);
            SelectedRemote = Remotes.FirstOrDefault(r => r.Name == name) ?? Remotes.FirstOrDefault();
            ShowEmptyRemotes = Remotes.Count == 0;
        }
        catch (Exception ex)
        {
            if (version == _remoteReadVersion)
                RemoteLoadError = FormatLabel("git.vm.load_remotes_failed_format", ex.Message);
        }
        finally
        {
            if (version == _remoteReadVersion) IsReadingRemotes = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanManageRemotes))]
    private Task AddRemoteAsync() => ChangeRemoteAsync(null);

    [RelayCommand(CanExecute = nameof(CanManageRemotes))]
    private Task EditRemoteAsync(GitRemoteDto remote) => ChangeRemoteAsync(remote);

    [RelayCommand(CanExecute = nameof(CanManageRemotes))]
    private Task RemoveRemoteAsync(GitRemoteDto remote) => ChangeRemoteAsync(remote, remove: true);

    private async Task ChangeRemoteAsync(GitRemoteDto? remote, bool remove = false)
    {
        if (!CanManageRemotes || SelectedRepository is not { } repo || (remove && remote is null)) return;
        var version = _remoteProjectVersion;
        if (_remoteConfigVersion == null) await LoadRemotesAsync();
        if (version != _remoteProjectVersion || _remoteConfigVersion is not { } reviewed || !CanManageRemotes) return;
        var failure = remove ? "git.vm.delete_remote_failed_format" :
            remote is null ? "git.vm.add_remote_failed_format" : "git.vm.update_remote_failed_format";
        IsWritingRemote = true;
        try
        {
            GitRemoteRequest? request = null;
            if (remove)
            {
                if (ShowConfirmAsync is null ||
                    !await ShowConfirmAsync(FormatLabel("git.vm.delete_remote_confirm_format", remote!.Name))) return;
            }
            else
            {
                if (ShowRemoteDialogAsync is null) return;
                request = await ShowRemoteDialogAsync(remote);
                if (request is null) return;
            }
            if (version != _remoteProjectVersion || IsBusy || (remote is not null && !Remotes.Contains(remote))) return;
            var result = remove ? await client.RemoveRemoteAsync(repo.Id, remote!.Name, reviewed) :
                remote is null ? await client.AddRemoteAsync(repo.Id, request!, reviewed) :
                await client.UpdateRemoteAsync(repo.Id, remote.Name, request!, reviewed);
            if (version != _remoteProjectVersion) return;
            if (!result.Success)
            {
                if (result.Operation == "config_changed")
                {
                    await LoadRemotesAsync();
                    if (version == _remoteProjectVersion) await NotifyAsync(localize("git.vm.status_changed"));
                }
                else await NotifyAsync(FormatLabel(failure, result.Message));
                return;
            }
            var success = remove ? "git.vm.delete_remote_format" :
                remote is null ? "git.vm.add_remote_format" : "git.vm.update_remote_format";
            SetStatus(success, request?.Name ?? remote!.Name);
            await LoadRemotesAsync(request?.Name);
        }
        catch (Exception ex)
        {
            if (version == _remoteProjectVersion) await NotifyAsync(FormatLabel(failure, ex.Message));
        }
        finally { IsWritingRemote = false; }
    }

    // ── 选中提交变化：加载提交详情（含变更文件列表）──
    partial void OnSelectedCommitChanged(GitCommitDto? value)
    {
        // A pane showing the previous commit's file has nothing to say about this one.
        if (IsInlineDiffOpen) CloseInlineDiff();
        _ = LoadCommitDetailAsync(value);
    }

}
