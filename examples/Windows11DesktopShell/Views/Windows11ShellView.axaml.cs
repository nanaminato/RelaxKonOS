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

    public Windows11ShellView()
    {
        InitializeComponent();
        ClearLauncherSearch.Click += (_, _) =>
        {
            if (DataContext is Windows11ShellViewModel vm) vm.SearchQuery = string.Empty;
            LauncherSearch.Focus();
        };
        LauncherSearch.TextChanged += (_, _) => AppResults.Offset = default;
        AppTiles.AddHandler(KeyDownEvent, NavigateTiles, RoutingStrategies.Tunnel);
        LauncherSearch.KeyDown += (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            if (e.Key == Key.Down && AppResults.IsVisible)
            {
                if (ResultButtons().FirstOrDefault() is { } first)
                    e.Handled = FocusResult(first);
                return;
            }
            if (e.Key != Key.Enter || DataContext is not Windows11ShellViewModel { IsSearching: true } vm) return;
            if (vm.FilteredApplications.FirstOrDefault() is not { } entry || !vm.OpenApplicationCommand.CanExecute(entry)) return;
            vm.OpenApplicationCommand.Execute(entry);
            e.Handled = true;
        };
        SizeChanged += (_, _) => TaskbarApplicationScroller.MaxWidth = Math.Max(80, Bounds.Width - 440);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape && DataContext is Windows11ShellViewModel vm && (vm.IsStartOpen || vm.IsQuickSettingsOpen))
            {
                vm.CloseFlyoutsCommand.Execute(null);
                _panelOpener?.Focus();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        DesktopArea.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(DesktopArea).Properties.IsLeftButtonPressed) return;
            if (IsWindowInput(e.Source)) return;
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
            else if (e.Key == Key.Delete)
            {
                var entry = vm.DesktopEntries.FirstOrDefault(item => item.IsSelected);
                if (entry is not null) vm.DeleteDesktopEntryCommand.Execute(entry);
                e.Handled = true;
            }
            else if (e.Key == Key.V && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0)
            {
                vm.PasteDesktopCommand.Execute(null);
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

    private IEnumerable<Button> ResultButtons() => AppTiles.GetVisualDescendants().OfType<Button>()
        .Where(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Classes.Contains("start-tile"));

    private static bool FocusResult(Button button)
    {
        if (!button.Focus(NavigationMethod.Directional)) return false;
        button.BringIntoView();
        return true;
    }

    private void NavigateTiles(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End))
            return;
        var buttons = ResultButtons().ToArray();
        if (buttons.FirstOrDefault(button => button.IsFocused) is not { } current) return;
        if (e.Key is Key.Home or Key.End)
        {
            e.Handled = FocusResult(e.Key == Key.Home ? buttons[0] : buttons[^1]);
            return;
        }

        // Use arranged tile positions so wrapping, zoom and a partial final row are respected.
        if (current.TranslatePoint(default, AppTiles) is not { } origin) return;
        var vertical = e.Key is Key.Up or Key.Down;
        var direction = e.Key is Key.Up or Key.Left ? -1 : 1;
        var next = buttons.Select(button => (Button: button, Point: button.TranslatePoint(default, AppTiles)))
            .Where(item => item.Point.HasValue)
            .Select(item => (item.Button, Delta: item.Point!.Value - origin))
            .Where(item => vertical ? item.Delta.Y * direction > 1
                : Math.Abs(item.Delta.Y) < 1 && item.Delta.X * direction > 1)
            .OrderBy(item => Math.Abs(item.Delta.Y)).ThenBy(item => Math.Abs(item.Delta.X))
            .FirstOrDefault().Button;
        if (next is not null) FocusResult(next);
        else if (e.Key == Key.Up) LauncherSearch.Focus(NavigationMethod.Directional);
        e.Handled = true;
    }

    private void OpenPanel_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button opener || DataContext is not Windows11ShellViewModel vm) return;
        _panelOpener = opener;
        if (opener == QuickSettingsButton)
        {
            vm.ToggleQuickSettingsCommand.Execute(null);
            if (vm.IsQuickSettingsOpen) QuickDisplaySettings.Focus();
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
        control.ContextMenu = new ContextMenu { ItemsSource = new object[]
        {
            new MenuItem { Header = entry.IsPinned ? vm.UnpinFromTaskbar : vm.PinToTaskbar, Command = vm.ToggleTaskbarPinCommand, CommandParameter = entry },
        } };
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
