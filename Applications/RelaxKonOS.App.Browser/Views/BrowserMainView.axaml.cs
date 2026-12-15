using RelaxKonOS.App.Browser.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using System.ComponentModel;
using System.Diagnostics;
using RelaxKonOS.App.Browser;
using RelaxKonOS.Protocol.Browser;

namespace RelaxKonOS.App.Browser.Views;

/// <summary>Bridges browser navigation to the view-model and selects the supported native host per platform.</summary>
public partial class BrowserMainView : UserControl
{
    internal string? WebViewDirectory { get; init; }

    /// <summary>The widest a tab may become; past this a browser tab stops growing.</summary>
    private const double MaximumTabWidth = 210;
    /// <summary>The narrowest a tab may become: one icon slot; the selected tab uses it for close.</summary>
    private const double MinimumTabWidth = 18;
    /// <summary>Width of each icon or close target slot.</summary>
    private const double TabMarkSlot = 18;
    private const double TabMarkSpacing = 6;
    /// <summary>Below this a tab has no room for a title and shows its mark alone.</summary>
    private const double TabTitleFloor = 60;
    /// <summary>Per-tab chrome: the item's margin plus its content padding.</summary>
    private const double TabItemChrome = 18;
    /// <summary>The new-tab command plus the gap before it, reserved so + stays inside the window.</summary>
    private const double TabRowChrome = 34;
    /// <summary>Distance one wheel notch travels along a strip that only scrolls sideways.</summary>
    private const double TabWheelStep = 60;

    public static readonly StyledProperty<double> TabContentWidthProperty = AvaloniaProperty.Register<BrowserMainView, double>(nameof(TabContentWidth), MaximumTabWidth);
    public double TabContentWidth { get => GetValue(TabContentWidthProperty); private set => SetValue(TabContentWidthProperty, value); }
    public static readonly StyledProperty<double> TabTitleWidthProperty = AvaloniaProperty.Register<BrowserMainView, double>(nameof(TabTitleWidth));
    public double TabTitleWidth { get => GetValue(TabTitleWidthProperty); private set => SetValue(TabTitleWidthProperty, value); }
    public static readonly StyledProperty<bool> IsTabTitleVisibleProperty = AvaloniaProperty.Register<BrowserMainView, bool>(nameof(IsTabTitleVisible), true);
    public bool IsTabTitleVisible { get => GetValue(IsTabTitleVisibleProperty); private set => SetValue(IsTabTitleVisibleProperty, value); }
    public static readonly StyledProperty<bool> IsCompactNavigationProperty = AvaloniaProperty.Register<BrowserMainView, bool>(nameof(IsCompactNavigation));
    public bool IsCompactNavigation { get => GetValue(IsCompactNavigationProperty); private set => SetValue(IsCompactNavigationProperty, value); }

    public void AttachWindowHeader(RelaxKonOS.WindowManager.ManagedWindow window)
    {
        if (ReferenceEquals(window.View.HeaderTabs, HeaderTabs)) return;
        HeaderTabs.DataContext = NavigationHeader.DataContext = DataContext;
        ContentDock.Children.Remove(HeaderTabs);
        ContentDock.Children.Remove(NavigationHeader);
        window.View.HeaderLeading = window.View.HeaderCenter = window.View.HeaderTrailing = null;
        window.View.HeaderTabs = HeaderTabs;
        window.View.HeaderToolbar = NavigationHeader;
    }

