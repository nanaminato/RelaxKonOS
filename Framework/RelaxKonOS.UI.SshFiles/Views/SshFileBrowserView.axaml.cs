using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RelaxKonOS.AppSDK;
using RelaxKonOS.UI.FileBrowser;

namespace RelaxKonOS.UI.SshFiles.Views;

internal partial class SshFileBrowserView : UserControl
{
    public static readonly StyledProperty<SshLabels> LabelsProperty =
        AvaloniaProperty.Register<SshFileBrowserView, SshLabels>(nameof(Labels));
    public SshLabels Labels => GetValue(LabelsProperty);

    public static readonly StyledProperty<string> SearchTextProperty =
        AvaloniaProperty.Register<SshFileBrowserView, string>(nameof(SearchText), string.Empty);
    public static readonly StyledProperty<double> TabContentWidthProperty =
        AvaloniaProperty.Register<SshFileBrowserView, double>(nameof(TabContentWidth), MaximumTabWidth);
    public double TabContentWidth { get => GetValue(TabContentWidthProperty); private set => SetValue(TabContentWidthProperty, value); }
    public static readonly StyledProperty<double> EntriesTableWidthProperty =
        AvaloniaProperty.Register<SshFileBrowserView, double>(nameof(EntriesTableWidth));
    public static readonly StyledProperty<string> NameSortGlyphProperty =
        AvaloniaProperty.Register<SshFileBrowserView, string>(nameof(NameSortGlyph));
    public static readonly StyledProperty<string> ModifiedSortGlyphProperty =
        AvaloniaProperty.Register<SshFileBrowserView, string>(nameof(ModifiedSortGlyph));
    public static readonly StyledProperty<string> TypeSortGlyphProperty =
        AvaloniaProperty.Register<SshFileBrowserView, string>(nameof(TypeSortGlyph));
    public static readonly StyledProperty<string> SizeSortGlyphProperty =
        AvaloniaProperty.Register<SshFileBrowserView, string>(nameof(SizeSortGlyph));

    private readonly FileBrowserPresentation _presentation;
    private readonly ISshFileSession _session;
    private readonly ISystemLanguage _language;
    private readonly ISshTransferPicker _transferPicker;
    private readonly Func<string, bool> _canOpenFile;
    private readonly Func<string, bool> _openFile;
    private readonly Action<string>? _selectPackage;
    private readonly Action? _cancelPicker;
    private readonly List<string> _history = [];
    private readonly ObservableCollection<TreeNodeModel> _navigationNodes = [];
    private readonly Dictionary<TreeNodeModel, Task> _treeLoads = [];
    private SshFileEntry[] _entries = [];
    private bool _hasFilteredOutEntries;
    private int _historyIndex = -1;
    private bool _showHidden;
    private SshFileEntry? _editingEntry;
    private bool _renameCommitInProgress;
    private SshStatus _statusMessage;
    private SshStatus StatusMessage
    {
        get => _statusMessage;
        set
        {
            _hiddenResult = null;
            _statusMessage = value;
            StatusText.Text = value.Resolve(_language);
        }
    }
    private int _sortIndex;
    private bool _descending;
    private string _path = ".";
    private bool _busy;
    private bool _initialized;
    private bool _viewReady;
    private bool _syncingTreeSelection;
    private int _treeRevision;
    private string? _homePath;
    private TreeNodeModel? _homeNode;
    private TreeNodeModel? _rootNode;
    private DataGridColumnHeader? _pressedSortHeader;
    private double _pressedSortHeaderWidth;
    private readonly Flyout _searchFlyout;
    private int _treeSelectionRevision;
    public Action? CloseAction { get; set; }

    public string SearchText { get => GetValue(SearchTextProperty); set => SetValue(SearchTextProperty, value); }

    /// <summary>Combined live width of the details columns, used to constrain row layout.</summary>
    public double EntriesTableWidth
    {
        get => GetValue(EntriesTableWidthProperty);
        private set => SetValue(EntriesTableWidthProperty, value);
    }

    public string NameSortGlyph { get => GetValue(NameSortGlyphProperty); private set => SetValue(NameSortGlyphProperty, value); }
    public string ModifiedSortGlyph { get => GetValue(ModifiedSortGlyphProperty); private set => SetValue(ModifiedSortGlyphProperty, value); }
    public string TypeSortGlyph { get => GetValue(TypeSortGlyphProperty); private set => SetValue(TypeSortGlyphProperty, value); }
    public string SizeSortGlyph { get => GetValue(SizeSortGlyphProperty); private set => SetValue(SizeSortGlyphProperty, value); }

