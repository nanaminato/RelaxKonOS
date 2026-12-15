using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RelaxKonOS.AppSDK;
using RelaxKonOS.UI.FileBrowser;
using RelaxKonOS.UI.Imaging;

namespace RelaxKonOS.UI.SshFiles.Views;

internal partial class SshFileBrowserView
{
    private readonly DirectoryListingCache<SshFileEntry[]> _listingCache = new();
    private long _listingGeneration;
    private long _attachmentVersion;
    private bool _readingDirectory;
    private ISshFileConnection? _cacheEndpoint;
    private bool _showingCachedFiles;
    internal bool IsShowingCachedFiles => _showingCachedFiles;

    private async void Back_Click(object? sender, RoutedEventArgs e) => await BackAsync();
    private async void Forward_Click(object? sender, RoutedEventArgs e) => await ForwardAsync();
    private async void Up_Click(object? sender, RoutedEventArgs e) => await NavigateAsync(ParentPath(_path));
    private async void Refresh_Click(object? sender, RoutedEventArgs e) => await RefreshAsync();

    private CancellationTokenSource? _addressWait;

    private async void AddressBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None)
        {
            if (e.Key is Key.Escape or Key.Enter) e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            _addressWait?.Cancel();
            SetAddressEditing(false);
            _presentation.Focus();
            return;
        }
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        if (_busy || AddressBox.IsReadOnly) return;
        var requestedPath = AddressBox.Text;
        if (string.IsNullOrEmpty(requestedPath))
        {
            SetAddressEditing(false);
            _presentation.Focus();
            return;
        }

        var attachment = _attachmentVersion;
        var endpoint = _session.Connection;
        using var wait = new CancellationTokenSource();
        _addressWait = wait;
        AddressBox.IsReadOnly = true;
        try
        {
            var opened = await NavigateAsync(requestedPath, addressWait: wait.Token);
            if (wait.IsCancellationRequested || attachment != _attachmentVersion || !AddressBox.IsVisible ||
                !ReferenceEquals(endpoint, _session.Connection)) return;
            if (opened)
            {
                SetAddressEditing(false);
                _presentation.Focus();
            }
            else
            {
                AddressBox.Text = requestedPath;
                AddressBox.SelectAll();
            }
        }
        finally
        {
            if (ReferenceEquals(_addressWait, wait)) _addressWait = null;
            if (attachment == _attachmentVersion) AddressBox.IsReadOnly = false;
        }
    }

    private void EditAddress_Click(object? sender, RoutedEventArgs e) => SetAddressEditing(true);

    private void AddressBox_LostFocus(object? sender, RoutedEventArgs e) => SetAddressEditing(false);

    private void SetAddressEditing(bool editing)
    {
        if (!editing || !AddressBox.IsVisible) AddressBox.Text = _path;
        AddressBox.IsVisible = editing;
        AddressDisplay.IsVisible = !editing;
        if (!editing) return;
        AddressBox.Focus();
        AddressBox.SelectAll();
    }

    private async void Breadcrumb_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path }) await NavigateAsync(path);
    }

    private async void NavigationTree_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingTreeSelection || _busy || NavigationTree.SelectedItem is not TreeNodeModel { Path: { } path } node
            || node.IsPlaceholder) return;
        await NavigateAsync(path);
    }

    private async Task<bool> NavigateAsync(string path, bool addHistory = true, bool forceRefresh = false,
        CancellationToken addressWait = default)
    {
        var endpoint = _session.Connection;
        if (_busy || endpoint is null) return false;
        if (!ReferenceEquals(_cacheEndpoint, endpoint))
        { _cacheEndpoint = endpoint; _listingCache.Clear(); }
        var generation = ++_listingGeneration;
        var cachePath = path.StartsWith('/') ? path : path == "." ? _path : Child(_path, path);
        if (CacheListingsMenu.IsChecked == true && !forceRefresh && _listingCache.TryGet(cachePath, out var cached))
        {
            CommitListing(cachePath, CloneEntries(cached), addHistory);
            _showingCachedFiles = true;
            StatusMessage = SshStatus.Key("explorer.cache.refreshing");
            _ = RevalidateDirectoryAsync(cachePath, generation);
            return true;
        }
        CancelRename();
        var attachment = _attachmentVersion;
        bool IsCurrent() => attachment == _attachmentVersion && ReferenceEquals(endpoint, _session.Connection);
        _readingDirectory = true;
        _busy = true;
        UpdateControls();
        var previousStatus = StatusMessage;
        StatusMessage = SshStatus.Key("ssh_files.loading", "Loading…");
        try
        {
            var requested = path == "." || path.StartsWith('/') ? path : Child(_path, path);
            // The SSH transport may keep reading. Only a completed, current wait can commit a listing.
            var read = _session.ReadDirectoryAsync(endpoint, requested, resolvePath: true);
            var (absolute, items) = await read.WaitAsync(addressWait);
            addressWait.ThrowIfCancellationRequested();
            if (!IsCurrent()) return false;
            var entries = ToEntries(items);
            if (CacheListingsMenu.IsChecked == true) _listingCache.Put(absolute, CloneEntries(entries), entries.Length);
            _showingCachedFiles = false;
            CommitListing(absolute, entries, addHistory, preserveViewport: forceRefresh);
            InitializeNavigationTree();
            await SyncNavigationTreeAsync();
            if (!IsCurrent()) return false;
            StatusMessage = "";
            return true;
        }
        catch (OperationCanceledException) when (addressWait.IsCancellationRequested)
        {
            if (IsCurrent()) StatusMessage = previousStatus;
            return false;
        }
        catch (Exception ex)
        {
            if (!IsCurrent()) return false;
            AddressBox.Text = _path;
            ReportDirectoryFailure(cachePath, ex);
            return false;
        }
        finally
        {
            if (attachment == _attachmentVersion)
            {
                _readingDirectory = false;
                _busy = false;
                if (!IsCurrent()) StatusMessage = "";
                CaptureActiveTab();
                UpdateControls();
            }
        }
    }

    private void CommitListing(string absolute, SshFileEntry[] entries, bool addHistory, bool preserveViewport = false)
    {
        CancelRename();
        if (_hiddenResult is not null) StatusMessage = "";
        var origin = _path;
        var anchor = preserveViewport && _path == absolute
            ? _presentation.CaptureViewportAnchor<SshFileEntry>() : null;
        // At the beginning, show new leading entries instead of scrolling past them.
        if (anchor is not null && ReferenceEquals(anchor, EntriesGrid.ItemsSource.Cast<SshFileEntry>().FirstOrDefault()))
            anchor = null;
        if (_path != absolute)
        {
            _activeTab.FilterOrigin = null;
            _presentation.ClearSelection();
        }
        _path = absolute;
        _homePath ??= _path;
        AddressBox.Text = _path;
        BuildBreadcrumbs();
        _entries = entries;
        _activeTab.Path = _path;
        if (addHistory && (_historyIndex < 0 || _history[_historyIndex] != _path))
        {
            _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
            _history.Add(_path);
            _historyIndex = _history.Count - 1;
        }
        ApplyView();
        var prefix = absolute.TrimEnd('/') + "/";
        if (origin.Length > prefix.Length && origin.StartsWith(prefix, StringComparison.Ordinal))
        {
            // Resolve the direct child once, including when breadcrumbs skip levels.
            var separator = origin.IndexOf('/', prefix.Length);
            var childPath = separator < 0 ? origin : origin[..separator];
            var child = EntriesGrid.ItemsSource.Cast<SshFileEntry>().FirstOrDefault(entry =>
                entry.IsDirectory && !entry.IsLink && entry.Path == childPath);
            if (child is not null) _presentation.RevealViewportAnchor(child);
        }
        if (anchor is not null && entries.FirstOrDefault(entry => entry.Path == anchor.Path &&
            entry.IsDirectory == anchor.IsDirectory && entry.IsLink == anchor.IsLink) is { } current)
            _presentation.RevealViewportAnchor(current);
        CaptureActiveTab();
        UpdateControls();
    }

    private SshFileEntry[] CloneEntries(IEnumerable<SshFileEntry> entries) => entries
        .Select(entry => new SshFileEntry(entry.Name, entry.Path, entry.IsDirectory, entry.IsLink, entry.Size, entry.Modified, _language)).ToArray();

    private SshFileEntry[] ToEntries(IEnumerable<SshDirectoryItem> items) => items
        .Select(item => new SshFileEntry(item.Name, item.Path, item.IsDirectory, item.IsLink, item.Size, item.Modified, _language)).ToArray();

    private async Task RevalidateDirectoryAsync(string path, long generation)
    {
        var endpoint = _session.Connection;
        try
        {
            if (endpoint is null) throw new InvalidOperationException("SSH session ended.");
            var (_, items) = await _session.ReadDirectoryAsync(endpoint, path);
            if (generation != _listingGeneration || _busy || _editingEntry is not null || !ReferenceEquals(endpoint, _session.Connection) || CacheListingsMenu.IsChecked != true) return;
            var entries = ToEntries(items);
            _listingCache.Put(path, CloneEntries(entries), entries.Length);
            _showingCachedFiles = false; CommitListing(path, entries, false, preserveViewport: true); StatusMessage = "";
        }
        catch (Exception error)
        {
            if (generation != _listingGeneration || _busy || !ReferenceEquals(endpoint, _session.Connection)) return;
            ReportDirectoryFailure(path, error);
        }
    }

    private void ReportDirectoryFailure(string path, Exception error)
    {
        var disconnected = !_session.IsConnected;
        if (disconnected || error is SshDirectoryAccessDeniedException)
        {
            _listingCache.Clear();
            foreach (var tab in _tabs)
                if (disconnected || tab.Path == path)
                {
                    tab.Entries = [];
                    tab.Selection.Clear();
                    tab.ViewportAnchor = null;
                    tab.FilterOrigin = null;
                    tab.IsStale = false;
                }
            if (disconnected || path == _path)
            {
                CancelRename();
                _presentation.ClearSelection();
                _entries = [];
                _showingCachedFiles = false;
                ApplyView();
                CaptureActiveTab();
                UpdateControls();
            }
            StatusMessage = disconnected
                ? SshStatus.Key("ssh_files.disconnected", "SSH disconnected. Reconnect to continue.")
                : SshStatus.Key("ssh_files.directory_denied", "You don't have permission to open this folder.");
            return;
        }

        if (path == _path && _entries.Length > 0)
        {
            _showingCachedFiles = true;
            _activeTab.IsStale = true;
            StatusMessage = StaleDirectoryMessage();
        }
        else StatusMessage = SshStatus.Key("ssh_files.open_failed", "Unable to open folder");
    }

    private static SshStatus StaleDirectoryMessage() =>
        SshStatus.Key("explorer.cache.refresh_failed", "Refresh failed. Files may be out of date. Try again.");

    private void CacheListings_Click(object? sender, RoutedEventArgs e)
    {
        var refresh = _showingCachedFiles;
        _listingGeneration++; _listingCache.Clear();
        if (refresh) _ = RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        _listingGeneration++; _listingCache.Clear();
        if (await NavigateAsync(_path, false, forceRefresh: true))
            await RebuildNavigationTreeAsync();
    }

    private void InitializeNavigationTree()
    {
        if (_homeNode is not null) return;
        _homeNode = CreateTreeNode(T("ssh_files.home", "Home"), _homePath ?? _path, TreeNodeIconKind.Home);
        _rootNode = CreateTreeNode(T("ssh_files.root", "Root"), "/", TreeNodeIconKind.Drive);
        _navigationNodes.Add(_homeNode);
        _navigationNodes.Add(_rootNode);
    }

    private TreeNodeModel CreateTreeNode(string label, string path, TreeNodeIconKind iconKind)
    {
        var node = new TreeNodeModel(label, path, iconKind);
        node.AddDummyChild();
        node.ExpandRequested = LoadTreeChildrenAsync;
        return node;
    }

    private void BuildBreadcrumbs()
    {
        BreadcrumbsHost.Children.Clear();
        var basePath = _homePath;
        var label = T("ssh_files.root", "Root");
        var path = "/";
        var remaining = _path.Trim('/');

        if (basePath is not null && IsAtOrWithin(basePath, _path))
        {
            label = T("ssh_files.home", "Home");
            path = basePath;
            remaining = _path[basePath.Length..].Trim('/');
        }

        AddBreadcrumb(label, path);
        foreach (var segment in remaining.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            path = path == "/" ? "/" + segment : path.TrimEnd('/') + "/" + segment;
            AddBreadcrumb(segment, path);
        }
        BreadcrumbNavigation.RevealLocation(BreadcrumbScroll);
    }

    private void AddBreadcrumb(string label, string path)
    {
        if (BreadcrumbsHost.Children.Count > 0)
            BreadcrumbsHost.Children.Add(new PathIcon { Width = 10, Height = 10,
                Data = Avalonia.Media.Geometry.Parse("M10 6 L8.59 7.41 L13.17 12 L8.59 16.59 L10 18 L16 12 Z"),
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center, Opacity = 0.5 });
        var text = new TextBlock { Text = label, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis };
        var button = new Button { Content = text, Tag = path, Padding = new Thickness(7, 0),
            Height = 26, MinHeight = 0, Background = Avalonia.Media.Brushes.Transparent, BorderThickness = new Thickness(0) };
        button.Bind(MaxWidthProperty, new Avalonia.Data.Binding("Viewport.Width") { Source = BreadcrumbScroll });
        Avalonia.Automation.AutomationProperties.SetName(button, label);
        ToolTip.SetTip(button, path);
        button.Click += Breadcrumb_Click;
        BreadcrumbsHost.Children.Add(button);
    }

    private async Task RebuildNavigationTreeAsync()
    {
        if (_homeNode is null) return;
        _treeRevision++;
        _treeLoads.Clear();
        _navigationNodes.Clear();
        _homeNode = null;
        _rootNode = null;
        InitializeNavigationTree();
        await SyncNavigationTreeAsync();
    }

    private async Task SyncNavigationTreeAsync()
    {
        if (_homeNode is null || _rootNode is null) return;
        var revision = ++_treeSelectionRevision;
        _syncingTreeSelection = true;
        try
        {
            var current = IsAtOrWithin(_homeNode.Path!, _path) ? _homeNode : _rootNode;
            var remainingPath = _path[current.Path!.Length..].Trim('/');
            foreach (var segment in remainingPath.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                await LoadTreeChildrenAsync(current);
                if (revision != _treeSelectionRevision) return;
                current.IsExpanded = true;
                var child = current.Children.FirstOrDefault(item => string.Equals(item.Label, segment,
                    StringComparison.Ordinal) && !item.IsPlaceholder);
                if (child is null) break;
                current = child;
            }
            NavigationTree.SelectedItem = current;
        }
        finally { if (revision == _treeSelectionRevision) _syncingTreeSelection = false; }
    }

    private async Task LoadTreeChildrenAsync(TreeNodeModel node)
    {
        if (node.HasLoadedChildren || node.Path is null) return;
        if (_treeLoads.TryGetValue(node, out var existing))
        {
            await existing;
            return;
        }

        var load = LoadTreeChildrenCoreAsync(node, _treeRevision);
        _treeLoads[node] = load;
        try { await load; }
        finally { _treeLoads.Remove(node); }
    }

    private async Task LoadTreeChildrenCoreAsync(TreeNodeModel node, int revision)
    {
        var endpoint = _session.Connection;
        if (endpoint is null) return;
        var generation = _listingGeneration;
        node.IsLoading = true;
        try
        {
            var (_, items) = await _session.ReadDirectoryAsync(endpoint, node.Path!);
            if (revision != _treeRevision || !ReferenceEquals(endpoint, _session.Connection)) return;
            var directories = items
                .Where(file => file.IsDirectory && !file.IsLink
                    && (_showHidden || !file.Name.StartsWith('.')))
                .OrderBy(file => file.Name, StringComparer.OrdinalIgnoreCase);

            node.MarkChildrenLoaded();
            foreach (var directory in directories)
                node.Children.Add(CreateTreeNode(directory.Name, directory.Path, TreeNodeIconKind.Folder));
        }
        catch (Exception)
        {
            if (generation == _listingGeneration && revision == _treeRevision && ReferenceEquals(endpoint, _session.Connection) && !_showingCachedFiles)
                StatusMessage = SshStatus.Key("ssh_files.tree_load_failed", "Unable to load folder tree");
        }
        finally { node.IsLoading = false; }
    }

    private Task BackAsync() => MoveInHistoryAsync(_historyIndex - 1);

    private Task ForwardAsync() => MoveInHistoryAsync(_historyIndex + 1);

    private async Task MoveInHistoryAsync(int next)
    {
        if (_busy || next < 0 || next >= _history.Count) return;
        var tab = _activeTab;
        if (!await NavigateAsync(_history[next], false) || !ReferenceEquals(tab, _activeTab)) return;
        _history[next] = _path;
        _historyIndex = next;
        CaptureActiveTab();
        UpdateControls();
    }

    private static string ParentPath(string path)
    {
        var trimmed = path.TrimEnd('/');
        var slash = trimmed.LastIndexOf('/');
        return slash <= 0 ? "/" : trimmed[..slash];
    }

    private static string Child(string directory, string name) =>
        directory.TrimEnd('/') + "/" + name;

    private static bool IsAtOrWithin(string parent, string candidate) => candidate == parent ||
        candidate.StartsWith(parent.TrimEnd('/') + "/", StringComparison.Ordinal);
}
