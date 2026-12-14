using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using RelaxKonOS.UI.FileBrowser;

namespace RelaxKonOS.UI.SshFiles.Views;

internal partial class SshFileBrowserView
{
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != SearchTextProperty || !_viewReady) return;
        var filtering = !string.IsNullOrWhiteSpace(SearchText);
        var wasFiltering = !string.IsNullOrWhiteSpace(change.OldValue as string);
        if (filtering && !wasFiltering && !_showingCachedFiles &&
            _presentation.CaptureViewportAnchor<SshFileEntry>() is { } start &&
            !ReferenceEquals(start, EntriesGrid.ItemsSource.Cast<SshFileEntry>().FirstOrDefault()))
            _activeTab.FilterOrigin = (start.Path, start.IsDirectory, start.IsLink);

        ApplyView();
        if (filtering || !wasFiltering) return;
        var origin = _activeTab.FilterOrigin;
        _activeTab.FilterOrigin = null;
        // Keep a selected result in sight when the unfiltered list grows again.
        if (EntriesGrid.SelectedItems.OfType<SshFileEntry>().FirstOrDefault() is { } selected)
            _presentation.RevealViewportAnchor(selected);
        else if (!_showingCachedFiles && origin is { } saved &&
                 EntriesGrid.ItemsSource.Cast<SshFileEntry>().FirstOrDefault(entry =>
                     (entry.Path, entry.IsDirectory, entry.IsLink) == saved) is { } restored)
            _presentation.RevealViewportAnchor(restored);
    }

    private void NavigationToolbar_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        UpButton.IsVisible = RefreshButton.IsVisible = e.NewSize.Width >= 520;
        var compact = e.NewSize.Width < 600;
        var source = _compactSearch ? CompactSearchBox : SearchBox;
        var transfer = compact != _compactSearch && source.IsFocused;
        var selection = (source.SelectionStart, source.SelectionEnd);
        if (compact != _compactSearch) _searchFlyout.Hide();
        _compactSearch = compact;
        CompactSearchButton.IsVisible = compact;
        InlineSearchHost.IsVisible = !compact;
        SearchBox.Width = Math.Clamp(e.NewSize.Width * 0.24, 140, 260);
        if (!transfer) return;

        // Wait for the compact button to be arranged before anchoring its popup.
        if (compact)
        {
            if (!CompactSearchButton.Focus()) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (!_compactSearch || !CompactSearchButton.IsFocused || !CompactSearchButton.IsEffectivelyVisible) return;
                _searchFlyout.ShowAt(CompactSearchButton);
                RestoreSelection(CompactSearchBox);
            }, DispatcherPriority.Loaded);
        }
        else RestoreSelection(SearchBox);

        void RestoreSelection(TextBox target)
        {
            if (!target.IsFocused && !target.Focus()) return;
            target.SelectionStart = selection.SelectionStart;
            target.SelectionEnd = selection.SelectionEnd;
        }
    }

    private void CommandToolbar_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var width = e.NewSize.Width;
        RenameButton.IsVisible = DeleteButton.IsVisible = width >= 760;
        CutButton.IsVisible = CopyButton.IsVisible = PasteButton.IsVisible = width >= 620;
        EditingDivider.IsVisible = width >= 620;
        ViewDivider.IsVisible = !IsPackagePicker && width >= 480;
        NewFolderLabel.IsVisible = SortLabel.IsVisible = ViewLabel.IsVisible = width >= 480;
        SortLabelChevron.IsVisible = ViewLabelChevron.IsVisible = width >= 480;
    }

    public void FocusSearchBox()
    {
        if (_compactSearch) _searchFlyout.ShowAt(CompactSearchButton);
        var search = _compactSearch ? CompactSearchBox : SearchBox;
        search.Focus(); search.SelectAll();
    }

    private void SearchBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control && sender is TextBox search)
        {
            search.SelectAll();
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Escape) return;
        ClearFilter_Click(sender, e);
    }

    private void ClearFilter_Click(object? sender, RoutedEventArgs e)
    {
        SearchText = string.Empty;
        _searchFlyout.Hide();
        _presentation.Focus();
        e.Handled = true;
    }

    private void ScrollBreadcrumbsToLocation() => Dispatcher.UIThread.Post(() =>
        BreadcrumbScroll.Offset = new Vector(Math.Max((double)0, BreadcrumbScroll.Extent.Width - BreadcrumbScroll.Viewport.Width), 0),
        DispatcherPriority.Loaded);

    private void ViewModeBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        CancelRename();
        if (_presentation is not null && ViewModeBox.SelectedIndex >= 0)
            _presentation.SetMode((ExplorerViewMode)ViewModeBox.SelectedIndex);
    }

    private void EntriesGrid_LayoutUpdated(object? sender, EventArgs e)
    {
        var width = Enumerable.Sum<DataGridColumn>(EntriesGrid.Columns, column => column.ActualWidth);
        if (width <= 0 || Math.Abs(width - EntriesTableWidth) < 0.1) return;
        EntriesTableWidth = width;
    }

    private void SortBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_viewReady) return;
        _sortIndex = Math.Max((int)0, (int)SortBox.SelectedIndex);
        UpdateSortGlyphs();
        ApplyView();
    }

    private void DescendingBox_Changed(object? sender, RoutedEventArgs e)
    {
        if (!_viewReady) return;
        _descending = DescendingBox.IsChecked == true;
        UpdateSortGlyphs();
        ApplyView();
    }

    private void HiddenBox_Changed(object? sender, RoutedEventArgs e)
    {
        if (!_viewReady) return;
        _showHidden = HiddenBox.IsChecked == true;
        ApplyView();
        _ = RebuildNavigationTreeAsync();
    }

    private void EntriesGrid_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_viewReady) UpdateControls();
    }

    private void EntriesGrid_SortHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _pressedSortHeader = null;
        if (!e.GetCurrentPoint(EntriesGrid).Properties.IsLeftButtonPressed) return;
        var header = FindVisualAncestor<DataGridColumnHeader>(e.Source);
        if (header is not null && SortIndexForHeader(header).HasValue)
        {
            _pressedSortHeader = header;
            _pressedSortHeaderWidth = header.Bounds.Width;
        }
    }

    private void EntriesGrid_SortHeaderPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        var pressedHeader = _pressedSortHeader;
        _pressedSortHeader = null;
        if (_busy || pressedHeader is null || !ReferenceEquals(pressedHeader, FindVisualAncestor<DataGridColumnHeader>(e.Source))) return;
        // Resizing a column must not also switch its sort order.
        if (Math.Abs(pressedHeader.Bounds.Width - _pressedSortHeaderWidth) >= 0.1) return;
        if (SortIndexForHeader(pressedHeader) is not { } sortIndex) return;

        _descending = _sortIndex == sortIndex ? !_descending : false;
        _sortIndex = sortIndex;
        SortBox.SelectedIndex = sortIndex;
        DescendingBox.IsChecked = _descending;
        UpdateSortGlyphs();
        ApplyView();
    }

    private int? SortIndexForHeader(DataGridColumnHeader header)
    {
        return ((header.Content as Control)?.Tag as string) switch
        {
            "name" => 0,
            "modified" => 1,
            "type" => 2,
            "size" => 3,
            _ => null
        };
    }

    private void UpdateSortGlyphs()
    {
        var glyph = _descending ? "↓" : "↑";
        NameSortGlyph = _sortIndex == 0 ? glyph : string.Empty;
        ModifiedSortGlyph = _sortIndex == 1 ? glyph : string.Empty;
        TypeSortGlyph = _sortIndex == 2 ? glyph : string.Empty;
        SizeSortGlyph = _sortIndex == 3 ? glyph : string.Empty;
    }

    private SshFileEntry[] Selection() => Enumerable.OfType<SshFileEntry>(EntriesGrid.SelectedItems).ToArray();

    private void ApplyView()
    {
        var matches = FileName.CreateFilter(SearchText);
        var filtering = !string.IsNullOrWhiteSpace(SearchText);
        FilterIndicator.IsVisible = filtering;
        ClearFilterButton.IsVisible = ClearCompactFilterButton.IsVisible = !string.IsNullOrEmpty(SearchText);
        var candidates = _entries.Where(file =>
            (_showHidden || !file.Name.StartsWith('.')) &&
            (!IsPackagePicker || file.IsDirectory || file.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)));
        var selected = Selection().Select(entry => (entry.Path, entry.IsDirectory, entry.IsLink)).ToHashSet();
        var sorted = candidates.Where(file => matches(file.Name)).ToArray();
        _hasFilteredOutEntries = filtering && sorted.Length == 0 && candidates.Any();
        UpdateCutAppearance();
        Array.Sort(sorted, CompareEntries);
        EntriesGrid.ItemsSource = sorted;
        foreach (var entry in sorted)
            if (selected.Contains((entry.Path, entry.IsDirectory, entry.IsLink))) EntriesGrid.SelectedItems.Add(entry);
        UpdateControls();
    }

    private int CompareEntries(SshFileEntry x, SshFileEntry y)
    {
        var group = y.IsDirectory.CompareTo(x.IsDirectory);
        if (group != 0) return group;
        var value = _sortIndex switch
        {
            1 => x.Modified.CompareTo(y.Modified),
            2 => StringComparer.CurrentCultureIgnoreCase.Compare(FileName.Extension(x.Name), FileName.Extension(y.Name)),
            3 => x.Size.CompareTo(y.Size),
            _ => FileName.CompareNaturally(x.Name, y.Name),
        };
        if (value == 0) value = FileName.CompareNaturally(x.Name, y.Name);
        if (value == 0) value = StringComparer.Ordinal.Compare(x.Path, y.Path);
        return _descending ? -Math.Sign(value) : Math.Sign(value);
    }
}
