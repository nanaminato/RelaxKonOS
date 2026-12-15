using RelaxKonOS.UI.FileBrowser;
using RelaxKonOS.UI.Imaging;
// 数据流移植自 Jaya ExplorerViewModel / NavigationViewModel / AddressbarViewModel / ToolbarViewModel /
// StatusbarViewModel（BSD-3），合并为单一 VM 适配 RelaxKonOS DI 约定（去 ServiceLocator/EventAggregator）。
// Copyright (c) 2020, Rubal Walia. 原始许可见 LICENSE-jaya.txt 与 THIRD_PARTY_NOTICES.md。
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Apps.Explorer.Models;
using RelaxKonOS.Protocol.Files;

namespace RelaxKonOS.Client.Apps.Explorer.ViewModels;

public sealed partial class ExplorerViewModel
{
    private readonly DirectoryListingCache<DirectoryDto> _listingCache = new();
    private string? _listingScope;
    public Func<string?>? FileListCacheScope { get; set; }
    public void InvalidateFileListCache()
    {
        _listingGeneration++; _listingCache.Clear();
        if (IsPickerMode) ClearDirectoryReadings();
        else if (IsShowingCachedFiles) { _directoryEntries.Clear(); ApplyEntryFilter(); }
        IsShowingCachedFiles = false;
    }
    private long _listingGeneration;
    private Task _cacheRefreshTask = Task.CompletedTask;
    [ObservableProperty] private bool _fileListCacheEnabled;
    [ObservableProperty] private bool _isShowingCachedFiles;
    partial void OnFileListCacheEnabledChanged(bool value)
    {
        var refresh = IsShowingCachedFiles && !value;
        _listingGeneration++; _listingCache.Clear(); IsShowingCachedFiles = false;
        if (refresh) _ = ReloadCurrentDirectoryAsync();
    }
    public bool CanGoBack => _historyIndex > 0;
    public bool CanGoForward => _historyIndex < _history.Count - 1;
    public bool CanGoUp => !string.IsNullOrEmpty(AddressbarPath);
    // ---- 加载根 ----

    public async Task LoadRootAsync()
    {
        if (_disposed) return;
        var initialScope = FileListCacheScope?.Invoke();
        IReadOnlyList<DriveDto>? initialDrives = null;
        bool StillCurrent() => !_disposed && initialScope == FileListCacheScope?.Invoke() && _usageMemory?.IsCurrent != false;
        IsBusy = true;
        StatusText = LocalizedText.Ref("explorer.status.loading_navigation");
        try
        {
            // Special locations are optional shortcuts. A root policy may deliberately deny the
            // root-home shortcut while still allowing a drive listing through the read fallback;
            // that must never erase the Computer navigation tree.
            var specialTask = _client.GetSpecialLocationsAsync(_lifetime.Token);
            var drivesTask = _client.GetDrivesAsync(_lifetime.Token);
            var drives = GetNavigationDrives(await drivesTask);
            IReadOnlyList<SpecialLocationDto> specials;
            try { specials = await specialTask; }
            catch { specials = []; }

            if (!StillCurrent()) return;
            initialDrives = drives;
            Nodes.Clear();

            // (1) 主目录组节点：静态填充快捷入口（不含 dummy child，叶子节点点击直接导航，不挂 ExpandRequested）。
            // 与 Windows 11 File Explorer Home 节点行为一致：展开=精选快捷入口；点击组节点本身=导航到家目录（右侧网格列全部子项）。
            var homeEntry = specials.FirstOrDefault(s => s.Kind == SpecialFolderKind.Home);
            TreeNodeModel? homeGroup = null;
            if (homeEntry is not null)
            {
                homeGroup = new TreeNodeModel(LocalizedText.Get("explorer.home"), homeEntry.Path, iconKind: TreeNodeIconKind.Home);
                foreach (var s in specials.Where(s => s.Kind != SpecialFolderKind.Home))
                {
                    var icon = s.Kind switch
                    {
                        SpecialFolderKind.Desktop   => TreeNodeIconKind.Desktop,
                        SpecialFolderKind.Documents => TreeNodeIconKind.Documents,
                        SpecialFolderKind.Downloads => TreeNodeIconKind.Downloads,
                        SpecialFolderKind.Pictures  => TreeNodeIconKind.Pictures,
                        SpecialFolderKind.Music      => TreeNodeIconKind.Music,
                        SpecialFolderKind.Videos     => TreeNodeIconKind.Videos,
                        _ => TreeNodeIconKind.Folder
                    };
                    // 快捷入口叶子节点：不 AddDummyChild、不挂 ExpandRequested（点击直接导航）
                    homeGroup.Children.Add(new TreeNodeModel(s.Name, s.Path, iconKind: icon));
                }
                Nodes.Add(homeGroup);
            }

            // (2) 此电脑节点：保留盘符列表 + dummy child 懒加载（与原 Jaya 逻辑一致）
            var thisPc = new TreeNodeModel(LocalizedText.Get("explorer.computer"), null,
                iconKind: TreeNodeIconKind.Computer, isComputer: true);
            thisPc.ExpandRequested = OnNodeExpandRequested;
            foreach (var d in drives)
            {
                var node = new TreeNodeModel(d.Name, d.Path,
                    iconKind: TreeNodeIconKind.Drive, isDrive: true);
                node.AddDummyChild();
                node.ExpandRequested = OnNodeExpandRequested;
                thisPc.Children.Add(node);
            }
            Nodes.Add(thisPc);


            if (homeGroup is not null) homeGroup.IsExpanded = true;
            thisPc.IsExpanded = true;
            StatusText = LocalizedText.Ref("explorer.status.root_ready", drives.Count, specials.Count);
        }
        catch (Exception) { if (StillCurrent()) StatusText = LocalizedText.Ref("explorer.status.load_failed"); }
        finally { IsBusy = false; }
        if (IsPickerMode && StillCurrent())
        {
            var directory = _initialDirectory ?? _usageMemory?.Directory(_memoryPurpose + ":" + _pickerOptions!.Mode, true);
            // Restore directly, bypassing the interactive elevation retry.
            if (directory is not null && await NavigateToAsyncCore(directory)) return;
            if (!StillCurrent()) return;
            var home = Nodes.FirstOrDefault(n => n.IconKind == TreeNodeIconKind.Home)?.Path;
            if (home is not null && !PathEquals(home, directory) && await NavigateToAsyncCore(home)) return;
            if (StillCurrent()) await NavigateToAsyncCore(null, initialDrives: initialDrives);
        }
    }

