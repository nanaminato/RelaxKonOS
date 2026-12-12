using Avalonia;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace RelaxKonOS.App.ProxyManager.Views;

public partial class ProxyManagerWorkspace : UserControl
{
    public void AttachWindowHeader(RelaxKonOS.WindowManager.ManagedWindow window)
    {
        Header.DataContext = DataContext;
        Header.Attach(window, HeaderActions);
    }

    public Func<Control?>? CreateDependencySettings { get; init; }

    private readonly Dictionary<Button, UserControl> _pages = [];
    private readonly Dictionary<Button, Control> _lastFocus = [];
    private readonly List<Button> _history = [];
    private Button? _selectedButton;

    public ProxyManagerWorkspace(ProxyManagerViewModel viewModel)
    {
        InitializeComponent();
        RelaxKonOS.WindowManager.CompactWorkspaceNavigation.Install(this, WorkspaceBody, LocExtension.CreateBinding(this, "common.view"));
        DataContext = viewModel;
        viewModel.NavigateRequested = section =>
        {
            if (FindNavigationButton(section) is { } button) ShowPage(button);
        };
        SizeChanged += (_, e) => ContentHost.Margin = e.NewSize.Width < 620
            ? new Thickness(12, 4, 12, 12) : new Thickness(24, 20);
        KeyDown += (_, e) =>
        {
            if (e.Handled || e.Key != Key.Left || e.KeyModifiers != KeyModifiers.Alt || _history.Count == 0) return;
            var previous = _history[^1];
            _history.RemoveAt(_history.Count - 1);
            ShowPage(previous, returning: true);
            e.Handled = true;
        };
        ShowPage(OverviewButton);
    }

    private void NavigationButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button) ShowPage(button);
    }

    private void ShowPage(Button button, bool returning = false)
    {
        if (button == _selectedButton) return;
        var initial = _selectedButton is null;
        if (_selectedButton is { } previous)
        {
            previous.Classes.Remove("nav-selected");
            if (!returning)
            {
                if (_history.Count == 32) _history.RemoveAt(0);
                _history.Add(previous);
            }
        }
        _selectedButton = button;
        button.Classes.Add("nav-selected");
        if (!_pages.TryGetValue(button, out var page))
        {
            page = button.Tag switch
            {
                "profiles" => new ProxyProfilesView(),
                "proxies" => new ProxyGroupsView(),
                "connections" => new ProxyConnectionsView(),
                "logs" => new ProxyLogsView(),
                "settings" => new ProxySettingsView(CreateDependencySettings?.Invoke()),
                _ => new ProxyOverviewView()
            };
            // A detached DataGrid would otherwise clear its two-way selection when it loses its data context.
            page.DataContext = DataContext;
            page.GotFocus += (_, e) =>
            {
                if (e.Source is Control control) _lastFocus[button] = control;
            };
            _pages.Add(button, page);
        }
        ContentHost.Content = page;
        if (initial) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_selectedButton != button || !page.IsAttachedToVisualTree()) return;
            if (_lastFocus.TryGetValue(button, out var last) && page.IsVisualAncestorOf(last)
                && last.IsEffectivelyVisible && last.IsEffectivelyEnabled && last.Focus()) return;
            page.GetVisualDescendants().OfType<Control>().FirstOrDefault(control =>
                control is TextBox or Button or DataGrid or CheckBox &&
                control.Focusable && control.IsEffectivelyEnabled && control.IsEffectivelyVisible)?.Focus();
        }, DispatcherPriority.Loaded);
    }

    private Button? FindNavigationButton(string section) => section switch
    {
        "overview" => OverviewButton,
        "profiles" => ProfilesButton,
        "proxies" => ProxiesButton,
        "connections" => ConnectionsButton,
        "logs" => LogsButton,
        "settings" => SettingsButton,
        _ => null,
    };
}
