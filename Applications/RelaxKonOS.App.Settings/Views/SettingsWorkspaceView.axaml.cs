using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.App.Settings.Views;

public partial class SettingsWorkspaceView : UserControl
{
    private readonly SettingsNavigationPresentation _navigation;

    public SettingsWorkspaceView()
    {
        InitializeComponent();
        SettingsSearchBar.BeforeFocusSearch = () => CloseNavigationDrawer(restoreFocus: false);
        // The window's title bar is not inside this view once it is fused, so the shortcut keys are
        // attached to both blocks instead of being handled by the content view alone.
        SettingsHeader.KeyDown += OnTitleBarKeyDown;
        SettingsSearchBar.KeyDown += OnTitleBarKeyDown;
        SettingsSearchBar.SearchBox.AddHandler(KeyDownEvent, (_, args) =>
        {
            if (args.KeyModifiers == KeyModifiers.None && args.Key is Key.Up or Key.Down or Key.Enter)
                args.Handled = SearchMatches.ActivateFromSearch(args.Key);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        SearchMatches.AddHandler(KeyDownEvent, (_, args) =>
        {
            if (args.KeyModifiers != KeyModifiers.None || args.Key != Key.Up || !SearchMatches.FirstResultFocused) return;
            SettingsSearchBar.FocusSearch();
            args.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _navigation = new SettingsNavigationPresentation(SettingsPageScroll, PageContent, PageHeading, () =>
            {
                // Showing results for the first keystroke must not select that character.
                if (!SettingsSearchBar.SearchBox.IsFocused) SettingsSearchBar.FocusSearch();
            },
            () => CloseNavigationDrawer(restoreFocus: false), key => (DataContext as ISettingsNavigationPresentation)?.Labels(key) ?? key);
        DataContextChanged += (_, _) => _navigation.Observe(DataContext as ISettingsNavigationPresentation);
        AttachedToVisualTree += (_, _) => _navigation.Observe(DataContext as ISettingsNavigationPresentation);
        DetachedFromVisualTree += (_, _) => { _navigation.Observe(null); _navigation.ClearHighlight(); };

        SizeChanged += (_, args) =>
        {
            var compact = args.NewSize.Width < 760;
            NavigationLayout.ColumnDefinitions[0].Width = new GridLength(compact ? 0 : 250);
            Sidebar.IsVisible = !compact;
            CompactNavigation.IsVisible = compact;
            SettingsHeader.TitleText.IsVisible = args.NewSize.Width >= 360;
            if (!compact && NavigationDrawer.IsVisible)
            {
                CloseNavigationDrawer(restoreFocus: false);
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (!SidebarNavigationList.IsEffectivelyVisible) return;
                    var index = Math.Max(0, SidebarNavigationList.SelectedIndex);
                    SidebarNavigationList.ScrollIntoView(index);
                    SidebarNavigationList.UpdateLayout();
                    SidebarNavigationList.ContainerFromIndex(index)?.Focus(NavigationMethod.Directional);
                }, Avalonia.Threading.DispatcherPriority.Loaded);
            }
        };
        HeadingLayout.SizeChanged += (_, args) =>
        {
            var narrow = args.NewSize.Width < 460;
            Grid.SetColumnSpan(Breadcrumbs, narrow ? 2 : 1);
            Grid.SetRow(PinCurrentPageButton, narrow ? 1 : 0);
            Grid.SetColumn(PinCurrentPageButton, narrow ? 0 : 1);
            PinCurrentPageButton.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        };
        KeyDown += (_, args) =>
        {
            switch (args.Key)
            {
                case Key.Escape when NavigationDrawer.IsVisible:
                    CloseNavigationDrawer(); args.Handled = true;
                    break;
                case Key.F when args.KeyModifiers.HasFlag(KeyModifiers.Control):
                    SettingsSearchBar.FocusSearch(); args.Handled = true;
                    break;
                case Key.Escape when DataContext is ISettingsNavigationPresentation { HasSearch: true } model:
                    model.SearchQuery = ""; SettingsSearchBar.FocusSearch(); args.Handled = true;
                    break;
            }
        };
    }

    private void OnTitleBarKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Handled) return;
        switch (args.Key)
        {
            case Key.F when args.KeyModifiers.HasFlag(KeyModifiers.Control):
                SettingsSearchBar.FocusSearch(); args.Handled = true;
                break;
            case Key.Escape when DataContext is ISettingsNavigationPresentation { HasSearch: true } model:
                model.SearchQuery = ""; args.Handled = true;
                break;
        }
    }