    private async Task OnNodeExpandRequested(TreeNodeModel node)
    {
        if (node.IsComputer || string.IsNullOrEmpty(node.Path)) { node.MarkChildrenLoaded(); return; }
        if (_disposed || node.IsLoading) return;
        node.IsLoading = true;
        try
        {
            var dir = await _client.GetDirectoryAsync(node.Path, _lifetime.Token);
            if (_disposed) return;
            node.Children.Clear();
            foreach (var sub in dir.Directories)
            {
                var child = new TreeNodeModel(sub.Name, sub.Path, iconKind: TreeNodeIconKind.Folder);
                child.AddDummyChild();
                child.ExpandRequested = OnNodeExpandRequested;
                node.Children.Add(child);
            }
            node.MarkChildrenLoaded();
        }
        catch (Exception)
        {
            // 展开操作由 TreeNodeModel 以 fire-and-forget 方式发起，不能让异常丢失，
            // 否则权限、网络或服务端错误都会表现为一个无法展开的空节点。
            if (!_disposed) StatusText = LocalizedText.Ref("explorer.status.path_load_failed", node.Path);
        }
        finally { node.IsLoading = false; }
    }

    partial void OnSelectedNodeChanged(TreeNodeModel? value)
    {
        // 同步设置 SelectedNode 时抑制反向导航（避免循环 + 重复历史入栈）
        if (_isSyncingTreeSelection) return;
        // Unloaded tree nodes contain a dummy child solely to show the expand glyph.
        // Its path is null, which used to be interpreted as the Computer root and
        // therefore replaced the current directory with the drive list.
        if (value is null || value.IsPlaceholder) return;
        if (value.IsNetwork)
        {
            // 网络占位：当前不实现浏览，仅状态栏提示，不导航
            StatusText = LocalizedText.Ref("explorer.status.network_not_implemented");
            return;
        }
        _ = value.IsComputer ? NavigateToAsync(null) : NavigateToAsync(value.Path);
    }

