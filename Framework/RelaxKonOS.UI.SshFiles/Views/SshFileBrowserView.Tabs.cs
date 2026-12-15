using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.UI.SshFiles.Views;

internal partial class SshFileBrowserView
{
    private const double MaximumTabWidth = 200;
    private const double MinimumTabWidth = 72;
    private const double TabItemChrome = 18;
    private const double TabRowChrome = 34;
    private const double TabMinimumPitch = MinimumTabWidth + TabItemChrome;

    private readonly ObservableCollection<SshFileBrowserTab> _tabs = [];
    private SshFileBrowserTab _activeTab;
    private bool _syncingTabs;

    internal IReadOnlyList<SshFileBrowserTab> Tabs => _tabs;
    internal SshFileBrowserTab ActiveTab => _activeTab;

    public void AttachWindowHeader(ManagedWindow window)
    {
        if (IsPackagePicker || ReferenceEquals(window.View.HeaderTabs, HeaderTabs)) return;
        BrowserRoot.Children.Remove(NavigationToolbar);
        BrowserRoot.Children.Remove(HeaderTabs);
        window.View.HeaderTabs = HeaderTabs;
        window.View.HeaderToolbar = NavigationToolbar;
        NavigationToolbar.AddHandler(KeyDownEvent, View_KeyDown, RoutingStrategies.Bubble, handledEventsToo: true);
        HeaderTabs.AddHandler(KeyDownEvent, View_KeyDown, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private void UpdateTabLayout(double available)
    {
        // The view model's tab list is the authority: a ListBox applies items a beat behind a
        // collection change, and dividing the row by a stale count would leave the last tab short.
        var count = _tabs.Count;
        // The share is floored: item measurement rounds every tab up to whole pixels, so a share
        // taken from an unrounded division would push the last tab past the edge of the row.
        TabContentWidth = count > 0 && available > 0
            ? Math.Clamp(Math.Floor(Math.Max(0, available - TabRowChrome) / count) - TabItemChrome, MinimumTabWidth, MaximumTabWidth)
            : MaximumTabWidth;

        // Decide against the width without arrows so showing them cannot latch overflow on.
        var unadornedWidth = available + (TabScrollLeft.IsVisible
            ? TabScrollLeft.Bounds.Width + TabScrollRight.Bounds.Width + 4 : 0);
        var filled = count > 0 && available > 0 && count * TabMinimumPitch + TabRowChrome > unadornedWidth + 0.5;
        if (TabScrollLeft.IsVisible != filled)
        {
            TabScrollLeft.IsVisible = TabScrollRight.IsVisible = filled;
            if (!filled) TabScroller.Offset = TabScroller.Offset.WithX(0);
        }
        UpdateTabScrollMarks();
        Dispatcher.UIThread.Post(ScrollActiveTabIntoView, DispatcherPriority.Background);
    }

    /// <summary>Keeps the tab the user is on inside the strip's window, however it was chosen.</summary>
    private void ScrollActiveTabIntoView()
    {
        if (FolderTabs.SelectedItem is not { } tab || FolderTabs.ContainerFromItem(tab) is not Control container) return;
        var extent = TabScroller.Extent.Width;
        var viewport = TabScroller.Viewport.Width;
        if (extent <= viewport || container.TranslatePoint(default, TabScroller) is not { } origin) return;
        var offset = TabScroller.Offset.X;
        if (ReferenceEquals(tab, _tabs.LastOrDefault())) offset = extent - viewport;
        else if (origin.X < 0) offset += origin.X;
        else if (origin.X + container.Bounds.Width > viewport) offset += origin.X + container.Bounds.Width - viewport;
        TabScroller.Offset = TabScroller.Offset.WithX(Math.Clamp((double)offset, 0, extent - viewport));
        UpdateTabScrollMarks();
    }

    private void TabScrollLeft_Click(object? sender, RoutedEventArgs e) => ScrollTabsBy(-1);
    private void TabScrollRight_Click(object? sender, RoutedEventArgs e) => ScrollTabsBy(1);

    /// <summary>Scrolls the strip by whole tabs; reports whether it actually moved.</summary>
    internal bool ScrollTabsBy(int direction)
    {
        var range = TabScroller.Extent.Width - TabScroller.Viewport.Width;
        if (range <= 0) return false;
        var next = Math.Clamp(TabScroller.Offset.X + direction * (TabContentWidth + TabItemChrome), 0, range);
        if (next == TabScroller.Offset.X) return false;
        TabScroller.Offset = TabScroller.Offset.WithX(next);
        UpdateTabScrollMarks();
        return true;
    }

    private void OnTabStripWheel(object? sender, PointerWheelEventArgs e)
    {
        if (ScrollTabsBy(e.Delta.Y > 0 ? -1 : 1)) e.Handled = true;
    }

    /// <summary>The marks stay on the row and go quiet at the end they have already reached.</summary>
    private void UpdateTabScrollMarks()
    {
        var range = TabScroller.Extent.Width - TabScroller.Viewport.Width;
        TabScrollLeft.IsEnabled = range > 0.5 && TabScroller.Offset.X > 0.5;
        TabScrollRight.IsEnabled = range > 0.5 && TabScroller.Offset.X < range - 0.5;
    }

    private void Tab_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_busy && !IsPackagePicker && e.GetCurrentPoint(FolderTabs).Properties.IsMiddleButtonPressed
            && FindDataContext<SshFileBrowserTab>(e.Source) is { } tab)
        { CloseTab(tab); e.Handled = true; }
    }