    private void NavigationHeader_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        IsCompactNavigation = e.NewSize.Width < 520;
        ForwardButton.IsVisible = HomeButton.IsVisible = SidebarButton.IsVisible = !IsCompactNavigation;
        UpdateBookmarkVisibility();
    }

    private void TabPicker_SelectionChanged(object? sender, SelectionChangedEventArgs e) => TabPickerButton.Flyout?.Hide();

    private const double DefaultSidebarWidth = 320;
    private const double SidebarSplitterWidth = 4;

    private BrowserViewModel? _observedViewModel;
    private readonly bool _useExternalBrowser = OperatingSystem.IsLinux();
    private NativeWebView? _webView;
    private readonly Grid _surfaces = new();
    private readonly Dictionary<BrowserTabViewModel, NativeWebView> _tabViews = new();
    private bool _nativeVisible = true;
    private bool _closed;
    private int _openMenus;
    private double _sidebarWidth = DefaultSidebarWidth;

    private ColumnDefinition SidebarColumn => BrowserContentGrid.ColumnDefinitions[2];
    private ColumnDefinition SidebarSplitterColumn => BrowserContentGrid.ColumnDefinitions[1];

    public BrowserMainView()
    {
        InitializeComponent();
        // The strip no longer measures itself: it is exactly as wide as its tabs, and the scroller
        // around it is what those tabs divide between them.
        TabScroller.SizeChanged += (_, e) =>
        {
            UpdateTabLayout(e.NewSize.Width);
            Avalonia.Threading.Dispatcher.UIThread.Post(ScrollActiveTabIntoView, Avalonia.Threading.DispatcherPriority.Background);
        };
        TabStrip.SelectionChanged += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(ScrollActiveTabIntoView, Avalonia.Threading.DispatcherPriority.Background);
        // Tunnelling on the strip's own scroller keeps the wheel inside the tab row.
        TabScroller.AddHandler(PointerWheelChangedEvent, OnTabStripWheel, RoutingStrategies.Tunnel);
        BrowserDiagnostics.Record(_useExternalBrowser
            ? "BrowserMainView initialized; Linux will use the system browser process."
            : "BrowserMainView initialized; creating embedded NativeWebView.");
        // Native surfaces are created lazily so an empty tab has no heavyweight adapter.
        if (!_useExternalBrowser)
            WebViewHost.Content = new RelaxKonOS.UI.NativeSurfaceLayer { Child = _surfaces };
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SidebarPanel.AddHandler(KeyDownEvent, NavigateCollection, RoutingStrategies.Tunnel);
        SidebarPanel.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || e.Handled) return;
            if (ViewModel is { CollectionFilter.Length: > 0 })
            {
                ClearCollectionFilter_Click(null, e);
                e.Handled = true;
                return;
            }
            if (ViewModel is { } model) model.IsSidebarVisible = false;
            if (SidebarButton.IsVisible) SidebarButton.Focus();
            else BrowserMenuButton.Focus();
            e.Handled = true;
        };
        BrowserContentGrid.SizeChanged += (_, _) =>
        {
            if (ViewModel is { } model) UpdateSidebarLayout(model.IsSidebarVisible);
        };
    }

    /// <summary>
    /// Gives every tab the same share of the strip. A browser answers one more tab by narrowing all
    /// of them rather than by pushing the + off the row; only once a tab is down to its own mark
    /// does the strip start scrolling, and the tab list stays the way to reach what scrolled away.
    /// </summary>
    private void UpdateTabLayout(double available)
    {
        // The view model's tab list is the authority: a ListBox applies items a beat behind a
        // collection change, and dividing the row by a stale count would leave the last tab short.
        var count = ViewModel?.Tabs.Count ?? TabStrip.ItemCount;
        // The share is floored: item measurement rounds every tab up to whole pixels, so a share
        // taken from an unrounded division would walk the + past the end of the row.
        var share = count > 0 && available > 0
            ? Math.Floor(Math.Max(0, available - TabRowChrome) / count) - TabItemChrome
            : MaximumTabWidth;
        TabContentWidth = Math.Clamp(share, MinimumTabWidth, MaximumTabWidth);
        IsTabTitleVisible = TabContentWidth >= TabTitleFloor;
        TabTitleWidth = Math.Max(0, TabContentWidth - 2 * TabMarkSlot - 2 * TabMarkSpacing);
    }

    /// <summary>Keeps the tab the user is on inside the strip's window, however it was chosen.</summary>
    private void ScrollActiveTabIntoView()
    {
        if (TabStrip.SelectedItem is not { } tab || TabStrip.ContainerFromItem(tab) is not Control container) return;
        var extent = TabScroller.Extent.Width;
        var viewport = TabScroller.Viewport.Width;
        if (extent <= viewport || container.TranslatePoint(default, TabScroller) is not { } origin) return;
        var offset = TabScroller.Offset.X;
        // The + rides after the last tab, so standing on that tab has to bring the row's own end
        // into the window too; scrolling to the tab's edge alone would leave the + just past it.
        var count = ViewModel?.Tabs.Count ?? TabStrip.ItemCount;
        if (count > 0 && ReferenceEquals(TabStrip.ContainerFromIndex(count - 1), container)) offset = extent;
        else if (origin.X < 0) offset += origin.X;
        else if (origin.X + container.Bounds.Width > viewport) offset += origin.X + container.Bounds.Width - viewport;
        TabScroller.Offset = TabScroller.Offset.WithX(Math.Clamp(offset, 0, extent - viewport));
    }

    /// <summary>Scrolls the strip by whole wheel notches; reports whether it actually moved.</summary>
    internal bool ScrollTabsBy(double notches)
    {
        var range = TabScroller.Extent.Width - TabScroller.Viewport.Width;
        if (range <= 0) return false;
        var next = Math.Clamp(TabScroller.Offset.X - notches * TabWheelStep, 0, range);
        if (next == TabScroller.Offset.X) return false;
        TabScroller.Offset = TabScroller.Offset.WithX(next);
        return true;
    }

    private void OnTabStripWheel(object? sender, PointerWheelEventArgs e)
    {
        if (ScrollTabsBy(e.Delta.Y)) e.Handled = true;
    }

    /// <summary>Moves keyboard focus to the address field and selects the current address.</summary>
    public void FocusAddressBox()
    {
        AddressBox.Focus();
        AddressBox.SelectAll();
    }

    private void CreateEmbeddedWebView(BrowserTabViewModel tab)
    {
        var webView = new NativeWebView();
        if (WebViewDirectory is { } directory)
            webView.EnvironmentRequested += (_, args) => ConfigureWebViewEnvironment(directory, args);
        webView.NavigationStarted += (_, args) =>
        {
            if (_closed || !_tabViews.ContainsKey(tab)) return;
            if (ViewModel?.SelectedTab == tab && TryOpenNativeLinkOnHost(args)) return;
            tab.Source = webView.Source;
            tab.IsLoading = true;
            tab.CanGoBack = webView.CanGoBack;
            tab.CanGoForward = webView.CanGoForward;
            if (ViewModel?.SelectedTab == tab)
                OnNavigationStarted(webView.Source, webView.CanGoBack, webView.CanGoForward, "NativeWebView");
        };
        webView.NavigationCompleted += (_, _) =>
        {
            if (_closed || !_tabViews.ContainsKey(tab)) return;
            tab.Source = webView.Source;
            tab.IsLoading = false;
            tab.CanGoBack = webView.CanGoBack;
            tab.CanGoForward = webView.CanGoForward;
            if (ViewModel?.SelectedTab == tab)
                OnNavigationCompleted(webView.Source, webView.CanGoBack, webView.CanGoForward, "NativeWebView");
            else if (webView.Source is { } source)
                ViewModel?.RecordBackgroundVisit(source);
        };
        _tabViews.Add(tab, webView);
        _surfaces.Children.Add(webView);
        _webView = webView;
        UpdateNativeVisibility();
    }

    private void SelectTab(BrowserTabViewModel tab)
    {
        _webView = _tabViews.GetValueOrDefault(tab);
        UpdateNativeVisibility();
    }

    private void CloseTabSurface(BrowserTabViewModel tab)
    {
        if (!_tabViews.Remove(tab, out var surface)) return;
        surface.Stop();
        surface.IsVisible = false;
        _surfaces.Children.Remove(surface);
    }

    private void UpdateNativeVisibility()
    {
        foreach (var surface in _tabViews.Values)
            surface.IsVisible = _nativeVisible && PageContent.IsVisible && _openMenus == 0 && ReferenceEquals(surface, _webView);
    }

    private static void ConfigureWebViewEnvironment(string browserRoot, WebViewEnvironmentRequestedEventArgs e)
    {
        BrowserDiagnostics.Record($"NativeWebView environment requested: {e.GetType().FullName}.");
        switch (e)
        {
            case Avalonia.Platform.WindowsWebView2EnvironmentRequestedEventArgs windows:
                windows.UserDataFolder = browserRoot;
                break;
            case Avalonia.Platform.GtkWebViewEnvironmentRequestedEventArgs gtk:
                gtk.BaseDataDirectory = browserRoot;
                gtk.BaseCacheDirectory = System.IO.Path.Combine(browserRoot, "cache");
                break;
            case Avalonia.Platform.LinuxWpeWebViewEnvironmentRequestedEventArgs wpe:
                wpe.DataDirectory = browserRoot;
                wpe.CacheDirectory = System.IO.Path.Combine(browserRoot, "cache");
                wpe.PreferWebKitGtkInstead = true;
                break;
            case Avalonia.Platform.AppleWKWebViewEnvironmentRequestedEventArgs apple:
                // WKWebView does not expose a directory override. Keep browser state in memory
                // rather than writing a second persistent store outside the selected root.
                apple.NonPersistentDataStore = true;
                break;
        }
    }

    private BrowserViewModel? ViewModel => DataContext as BrowserViewModel;

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        BrowserDiagnostics.Record("BrowserMainView loaded.");
        WireWebViewCommands();
        ObserveViewModel();
        // Let an embedded WebView receive keyboard input.
        _webView?.Focus();
    }

    /// <summary>把 VM 的 GoBack/GoForward/Refresh/Stop 命令接到 NativeWebView 的实际方法。</summary>
    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        BrowserDiagnostics.Record("BrowserMainView unloaded.");
        if (_observedViewModel is null)
            return;

        _observedViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        _observedViewModel.Tabs.CollectionChanged -= TabsChanged;
        _observedViewModel = null;
    }

    /// <summary>Keeps an embedded platform-native WebView from floating above inactive windows.</summary>
    public void SetWebViewVisible(bool isVisible)
    {
        _nativeVisible = isVisible;
        UpdateNativeVisibility();
    }

    public void ClosePlatformBrowser()
    {
        if (_closed) return;
        _closed = true;
        foreach (var tab in _tabViews.Keys.ToArray()) CloseTabSurface(tab);
        if (_observedViewModel is { } model)
        {
            model.PropertyChanged -= ViewModel_PropertyChanged;
            model.ViewNavigateRequested = null;
            model.ViewTabSelectedRequested = null;
            model.ViewTabClosedRequested = null;
            model.ViewGoBackRequested = null;
            model.ViewGoForwardRequested = null;
            model.ViewRefreshRequested = null;
            model.ViewStopRequested = null;
            model.OpenWithHostRequested = null;
        }
        _observedViewModel = null;
        _webView = null;
    }

    private void ObserveViewModel()
    {
        var viewModel = ViewModel;
        if (ReferenceEquals(_observedViewModel, viewModel))
            return;

        if (_observedViewModel is not null)
        {
            _observedViewModel.PropertyChanged -= ViewModel_PropertyChanged;
            _observedViewModel.Tabs.CollectionChanged -= TabsChanged;
        }

        _unfilteredPositions.Clear();
        _observedViewModel = viewModel;
        if (viewModel is null)
            return;

        viewModel.PropertyChanged += ViewModel_PropertyChanged;
        UpdateBookmarkVisibility();
        // Every tab that arrives or leaves re-divides the row, so the share is recomputed from the
        // tab count rather than from the strip's own size.
        viewModel.Tabs.CollectionChanged += TabsChanged;
        UpdateSidebarLayout(viewModel.IsSidebarVisible);
        UpdateTabLayout(TabScroller.Bounds.Width);
    }

    private void TabsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        UpdateTabLayout(TabScroller.Bounds.Width);
        Avalonia.Threading.Dispatcher.UIThread.Post(ScrollActiveTabIntoView, Avalonia.Threading.DispatcherPriority.Background);
    }

    private void UpdateBookmarkVisibility() =>
        BookmarkButton.IsVisible = !IsCompactNavigation && ViewModel?.HasAddressDraft != true;

    private readonly Dictionary<ListBox, Vector> _unfilteredPositions = new();

    private void TrackCollectionPosition(BrowserViewModel model)
    {
        var list = model.IsHistorySidebar ? HistoryList : BookmarksList;
        if (list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is not { } scroll) return;
        // A tab switch clears the old filter before its list can lay out again.
        // Keep the original offset until that particular list is visible.
        if (model.HasCollectionFilter) _unfilteredPositions.TryAdd(list, scroll.Offset);
        if (!_unfilteredPositions.TryGetValue(list, out var previous)) return;
        var target = model.HasCollectionFilter ? default : previous;
        var query = model.CollectionFilter;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (ViewModel != model || model.CollectionFilter != query || !list.IsEffectivelyVisible) return;
            list.UpdateLayout();
            scroll.Offset = target;
            if (!model.HasCollectionFilter) _unfilteredPositions.Remove(list);
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not BrowserViewModel viewModel) return;
        if (e.PropertyName == nameof(BrowserViewModel.IsSidebarVisible))
        {
            UpdateSidebarLayout(viewModel.IsSidebarVisible);
            if (viewModel.IsSidebarVisible && !viewModel.HasCollectionFilter) TrackCollectionPosition(viewModel);
        }
        else if (e.PropertyName is nameof(BrowserViewModel.HasCollectionFilter) or nameof(BrowserViewModel.ActiveSidebarTab))
            TrackCollectionPosition(viewModel);
        else if (e.PropertyName == nameof(BrowserViewModel.HasAddressDraft))
            UpdateBookmarkVisibility();
        else if (e.PropertyName == nameof(BrowserViewModel.SelectedTab))
            DismissCompactCollection();
    }

    private void DismissCompactCollection()
    {
        if (!PageContent.IsVisible && ViewModel is { } model) model.IsSidebarVisible = false;
    }

    private void UpdateSidebarLayout(bool isVisible)
    {
        var available = BrowserContentGrid.Bounds.Width;
        var compact = isVisible && available is > 0 and < 480;
        if (!isVisible && SidebarSplitter.IsVisible && SidebarColumn.ActualWidth > 0)
            _sidebarWidth = SidebarColumn.ActualWidth;

        PageContent.IsVisible = !compact;
        SidebarSplitter.IsVisible = isVisible && !compact;
        SidebarSplitterColumn.Width = new GridLength(SidebarSplitter.IsVisible ? SidebarSplitterWidth : 0);
        BrowserContentGrid.ColumnDefinitions[0].Width = compact ? new GridLength(0) : GridLength.Star;
        var preferredWidth = available > 0 ? Math.Min(_sidebarWidth, available * 0.45) : _sidebarWidth;
        SidebarColumn.Width = compact ? GridLength.Star : new GridLength(isVisible ? preferredWidth : 0);
        UpdateNativeVisibility();
    }

    private void WireWebViewCommands()
    {
        if (ViewModel is null) return;
        ViewModel.ViewNavigateRequested = NavigatePlatformWebView;
        ViewModel.ViewTabSelectedRequested = SelectTab;
        ViewModel.ViewTabClosedRequested = CloseTabSurface;
        if (ViewModel.SelectedTab is { } tab) SelectTab(tab);
        ViewModel.ViewGoBackRequested = () => { DismissCompactCollection(); _webView?.GoBack(); };
        ViewModel.ViewGoForwardRequested = () => { DismissCompactCollection(); _webView?.GoForward(); };
        ViewModel.ViewRefreshRequested = () =>
        {
            if (_webView is not null)
                _webView.Refresh();
            else if (ViewModel.SelectedTab?.Source is { } source)
                OpenWithSystemBrowser(source);
        };
        ViewModel.ViewStopRequested = () => _webView?.Stop();
        ViewModel.OpenWithHostRequested = source =>
        {
            DismissCompactCollection();
            OpenWithSystemBrowser(source, reportNavigation: false);
        };
        ViewModel.UpdateNavigationState(_webView?.CanGoBack ?? false, _webView?.CanGoForward ?? false);
    }

    private void CloseTab_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: BrowserTabViewModel tab })
            ViewModel?.CloseTabCommand.Execute(tab);
        e.Handled = true;
    }

    private void FocusAddress_Click(object? sender, RoutedEventArgs e) => FocusAddressBox();

    // ---- 地址栏 ----

    private static int PageTarget(ListBox list, bool down, int? current = null)
    {
        // History headings make row heights uneven. Count only fully visible entries.
        var viewport = list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        if (viewport is null || list.ItemCount == 0) return 0;
        var first = int.MaxValue;
        var last = -1;
        var mostVisible = 0;
        var maxHeight = 0d;
        var step = 0;
        foreach (var row in list.GetRealizedContainers())
        {
            var index = list.IndexFromContainer(row);
            if (index < 0 || row.TranslatePoint(default, viewport) is not { } point) continue;
            var bottom = point.Y + row.Bounds.Height;
            var height = Math.Min(bottom, viewport.Viewport.Height) - Math.Max(0, point.Y);
            if (height > maxHeight) (mostVisible, maxHeight) = (index, height);
            if (height <= 0 || point.Y < -1 || bottom > viewport.Viewport.Height + 1) continue;
            first = Math.Min(first, index);
            last = Math.Max(last, index);
            step++;
        }
        if (current is null) return step == 0 ? mostVisible : down ? last : first;
        step = Math.Max(1, step);
        return Math.Clamp(current.Value + (down ? step : -step), 0, list.ItemCount - 1);
    }

    private void NavigateCollection(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _openMenus != 0 || ViewModel is not { } model) return;
        if (e.Key == Key.F && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
        {
            CollectionSearch.Focus(NavigationMethod.Directional);
            CollectionSearch.SelectAll();
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers != KeyModifiers.None) return;
        var list = model.IsHistorySidebar ? HistoryList : BookmarksList;
        int index;
        if (CollectionSearch.IsFocused)
        {
            if (e.Key is Key.PageUp or Key.PageDown)
                index = PageTarget(list, e.Key == Key.PageDown);
            else if (e.Key is Key.Up or Key.Down)
                index = e.Key == Key.Down ? 0 : list.ItemCount - 1;
            else return;
        }
        else
        {
            if (e.Source is not Button button || !button.Classes.Contains("browser-entry") ||
                button.FindAncestorOfType<ListBoxItem>() is not { } row) return;
            var current = list.IndexFromContainer(row);
            if (current < 0) return;
            if (current == 0 && e.Key == Key.Up)
            {
                CollectionSearch.Focus(NavigationMethod.Directional);
                CollectionSearch.SelectAll();
                e.Handled = true;
                return;
            }
            index = e.Key switch
            {
                Key.Down => Math.Min(current + 1, list.ItemCount - 1),
                Key.Up => current - 1,
                Key.Home => 0,
                Key.End => list.ItemCount - 1,
                Key.PageUp or Key.PageDown => PageTarget(list, e.Key == Key.PageDown, current),
                _ => -1
            };
            if (index < 0) return;
        }

        e.Handled = true;
        if (list.ItemCount == 0) return;
        // Realize the row before focusing its open action, never the adjacent menu.
        list.ScrollIntoView(index);
        list.UpdateLayout();
        var target = list.ContainerFromIndex(index)?.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(b => b.Classes.Contains("browser-entry"));
        if (target != null && (target.IsFocused || target.Focus(NavigationMethod.Directional))) target.BringIntoView();
    }

    private void ClearCollectionFilter_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is { } model) model.CollectionFilter = "";
        CollectionSearch.Focus();
    }

    private void Go_Click(object? sender, RoutedEventArgs e)
    {
        AddressBox.Focus();
        SubmitAddress();
    }

    private void SubmitAddress()
    {
        DismissCompactCollection();
        ViewModel?.NavigateCommand.Execute(AddressBox.Text);
    }

    private void AddressBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && ViewModel?.RestoreAddress() == true)
        {
            AddressBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            SubmitAddress();
            e.Handled = true;
        }
    }

    internal void FocusBrowserMenu() => BrowserMenuButton.Focus();

    private void MenuOpened(object? sender, EventArgs e)
    {
        ++_openMenus;
        UpdateNativeVisibility();
    }

    private void MenuClosed(object? sender, EventArgs e)
    {
        _openMenus = Math.Max(0, _openMenus - 1);
        UpdateNativeVisibility();
    }

    private void OpenEntry_Click(object? sender, RoutedEventArgs e)
    {
        var url = (sender as Control)?.DataContext switch
        {
            BookmarkDto bookmark => bookmark.Url,
            BrowserHistoryRow history => history.Item.Url,
            _ => null
        };
        if (url is null) return;
        DismissCompactCollection();
        ViewModel?.NavigateCommand.Execute(url);
    }

    private async void EntryMenu_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem menu || ViewModel is not { } model) return;
        var bookmark = menu.DataContext as BookmarkDto;
        var history = (menu.DataContext as BrowserHistoryRow)?.Item;
        var url = bookmark?.Url ?? history?.Url;
        if (url is null) return;
        try
        {
            switch (menu.Tag as string)
            {
                case "open":
                    DismissCompactCollection();
                    await model.NavigateCommand.ExecuteAsync(url);
                    break;
                case "new-tab":
                    model.AddTabCommand.Execute(null);
                    await model.NavigateCommand.ExecuteAsync(url);
                    break;
                case "copy":
                    var clipboard = TopLevel.GetTopLevel(this)?.Clipboard ?? throw new InvalidOperationException("Clipboard is unavailable.");
                    await clipboard.SetTextAsync(url);
                    model.StatusText = model.Text.Ref("browser.copied_link");
                    break;
                case "delete" when bookmark is not null: await model.DeleteBookmarkCommand.ExecuteAsync(bookmark); break;
                case "delete" when history is not null: await model.DeleteHistoryCommand.ExecuteAsync(history); break;
            }
        }
        catch (Exception error)
        {
            model.StatusText = model.Text.Ref("browser.entry_failed", error.Message);
        }
    }

    private void NavigatePlatformWebView(Uri source)
    {
        DismissCompactCollection();
        if (!_useExternalBrowser && _webView is null && ViewModel?.SelectedTab is { } tab)
            CreateEmbeddedWebView(tab);
        if (_webView is not null)
        {
            if (_webView.Source == source) { _webView.Refresh(); return; }
            _webView.Navigate(source);
            return;
        }

        OpenWithSystemBrowser(source);
    }

    private void OpenWithSystemBrowser(Uri source, bool reportNavigation = true)
    {
        try
        {
            var startInfo = new ProcessStartInfo(source.AbsoluteUri)
            {
                UseShellExecute = true,
            };
            Process.Start(startInfo);
            BrowserDiagnostics.Record($"Delegated navigation to the host browser: {BrowserDiagnostics.SanitizeUri(source)}.");
            if (reportNavigation)
            {
                OnNavigationStarted(source, false, false, "SystemBrowser");
                OnNavigationCompleted(source, false, false, "SystemBrowser");
            }
        }
        catch (Exception exception)
        {
            BrowserDiagnostics.Record($"Host browser launch failed: {exception.GetType().Name}: {exception.Message}");
            if (reportNavigation)
                ViewModel?.OnNavigationCompleted(source, isSuccess: false);
        }
    }

    /// <summary>Cancel an embedded, user-clicked HTTP(S) navigation when the user selected the host browser.</summary>
    private bool TryOpenNativeLinkOnHost(object? navigationArgs)
    {
        var source = _webView?.Source;
        if (ViewModel?.LinkOpenTarget != BrowserLinkOpenTarget.HostBrowser || source is null
            || (!source.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)
                && !source.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
            return false;

        try
        {
            // Avalonia exposes a platform-neutral event but currently uses platform-specific
            // argument types. All supported adapters expose Cancel; dynamic keeps this source
            // independent of backend-only assemblies.
            ((dynamic)navigationArgs!).Cancel = true;
            OpenWithSystemBrowser(source);
            return true;
        }
        catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            // A backend without cancellable navigation still keeps the in-app page usable.
            return false;
        }
    }

    private void OnNavigationStarted(Uri? url, bool canGoBack, bool canGoForward, string host)
    {
        BrowserDiagnostics.Record($"{host} navigation started: {BrowserDiagnostics.SanitizeUri(url)}.");
        if (ViewModel is null)
            return;

        if (url is not null)
            ViewModel.OnNavigationStarted(url);
        ViewModel.UpdateNavigationState(canGoBack, canGoForward);
    }

    private void OnNavigationCompleted(Uri? url, bool canGoBack, bool canGoForward, string host)
    {
        BrowserDiagnostics.Record($"{host} navigation completed: {BrowserDiagnostics.SanitizeUri(url)}.");
        if (ViewModel is null)
            return;

        ViewModel.OnNavigationCompleted(url, isSuccess: true);
        ViewModel.UpdateNavigationState(canGoBack, canGoForward);
    }
}