    public SshFileBrowserView(ISshFileSession session, ISystemLanguage language, ISshTransferPicker transferPicker,
        Func<string, bool>? canOpenFile = null,
        Func<string, bool>? openFile = null, Action<string>? selectPackage = null, Action? cancelPicker = null)
    {
        _session = session;
        _language = language;
        _transferPicker = transferPicker;
        _sessionClipboard = Clipboards.GetOrCreateValue(session);
        _canOpenFile = canOpenFile ?? (_ => false);
        _openFile = openFile ?? (_ => false);
        _selectPackage = selectPackage;
        _cancelPicker = cancelPicker;
        _activeTab = new SshFileBrowserTab(language);
        SetValue(LabelsProperty, new SshLabels(language));
        InitializeComponent();
        HeaderTabs.IsVisible = !IsPackagePicker;
        if (!IsPackagePicker) _tabs.Add(_activeTab);
        FolderTabs.ItemsSource = FolderPicker.ItemsSource = _tabs;
        FolderTabs.SelectedItem = _activeTab;
        TabScroller.SizeChanged += (_, e) => UpdateTabLayout(e.NewSize.Width);
        TabScroller.ScrollChanged += (_, _) => UpdateTabScrollMarks();
        TabScroller.AddHandler(PointerWheelChangedEvent, OnTabStripWheel, RoutingStrategies.Tunnel);
        _tabs.CollectionChanged += (_, _) => UpdateTabLayout(TabScroller.Bounds.Width);
        FolderTabs.AddHandler(PointerPressedEvent, Tab_PointerPressed, RoutingStrategies.Tunnel);
        _searchFlyout = (Flyout)CompactSearchButton.Flyout!;
        _searchFlyout.Opened += (_, _) => { CompactSearchBox.Focus(); CompactSearchBox.SelectAll(); };
        FileActions.IsVisible = !IsPackagePicker;
        BreadcrumbNavigation.Attach(BreadcrumbScroll);
        SizeChanged += (_, e) =>
        {
            FileContentGrid.ColumnDefinitions[0].Width = new GridLength(e.NewSize.Width < 620 ? 0 : 210);
            FileContentGrid.ColumnDefinitions[1].Width = new GridLength(e.NewSize.Width < 620 ? 0 : 4);
            var stackStatus = e.NewSize.Width < 480;
            Grid.SetRow(StatusText, stackStatus ? 1 : 0);
            Grid.SetColumn(StatusText, stackStatus ? 0 : 1);
            StatusText.Margin = stackStatus ? new Thickness(0, 2, 0, 0) : new Thickness(10, 0, 0, 0);
            StatusText.MaxWidth = stackStatus ? double.PositiveInfinity : e.NewSize.Width * 0.55;
        };
        PickerPanel.IsVisible = IsPackagePicker;
        PickerFilterText.Text = IsPackagePicker
            ? T("server_center.wizard.bundle_file_type", "RelaxKonOS release bundle") + " (*.zip)"
            : string.Empty;
        EntriesGrid.SelectionMode = IsPackagePicker ? DataGridSelectionMode.Single : DataGridSelectionMode.Extended;
        _presentation = new FileBrowserPresentation(EntriesHost, EntriesGrid, () => !_busy);
        _presentation.AttachSelectionMenu(EntriesGrid.ContextMenu, EntriesGrid.ContextMenu,
            () => FileMenu_Opening(EntriesGrid.ContextMenu, new System.ComponentModel.CancelEventArgs()));
        if (!IsPackagePicker)
            _presentation.AttachListEscape(() => _editingEntry != null,
                () => !string.IsNullOrEmpty(SearchText), ClearFilter_Click);
        _presentation.AttachFilterNavigation(SearchBox);
        _presentation.AttachFilterNavigation(CompactSearchBox, _searchFlyout.Hide);
        _presentation.Items.AddHandler(PointerPressedEvent, EntriesGrid_PointerPressed, RoutingStrategies.Tunnel);
        _presentation.Items.DoubleTapped += EntriesGrid_DoubleTapped;
        // The hidden details grid can mirror the icon selection without raising its routed event.
        _presentation.Items.SelectionChanged += EntriesGrid_SelectionChanged;
        foreach (var surface in new Control[] { EntriesGrid, _presentation.Items })
        {
            surface.PointerMoved += EntriesGrid_PointerMoved;
            surface.AddHandler(PointerReleasedEvent, EntriesGrid_PointerReleased, RoutingStrategies.Tunnel);
            surface.PointerCaptureLost += (_, _) => ClearPendingDrag();
            DragDrop.SetAllowDrop(surface, true);
        }
        DragDrop.SetAllowDrop(BrowserRoot, true);
        BrowserRoot.AddHandler(DragDrop.DragOverEvent, Files_DragOver);
        BrowserRoot.AddHandler(DragDrop.DropEvent, Files_Drop);
        NavigationTree.ItemsSource = _navigationNodes;
        _viewReady = true;
        // The grid marks pointer presses as handled while it updates the selection, so the
        // right-click handler has to run in the tunnel phase (same as ExplorerMainView).
        EntriesGrid.AddHandler(PointerPressedEvent, EntriesGrid_PointerPressed, RoutingStrategies.Tunnel);
        EntriesGrid.AddHandler(PointerPressedEvent, EntriesGrid_SortHeaderPointerPressed, RoutingStrategies.Tunnel);
        EntriesGrid.AddHandler(PointerReleasedEvent, EntriesGrid_SortHeaderPointerReleased, RoutingStrategies.Tunnel);
        EntriesGrid.LayoutUpdated += EntriesGrid_LayoutUpdated;
        // The details grid consumes a few keys itself (F2 starts an edit, Ctrl+C copies cell text).
        // Registering with handledEventsToo keeps the browser shortcuts — F5, F2, Delete,
        // Alt+arrows, Ctrl+C/X/V/A/F and Escape — working while the list has focus.
        AddHandler(PointerPressedEvent, HistoryPointerPressed, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, View_KeyDown, RoutingStrategies.Bubble, handledEventsToo: true);
        UpdateSortGlyphs();
        AttachedToVisualTree += (_, _) =>
        {
            _language.LanguageChanged += LanguageChanged;
            _sessionClipboard.Changed += ClipboardChanged;
            _sessionClipboard.Moved += FilesMoved;
            ClipboardChanged();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            _language.LanguageChanged -= LanguageChanged;
            _sessionClipboard.Changed -= ClipboardChanged;
            _sessionClipboard.Moved -= FilesMoved;
            _attachmentVersion++;
            _addressWait?.Cancel();
            AddressBox.IsReadOnly = false;
            SetAddressEditing(false);
            if (_readingDirectory || _showingCachedFiles)
            {
                if (_readingDirectory) _busy = false;
                _readingDirectory = _showingCachedFiles = _initialized = false;
                StatusMessage = "";
            }
            _listingGeneration++; _listingCache.Clear();
            CancelRename(); ClearPendingDrag();
        };
        AttachedToVisualTree += async (_, _) =>
        {
            if (_initialized) return;
            _initialized = true;
            await NavigateAsync(_path, addHistory: _path == ".");
        };
        UpdateControls();
    }