    partial void OnAddressbarPathChanged(string? value)
    {
        if (IsPickerMode)
        {
            _typedOpenName = false;
            OnPropertyChanged(nameof(ShowInvalidSaveName));
            OnPropertyChanged(nameof(HasPendingPickerAddress));
            OnPropertyChanged(nameof(ShowPickerEmptyState));
            ConfirmPickerCommand.NotifyCanExecuteChanged();
        }
        if (!_isSwitchingTabs && ActiveTab is { } tab) tab.Path = value;
        // AddressbarPath is the committed location; the editable draft lives in AddressInput.
        // Synchronize the tree after a successful directory load, not from property notifications.
        GoUpCommand.NotifyCanExecuteChanged();
        OpenTerminalCommand.NotifyCanExecuteChanged();
        PasteCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanGoUp));
    }

    partial void OnSelectedEntryChanged(FileSystemEntryDto? value)
    {
        if (value is not null && _hiddenMutation is { } pending) StatusText = pending.Success;
        NotifySelectionCommands();
        OpenTerminalCommand.NotifyCanExecuteChanged();
        ConfirmPickerCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasSelection));
        if (IsPickerMode && !AllowMultipleFiles)
        {
            SelectedEntries.Clear();
            if (value is not null) SelectedEntries.Add(value);
            UpdatePickerEntryName();
        }
    }

    partial void OnIsBusyChanged(bool value)
    {
        if (IsPickerMode)
        {
            OnPropertyChanged(nameof(IsPickerNameReadOnly));
            if (value) ConfirmPickerCommand.Cancel();
            ConfirmPickerCommand.NotifyCanExecuteChanged();
        }
        OnPropertyChanged(nameof(CanChangeTabs));
        NewTabCommand.NotifyCanExecuteChanged();
        CloseTabCommand.NotifyCanExecuteChanged();
        SaveDefaultViewCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(ShowPickerEmptyState));
        OnPropertyChanged(nameof(HasSelection));
        NotifySelectionCommands();
        PasteCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedFilterChanged(ExplorerFileFilter? value)
    {
        if (!_pickerInitialized || !IsFilePickerMode || _disposed) return;
        ApplyEntryFilter();
        if (!IsBusy) _ = ReloadCurrentDirectoryAsync();
    }

    partial void OnPickerEntryNameChanged(string value)
    {
        OnPropertyChanged(nameof(ShowInvalidSaveName));
        if (_pickerLookupFailed && HasPickerListing) ShowPickerCounts();
        if (_isUpdatingPickerText) return;
        _typedOpenName = IsFilePickerMode && !IsSaveFilePickerMode && !string.IsNullOrEmpty(value);
        ConfirmPickerCommand.Cancel();
        SelectedEntries.Clear();
        ConfirmPickerCommand.NotifyCanExecuteChanged();
    }

    // ---- 导航 ----

    private CancellationTokenSource? _addressRead;

    public Task NavigateToAsync(string? path) => NavigateLocationAsync(path, fromAddress: false);

    private void RememberVisit()
    {
        if (IsPickerMode || IsShowingCachedFiles || _historyIndex < 0) return;
        var visit = _history[_historyIndex];
        if (!PathEquals(visit.Path, AddressbarPath)) return;
        var selected = GetSelectedEntries();
        var anchor = selected.Count == 0 ? CaptureViewportAnchor?.Invoke() : null;
        _history[_historyIndex] = visit with
        {
            Selection = selected.Select(entry => (entry.Path, entry.Type)).ToArray(),
            ViewportAnchor = anchor is null ? null : (anchor.Path, anchor.Type)
        };
    }

    private void RestoreVisit()
    {
        if (IsPickerMode || IsShowingCachedFiles || _historyIndex < 0) return;
        var visit = _history[_historyIndex];
        if (!PathEquals(visit.Path, AddressbarPath)) return;
        if (visit.Selection.Count == 0)
        {
            if (visit.ViewportAnchor is { } anchor &&
                Entries.FirstOrDefault(entry => (entry.Path, entry.Type) == anchor) is { } row)
                RevealViewportAnchor?.Invoke(row);
            return;
        }
        RestoreSelection(visit.Selection);
    }

    private void RestoreSelection(IEnumerable<(string Path, FileSystemEntryType Type)> selected)
    {
        var wanted = selected.ToHashSet();
        var visible = Entries.Where(entry => wanted.Contains((entry.Path, entry.Type))).ToArray();
        if (visible.Length == 0) return;
        SelectedEntry = visible[0];
        UpdatePickerSelection(visible);
        OnPropertyChanged(nameof(SelectedEntries));
    }

    private async Task NavigateLocationAsync(string? path, bool fromAddress)
    {
        if (_isSwitchingTabs) return;
        RememberVisit();
        var navigated = await NavigateToAsyncCore(path, interactive: true, fromAddress: fromAddress,
            revealOrigin: !fromAddress);
        if (!navigated) return;
        if (_historyIndex >= 0 && PathEquals(_history[_historyIndex].Path, AddressbarPath)) return;
        if (_historyIndex < _history.Count - 1)
            _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
        _history.Add(new(AddressbarPath, [], null));
        _historyIndex = _history.Count - 1;
        RefreshHistoryCommands();
    }

    private async Task<bool> NavigateToAsyncCore(string? path, bool batchRefresh = false, bool tabSwitch = false, bool forceRefresh = false, bool interactive = false,
        IReadOnlyList<DriveDto>? initialDrives = null, bool fromAddress = false, bool preserveVisit = false, bool revealOrigin = false)
    {
        // Keep the committed location and listing intact until the server accepts navigation.
        // Ignore overlapping navigation while a request (including tree synchronization) is active.
        if (_disposed || (_isSwitchingTabs && !tabSwitch) || _isNavigating || _isRenameBusy || (IsBatchActive && !batchRefresh)) return false;
        _hiddenMutation = null;
        var scope = FileListCacheScope?.Invoke();
        if (scope != _listingScope)
        {
            _listingScope = scope;
            _filterOrigins.Clear();
            // A path can identify unrelated files in a different session or workspace.
            for (var i = 0; i < _history.Count; i++) _history[i] = _history[i] with { Selection = [], ViewportAnchor = null };
            foreach (var tab in Tabs)
                tab.Navigation = tab.Navigation with
                {
                    History = tab.Navigation.History.Select(visit => visit with { Selection = [], ViewportAnchor = null }).ToArray()
                };
            ClearDirectoryReadings();
        }
        var generation = ++_listingGeneration;
        if (batchRefresh) _listingCache.Clear();
        if (FileListCacheEnabled && !forceRefresh && _listingCache.TryGet(path ?? "\0roots", out var cached))
        {
            ApplyCachedDirectory(cached);
            _cacheRefreshTask = RevalidateDirectoryAsync(path, generation);
            return true;
        }
        using var addressRead = fromAddress ? CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token) : null;
        _addressRead = addressRead;
        var token = addressRead?.Token ?? _lifetime.Token;
        // Some providers finish a read even after cancellation. Detach only address lookups.
        Task<T> AwaitRead<T>(Task<T> read) => addressRead is null ? read : read.WaitAsync(token);
        _isNavigating = true;
        var wasBusy = IsBusy;
        IsBusy = true;
        try
        {
            var loaded = new List<FileSystemEntryDto>();
            string? confirmedPath;
            LocalizedStatus status;
            if (path is null)
            {
                var drives = initialDrives ?? GetNavigationDrives(await AwaitRead(_client.GetDrivesAsync(token)));
                if (token.IsCancellationRequested || _disposed || (IsPickerMode && generation != _listingGeneration) || FileListCacheScope?.Invoke() != scope) return false;
                loaded.AddRange(drives.Select(ToDriveEntry));
                if (FileListCacheEnabled) _listingCache.Put("\0roots", new DirectoryDto("", "", FileSystemEntryType.Drive,
                    loaded.ToArray(), [], null, null), loaded.Count);
                confirmedPath = null;
                status = LocalizedText.Ref("explorer.status.drives_ready", drives.Count);
            }
            else
            {
                bool StillCurrent() => !token.IsCancellationRequested && !_disposed && generation == _listingGeneration &&
                    FileListCacheScope?.Invoke() == scope && (_usageMemory?.IsCurrent ?? true);
                DirectoryDto dir;
                try
                {
                    dir = await AwaitRead(_client.GetDirectoryAsync(path, token));
                }
                catch (RelaxKonOsAuthException ex) when (interactive &&
                    ex.Type.EndsWith("/elevation-required", StringComparison.Ordinal))
                {
                    // Keep navigation locked during the prompt. A second refusal is a normal read failure.
                    if (!StillCurrent()) return false;
                    if (RequestFileElevationAsync is null || !await RequestFileElevationAsync(path, FileElevationCapability.Read))
                        throw;
                    if (!StillCurrent()) return false;
                    dir = await AwaitRead(_client.GetDirectoryAsync(path, token));
                }
                if (!StillCurrent()) return false;
                if (FileListCacheEnabled) _listingCache.Put(dir.Path, dir, dir.Directories.Count + dir.Files.Count);
                loaded.AddRange(dir.Directories);
                if (!IsFolderPickerMode)
                    loaded.AddRange(dir.Files
                        .Select(f => new FileSystemEntryDto(f.Path, f.Name, f.Size, FileSystemEntryType.File,
                            f.Created, f.Modified, f.Accessed, f.IsHidden, f.IsSystem, f.MimeType)));
                confirmedPath = dir.Path;
                status = LocalizedText.Ref("explorer.status.directory_ready", dir.Directories.Count, dir.Files.Count);
            }
            if (_usageMemory is not null && !_usageMemory.IsCurrent) return false;
            _addressRead = null;
            var origin = AddressbarPath;
            var locationChanged = !PathEquals(origin, confirmedPath);
            // Capture the latest selection and viewport only once the new listing is ready.
            var restore = preserveVisit && !locationChanged && !IsShowingCachedFiles && !IsPickerMode;
            // Manual refresh preserves what the user is reading, even when the selection is offscreen.
            var reading = restore ? CaptureViewportAnchor?.Invoke() : null;
            var atStart = reading is not null && ReferenceEquals(Entries.FirstOrDefault(), reading);
            var selection = restore ? GetSelectedEntries() : null;
            IsShowingCachedFiles = false;
            CancelRename();
            _directoryEntries.Clear();
            _directoryEntries.AddRange(loaded);
            HasPickerListing = IsPickerMode;
            AddressbarPath = confirmedPath;
            AddressInput = confirmedPath;
            IsEditingAddress = false;
            if (locationChanged) SearchText = string.Empty;
            ApplyEntryFilter();
            // A breadcrumb may skip several levels. Match the actual child of the
            // confirmed directory, never a similarly named file or a hidden row.
            if (revealOrigin && locationChanged && origin is not null &&
                ExplorerPath.IsAncestorOrEqual(confirmedPath, origin))
            {
                var child = Entries.FirstOrDefault(entry => entry.Type == FileSystemEntryType.Directory &&
                    ExplorerPath.IsAncestorOrEqual(entry.Path, origin));
                if (child is not null)
                {
                    // Browsing back must never change a picker's pending file or save name.
                    if (IsPickerMode) RevealViewportAnchor?.Invoke(child);
                    else RestoreSelection([(child.Path, child.Type)]);
                }
            }
            if (restore)
            {
                if (selection is { Count: > 0 }) RestoreSelection(selection.Select(entry => (entry.Path, entry.Type)));
                if (reading is not null)
                {
                    var target = atStart ? Entries.FirstOrDefault() :
                        Entries.FirstOrDefault(entry => entry.Path == reading.Path && entry.Type == reading.Type);
                    if (target is not null) RevealViewportAnchor?.Invoke(target);
                }
            }
            UpdatePickerEntryName();
            UpdateBreadcrumbs();
            ShowListingStatus(status);
            await SyncTreeSelectionAsync(confirmedPath);
            return true;
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested && !_disposed && generation == _listingGeneration && FileListCacheScope?.Invoke() == scope)
                ReportDirectoryFailure(path, ex);
            return false;
        }
        finally
        {
            _addressRead = null;
            _isNavigating = false;
            IsBusy = wasBusy;
        }
    }

    private void ApplyCachedDirectory(DirectoryDto directory)
    {
        var confirmedPath = directory.Path.Length == 0 ? null : directory.Path;
        var changed = !PathEquals(AddressbarPath, confirmedPath);
        CancelRename(); _directoryEntries.Clear(); _directoryEntries.AddRange(directory.Directories);
        if (!IsFolderPickerMode) _directoryEntries.AddRange(directory.Files
            .Select(file => new FileSystemEntryDto(file.Path, file.Name, file.Size, FileSystemEntryType.File,
                file.Created, file.Modified, file.Accessed, file.IsHidden, file.IsSystem, file.MimeType)));
        AddressbarPath = AddressInput = confirmedPath; IsEditingAddress = false;
        if (changed) SearchText = string.Empty;
        HasPickerListing = IsPickerMode;
        ApplyEntryFilter(); UpdatePickerEntryName(); UpdateBreadcrumbs();
        IsShowingCachedFiles = true;
        StatusText = LocalizedText.Ref("explorer.cache.refreshing");
    }

    private async Task RevalidateDirectoryAsync(string? path, long generation)
    {
        var scope = _listingScope;
        try
        {
            var directory = path is not null ? await _client.GetDirectoryAsync(path, _lifetime.Token)
                : new DirectoryDto("", "", FileSystemEntryType.Drive,
                    GetNavigationDrives(await _client.GetDrivesAsync(_lifetime.Token)).Select(ToDriveEntry).ToArray(), [], null, null);
            if (_disposed || generation != _listingGeneration || FileListCacheScope?.Invoke() != scope || !FileListCacheEnabled || IsBusy || IsRenaming || IsBatchActive) return;
            _listingCache.Put(path ?? "\0roots", directory, directory.Directories.Count + directory.Files.Count);
            ApplyCachedDirectory(directory); IsShowingCachedFiles = false;
            ShowListingStatus(path is null ? LocalizedText.Ref("explorer.status.drives_ready", directory.Directories.Count)
                : LocalizedText.Ref("explorer.status.directory_ready", directory.Directories.Count, directory.Files.Count));
            await SyncTreeSelectionAsync(path is null ? null : directory.Path);
        }
        catch (Exception error)
        {
            if (_disposed || generation != _listingGeneration || FileListCacheScope?.Invoke() != scope) return;
            ReportDirectoryFailure(path, error);
        }
    }

    private void ClearDirectoryReadings()
    {
        _typedOpenName = false;
        HasPickerListing = false;
        _listingCache.Clear();
        CancelRename();
        _directoryEntries.Clear();
        ApplyEntryFilter();
        IsShowingCachedFiles = false;
    }

    private void ReportDirectoryFailure(string? path, Exception error)
    {
        var sameLocation = PathEquals(AddressbarPath, path);
        if (sameLocation) HasPickerListing = false;
        if (error is RelaxKonOsAuthException { Status: 401 or 403 } or UnauthorizedAccessException)
        {
            if (sameLocation || error is RelaxKonOsAuthException { Status: 401 }) ClearDirectoryReadings();
            else _listingCache.Clear();
            StatusText = LocalizedText.Ref("explorer.status.directory_denied");
        }
        else
        {
            StatusText = LocalizedText.Ref(sameLocation && _directoryEntries.Any(IsVisibleEntry)
                ? "explorer.cache.refresh_failed" : "explorer.status.load_failed");
        }
    }

    // ---- 树选中同步（防循环） ----

    /// <summary>路径变化后反向同步树选中：找到对应节点，必要时逐级懒加载祖先，最终设 SelectedNode。
    /// 失败不抛（找不到时保持原选中，不阻塞右侧网格已展示内容）。</summary>
    private async Task SyncTreeSelectionAsync(string? path)
    {
        if (_isSyncingTreeSelection) return;
        // 早退：当前已选中节点的 path 与目标一致（如树点击触发的导航场景，避免冗余查找）
        if (SelectedNode is { } current && PathEquals(current.Path, path)) return;

        _isSyncingTreeSelection = true;
        try
        {
            var node = await FindAndExpandNodeAsync(path);
            if (PathEquals(AddressbarPath, path) && node is not null && !ReferenceEquals(SelectedNode, node))
                SelectedNode = node;   // 触发 OnSelectedNodeChanged，但被 _isSyncingTreeSelection 抑制
        }
        finally { _isSyncingTreeSelection = false; }
    }

    /// <summary>查找路径对应的树节点，必要时逐级懒加载祖先。返回 null 表示未找到（不抛）。</summary>
    private async Task<TreeNodeModel?> FindAndExpandNodeAsync(string? path)
    {
        // null 路径 → 选 "此电脑" 节点（与 NavigateToAsync(null) 的盘符聚合视图对应）
        if (string.IsNullOrEmpty(path))
            return Nodes.FirstOrDefault(n => n.IsComputer);

        // 1) 先在顶层根节点与其快捷入口叶子里精确匹配（O(1) 命中主目录组节点 / 桌面 / 文档等）
        foreach (var root in Nodes)
        {
            if (!root.IsPlaceholder && PathEquals(root.Path, path))
                return root;
            foreach (var child in root.Children)
                if (!child.IsPlaceholder && PathEquals(child.Path, path))
                    return child;
        }

        // 2) 否则按路径分段从"此电脑"下的盘符节点下钻，逐级懒加载祖先
        var thisPc = Nodes.FirstOrDefault(n => n.IsComputer);
        if (thisPc is null) return null;
        foreach (var drive in thisPc.Children)
        {
            if (drive.IsPlaceholder) continue;
            // 仅当下钻起点是目标路径的祖先时才进入（避免对每个盘符都展开）
            if (!ExplorerPath.IsAncestorOrEqual(drive.Path, path)) continue;
            var found = await DescendAsync(drive, path);
            if (found is not null) return found;
        }
        return null;

        async Task<TreeNodeModel?> DescendAsync(TreeNodeModel start, string target)
        {
            var current = start;
            while (current is not null && !PathEquals(current.Path, target))
            {
                // 若子节点未懒加载：直接调 OnNodeExpandRequested 并 await（绕过 IsExpanded setter 的 fire-and-forget）
                if (!current.HasLoadedChildren && current.ExpandRequested is not null)
                {
                    await OnNodeExpandRequested(current);
                    current.IsExpanded = true;   // 加载已完成，setter 检测 _hasLoadedChildren 不再 Invoke
                }
                current = current.Children.FirstOrDefault(c =>
                    !c.IsPlaceholder && ExplorerPath.IsAncestorOrEqual(c.Path, target));
            }
            return PathEquals(current?.Path, target) ? current : null;
        }
    }

    // ---- 路径规范化辅助 ----

    private static bool PathEquals(string? a, string? b)
        => ExplorerPath.Equal(a, b);

    // The server filters pseudo mounts and evaluates access for the current session.
    // Preserve independently browsable mounted disks rather than collapsing Linux to '/'.
    private static IReadOnlyList<DriveDto> GetNavigationDrives(IReadOnlyList<DriveDto> drives)
        => drives.Where(d => d.IsReady && d.IsBrowsable).ToArray();

    private static FileSystemEntryDto ToDriveEntry(DriveDto drive)
        => new(drive.Path, drive.Name, drive.TotalSize, FileSystemEntryType.Drive, null, null, null, false, false, null)
        { AvailableFreeSpace = drive.AvailableFreeSpace };
    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private Task GoBackAsync() => CanGoBack ? VisitAsync(_historyIndex - 1) : Task.CompletedTask;

    [RelayCommand(CanExecute = nameof(CanGoForward))]
    private Task GoForwardAsync() => CanGoForward ? VisitAsync(_historyIndex + 1) : Task.CompletedTask;

    private async Task VisitAsync(int index)
    {
        RememberVisit();
        if (await NavigateToAsyncCore(_history[index].Path, interactive: true, revealOrigin: IsPickerMode))
        {
            _historyIndex = index;
            RestoreVisit();
        }
        RefreshHistoryCommands();
    }

    [RelayCommand(CanExecute = nameof(CanGoUp))]
    private async Task GoUpAsync()
    {
        if (string.IsNullOrEmpty(AddressbarPath)) return;
        var parent = ExplorerBreadcrumb.ParentPath(AddressbarPath);
        await NavigateToAsync(string.IsNullOrEmpty(parent) ? null : parent);
    }

    [RelayCommand]
    private Task RefreshAsync() => ReloadCurrentDirectoryAsync(manual: true);

    private async Task ReloadCurrentDirectoryAsync(bool manual = false)
    {
        _listingCache.Clear();
        await NavigateToAsyncCore(_history.Count > 0 ? _history[_historyIndex].Path : AddressbarPath,
            forceRefresh: true, interactive: manual, preserveVisit: manual);
    }

    /// <summary>地址栏回车跳转。</summary>
    public async Task AddressbarGoAsync(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) { await NavigateLocationAsync(null, fromAddress: true); return; }
        path = path.Trim();
        if (ExplorerPath.IsWindows(path) && path.Length == 2) path += "\\";
        if (!ExplorerPath.IsAbsolute(path) && !string.IsNullOrEmpty(AddressbarPath))
            path = ExplorerPath.Resolve(AddressbarPath, path);
        await NavigateLocationAsync(path, fromAddress: true);
    }

    private void RefreshHistoryCommands()
    {
        GoBackCommand.NotifyCanExecuteChanged();
        GoForwardCommand.NotifyCanExecuteChanged();
        GoUpCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanGoUp));
    }
}
