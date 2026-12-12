using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.Data;
using RelaxKonOS.AppSDK;
using Avalonia.Interactivity;

namespace RelaxKonOS.App.ServerCenter.Views;

/// <summary>Desktop-hosted server manager with the same sidebar navigation model as Docker Manager.</summary>
public partial class ServerCenterWorkspace : UserControl
{
    public void AttachWindowHeader(RelaxKonOS.WindowManager.ManagedWindow window)
    {
        Header.DataContext = DataContext;
        Header.Attach(window);
    }

    private readonly IServerCenterWorkspacePresentation _presentation;
    private Button? _selectedButton;
    private readonly Dictionary<string, Control> _pages = [];
    private readonly List<Button> _history = [];
    private int _position = -1;

    public ServerCenterWorkspace(IServerCenterWorkspacePresentation presentation)
    {
        InitializeComponent();
        _presentation = presentation;
        DataContext = presentation;
        RelaxKonOS.WindowManager.CompactWorkspaceNavigation.Install(this, WorkspaceBody,
            new Binding(nameof(IServerCenterWorkspacePresentation.NavigationMenuTitle)) { Source = presentation });
        SizeChanged += (_, e) => ContentHost.Margin = e.NewSize.Width < 620
            ? new Thickness(12, 6, 12, 10) : new Thickness(20, 16);
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.Alt || e.Key is not (Key.Left or Key.Right)) return;
            var next = _position + (e.Key == Key.Left ? -1 : 1);
            if (next < 0 || next >= _history.Count) return;
            _position = next;
            var button = _history[next];
            ShowPage((string)button.Tag!, button, fromHistory: true);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        ShowPage("hosts", HostsButton);
    }

    private void NavigationButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string page } button)
            ShowPage(page, button);
    }

    private void ShowPage(string page, Button button, bool fromHistory = false, bool focusPage = false)
    {
        if (button == _selectedButton) return;
        if (!fromHistory)
        {
            if (_position + 1 < _history.Count) _history.RemoveRange(_position + 1, _history.Count - _position - 1);
            if (_history.Count >= 50) _history.RemoveAt(0);
            _history.Add(button);
            _position = _history.Count - 1;
        }
        _selectedButton?.Classes.Remove("nav-selected");
        _selectedButton = button;
        button.Classes.Add("nav-selected");
        if (!_pages.TryGetValue(page, out var content)) content = _pages[page] = page switch
        {
            "deployment" => new ServerCenterDeploymentPage(_presentation.Deployment, () => ShowPage("hosts", HostsButton, focusPage: true)),
            "history" => new ServerCenterHistoryPage(_presentation.History),
            _ => new ServerCenterHostsPage(_presentation.Hosts),
        };
        ContentHost.Content = content;
        if (!fromHistory && !focusPage) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(ContentHost.Content, content)) return;
            if (content is ServerCenterHostsPage hosts && hosts.FindControl<TextBox>("HostInput") is { } address)
            {
                var start = address.SelectionStart;
                var end = address.SelectionEnd;
                address.Focus();
                address.SelectionStart = start;
                address.SelectionEnd = end;
            }
            else if (content is ServerCenterHistoryPage history) history.FindControl<DataGrid>("HistoryGrid")?.Focus();
            else if (content is ServerCenterDeploymentPage deployment) deployment.FindControl<ComboBox>("DeploymentHosts")?.Focus();
        }, DispatcherPriority.Loaded);
    }
}
