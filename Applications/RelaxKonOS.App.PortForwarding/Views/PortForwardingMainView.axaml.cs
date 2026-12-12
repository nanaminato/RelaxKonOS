using Avalonia.Controls;
using Avalonia.Interactivity;

namespace RelaxKonOS.App.PortForwarding.Views;

/// <summary>Workspace for this device’s local port forwards and SSH settings.</summary>
public partial class PortForwardingMainView : UserControl
{
    public void AttachWindowHeader(RelaxKonOS.WindowManager.ManagedWindow window)
    {
        Header.DataContext = DataContext;
        Header.Attach(window, HeaderActions);
    }

    private Button? _selectedButton;
    private readonly PortForwardingForwardsView _forwards = new();

    public PortForwardingMainView()
    {
        InitializeComponent();
        RelaxKonOS.WindowManager.CompactWorkspaceNavigation.Install(this, WorkspaceBody,
            LocExtension.CreateBinding(this, "common.view"));
        SizeChanged += (_, e) => PageBody.Margin = e.NewSize.Width < 620
            ? new Avalonia.Thickness(12, 4, 12, 12) : new Avalonia.Thickness(18, 16);
        _forwards.Bind(DataContextProperty, new Avalonia.Data.Binding(nameof(DataContext)) { Source = this });
        ShowPage("forwards", ForwardsButton);
    }

    private void NavigationButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string page } button)
            ShowPage(page, button);
    }

    private void ShowPage(string page, Button button)
    {
        _selectedButton?.Classes.Remove("nav-selected");
        _selectedButton = button;
        button.Classes.Add("nav-selected");
        if (page == "connection")
        {
            ContentHost.Content = new ScrollViewer
            {
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                Content = new PortForwardingConnectionView { Margin = new Avalonia.Thickness(0, 0, 10, 0) }
            };
            return;
        }
        ContentHost.Content = _forwards;
    }
}
