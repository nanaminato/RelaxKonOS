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
    /// <summary>收藏仅提供路径，每次打开都重新解析。</summary>
    [RelayCommand(CanExecute = nameof(CanOpenProject))]
    private async Task OpenProjectAsync(GitProjectItem repo)
    {
        if (repo is null) return;
        if (repo.Favorite is not null)
        {
            await OpenWorktreePathAsync(repo.Path);
            return;
        }
        if (OpenEditorProjectAsync is not null && !await OpenEditorProjectAsync(repo)) return;
        try
        {
            IsPickerMode = false;
            SelectedRepository = repo;
            ActivePage = GitClientPage.Overview;
            SetStatus("git.vm.loading_project_format", repo.Name);

            Log("调用 RefreshAllAsync（并行 status/branches/log）…");
            await RefreshAllAsync();
            if (SelectedRepository?.Id != repo.Id) return;
            await PresentConflictResolutionAsync();
            Log($"RefreshAllAsync 完成。Branches={Branches.Count} Commits={Commits.Count} " +
                $"Staged={StagedFiles.Count} Unstaged={UnstagedFiles.Count} Untracked={UntrackedFiles.Count}");

            Log("启动自动刷新（10s 轮询）…");
            StartStatusTimer();

            Log("调用 RefreshRemotesAsync…");
            await RefreshRemotesAsync();
            if (SelectedRepository?.Id != repo.Id) return;
            Log($"OpenProjectAsync 结束，Remotes={Remotes.Count}，Ready");
            SetStatus("git.vm.ready_project_branch_format", repo.Name, Status?.Branch ?? localize("git.status.unknown_branch"));
        }
        catch (Exception ex)
        {
            await NotifyAsync(FormatLabel("git.vm.open_project_failed_format", ex.Message));
        }
    }

    /// <summary>打开远程文件夹选择器；选中后探测 Git 状态：是仓库则直接打开；否则提示初始化。</summary>
    [RelayCommand(CanExecute = nameof(CanOpenProject))]
    private async Task OpenFolderAsync()
    {
        if (!CanOpenProject) return;
        Log("OpenFolderAsync 开始");
        if (ShowRemotePathPickerAsync is null)
        {
            await NotifyAsync(localize("git.vm.path_picker_unavailable"));
            Log("ShowRemotePathPickerAsync 委托未设置");
            return;
        }

        var path = await ShowRemotePathPickerAsync();
        if (string.IsNullOrWhiteSpace(path) || !CanOpenProject || !await PrepareEditorAsync()) return;

        if (!IsGitAvailable && OpenPlainFolderAsync is not null)
        {
            await OpenPlainFolderAsync(path);
            return;
        }

        await ProbeAndOpenAsync(path);
    }

    internal GitProjectItem? FindRegisteredProject(string path)
    {
        static string Key(string value)
        {
            if (value.StartsWith(@"\\", StringComparison.Ordinal) ||
                value.Length >= 3 && char.IsAsciiLetter(value[0]) && value[1] == ':' && value[2] is '\\' or '/')
                return value.Replace('\\', '/').TrimEnd('/') + "/";
            return value.TrimEnd('/') + "/";
        }

        var key = Key(path);
        return Repositories.FirstOrDefault(repo => string.Equals(Key(repo.Path), key, RepositoryPathComparison));
    }
    [RelayCommand(CanExecute = nameof(CanOpenProject))]
    private async Task AddFavoriteAsync()
    {
        if (ShowFavoriteDialogAsync is null || await ShowFavoriteDialogAsync() is not { } input) return;
        if (!CanOpenProject) return;
        if (FindRegisteredProject(input.Path) is { } existing)
        {
            await OpenProjectCommand.ExecuteAsync(existing);
            return;
        }
        IsBusy = true;
        try
        {
            var resolved = await client.ResolveWorktreeAsync(new(input.Path));
            if (resolved.Worktree is not { } tree)
            {
                await NotifyAsync(DescribeNotRepository(resolved));
                return;
            }
            await client.AddFavoriteAsync(new(tree.WorktreeRef, input.Name));
            await RefreshRepositoriesAsync();
        }
        catch (Exception ex) { await NotifyAsync(FormatLabel("git.vm.register_failed_format", ex.Message)); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanOpenProject))]
    private async Task RemoveFavoriteAsync(GitProjectItem item)
    {
        if (item?.Favorite is not { } favorite) return;
        IsBusy = true;
        try
        {
            await client.RemoveFavoriteAsync(favorite.FavoriteId, favorite.Revision);
            await RefreshRepositoriesAsync();
        }
        catch (Exception ex) { await NotifyAsync(FormatLabel("git.status.error_format", ex.Message)); }
        finally { IsBusy = false; }
    }

    internal async Task OpenWorktreePathAsync(string path)
    {
        if (CanOpenProject && await PrepareEditorAsync()) await ProbeAndOpenAsync(path);
    }

    private async Task ProbeAndOpenAsync(string path)
    {
        IsProbing = true;
        IsBusy = true;
        ProbeHint = FormatLabel("git.picker.probing_format", path);
        try
        {
            var probe = await client.ResolveWorktreeAsync(new(path));
            if (probe.Worktree is null)
            {
                ProbeHint = DescribeNotRepository(probe);
                // Git refused to open the path (owner mismatch, permission denied, boundary down). That
                // is not an empty directory: initialising would fail for the same reason and bury the
                // real cause, so the reason itself is the answer.
                if (probe.Kind != GitResolveKind.PlainDirectory)
                {
                    await NotifyAsync(ProbeHint);
                    return;
                }
                if (OpenPlainFolderAsync is not null)
                {
                    await OpenPlainFolderAsync(path);
                    return;
                }

                if (!await ConfirmInitAsync(path)) return;

                if (!await TryInitializeAsync(path, probe.DirectoryRevision!)) return;
                probe = await client.ResolveWorktreeAsync(new(path));
                if (probe.Worktree is null)
                {
                    ProbeHint = DescribeNotRepository(probe);
                    await NotifyAsync(ProbeHint);
                    return;
                }
            }

            var tree = probe.Worktree;
            await OpenProjectAsync(new(tree.WorktreeRef, tree.DisplayName, tree.RootPath, tree.Branch));
        }
        catch (Exception ex)
        {
            await NotifyAsync(FormatLabel("git.vm.probe_failed_format", ex.Message));
            ProbeHint = FormatLabel("git.vm.probe_failed_format", ex.Message);
        }
        finally
        {
            IsProbing = false;
            IsBusy = false;
        }
    }

    public async Task InitializeEditorProjectAsync(string path)
    {
        if (IsBusy || !await PrepareEditorAsync()) return;
        IsBusy = true;
        try
        {
            var probe = await client.ResolveWorktreeAsync(new(path));
            if (probe.Kind != GitResolveKind.PlainDirectory)
            {
                if (probe.Worktree != null) await ProbeAndOpenAsync(path);
                else await NotifyAsync(DescribeNotRepository(probe));
                return;
            }
            if (await ConfirmInitAsync(path) && await TryInitializeAsync(path, probe.DirectoryRevision!))
                await ProbeAndOpenAsync(path);
        }
        catch (Exception ex)
        {
            await NotifyAsync(FormatLabel("git.vm.init_failed_format", ex.Message));
        }
        finally { IsBusy = false; }
    }

    private string DescribeNotRepository(GitResolveResult probe)
        => localize(probe.Problem switch
        {
            null or "" => "git.vm.not_repo",
            "git.bare_repository" => "git.vm.bare_repository",
            "git.invalid_head" => "git.vm.invalid_head",
            _ => "git.vm.discovery_failed"
        });

    private async Task<bool> ConfirmInitAsync(string path)
    {
        var init = ShowInitConfirmAsync is not null && await ShowInitConfirmAsync(path);
        Log($"ShowInitConfirm 返回: {init}");
        return init;
    }

    private async Task<bool> TryInitializeAsync(string path, string revision)
    {
        try
        {
            var initResult = await client.InitRepositoryAsync(new(path, revision));
            Log($"git init 返回: Success={initResult.Success} Message={initResult.Message}");
            if (!initResult.Success)
            {
                var message = FormatLabel("git.vm.init_failed_format", initResult.Message);
                ProbeHint = message;
                await NotifyAsync(message);
                return false;
            }
            SetStatus("git.vm.initialized");
            return true;
        }
        catch (Exception ex)
        {
            var message = FormatLabel("git.vm.init_failed_format", ex.Message);
            ProbeHint = message;
            await NotifyAsync(message);
            return false;
        }
    }

}
