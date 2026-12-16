using RelaxKonOS.AppSDK;
using RelaxKonOS.UI.FileBrowser;
using System.ComponentModel;
using RelaxKonOS.WindowManager;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.Protocol.Files;

namespace RelaxKonOS.App.Explorer;

public partial class ExplorerMainView : UserControl, IExplorerBrowserView
{
    public static readonly StyledProperty<double> EntriesTableWidthProperty =
        AvaloniaProperty.Register<ExplorerMainView, double>(nameof(EntriesTableWidth));

    public static readonly StyledProperty<double> TabContentWidthProperty =
        AvaloniaProperty.Register<ExplorerMainView, double>(nameof(TabContentWidth), MaximumTabWidth);

    /// <summary>Width every folder tab takes; it shrinks with the tab count down to its floor.</summary>
    public double TabContentWidth
    {
        get => GetValue(TabContentWidthProperty);
        private set => SetValue(TabContentWidthProperty, value);
    }

    private sealed record ExplorerDragPayload(IExplorerBrowserModel Source, IReadOnlyList<FileSystemEntryDto> Entries);
    private static readonly DataFormat<ExplorerDragPayload> ExplorerEntriesFormat =
        DataFormat.CreateInProcessFormat<ExplorerDragPayload>("relaxkonos/explorer-entries");
    private const double MinimumDragDistance = 5;

    /// <summary>A folder tab states its location's mark, its name and its close mark together.</summary>
    private const double MaximumTabWidth = 200;
    /// <summary>The floor a tab shrinks to before the strip starts scrolling instead.</summary>
    private const double MinimumTabWidth = 72;
    /// <summary>Per-tab chrome: the item's margin plus its content padding.</summary>
    private const double TabItemChrome = 18;
    private const double TabRowChrome = 34;
    private const double TabMinimumPitch = MinimumTabWidth + TabItemChrome;
    /// <summary>Distance one wheel notch travels along a strip that only scrolls sideways.</summary>
    private const double TabWheelStep = 60;

    private readonly FileBrowserPresentation _presentation;
    private PointerPressedEventArgs? _dragTrigger;
    private FileSystemEntryDto? _dragEntry;
    private IReadOnlyList<FileSystemEntryDto>? _preservedDragSelection;
    private bool _toggleSelectionOnRelease;
    private Point _dragStart;
    private readonly ContextMenu? _entryContextMenu;
    private IExplorerBrowserModel? _attachedViewModel;
    private DataGridColumnHeader? _pressedSortHeader;
    private double _pressedSortHeaderWidth;
    private readonly Flyout _searchFlyout;

    /// <summary>Combined live width of the details columns, used to constrain row layout.</summary>
    public double EntriesTableWidth
    {
        get => GetValue(EntriesTableWidthProperty);
        private set => SetValue(EntriesTableWidthProperty, value);
    }

    private readonly ComputerOverviewView _computerOverview = new();
    private IReadOnlyList<CloudConnectionDto> _cloudAccounts = [];

    private void UpdateComputerOverview()
    {
        var show = ViewModel is { AddressbarPath: null } && !CloudBrowser.IsVisible;
        _computerOverview.IsVisible = show;
        EntriesScrollViewer.IsVisible = !show && !CloudBrowser.IsVisible;
        if (!show || ViewModel is not { } model) return;
        var previous = _computerOverview.Cards.FirstOrDefault(button => button.IsFocused)?.Tag as ComputerDriveCard;
        var matches = FileName.CreateFilter(model.SearchText);
        _computerOverview.Update(model.Entries, _cloudAccounts.Where(account => matches(account.Name)),
            Localize, model.FormatDriveCapacity, !string.IsNullOrWhiteSpace(model.SearchText), model.IsBusy);
        if (previous is null) return;

        // Names and positions can change during a refresh. Never focus a different account.
        var target = _computerOverview.Cards.FirstOrDefault(button =>
            button.Tag is ComputerDriveCard card && card.ConnectionId == previous.ConnectionId && card.Path == previous.Path);
        _computerOverview.UpdateLayout();
        if (target is null) EditAddressButton.Focus(NavigationMethod.Directional);
        else if (target.Focus(NavigationMethod.Directional)) target.BringIntoView();
    }