    /// <summary>The leading title-bar block: the back action and this window's own name.</summary>
    public SettingsHeaderView Header => SettingsHeader;

    /// <summary>The centre title-bar block: the search field.</summary>
    public SettingsSearchBarView SearchBar => SettingsSearchBar;

    /// <summary>
    /// Hands the two title-bar blocks to the host's role slots. This is the whole application-side
    /// contract: no view names a column, an inset or a bar height, so all three window-chrome
    /// recipes - and any recipe the host adds later - place them without this file changing.
    /// </summary>
    public void AttachWindowHeader(RelaxKonOS.WindowManager.ManagedWindow window)
    {
        SettingsHeader.DataContext = DataContext;
        SettingsSearchBar.DataContext = DataContext;
        HeaderHost.Children.Clear();
        window.View.HeaderLeading = SettingsHeader;
        window.View.HeaderCenter = SettingsSearchBar;
        window.View.HeaderTrailing = null;
    }

    private void OnOpenNavigationClick(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        NavigationDrawer.IsVisible = true;
        if (DataContext is ISettingsWorkspace model)
        {
            DrawerNavigationList.SetCurrentValue(ListBox.SelectedItemProperty, model.SelectedCategory);
            if (model.SelectedCategory is { } page) DrawerNavigationList.ScrollIntoView(page);
        }
        CloseNavigationButton.Focus();
    }

    private void OnCloseNavigationClick(object? sender, Avalonia.Interactivity.RoutedEventArgs args) => CloseNavigationDrawer();

    private void CloseNavigationDrawer(bool restoreFocus = true)
    {
        if (!NavigationDrawer.IsVisible) return;
        NavigationDrawer.IsVisible = false;
        if (restoreFocus && NavigationMenuButton.IsEffectivelyVisible) NavigationMenuButton.Focus();
    }

    private void OnDrawerKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key != Key.Enter || DrawerNavigationList.SelectedItem is not SettingsPageModel page) return;
        NavigateTo(page.Route);
        args.Handled = true;
    }

    private void OnSidebarTapped(object? sender, TappedEventArgs args)
    {
        if (args.Source is Visual source &&
            source.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is SettingsPageModel page)
            ActivateCategory(page);
    }

    private void OnSidebarKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key != Key.Enter || SidebarNavigationList.SelectedItem is not SettingsPageModel page) return;
        ActivateCategory(page);
        args.Handled = true;
    }

    private void ActivateCategory(SettingsPageModel page)
    {
        // Re-selecting the current category raises no selection change on a detail page.
        if (DataContext is ISettingsWorkspace model && (model.HasSearch || model.SelectedPage?.Route != page.Route))
            NavigateTo(page.Route);
    }

    private void OnQuickLinkClick(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (sender is Button { Tag: string route })
            NavigateTo(route);
    }

    private void OnPageRouteRequested(object? sender, string route) => NavigateTo(route);

    private void NavigateTo(string route)
    {
        if (DataContext is ISettingsWorkspace model)
        {
            var fromDrawer = NavigationDrawer.IsVisible;
            model.OpenPageCommand.Execute(route);
            CloseNavigationDrawer(restoreFocus: false);
            if (fromDrawer) PageHeading.Focus();
        }
    }

}
