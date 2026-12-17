using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Data;
using Avalonia.VisualTree;
using Avalonia.Threading;

namespace RelaxKonOS.App.Tunnels.Views;

/// <summary>Shell for the tunnel manager. The individual views inherit one shared view model.</summary>
public partial class TunnelManagerView : UserControl
{
    public void AttachWindowHeader(RelaxKonOS.WindowManager.ManagedWindow window)
    {
        Header.DataContext = DataContext;
        Header.Attach(window, HeaderActions);
    }

    public Func<Control?>? CreateDependencySettings { get; init; }
    public Func<Control?>? CreateNativeObservation { get; init; }

    private readonly Dictionary<string, Control> _pages = new();
    private readonly Dictionary<Button, Control> _focus = new();
    private readonly Button _menu;
    private Button _selectedButton = null!;
    private IDisposable? _titleBinding;

    public TunnelManagerView()
    {
        InitializeComponent();
        RelaxKonOS.WindowManager.CompactWorkspaceNavigation.Install(this, WorkspaceBody,
            LocExtension.CreateBinding(this, "common.view"));
        _menu = WorkspaceBody.Children.OfType<Button>().Single(b => b.Name == "CompactWorkspaceMenu");
        CompactTitle.Bind(IsVisibleProperty, new Binding(nameof(IsVisible)) { Source = _menu });
        SizeChanged += (_, args) =>
        {
            ContentHost.Margin = _menu.IsVisible ? new Avalonia.Thickness(12, 4, 12, 10) : new Avalonia.Thickness(20, 16);
            History.Height = Math.Min(180, args.NewSize.Height * 0.3);
        };
        ContentHost.GotFocus += (_, args) =>
        {
            if (args.Source is Control control) _focus[_selectedButton] = control;
        };
        KeyDown += (_, args) =>
        {
            if (args.Key != Key.F6 || args.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift) ||
                !WorkspaceBody.IsVisible) return;
            if (ContentHost.IsKeyboardFocusWithin) (_menu.IsVisible ? _menu : _selectedButton).Focus();
            else FocusPage();
            args.Handled = true;
        };
        AttachedToVisualTree += (_, _) =>
        {
            SettingsButton.IsVisible = CreateDependencySettings is not null;
            NativeButton.IsVisible = CreateNativeObservation is not null;
        };
        ShowPage("overview", OverviewButton);
    }

    private void FocusPage()
    {
        if (_focus.TryGetValue(_selectedButton, out var previous) && previous.IsEffectivelyVisible &&
            previous.IsEffectivelyEnabled && ContentHost.IsVisualAncestorOf(previous) && previous.Focus()) return;
        var target = ContentHost.GetVisualDescendants().OfType<Control>()
            .FirstOrDefault(c => c.Focusable && c.IsTabStop && c.IsEffectivelyEnabled && c.IsEffectivelyVisible);
        target?.Focus();
    }

    private void NavigationButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string section } button) Navigate(section, button);
    }

    private void Navigate(string section, Button button)
    {
        ShowPage(section, button);
        Dispatcher.UIThread.Post(() =>
        {
            if (_selectedButton == button && WorkspaceBody.IsVisible) FocusPage();
        }, DispatcherPriority.Loaded);
    }

    private void ShowPage(string section, Button button)
    {
        if (_selectedButton == button) return;
        if (!_pages.TryGetValue(section, out var page))
        {
            Control? content = section switch
            {
                "tunnels" => new TunnelDefinitionsView(),
                "servers" => new TunnelServersView(),
                "frps" => new TunnelManagedFrpsView(),
                "runtime" => new TunnelRuntimeView(),
                "native" => CreateNativeObservation?.Invoke(),
                "settings" => CreateDependencySettings?.Invoke(),
                _ => new TunnelOverviewView
                {
                    Navigate = target =>
                    {
                        var destination = target switch
                        {
                            "servers" => ServersButton,
                            "tunnels" => TunnelsButton,
                            "runtime" => RuntimeButton,
                            _ => throw new ArgumentOutOfRangeException(nameof(target))
                        };
                        Navigate(target, destination);
                    }
                }
            };
            if (content is null) return;
            page = section is "tunnels" or "servers" ? content : new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = content
            };
            _pages.Add(section, page);
        }
        _selectedButton?.Classes.Remove("nav-selected");
        _selectedButton = button;
        button.Classes.Add("nav-selected");
        _titleBinding?.Dispose();
        _titleBinding = CompactTitle.Bind(TextBlock.TextProperty, new Binding(nameof(Button.Content)) { Source = button });
        ContentHost.Content = page;
    }
}