    private void CaptureActiveTab()
    {
        _activeTab.Path = _path;
        _activeTab.Entries = _entries;
        _activeTab.IsStale = _showingCachedFiles;
        _activeTab.History.Clear(); _activeTab.History.AddRange(_history);
        _activeTab.HistoryIndex = _historyIndex;
        _activeTab.SearchText = SearchText;
        _activeTab.SortIndex = _sortIndex;
        _activeTab.Descending = _descending;
        _activeTab.ShowHidden = _showHidden;
        _activeTab.ViewModeIndex = ViewModeBox.SelectedIndex;
    }

    internal void NewTab()
    {
        if (_busy || IsPackagePicker) return;
        CaptureActiveTab();
        var tab = new SshFileBrowserTab(_language) { Path = _path, Entries = _entries, IsStale = _showingCachedFiles,
            SortIndex = _sortIndex, Descending = _descending, ShowHidden = _showHidden,
            ViewModeIndex = ViewModeBox.SelectedIndex, HistoryIndex = 0 };
        tab.History.Add(_path);
        _tabs.Add(tab);
        SwitchTab(tab);
    }

    internal void SwitchTab(SshFileBrowserTab tab)
    {
        if (_busy || IsPackagePicker || ReferenceEquals(tab, _activeTab) || !_tabs.Contains(tab)) return;
        _listingGeneration++;
        CancelRename();
        CaptureActiveTab();
        _activeTab.Selection.Clear();
        _activeTab.Selection.UnionWith(Selection());
        _activeTab.ViewportAnchor = _activeTab.Selection.Count == 0
            ? _presentation.CaptureViewportAnchor<SshFileEntry>() : null;
        if (_hiddenResult is not null) StatusMessage = "";
        _activeTab = tab;
        var hiddenChanged = _showHidden != tab.ShowHidden;
        _syncingTabs = true;
        var ready = _viewReady;
        _viewReady = false;
        try
        {
            _presentation.ClearSelection();
            _path = tab.Path; _entries = tab.Entries; _showingCachedFiles = tab.IsStale;
            _history.Clear(); _history.AddRange(tab.History); _historyIndex = tab.HistoryIndex;
            SearchText = tab.SearchText;
            _sortIndex = tab.SortIndex; _descending = tab.Descending; _showHidden = tab.ShowHidden;
            SortBox.SelectedIndex = _sortIndex; DescendingBox.IsChecked = _descending; HiddenBox.IsChecked = _showHidden;
            ViewModeBox.SelectedIndex = tab.ViewModeIndex;
            SetAddressEditing(false); AddressBox.Text = _path;
            _searchFlyout.Hide();
            BuildBreadcrumbs(); UpdateSortGlyphs();
            FolderTabs.SelectedItem = FolderPicker.SelectedItem = tab;
        }
        finally { _viewReady = ready; _syncingTabs = false; }
        ApplyView();
        // Tabs can share a snapshot, but their selections belong to the individual tab.
        if (tab.Selection.Count > 0)
        {
            foreach (var entry in EntriesGrid.ItemsSource.Cast<SshFileEntry>().Where(tab.Selection.Contains))
                EntriesGrid.SelectedItems.Add(entry);
            tab.Selection.Clear();
            if (EntriesGrid.SelectedItem is SshFileEntry first)
            {
                if (EntriesGrid.IsVisible) EntriesGrid.ScrollIntoView(first, null);
                else _presentation.Items.ScrollIntoView(first);
            }
        }
        else if (tab.ViewportAnchor is { } anchor)
        {
            _presentation.RevealViewportAnchor(anchor);
            tab.ViewportAnchor = null;
        }
        StatusMessage = _showingCachedFiles ? StaleDirectoryMessage() : "";
        Dispatcher.UIThread.Post(ScrollActiveTabIntoView, DispatcherPriority.Background);
        _ = hiddenChanged ? RebuildNavigationTreeAsync() : SyncNavigationTreeAsync();
    }

    internal void CloseTab(SshFileBrowserTab tab)
    {
        if (_busy || IsPackagePicker || !_tabs.Contains(tab)) return;
        if (_tabs.Count == 1) { CloseAction?.Invoke(); return; }
        if (ReferenceEquals(tab, _activeTab))
        {
            var index = _tabs.IndexOf(tab);
            SwitchTab(_tabs[index == _tabs.Count - 1 ? index - 1 : index + 1]);
        }
        _tabs.Remove(tab);
    }

    private void NewTab_Click(object? sender, RoutedEventArgs e) => NewTab();
    private void CloseTab_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: SshFileBrowserTab tab }) CloseTab(tab);
    }
    private void FolderTabs_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingTabs || !_viewReady) return;
        if (FolderTabs.SelectedItem is SshFileBrowserTab tab) SwitchTab(tab);
        FolderTabs.SelectedItem = _activeTab;
    }
    private void FolderPicker_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingTabs || !_viewReady) return;
        if (FolderPicker.SelectedItem is SshFileBrowserTab tab) SwitchTab(tab);
        FolderPicker.SelectedItem = _activeTab;
        FolderPickerButton.Flyout?.Hide();
    }
}