    private void LanguageChanged(object? sender, SystemLanguageChangedEventArgs e)
    {
        SetValue(LabelsProperty, new SshLabels(_language));
        foreach (var entry in _entries.Concat(_tabs.SelectMany(tab => tab.Entries)).Distinct()) entry.RefreshLocalizedText();
        foreach (var tab in _tabs) tab.RefreshLocalizedText();
        if (_homeNode is not null) _homeNode.Label = T("ssh_files.home", "Home");
        if (_rootNode is not null) _rootNode.Label = T("ssh_files.root", "Root");
        BuildBreadcrumbs();
        StatusText.Text = StatusMessage.Resolve(_language);
        if (IsPackagePicker) PickerFilterText.Text = T("server_center.wizard.bundle_file_type", "RelaxKonOS release bundle") + " (*.zip)";
        UpdateControls();
    }

    private async void Open_Click(object? sender, RoutedEventArgs e)
    {
        if (EntriesGrid.SelectedItem is SshFileEntry entry)
            await OpenEntryAsync(entry);
    }

    private bool IsPackagePicker => _selectPackage is not null;

    private void ConfirmPicker_Click(object? sender, RoutedEventArgs e)
    {
        if (!CanConfirmPackage())
        {
            StatusMessage = SshStatus.Key("server_center.wizard.bundle_required", "Choose a signed .zip release bundle to continue.");
            return;
        }
        _selectPackage!(Selection()[0].Path);
    }

    private void CancelPicker_Click(object? sender, RoutedEventArgs e) => _cancelPicker?.Invoke();