    private void ComputerEntriesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        // A folder load populates entries before committing its path. Wait for its final
        // IsBusy notification rather than rebuilding root cards for every incoming file.
        if (ViewModel is { IsBusy: false }) UpdateComputerOverview();
    }

    private Func<Guid?, Task>? _openCloud;
    private bool _hasCloudStorage;

    public Control ContentControl => this;
    public bool IsCloudStorageOpen => CloudBrowser.IsVisible;

    public void SetCloudBrowser(Control browser, Func<Guid?, Task> open)
    {
        CloudBrowser.Content = browser;
        _openCloud = open;
    }

    private void UpdateCloudStorageEntry()
    {
        var compact = FileContentGrid.Bounds.Width < 620;
        CloudStorageButton.IsVisible = _hasCloudStorage && !compact;
        CloudRootScroll.IsVisible = CloudStorageButton.IsVisible && CloudRoots.Items.Count > 0;
        CloudStorageCompactButton.IsVisible = _hasCloudStorage && compact;
    }

    /// <summary>
    /// One projection for every surface that lists cloud accounts: the rail, the overview cards
    /// and the group header's count all read the same rebuilt rows.
    /// </summary>
    public void SetCloudAccounts(IReadOnlyList<CloudConnectionDto>? sources)
    {
        _hasCloudStorage = sources is not null;
        CloudRoots.ItemsSource = sources?.Select(item => new CloudAccountPresentation(item.Id, item.Name, item.Protocol,
            ViewModel?.CloudProviderName(item.Protocol) ?? item.Protocol,
            Localize(item.CanWrite ? "explorer.cloud.access_readwrite" : "explorer.cloud.access_readonly"))).ToArray();
        CloudRootCount.Text = sources is { Count: > 0 } ? sources.Count.ToString() : "";
        _cloudAccounts = sources?.ToArray() ?? [];
        UpdateComputerOverview();
        UpdateCloudStorageEntry();
    }

    private sealed record CloudAccountPresentation(Guid Id, string Name, string Protocol, string KindText, string AccessText);
    private string Localize(string key) => ViewModel?.Localize(key) ?? key;

    private async void CloudStorage_Click(object? sender, RoutedEventArgs e) => await OpenCloudStorageAsync(null);

    private async void CloudRoot_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: CloudAccountPresentation account }) await OpenCloudStorageAsync(account.Id);
    }

    private async Task OpenCloudStorageAsync(Guid? connection)
    {
        if (_openCloud is null) return;
        CloudBrowser.IsVisible = true;
        EntriesScrollViewer.IsVisible = false;
        _computerOverview.IsVisible = false;
        NavigationTree.IsHitTestVisible = false;
        HeaderHost.IsEnabled = false;
        NavigationToolbar.IsVisible = CommandToolbar.IsVisible = HostStatusBar.IsVisible = false;
        await _openCloud(connection);
    }

    public void CloseCloudStorage()
    {
        CloudBrowser.IsVisible = false;
        UpdateComputerOverview();
        NavigationTree.IsHitTestVisible = true;
        HeaderHost.IsEnabled = true;
        NavigationToolbar.IsVisible = CommandToolbar.IsVisible = HostStatusBar.IsVisible = true;
    }

    public ExplorerMainView()
    {
        InitializeComponent();
        Grid.SetColumn(_computerOverview, 2);
        FileContentGrid.Children.Add(_computerOverview);
        _computerOverview.ClearRequested += ClearFilter_Click;
        _computerOverview.OpenRequested += async card =>
        {
            if (ViewModel is not { IsBusy: false } vm) return;
            if (card.ConnectionId is { } id) await OpenCloudStorageAsync(id);
            else if (card.Path is { } path) await vm.NavigateToAsync(path);
        };
        FileContentGrid.SizeChanged += (_, _) => UpdateCloudStorageEntry();
        TabScroller.ScrollChanged += (_, _) => UpdateTabScrollMarks();
        BreadcrumbNavigation.Attach(BreadcrumbScroll);
        // The strip is exactly as wide as its tabs now, so the width the tabs divide between them
        // is the scroller's — and that is also what decides whether the row has filled up.
        TabScroller.SizeChanged += (_, e) => UpdateTabLayout(e.NewSize.Width);
        // Tunnelling on the strip's own scroller keeps the wheel inside the tab row.
        TabScroller.AddHandler(PointerWheelChangedEvent, OnTabStripWheel, RoutingStrategies.Tunnel);
        _searchFlyout = (Flyout)CompactSearchButton.Flyout!;
        _searchFlyout.Opened += (_, _) => { CompactSearchBox.Focus(); CompactSearchBox.SelectAll(); };
        _entryContextMenu = EntriesGrid.ContextMenu;
        _presentation = new FileBrowserPresentation(EntriesScrollViewer, EntriesGrid, () => ViewModel is { IsBusy: false },
            entry => entry is FileSystemEntryDto { Type: FileSystemEntryType.Drive } drive
                ? ViewModel?.FormatDriveCapacity(drive) : null)
        {
            FilterCards = () => _computerOverview.IsEffectivelyVisible ? _computerOverview.Cards : null
        };
        _computerOverview.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && ViewModel is { IsBusy: false } model &&
                !string.IsNullOrEmpty(model.SearchText)) ClearFilter_Click(_computerOverview, e);
        };
        _presentation.AttachSelectionMenu(_entryContextMenu, EntriesScrollViewer.ContextMenu,
            () => EntryContextMenu_Opening(_entryContextMenu, new CancelEventArgs()));
        _presentation.AttachListEscape(() => ViewModel?.EditingEntry != null,
            () => !string.IsNullOrEmpty(ViewModel?.SearchText), ClearFilter_Click);
        _presentation.AttachFilterNavigation(SearchBox);
        _presentation.AttachFilterNavigation(CompactSearchBox, _searchFlyout.Hide);
        _presentation.Items.AddHandler(PointerPressedEvent, EntriesGrid_PointerPressed, RoutingStrategies.Tunnel);
        _presentation.Items.PointerMoved += EntriesGrid_PointerMoved;
        _presentation.Items.PointerReleased += EntriesGrid_PointerReleased;
        _presentation.Items.DoubleTapped += EntriesGrid_DoubleTapped;
        _presentation.Items.KeyDown += EntriesGrid_KeyDown;
        DragDrop.SetAllowDrop(_presentation.Items, true);
        EntriesGrid.AddHandler(PointerPressedEvent, EntriesGrid_PointerPressed, RoutingStrategies.Tunnel);
        EntriesGrid.AddHandler(PointerPressedEvent, EntriesGrid_SortHeaderPointerPressed, RoutingStrategies.Tunnel);
        EntriesGrid.AddHandler(PointerReleasedEvent, EntriesGrid_SortHeaderPointerReleased, RoutingStrategies.Tunnel);
        var preferred = EntriesGrid.Columns.Select(column => column.Width.Value).ToArray();
        var automatic = preferred.ToArray();
        EntriesGrid.TemplateApplied += (_, args) =>
        {
            if (args.NameScope.Find<Control>("PART_RowsPresenter") is not { } viewport) return;
            viewport.SizeChanged += (_, change) =>
            {
                if (change.WidthChanged && change.NewSize.Width > 0)
                    FitEntryColumns(Math.Floor(change.NewSize.Width), preferred, automatic);
            };
        };
        EntriesGrid.LayoutUpdated += EntriesGrid_LayoutUpdated;
        DataContextChanged += ExplorerMainView_DataContextChanged;
        SizeChanged += (_, e) =>
        {
            FileContentGrid.ColumnDefinitions[0].Width = new GridLength(e.NewSize.Width < 620 ? 0 : 210);
            FileContentGrid.ColumnDefinitions[1].Width = new GridLength(e.NewSize.Width < 620 ? 0 : 4);
        };
    }

    /// <summary>
    /// Gives every folder tab the same share of the row, down to a readable floor. Once the tabs
    /// have reached that floor and still fill the row the strip becomes scrollable and the two
    /// scroll marks appear, so a folder is never left unreachable — only moved out of sight.
    /// </summary>
    private void UpdateTabLayout(double available)
    {
        // The view model's tab list is the authority: a ListBox applies items a beat behind a
        // collection change, and dividing the row by a stale count would leave the last tab short.
        var count = ViewModel?.HistoryTabs.Cast<object>().Count() ?? FolderTabs.ItemCount;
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
        if (ReferenceEquals(tab, ViewModel?.HistoryTabs.Cast<object>().LastOrDefault())) offset = extent - viewport;
        else if (origin.X < 0) offset += origin.X;
        else if (origin.X + container.Bounds.Width > viewport) offset += origin.X + container.Bounds.Width - viewport;
        TabScroller.Offset = TabScroller.Offset.WithX(Math.Clamp(offset, 0, extent - viewport));
        UpdateTabScrollMarks();
    }

    private void TabScrollLeft_Click(object? sender, RoutedEventArgs e) => ScrollTabsBy(-1);
    private void TabScrollRight_Click(object? sender, RoutedEventArgs e) => ScrollTabsBy(1);

    /// <summary>Scrolls the strip by whole tabs; reports whether it actually moved.</summary>
    public bool ScrollTabsBy(int direction)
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

    public void AttachWindowHeader(ManagedWindow window)
    {
        if (ViewModel is null) return;
        HeaderTabs.DataContext = DataContext;
        NavigationToolbar.DataContext = DataContext;
        HeaderHost.Children.Clear();
        window.View.HeaderTabs = HeaderTabs;
        window.View.HeaderToolbar = NavigationToolbar;
    }

    private void NavigationToolbar_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        FileBrowserPresentation.LayoutCommands(MoreActionsButton, e.NewSize.Width >= 520,
            (GoUpButton, OverflowUp), (RefreshButton, OverflowRefresh));
        FileBrowserPresentation.LayoutSearch(e.NewSize.Width, InlineSearchHost, SearchBox,
            CompactSearchButton, _searchFlyout, CompactSearchBox);
    }

    private void CommandToolbar_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        // Respond to this row's available width, including when the host reparents navigation.
        var width = e.NewSize.Width;
        FileBrowserPresentation.LayoutCommands(MoreActionsButton, width >= 760,
            (RenameAction, OverflowRename), (DeleteAction, OverflowDelete));
        FileBrowserPresentation.LayoutCommands(MoreActionsButton, width >= 620,
            (CutAction, OverflowCut), (CopyAction, OverflowCopy), (PasteAction, OverflowPaste));
        EditingDivider.IsVisible = width >= 620;
        ViewDivider.IsVisible = width >= 480;
        var labels = width >= 480;
        NewFolderLabel.IsVisible = SortLabel.IsVisible = ViewLabel.IsVisible = labels;
        SortChevron.IsVisible = ViewChevron.IsVisible = labels;
    }

    private async void FolderTabs_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        // However the active location changed — the user, a shortcut, or the view model itself —
        // the tab that names it has to end up visible.
        Dispatcher.UIThread.Post(ScrollActiveTabIntoView, DispatcherPriority.Background);
        if (ViewModel is not { } vm || FolderTabs.SelectedItem is not { } tab
            || ReferenceEquals(tab, vm.SelectedTab)) return;
        await vm.SelectTabAsync(tab);
        FolderTabs.SetCurrentValue(ListBox.SelectedItemProperty, vm.SelectedTab);
        Dispatcher.UIThread.Post(ScrollActiveTabIntoView, DispatcherPriority.Background);
    }

    private void FitEntryColumns(double available, double[] preferred, double[] automatic)
    {
        // Leave manually sized columns alone. The remaining columns share the space
        // between their minimum and design widths, including when the scrollbar appears.
        var columns = EntriesGrid.Columns;
        bool CanFit(int i) => columns[i].Width.IsAbsolute &&
            Math.Abs(columns[i].Width.Value - automatic[i]) < 0.01;
        var flexible = 0d;
        for (var i = 0; i < columns.Count; i++)
        {
            if (CanFit(i))
            {
                available -= columns[i].MinWidth;
                flexible += preferred[i] - columns[i].MinWidth;
            }
            else available -= columns[i].ActualWidth;
        }
        var ratio = flexible > 0 ? Math.Clamp(available / flexible, 0, 1) : 0;
        // Round column boundaries together so fractional shares leave no strip at the right.
        var total = 0d;
        for (var i = 0; i < columns.Count; i++)
        {
            if (!CanFit(i)) continue;
            var minimum = columns[i].MinWidth;
            var start = Math.Round(total);
            total += (preferred[i] - minimum) * ratio;
            var width = minimum + Math.Round(total) - start;
            if (width == automatic[i]) continue;
            automatic[i] = width;
            columns[i].Width = new DataGridLength(width);
        }
    }

    private void EntriesGrid_LayoutUpdated(object? sender, EventArgs e)
    {
        var width = EntriesGrid.Columns.Sum(column => column.ActualWidth);
        if (width <= 0 || Math.Abs(width - EntriesTableWidth) < 0.1) return;
        EntriesTableWidth = width;
    }

    private void ExplorerMainView_DataContextChanged(object? sender, EventArgs e)
    {
        if (_attachedViewModel is not null)
        {
            _attachedViewModel.RequestRenameFocus = null;
            _attachedViewModel.RevealViewportAnchor = null;
            _attachedViewModel.CaptureViewportAnchor = null;
            _attachedViewModel.PropertyChanged -= ViewModel_PropertyChanged;
            _attachedViewModel.TabChanges.CollectionChanged -= TabsChanged;
            _attachedViewModel.Entries.CollectionChanged -= ComputerEntriesChanged;
        }
        _attachedViewModel = ViewModel;
        ((EntryIsEditingConverter)Resources["EntryIsEditingConverter"]!).Model = ViewModel;
        ((CutEntryOpacityConverter)Resources["CutEntryOpacityConverter"]!).Model = ViewModel;
        CompactSearchBox.DataContext = DataContext;
        if (_attachedViewModel is not null)
        {
            _attachedViewModel.RequestRenameFocus = FocusRenameEditor;
            _attachedViewModel.RevealViewportAnchor = _presentation.RevealViewportAnchor;
            _attachedViewModel.CaptureViewportAnchor = _presentation.CaptureViewportAnchor<FileSystemEntryDto>;
            _attachedViewModel.PropertyChanged += ViewModel_PropertyChanged;
            // Every tab that arrives or leaves re-divides the row, so the share is recomputed from
            // the tab count rather than from the strip's own size.
            _attachedViewModel.TabChanges.CollectionChanged += TabsChanged;
            _attachedViewModel.Entries.CollectionChanged += ComputerEntriesChanged;
            UpdateComputerOverview();
            _presentation.SetMode(_attachedViewModel.ViewMode);
            UpdateTabLayout(TabScroller.Bounds.Width);
        }
    }

    private void TabsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        UpdateTabLayout(TabScroller.Bounds.Width);
        Dispatcher.UIThread.Post(ScrollActiveTabIntoView, DispatcherPriority.Background);
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IExplorerBrowserModel.IsBusy) && ViewModel is { IsBusy: false })
            Dispatcher.UIThread.Post(() =>
            {
                if (ViewModel is not { IsBusy: false }
                    || this.GetVisualAncestors().OfType<RemoteWindow>().FirstOrDefault()?.DataContext is not ManagedWindow { IsActive: true }) return;
                var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
                if (focused is not Control control || control is TopLevel or RemoteWindow || TopLevel.GetTopLevel(control) is null
                    || !control.IsEffectivelyVisible || !control.IsEffectivelyEnabled)
                {
                    FocusLocation();
                }
            }, DispatcherPriority.Loaded);
        if (e.PropertyName is nameof(IExplorerBrowserModel.AddressbarPath) or nameof(IExplorerBrowserModel.IsBusy)
            or nameof(IExplorerBrowserModel.SearchText)) UpdateComputerOverview();
        switch (e.PropertyName)
        {
            case nameof(IExplorerBrowserModel.SelectedEntries) when ViewModel is { } browser:
                var selected = browser.SelectedEntries.ToArray();
                if (selected.Length == 0) break;
                EntriesGrid.SelectedItem = selected[0];
                foreach (var entry in selected.Skip(1))
                    if (!EntriesGrid.SelectedItems.Contains(entry)) EntriesGrid.SelectedItems.Add(entry);
                if (EntriesGrid.IsVisible) EntriesGrid.ScrollIntoView(selected[0], null);
                else _presentation.Items.ScrollIntoView(selected[0]);
                break;
            case nameof(IExplorerBrowserModel.AddressbarPath):
                BreadcrumbNavigation.RevealLocation(BreadcrumbScroll);
                break;
            case nameof(IExplorerBrowserModel.ViewMode) when ViewModel is { } vm:
                _presentation.SetMode(vm.ViewMode);
                break;
        }
    }

    private void ViewModeBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_presentation is not null && ViewModel is { } vm && ViewModeBox.SelectedIndex >= 0)
            vm.ViewModeIndex = ViewModeBox.SelectedIndex;
    }

    /// <summary>Moves keyboard focus to the current-folder address field.</summary>
    public void FocusAddressBox()
    {
        if (ViewModel is not { IsBusy: false } vm || IsCloudStorageOpen) return;
        // Repeated shortcuts must not overwrite a path the user is already typing.
        if (!vm.IsEditingAddress)
        {
            vm.AddressInput = vm.AddressbarPath;
            vm.IsEditingAddress = true;
        }
        AddressBox.Focus();
        AddressBox.SelectAll();
    }

    public bool IsTextEditing => TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox;

    public TextBox ActiveSearchBox => CompactSearchButton.IsVisible ? CompactSearchBox : SearchBox;

    public void FocusSearchBox()
    {
        if (CloudBrowser.IsVisible && CloudBrowser.Content is CloudBrowserView cloud)
        {
            cloud.FocusFilter();
            return;
        }
        if (CompactSearchButton.IsVisible) _searchFlyout.ShowAt(CompactSearchButton);
        ActiveSearchBox.Focus();
        ActiveSearchBox.SelectAll();
    }

    private void AddressBarFrame_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(AddressBarFrame).Properties.IsLeftButtonPressed) return;
        // Breadcrumbs and the edit button retain their own click actions. All remaining
        // space (including the scroll viewport and padding) behaves like Windows Explorer.
        for (var visual = e.Source as Visual; visual is not null && visual != AddressBarFrame;
             visual = visual.GetVisualParent())
            if (visual is Button or Avalonia.Controls.Primitives.ScrollBar) return;
        FocusAddressBox();
        e.Handled = true;
    }

    private void EditAddress_Click(object? sender, RoutedEventArgs e) => FocusAddressBox();

    private void Breadcrumb_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button) _ = ViewModel?.NavigateToAsync(button.Tag as string);
    }

    private void AddressBox_LostFocus(object? sender, RoutedEventArgs e)
    {
        // Opening a permission prompt moves focus without cancelling the submitted address.
        if (ViewModel is { IsBusy: false } model) model.CancelAddressEdit();
    }

    private void SearchBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        if (e.KeyModifiers != KeyModifiers.None)
        {
            e.Handled = true;
            return;
        }
        ClearFilter_Click(sender, e);
    }

    private void ClearFilter_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } vm) vm.SearchText = string.Empty;
        _searchFlyout.Hide();
        FocusLocation();
        e.Handled = true;
    }

    private void EntriesGrid_KeyDown(object? sender, KeyEventArgs e)
    {
        if (ViewModel is not { IsBusy: false } vm) return;
        switch (e.Key)
        {
            case Key.Enter when e.KeyModifiers == KeyModifiers.None && vm.OpenCommand.CanExecute(null):
                vm.OpenCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Enter when e.KeyModifiers == KeyModifiers.Alt && vm.PropertiesCommand.CanExecute(null):
                vm.PropertiesCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Back when e.KeyModifiers == KeyModifiers.None && vm.GoBackCommand.CanExecute(null):
                vm.GoBackCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.A when e.KeyModifiers == KeyModifiers.Control && vm.AllowsMultipleSelection:
                EntriesGrid.SelectAll();
                e.Handled = true;
                break;
        }
    }

    private IExplorerBrowserModel? ViewModel => DataContext as IExplorerBrowserModel;

    private void FocusLocation()
    {
        if (!_computerOverview.IsVisible)
        {
            _presentation.Focus();
            return;
        }
        var target = _computerOverview.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled) ?? EditAddressButton;
        if (target.Focus(NavigationMethod.Directional)) target.BringIntoView();
    }

    private async void AddressBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None)
        {
            if (e.Key is Key.Escape or Key.Enter) e.Handled = true;
            return;
        }
        switch (e.Key)
        {
            case Key.Escape:
                ViewModel?.CancelAddressEdit();
                FocusLocation();
                e.Handled = true;
                break;
            case Key.Enter when sender is TextBox tb:
                e.Handled = true;
                if (ViewModel is not { IsBusy: false } model) return;
                await model.AddressbarGoAsync(tb.Text);
                if (ReferenceEquals(model, ViewModel) && model.IsEditingAddress && tb.IsFocused)
                    tb.SelectAll();
                break;
        }
    }

    /// <summary>Double-click only activates the row under the pointer.</summary>
    private void EntriesGrid_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (IsWithinTextBox(e.Source) ||
            (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Shift)) != 0) return;
        if (FindDataContext<FileSystemEntryDto>(e.Source) is { } entry && ViewModel is { IsBusy: false } vm)
            _ = vm.InvokeEntryAsync(entry);
    }

    private void EntriesGrid_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is DataGrid grid)
            ViewModel?.UpdatePickerSelection(grid.SelectedItems?.Cast<object>() ?? []);
    }

    private void EntriesGrid_SortHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _pressedSortHeader = null;
        if (!e.GetCurrentPoint(EntriesGrid).Properties.IsLeftButtonPressed) return;
        var header = FindVisualAncestor<DataGridColumnHeader>(e.Source);
        if (header is not null && SortFieldForHeader(header) is not null)
        {
            _pressedSortHeader = header;
            _pressedSortHeaderWidth = header.Bounds.Width;
        }
    }

    private void EntriesGrid_SortHeaderPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        var pressedHeader = _pressedSortHeader;
        _pressedSortHeader = null;
        if (pressedHeader is null || !ReferenceEquals(pressedHeader, FindVisualAncestor<DataGridColumnHeader>(e.Source))) return;
        // A drag on the column divider changes the column width; it must not also sort.
        if (Math.Abs(pressedHeader.Bounds.Width - _pressedSortHeaderWidth) >= 0.1) return;
        if (SortFieldForHeader(pressedHeader) is { } field && ViewModel is { IsBusy: false } vm)
            vm.SortByColumn(field);
    }

    private void EntriesGrid_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        ClearPendingDrag();
        if (IsWithinTextBox(e.Source)) return;
        var entry = FindDataContext<FileSystemEntryDto>(e.Source);
        var point = e.GetCurrentPoint(this);
        if (point.Properties.IsRightButtonPressed)
        {
            EntriesGrid.ContextMenu = entry is null ? EntriesScrollViewer.ContextMenu : _entryContextMenu;
            _presentation.Items.ContextMenu = EntriesGrid.ContextMenu;
            if (entry is null) _presentation.ClearSelection();
            else if (!EntriesGrid.SelectedItems.Contains(entry)) EntriesGrid.SelectedItem = entry;
            return;
        }

        if (!point.Properties.IsLeftButtonPressed || entry is null || ViewModel?.CanDragEntry(entry) != true)
            return;

        _dragTrigger = e;
        _dragEntry = entry;
        _dragStart = e.GetPosition(this);
        // Delay collapsing/toggling an existing multi-selection until a click is released.
        // If a drag starts, it operates on the whole original selection instead.
        if (EntriesGrid.SelectedItems.Contains(entry) && EntriesGrid.SelectedItems.Count > 1
            && (e.KeyModifiers == KeyModifiers.None || e.KeyModifiers == KeyModifiers.Control))
        {
            _preservedDragSelection = ViewModel.GetDragEntries(entry);
            _toggleSelectionOnRelease = e.KeyModifiers == KeyModifiers.Control;
            _presentation.Focus();
            e.Handled = true;
        }
    }

    private async void EntriesGrid_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragTrigger is null || _dragEntry is null) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            ClearPendingDrag();
            return;
        }

        var position = e.GetPosition(this);
        if (Math.Abs(position.X - _dragStart.X) < MinimumDragDistance &&
            Math.Abs(position.Y - _dragStart.Y) < MinimumDragDistance)
            return;

        var trigger = _dragTrigger;
        var entry = _dragEntry;
        var vm = ViewModel;
        var entries = _preservedDragSelection ?? vm?.GetDragEntries(entry);
        ClearPendingDrag();
        if (vm is null || entries is null || entries.Count == 0) return;

        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(ExplorerEntriesFormat, new ExplorerDragPayload(vm, entries.ToArray())));
        await DragDrop.DoDragDropAsync(trigger, data, DragDropEffects.Move | DragDropEffects.Copy);
    }

    private void EntriesGrid_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_preservedDragSelection is not null && _dragEntry is { } entry)
        {
            if (_toggleSelectionOnRelease) EntriesGrid.SelectedItems.Remove(entry);
            else
            {
                _presentation.ClearSelection();
                EntriesGrid.SelectedItem = entry;
            }
        }
        ClearPendingDrag();
    }

    private void Explorer_DragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = TryGetDrop(e, out _, out _) ? DropEffect(e) : DragDropEffects.None;
        e.Handled = true;
    }

    private static DragDropEffects DropEffect(DragEventArgs e)
        => e.KeyModifiers.HasFlag(KeyModifiers.Control) ? DragDropEffects.Copy : DragDropEffects.Move;

    private async void Explorer_Drop(object? sender, DragEventArgs e)
    {
        if (!TryGetDrop(e, out var payload, out var targetDirectory))
        {
            e.DragEffects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var copy = DropEffect(e) == DragDropEffects.Copy;
        e.DragEffects = DropEffect(e);
        e.Handled = true;
        if (ViewModel is not { } vm) return;
        var result = await vm.TransferAsync(payload.Entries, targetDirectory, copy);
        if (!copy && result && !ReferenceEquals(payload.Source, vm) && !payload.Source.IsBusy)
            await payload.Source.RefreshAfterDropAsync();
    }

    private bool TryGetDrop(DragEventArgs e, out ExplorerDragPayload payload, out string targetDirectory)
    {
        payload = e.DataTransfer.TryGetValue(ExplorerEntriesFormat)!;
        targetDirectory = FindDropTargetPath(e.Source) ?? string.Empty;
        return !e.KeyModifiers.HasFlag(KeyModifiers.Alt)
            && !(e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            && payload is not null && !payload.Source.IsBusy
            && ViewModel?.CanTransferEntriesToDirectory(payload.Entries, targetDirectory, DropEffect(e) == DragDropEffects.Copy) == true;
    }

    private string? FindDropTargetPath(object? source)
    {
        for (var control = source as Control; control is not null; control = control.GetVisualParent() as Control)
        {
            switch (control.DataContext)
            {
                case FileSystemEntryDto
                {
                    Type: FileSystemEntryType.Directory or FileSystemEntryType.Drive
                } entry:
                    return entry.Path;
                case TreeNodeModel
                {
                    IsPlaceholder: false,
                    IsComputer: false,
                    IsNetwork: false,
                    Path: { Length: > 0 } path
                }:
                    return path;
            }

            // Empty space in the file list represents the directory currently being viewed.
            if (ReferenceEquals(control, EntriesGrid) || ReferenceEquals(control, _presentation.Items) || ReferenceEquals(control, EntriesScrollViewer))
                return ViewModel?.AddressbarPath;
        }

        return null;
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
            if (control is T value) return value;
        return null;
    }

    private string? SortFieldForHeader(DataGridColumnHeader header)
    {
        if (ViewModel is not { } vm || header.Content is not string text) return null;
        if (text == vm.NameColumnHeader) return "Name";
        if (text == vm.ModifiedColumnHeader) return "Modified";
        if (text == vm.TypeColumnHeader) return "Type";
        return text == vm.SizeColumnHeader ? "Size" : null;
    }

    private static bool IsWithinTextBox(object? source)
    {
        for (var control = source as Control; control is not null; control = control.GetVisualParent() as Control)
        {
            switch (control)
            {
                case TextBox:
                    return true;
                case DataGrid:
                    return false;
            }
        }
        return false;
    }

    private void FocusRenameEditor(FileSystemEntryDto entry)
    {
        if (EntriesGrid.IsVisible) EntriesGrid.ScrollIntoView(entry, null);
        else _presentation.Items.ScrollIntoView(entry);
        Dispatcher.UIThread.Post(() =>
        {
            var editor = EntriesScrollViewer.GetVisualDescendants().OfType<TextBox>()
                .FirstOrDefault(textBox => textBox.Classes.Contains("inline-rename")
                    && ReferenceEquals(textBox.DataContext, entry));
            if (editor is null || !ReferenceEquals(ViewModel?.EditingEntry, entry)) return;
            editor.Focus();
            var draft = editor.Text ?? entry.Name;
            var extensionIndex = entry.Type == FileSystemEntryType.File ? draft.LastIndexOf('.') : -1;
            if (extensionIndex > 0 && extensionIndex < draft.Length - 1)
            {
                editor.SelectionStart = 0;
                editor.SelectionEnd = extensionIndex;
            }
            else editor.SelectAll();
        });
    }

    private async void RenameBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not TextBox { DataContext: FileSystemEntryDto entry } editor || ViewModel is not { } vm) return;
        if (vm.IsRenameBusy || editor.IsReadOnly)
        {
            e.Handled = e.Key is Key.Escape or Key.Enter;
            return;
        }
        switch (e.Key)
        {
            case Key.Escape:
                vm.CancelRename();
                _presentation.Focus();
                e.Handled = true;
                break;
            case Key.Enter when e.KeyModifiers == KeyModifiers.None:
                e.Handled = true;
                await CommitRenameFromEditorAsync(vm, entry, editor);
                break;
        }
    }

    private async void RenameBox_LostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is not TextBox { DataContext: FileSystemEntryDto entry } editor
            || ViewModel is not { IsRenameBusy: false } vm || !ReferenceEquals(vm.EditingEntry, entry)) return;

        // LostFocus runs before the new target is published. Caption and shell gestures must
        // leave the draft for the window close guard instead of submitting it on pointer-down.
        await Task.Yield();
        if (editor.IsFocused || vm.IsRenameBusy || !ReferenceEquals(ViewModel, vm) || !HasBrowserFocus()) return;
        await CommitRenameFromEditorAsync(vm, entry, editor);
    }

    private bool HasBrowserFocus() =>
        TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Control target &&
        (target == this || this.IsVisualAncestorOf(target) ||
         NavigationToolbar.IsVisualAncestorOf(target) || HeaderTabs.IsVisualAncestorOf(target));

    private async Task CommitRenameFromEditorAsync(IExplorerBrowserModel vm, FileSystemEntryDto entry, TextBox editor)
    {
        if (!ReferenceEquals(vm.EditingEntry, entry) || vm.IsRenameBusy || editor.IsReadOnly) return;
        editor.IsReadOnly = true;
        bool committed;
        try { committed = await vm.CommitRenameAsync(); }
        finally { editor.IsReadOnly = false; }

        if (!ReferenceEquals(ViewModel, vm)) return;
        if (committed)
        {
            if (HasBrowserFocus()) _presentation.Focus();
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(ViewModel, vm) && ReferenceEquals(vm.EditingEntry, entry)
                && ReferenceEquals(editor.DataContext, entry) && !vm.IsRenameBusy && HasBrowserFocus())
            {
                editor.Focus();
                editor.SelectAll();
            }
        });
    }

    private void ClearPendingDrag()
    {
        _dragTrigger = null;
        _dragEntry = null;
        _preservedDragSelection = null;
        _toggleSelectionOnRelease = false;
    }

}
