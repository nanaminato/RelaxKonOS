using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RelaxKonOS.Shell;
using Avalonia.Input;
using RelaxKonOS.Example.Windows11DesktopShell.ViewModels;

namespace RelaxKonOS.Example.Windows11DesktopShell.Views;

public partial class Windows11ShellView : UserControl
{
    private Button? _panelOpener;
    private (ScrollViewer View, Vector Offset)? _startPosition;

    public Windows11ShellView()
    {
        InitializeComponent();
        StartLayer.PropertyChanged += (_, change) =>
        {
            if (change.Property != IsVisibleProperty) return;
            StartLayer.LayoutUpdated -= RestoreStartPosition;
            _startPosition = null;
            if (StartLayer.IsVisible)
            {
                QuickActionsScroll.Offset = default;
                AppResults.Offset = default;
            }
        };
        SwitchLauncherList.Click += (_, _) =>
        {
            AppResults.Offset = default;
            LauncherSearch.Focus();
        };
        ClearLauncherSearch.Click += (_, _) =>
        {
            if (DataContext is Windows11ShellViewModel vm) vm.SearchQuery = string.Empty;
            LauncherSearch.Focus();
        };
        LauncherSearch.TextChanging += (_, _) =>
        {
            StartLayer.LayoutUpdated -= RestoreStartPosition;
            if (!StartLayer.IsVisible) return;
            if (!string.IsNullOrWhiteSpace(LauncherSearch.Text))
            {
                var page = DataContext is Windows11ShellViewModel { IsAllAppsOpen: true } ? AppResults : QuickActionsScroll;
                _startPosition ??= (page, page.Offset);
                AppResults.Offset = default;
            }
            else if (_startPosition.HasValue)
            {
                // Wait until the unfiltered list has its full extent before setting the offset.
                StartLayer.LayoutUpdated += RestoreStartPosition;
            }
        };
        StartLayer.AddHandler(KeyDownEvent, NavigateStart, RoutingStrategies.Tunnel);
        LauncherInteraction.Attach(LauncherSearch, AppTiles, AppResults, "start-tile");
        PinnedTiles.ItemsPanel = AppTiles.ItemsPanel;
        PinnedTiles.ItemTemplate = AppTiles.ItemTemplate;
        LauncherInteraction.Attach(LauncherSearch, StartHome, QuickActionsScroll, "start-tile");
        QuickPanel.AddHandler(KeyDownEvent, NavigateQuickSettings, RoutingStrategies.Tunnel);
        LauncherInteraction.KeepFocusVisible(QuickPanel, QuickScroll);
        Windows11ShellViewModel? launcher = null;
        DataContextChanged += (_, _) =>
        {
            if (launcher is not null) launcher.LauncherItemsChanging -= RestoreSearchFocus;
            launcher = DataContext as Windows11ShellViewModel;
            if (launcher is not null) launcher.LauncherItemsChanging += RestoreSearchFocus;
        };

        void RestoreSearchFocus(bool pinned)
        {
            var items = pinned ? PinnedTiles : AppTiles;
            if (items.IsKeyboardFocusWithin && LauncherSearch.IsEffectivelyVisible)
                LauncherSearch.Focus(NavigationMethod.Directional);
        }

        LauncherSearch.KeyDown += (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            if (e.Key != Key.Enter || DataContext is not Windows11ShellViewModel { IsSearching: true } vm) return;
            if (vm.FilteredApplications.FirstOrDefault() is not { } entry || !vm.OpenApplicationCommand.CanExecute(entry)) return;
            vm.OpenApplicationCommand.Execute(entry);
            e.Handled = true;
        };
        LauncherInteraction.EnableHorizontalWheel(TaskbarApplicationScroller, 48);
        LauncherInteraction.KeepFocusVisible(DesktopShortcuts, DesktopScroller);
        LauncherInteraction.EnableHorizontalWheel(DesktopScroller, 102);
        LauncherInteraction.AttachButtonNavigation(TaskbarRow, arrowsOnly: true);
        LauncherInteraction.AttachTaskbarNavigation(TaskbarApplications, TaskbarApplicationScroller);
        LauncherInteraction.AttachTaskbarNavigation(StyleChoices, StyleScroller, vertical: true);
        void AlignTaskbar()
        {
            var reserve = SystemTray.Bounds.Width + SystemTray.Margin.Right;
            TaskbarCenter.Margin = new Thickness(Math.Clamp(Bounds.Width - reserve - 242, 0, reserve), 0, 0, 0);
        }
        StartActions.SizeChanged += (_, e) => StartActions.Columns = e.NewSize.Width < 390 ? 2 : 3;
        SystemTray.SizeChanged += (_, _) => AlignTaskbar();
        SizeChanged += (_, e) =>
        {
            var narrowTray = e.NewSize.Width < 460;
            StartButton.Width = SearchButton.Width = TaskViewButton.Width =
                QuickSettingsButton.Width = TrayShowDesktop.Width = narrowTray ? 36 : 46;
            TaskbarActions.Spacing = narrowTray ? 0 : 4;
            TrayClock.Margin = new Thickness(narrowTray ? 4 : 8, 0);
            TrayClock.Width = Math.Clamp(e.NewSize.Width - 340, 72, 100);
            AlignTaskbar();
            QuickPanel.HorizontalAlignment = e.NewSize.Width < 364
                ? Avalonia.Layout.HorizontalAlignment.Stretch : Avalonia.Layout.HorizontalAlignment.Right;
            QuickPanel.Width = Math.Min(340, Math.Max(0, e.NewSize.Width - 24));
            QuickHeading.IsVisible = e.NewSize.Height >= 300;
            QuickPanel.Padding = new Thickness(e.NewSize.Height < 300 ? 8 : 16);
            var compact = e.NewSize.Height < 470;
            SearchRow.Margin = compact ? new Thickness(12, 8) : new Thickness(32, 28, 32, 18);
            if (compact && StartFooter.IsKeyboardFocusWithin && LauncherSearch.IsEffectivelyVisible)
                LauncherSearch.Focus(NavigationMethod.Directional);
            SectionHeading.IsVisible = StartFooter.IsVisible = !compact;
            Grid.SetRow(SectionRow, compact ? 0 : 1);
            Grid.SetColumn(SectionRow, compact ? 1 : 0);
            SectionRow.Margin = compact ? new Thickness(0, 8, 12, 8) : new Thickness(38, 0, 38, 12);
            QuickActionsScroll.Margin = AppResults.Margin = compact ? new Thickness(10, 0, 10, 6) : new Thickness(30, 0, 30, 26);
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape && DataContext is Windows11ShellViewModel vm && (vm.IsStartOpen || vm.IsQuickSettingsOpen))
            {
                DismissPanel(vm);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        DesktopArea.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(DesktopArea).Properties.IsLeftButtonPressed) return;
            if (IsWindowInput(e.Source)) return;
            if (e.Source is Visual source && source.GetVisualAncestors().Prepend(source)
                .Any(visual => visual is Avalonia.Controls.Primitives.ScrollBar)) return;
            for (var control = e.Source as Control; control is not null && control != DesktopArea; control = control.Parent as Control)
                if (control is Button || control == WindowHost) return;
            if (DataContext is not Windows11ShellViewModel vm) return;
            _initialSelection = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Shift)) != 0
                ? vm.DesktopEntries.Where(item => item.IsSelected).Select(item => item.Id).ToArray() : [];
            vm.SetDesktopSelection(_initialSelection);
            _origin = e.GetPosition(DesktopArea);
            DesktopArea.Focus();
            _selectionPointer = e.Pointer;
            e.Pointer.Capture(DesktopArea);
            e.Handled = true;
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        DesktopArea.PointerMoved += (_, e) =>
        {
            if (_origin is not { } origin || DataContext is not Windows11ShellViewModel vm) return;
            var bounds = new Rect(origin, e.GetPosition(DesktopArea)).Normalize();
            if (bounds.Width < 4 && bounds.Height < 4) return;
            SelectionRectangle.IsVisible = true;
            Canvas.SetLeft(SelectionRectangle, bounds.X);
            Canvas.SetTop(SelectionRectangle, bounds.Y);
            SelectionRectangle.Width = bounds.Width;
            SelectionRectangle.Height = bounds.Height;
            var hits = DesktopArea.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible && button.DataContext is ShellDesktopEntry)
                .Where(button => button.TranslatePoint(default, DesktopArea) is { } point && bounds.Intersects(new Rect(point, button.Bounds.Size)))
                .Select(button => ((ShellDesktopEntry)button.DataContext!).Id);
            vm.SetDesktopSelection(_initialSelection.Concat(hits));
            e.Handled = true;
        };
        DesktopArea.PointerReleased += (_, e) =>
        {
            if (_origin is null) return;
            EndSelection();
            e.Handled = true;
        };
        DesktopArea.PointerCaptureLost += (_, _) => EndSelection();
        DesktopArea.KeyDown += (_, e) =>
        {
            if (IsWindowInput(e.Source) || e.Handled) return;
            if (DataContext is not Windows11ShellViewModel vm) return;
            if (e.Key == Key.A && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0)
            {
                if (vm.AreDesktopIconsVisible) vm.SetDesktopSelection(vm.DesktopEntries.Select(item => item.Id));
                e.Handled = true;
            }
            else if (e.Key is Key.C or Key.X && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0)
            {
                var entry = vm.DesktopEntries.FirstOrDefault(item => item.IsSelected && item.Kind is ShellDesktopEntryKind.File or ShellDesktopEntryKind.Folder);
                if (entry is not null) (e.Key == Key.C ? vm.CopyDesktopEntryCommand : vm.CutDesktopEntryCommand).Execute(entry);
                e.Handled = true;
            }
            else if (vm.IsWorkspaceDesktop && e.Key == Key.F2 && e.KeyModifiers == KeyModifiers.None)
            {
                var selection = vm.DesktopEntries.Where(item => item.IsSelected).Take(2).ToArray();
                if (selection is [{ Kind: ShellDesktopEntryKind.File or ShellDesktopEntryKind.Folder } entry])
                    vm.RenameDesktopEntryCommand.Execute(entry);
                e.Handled = true;
            }
            else if (e.Key == Key.Delete)
            {
                var entry = vm.DesktopEntries.FirstOrDefault(item => item.IsSelected);
                if (entry is not null) vm.DeleteDesktopEntryCommand.Execute(entry);
                e.Handled = true;
            }
            else if (vm.IsWorkspaceDesktop && e.Key == Key.V && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
            {
                var selection = vm.DesktopEntries.Where(item => item.IsSelected).Take(2).ToArray();
                if (selection is [{ Kind: ShellDesktopEntryKind.Folder } folder])
                    vm.PasteDesktopEntryCommand.Execute(folder);
                else vm.PasteDesktopCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                EndSelection();
                vm.ClearDesktopSelection();
                e.Handled = true;
            }
        };
    }

    private void DismissPanel_OnClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is Windows11ShellViewModel vm) DismissPanel(vm);
    }

    private void DismissPanel(Windows11ShellViewModel vm)
    {
        vm.CloseFlyoutsCommand.Execute(null);
        _panelOpener?.Focus();
        _panelOpener = null;
    }

    private void RestoreStartPosition(object? sender, EventArgs e)
    {
        StartLayer.LayoutUpdated -= RestoreStartPosition;
        var position = _startPosition;
        _startPosition = null;
        if (position is { } saved && saved.View.IsEffectivelyVisible)
            saved.View.Offset = saved.Offset;
    }

    private void NavigateStart(object? sender, KeyEventArgs e)
    {
        if (e.Handled || DataContext is not Windows11ShellViewModel { IsStartOpen: true } vm) return;
        if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
        {
            if (!LauncherSearch.Focus(NavigationMethod.Directional)) return;
            LauncherSearch.SelectAll();
            e.Handled = true;
            return;
        }
        if (e.Key != Key.Left || e.KeyModifiers != KeyModifiers.Alt) return;
        if (vm.IsSearching) vm.SearchQuery = string.Empty;
        else if (vm.IsAllAppsOpen) vm.ToggleAllAppsCommand.Execute(null);
        else return;
        LauncherSearch.Focus(NavigationMethod.Directional);
        e.Handled = true;
    }

    private void NavigateQuickSettings(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Up or Key.Down or Key.Home or Key.End)) return;
        var actions = new[] { QuickDisplaySettings, QuickPersonalization, QuickOpenSettings }
            .Where(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled).ToArray();
        if (actions.Length == 0) return;
        var current = Array.FindIndex(actions, button => button.IsKeyboardFocusWithin);
        var index = e.Key switch
        {
            Key.Home => 0,
            Key.End => actions.Length - 1,
            Key.Up => Math.Max(0, current - 1),
            _ => Math.Min(actions.Length - 1, current + 1)
        };
        if (!actions[index].Focus(NavigationMethod.Directional)) return;
        e.Handled = true;
        if (index == 0) QuickScroll.Offset = default;
        else actions[index].BringIntoView();
    }

    private void OpenPanel_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button opener || DataContext is not Windows11ShellViewModel vm) return;
        _panelOpener = opener;
        if (opener == QuickSettingsButton)
        {
            vm.ToggleQuickSettingsCommand.Execute(null);
            if (vm.IsQuickSettingsOpen)
            {
                QuickPanel.UpdateLayout();
                QuickScroll.Offset = default;
                (QuickDisplaySettings.IsVisible ? QuickDisplaySettings : QuickPersonalization).Focus();
            }
        }
        else
        {
            if (opener == StartButton || !vm.IsStartOpen) vm.ToggleStartCommand.Execute(null);
            if (vm.IsStartOpen) LauncherSearch.Focus();
        }
    }

    private void AllApplication_OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is not Control { DataContext: ShellApplicationEntry entry } control || DataContext is not Windows11ShellViewModel vm) return;
        var menu = new ContextMenu();
        menu.Opening += (_, _) => menu.ItemsSource = new object[]
        {
            new MenuItem { Header = vm.TaskbarEntries.Any(item => item.Id == entry.Id && item.IsPinned) ? vm.UnpinFromTaskbar : vm.PinToTaskbar, Command = vm.ToggleApplicationPinCommand, CommandParameter = entry },
        };
        control.ContextMenu = menu;
    }

    private void TaskbarApplication_OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (sender is not Control { DataContext: ShellTaskbarEntry entry } control || DataContext is not Windows11ShellViewModel vm) return;
        control.ContextMenu = new TaskbarWindowMenu(() => vm.GetWindows(entry), vm.ActivateWindow,
            vm.CloseWindow, () => vm.CloseWindowLabel,
            () => new MenuItem { Header = entry.IsPinned ? vm.UnpinFromTaskbar : vm.PinToTaskbar, Command = vm.ToggleTaskbarPinCommand, CommandParameter = entry });
    }

    private void TaskbarApplication_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ShellTaskbarEntry { IsRunning: true } entry } button
            || DataContext is not Windows11ShellViewModel vm || button.ContextMenu is not TaskbarWindowMenu menu) return;
        vm.CloseFlyoutsCommand.Execute(null);
        e.Handled = menu.TryOpenGroup(button);
    }

    private bool IsWindowInput(object? source) => source is Visual visual &&
        (ReferenceEquals(visual, WindowHost) || visual.GetVisualAncestors().Contains(WindowHost));

    private void EndSelection()
    {
        _origin = null;
        SelectionRectangle.IsVisible = false;
        var captured = _selectionPointer;
        _selectionPointer = null;
        captured?.Capture(null);
    }

    private IPointer? _selectionPointer;
    private Point? _origin;
    private string[] _initialSelection = [];

    public Canvas WindowHostSurface => WindowHost;
    public Canvas FullScreenHostSurface => FullScreenHost;
    public Panel ShellOverlaySurface => ShellOverlayHost;
    public Control InputBackdropSurface => InputBackdrop;

    /// <summary>The wallpaper surface that owns the desktop menu, below icons and managed windows.</summary>
    public Control DesktopBackdropSurface => DesktopBackdrop;

    private void Desktop_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Handled) return;
        // Selection belongs to the wallpaper: a press inside a managed window, on a shortcut, on the
        // display-style panel or on the taskbar must keep it. Only the empty desktop surface itself
        // replaces the selection, which is what the platform does on both buttons.
        if (!ReferenceEquals(e.Source, DesktopBackdrop)) return;
        if (DataContext is Windows11ShellViewModel viewModel) viewModel.ClearDesktopSelection();
    }
}
