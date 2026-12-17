using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Threading;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.Docker.Views;

/// <summary>Docker Manager shell. Layout lives in AXAML; this class only switches pages.</summary>
public partial class DockerManagerWorkspace : UserControl
{
    public void AttachWindowHeader(ManagedWindow window)
    {
        Header.DataContext = DataContext;
        Header.Attach(window, HeaderActions);
    }

    private readonly DockerProxyStatusViewModel _proxyViewModel;
    private readonly DockerImageMirrorsViewModel _imageMirrorsViewModel;
    private readonly Func<Control?>? _createSettingsPage;
    private readonly Func<Control?>? _createNativePage;
    private Control? _nativePage;
    private readonly Func<Task> _showCreateContainer;
    private readonly Func<Task> _showDeployStack;
    private readonly Func<Task> _showPullImage;
    private readonly Func<Task> _showCreateNetwork;
    private readonly Func<Task> _showCreateVolume;
    private Button? _selectedButton;

    public DockerManagerWorkspace(DockerManagerViewModel viewModel, DockerProxyStatusViewModel proxyViewModel, DockerImageMirrorsViewModel imageMirrorsViewModel, Func<Task> showCreateContainer, Func<Task> showDeployStack, Func<Task> showPullImage, Func<Task> showCreateNetwork, Func<Task> showCreateVolume, Func<Control?>? createSettingsPage = null, Func<Control?>? createNativePage = null)
    {
        _proxyViewModel = proxyViewModel;
        _imageMirrorsViewModel = imageMirrorsViewModel;
        _createSettingsPage = createSettingsPage;
        _createNativePage = createNativePage;
        _showCreateContainer = showCreateContainer;
        _showDeployStack = showDeployStack;
        _showPullImage = showPullImage;
        _showCreateNetwork = showCreateNetwork;
        _showCreateVolume = showCreateVolume;
        InitializeComponent();
        WeakReference<Control>? previous = null;
        AddHandler(GotFocusEvent, (_, e) =>
        {
            if (e.Source is Control control && WorkspaceBody.IsVisualAncestorOf(control))
                previous = new(control);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        Activity.FindControl<Button>("Dismiss")!.Click += (_, _) =>
        {
            if (!Activity.IsKeyboardFocusWithin) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (viewModel.HasOperationActivity || TopLevel.GetTopLevel(this) is not { } host ||
                    host.FocusManager?.GetFocusedElement() is not null) return;
                if (previous?.TryGetTarget(out var target) == true && WorkspaceBody.IsVisualAncestorOf(target) &&
                    target.Focus(Avalonia.Input.NavigationMethod.Directional)) return;
                _selectedButton?.Focus(Avalonia.Input.NavigationMethod.Directional);
            }, DispatcherPriority.Input);
        };
        SettingsButton.IsVisible = createSettingsPage is not null;
        NativeButton.IsVisible = createNativePage is not null;
        CompactWorkspaceNavigation.Install(this, WorkspaceBody, (Binding)new LocExtension("common.view").ProvideValue(null!));
        SizeChanged += (_, e) =>
        {
            Activity.FitWorkspace(e.NewSize.Height);
            HeaderStatusLabel.IsVisible = e.NewSize.Width >= 600;
            ContentHost.Margin = e.NewSize.Width < 700 ? new Thickness(8) : new Thickness(20, 16);
        };
        DataContext = viewModel;
        ShowPage("overview", OverviewButton);
    }

    private void NavigationButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string section } button)
            ShowPage(section, button);
    }

    private void Navigate(string section)
    {
        var button = Navigation.Children.OfType<Button>().Single(item => Equals(item.Tag, section));
        ShowPage(section, button);
        var target = ContentHost.Content;
        Dispatcher.UIThread.Post(() =>
        {
            if (ContentHost.Content == target)
                ContentHost.GetVisualDescendants().OfType<Button>().FirstOrDefault(action => action.IsEffectivelyEnabled && action.IsEffectivelyVisible)?.Focus();
        }, DispatcherPriority.Loaded);
    }

    private void ShowPage(string section, Button button)
    {
        if (_selectedButton == button) return;
        if (_selectedButton is not null)
        {
            _selectedButton.Classes.Remove("nav-selected");
        }

        _selectedButton = button;
        button.Classes.Add("nav-selected");
        switch (section)
        {
            case "proxy":
                _ = _proxyViewModel.LoadAsync();
                break;
            case "mirrors":
                _ = _imageMirrorsViewModel.LoadAsync();
                break;
        }

        Control page = section switch
        {
            "containers" => new DockerContainersView(_showCreateContainer),
            "stacks" => new DockerStacksView(_showDeployStack),
            "images" => new DockerImagesView(_showPullImage),
            "mirrors" => new DockerImageMirrorsView(_imageMirrorsViewModel),
            "proxy" => new DockerProxyView(_proxyViewModel),
            "networks" => new DockerNetworksView(_showCreateNetwork),
            "volumes" => new DockerVolumesView(_showCreateVolume),
            "native" => _nativePage ??= _createNativePage?.Invoke() ?? new DockerOverviewView(Navigate),
            "settings" => _createSettingsPage?.Invoke() ?? new DockerOverviewView(Navigate),
            _ => new DockerOverviewView(Navigate)
        };
        // Resource lists fill the available workspace; overview, settings and the multi-table
        // orchestration page keep their own scrollable document presentation.
        ContentHost.Content = section is "containers" or "images" or "networks" or "volumes"
            ? page
            : new ScrollViewer
            {
                Content = page,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto
            };
    }
}