    private async void EntriesGrid_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Shift)) != 0) return;
        // Activate the row under the pointer rather than the previous selection.
        var entry = FindDataContext<SshFileEntry>(e.Source);
        if (FindVisualAncestor<TextBox>(e.Source) is null && entry is not null) await OpenEntryAsync(entry);
    }

    private static T? FindDataContext<T>(object? source) where T : class
    {
        for (var control = source as Control; control is not null; control = control.GetVisualParent() as Control)
            if (control.DataContext is T value)
                return value;
        return null;
    }

    private static T? FindVisualAncestor<T>(object? source) where T : Control
    {
        for (var control = source as Control; control is not null; control = control.GetVisualParent() as Control)
            if (control is T value)
                return value;
        return null;
    }

    private void FileMenu_Opening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        var selected = Selection();
        var single = selected.Length == 1;
        var manage = !IsPackagePicker;
        var hasItems = manage && selected.Length > 0;
        var canOpen = single && (selected[0].IsDirectory ||
            (IsPackagePicker ? CanConfirmPackage() : _canOpenFile(selected[0].Path)));

        OpenMenuItem.IsVisible = canOpen;
        OpenMenuItem.IsEnabled = !_busy && canOpen;
        CopyMenuItem.IsVisible = CutMenuItem.IsVisible = DeleteMenuItem.IsVisible = DownloadMenuItem.IsVisible = hasItems;
        CopyMenuItem.IsEnabled = CutMenuItem.IsEnabled = DeleteMenuItem.IsEnabled = DownloadMenuItem.IsEnabled = !_busy && hasItems;
        PasteMenuItem.IsVisible = manage;
        PasteMenuItem.IsEnabled = manage && !_busy && Clipboard.Count > 0;
        RenameMenuItem.IsVisible = PropertiesMenuItem.IsVisible = manage && single;
        RenameMenuItem.IsEnabled = PropertiesMenuItem.IsEnabled = manage && !_busy && single;
        FolderCommandsSeparator.IsVisible = manage;
        NewFolderMenuItem.IsVisible = UploadMenuItem.IsVisible = manage;
        NewFolderMenuItem.IsEnabled = UploadMenuItem.IsEnabled = manage && !_busy;
        RefreshMenuItem.IsEnabled = !_busy;
    }

    private bool CanBrowseHistory => !_busy && _editingEntry is null && !AddressBox.IsVisible &&
        TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not TextBox;

    private async void HistoryPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None) return;
        var kind = e.GetCurrentPoint(this).Properties.PointerUpdateKind;
        if (kind is not (PointerUpdateKind.XButton1Pressed or PointerUpdateKind.XButton2Pressed) || !CanBrowseHistory) return;
        e.Handled = true;
        await (kind == PointerUpdateKind.XButton1Pressed ? BackAsync() : ForwardAsync());
    }

    private async void View_KeyDown(object? sender, KeyEventArgs e)
    {
        if (!e.Handled && !IsPackagePicker && e.KeyModifiers is KeyModifiers.Control or (KeyModifiers.Control | KeyModifiers.Shift))
        {
            switch (e.Key)
            {
                case Key.T when e.KeyModifiers == KeyModifiers.Control:
                    e.Handled = true; NewTab(); return;
                case Key.W when e.KeyModifiers == KeyModifiers.Control:
                    e.Handled = true; CloseTab(_activeTab); return;
                case Key.Tab:
                {
                    e.Handled = true;
                    var direction = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1;
                    SwitchTab(_tabs[(_tabs.IndexOf(_activeTab) + direction + _tabs.Count) % _tabs.Count]);
                    return;
                }
            }
        }
        if (e.Handled && e.Key == Key.Escape) return;
        if (FindVisualAncestor<TextBox>(e.Source) is not null && e.Key is not (Key.F5 or Key.L)) return;
        if (_busy) return;
        switch (e.Key)
        {
            case Key.Enter when e.KeyModifiers == KeyModifiers.None && Selection() is [var entry]:
                e.Handled = true; await OpenEntryAsync(entry);
                break;
            case Key.Enter when e.KeyModifiers == KeyModifiers.Alt:
                e.Handled = true; await ShowPropertiesAsync();
                break;
            case Key.BrowserBack or Key.BrowserForward when !e.Handled && e.KeyModifiers == KeyModifiers.None && CanBrowseHistory:
                e.Handled = true;
                await (e.Key == Key.BrowserBack ? BackAsync() : ForwardAsync());
                break;
            case Key.Back when e.KeyModifiers == KeyModifiers.None:
                e.Handled = true; await BackAsync();
                break;
            case Key.F5 when e.KeyModifiers == KeyModifiers.None:
                e.Handled = true; await RefreshAsync();
                break;
            case Key.N when !e.Handled && !IsPackagePicker && _editingEntry is null &&
                e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift):
                e.Handled = true; await CreateDirectoryAsync();
                break;
            case Key.F2 when e.KeyModifiers == KeyModifiers.None:
                e.Handled = true; await RenameAsync();
                break;
            case Key.Delete when e.KeyModifiers == KeyModifiers.None:
                e.Handled = true; await DeleteAsync();
                break;
            case Key.Up when e.KeyModifiers == KeyModifiers.Alt:
                e.Handled = true; await NavigateAsync(ParentPath(_path));
                break;
            case Key.Left when e.KeyModifiers == KeyModifiers.Alt:
                e.Handled = true; await BackAsync();
                break;
            case Key.Right when e.KeyModifiers == KeyModifiers.Alt:
                e.Handled = true; await ForwardAsync();
                break;
            case Key.C when e.KeyModifiers == KeyModifiers.Control:
            case Key.X when e.KeyModifiers == KeyModifiers.Control:
                e.Handled = true; CopySelection(e.Key == Key.X);
                break;
            case Key.V when e.KeyModifiers == KeyModifiers.Control:
                e.Handled = true; await PasteAsync();
                break;
            case Key.A when e.KeyModifiers == KeyModifiers.Control:
                e.Handled = true;
                if (!IsPackagePicker) EntriesGrid.SelectAll();
                break;
            case Key.F when e.KeyModifiers == KeyModifiers.Control:
                e.Handled = true; FocusSearchBox();
                break;
            case Key.L when e.KeyModifiers == KeyModifiers.Control:
                e.Handled = true; SetAddressEditing(true);
                break;
            case Key.Escape when e.KeyModifiers == KeyModifiers.None:
                e.Handled = true; _presentation.ClearSelection();
                break;
        }
    }

    private async Task OpenEntryAsync(SshFileEntry entry)
    {
        if (_busy) return;
        if (entry.IsDirectory)
        {
            await NavigateAsync(entry.Path);
            return;
        }
        if (IsPackagePicker && entry.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            _selectPackage!(entry.Path);
            return;
        }
        if (_canOpenFile(entry.Path) && !_openFile(entry.Path))
            StatusMessage = SshStatus.Key("ssh_files.file_open_failed", "Unable to open this file with an associated application");
    }

    private void UpdateControls()
    {
        var selected = Selection();
        var count = (EntriesGrid.ItemsSource as SshFileEntry[])?.Length ?? 0;
        NoFilterMatches.IsVisible = !_busy && _hasFilteredOutEntries;
        SummaryText.Text = selected.Length == 0
            ? string.Format(T("ssh_files.count", "Items: {0}"), count)
            : string.Format(T("ssh_files.selected_count", "Selected: {0} of {1}"), selected.Length, count);
        BackButton.IsEnabled = !_busy && _historyIndex > 0;
        ForwardButton.IsEnabled = !_busy && _historyIndex < _history.Count - 1;
        UpButton.IsEnabled = !_busy && _path != "/";
        RefreshButton.IsEnabled = !_busy;
        NewFolderButton.IsEnabled = UploadButton.IsEnabled = UploadFolderButton.IsEnabled = !IsPackagePicker && !_busy;
        RenameButton.IsEnabled = !IsPackagePicker && !_busy && selected.Length == 1;
        DeleteButton.IsEnabled = DownloadButton.IsEnabled = !IsPackagePicker && !_busy && selected.Length > 0;
        CopyButton.IsEnabled = CutButton.IsEnabled = PasteButton.IsEnabled = !IsPackagePicker && !_busy && selected.Length > 0;
        if (!IsPackagePicker) PasteButton.IsEnabled = !_busy && Clipboard.Count > 0;
        PickerEntryName.Text = IsPackagePicker && Selection() is [var picked] ? picked.Name : string.Empty;
        ConfirmPickerButton.IsEnabled = CanConfirmPackage();
        NavigationTree.IsEnabled = !_busy;
        // Keep the read-only address editor focused while resolving a typed path.
        AddressDisplay.IsEnabled = InlineSearchHost.IsEnabled = CompactSearchButton.IsEnabled = !_busy;
        CommandToolbar.IsEnabled = !_busy;
        OverflowProperties.IsEnabled = !_busy && selected.Length == 1;
        FolderTabs.IsEnabled = FolderPickerButton.IsEnabled = NewTabButton.IsEnabled = !_busy;
    }

    private bool CanConfirmPackage() => IsPackagePicker && !_busy && Selection() is [var entry] &&
        !entry.IsDirectory && entry.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    private string T(string key, string fallback) => SshFilesLocalization.Get(_language, key, fallback);

}
