using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Data;
using Avalonia.VisualTree;
using Avalonia.Threading;

namespace RelaxKonOS.App.WebServers.Views;

/// <summary>Web Server Manager shell. Layout lives in AXAML; this class only switches pages.</summary>
public partial class WebServerManagerWorkspace : UserControl
{
    public void AttachWindowHeader(RelaxKonOS.WindowManager.ManagedWindow window)
    {
        Header.DataContext = DataContext;
        Header.Attach(window);
    }

    private NativeSitesViewModel? _native;
    internal void AttachNativeSites(NativeSitesViewModel model)
    {
        _native = model;
        NativePageButton.IsVisible = true;
    }

    private readonly Dictionary<Button, Control> _pages = new();
    private readonly Dictionary<Button, Control> _focus = new();
    private readonly Button _menu;
    private Button _selectedButton = null!;
    private IDisposable? _titleBinding;
    private readonly Func<Control?>? _createSettings;

    private WebServerManagerWorkspace(WebServerManagerViewModel viewModel, Func<Control?>? createSettings)
    {
        _createSettings = createSettings;
        InitializeComponent();
        NativePageButton.IsVisible = false;
        SettingsPageButton.IsVisible = createSettings is not null;
        RelaxKonOS.WindowManager.CompactWorkspaceNavigation.Install(this, WorkspaceBody,
            (Binding)new LocExtension("webservers.view").ProvideValue(null!));
        _menu = WorkspaceBody.Children.OfType<Button>().Single(button => button.Name == "CompactWorkspaceMenu");
        CompactTitle.Bind(IsVisibleProperty, new Binding(nameof(IsVisible)) { Source = _menu });
        SizeChanged += (_, args) =>
        {
            var compact = _menu.IsVisible;
            History.Height = Math.Min(180, args.NewSize.Height * 0.28);
            Grid.SetColumnSpan(Summary, compact ? 2 : 1);
            Grid.SetColumn(OperationActions, compact ? 0 : 1);
            Grid.SetColumnSpan(OperationActions, compact ? 2 : 1);
            Grid.SetRow(OperationActions, compact ? 1 : 0);
        };
        ContentHost.GotFocus += (_, args) =>
        {
            if (args.Source is Control control) _focus[_selectedButton] = control;
        };
        KeyDown += (_, args) =>
        {
            if (args.Key != Key.F6 || args.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift)
                || !WorkspaceBody.IsVisible) return;
            if (ContentHost.IsKeyboardFocusWithin) (_menu.IsVisible ? _menu : _selectedButton).Focus();
            else FocusPage();
            args.Handled = true;
        };
        DataContext = viewModel;
        ShowPage("instances", InstancesPageButton);
    }

    public static WebServerManagerWorkspace Create(WebServerManagerViewModel viewModel,
        Func<Control?>? createSettings = null) => new(viewModel, createSettings);

    private void FocusPage()
    {
        if (_focus.TryGetValue(_selectedButton, out var previous) && previous.IsEffectivelyVisible &&
            previous.IsEffectivelyEnabled && ContentHost.IsVisualAncestorOf(previous) && previous.Focus()) return;
        ContentHost.GetVisualDescendants().OfType<Control>()
            .FirstOrDefault(c => c.Focusable && c.IsTabStop && c.IsEffectivelyEnabled && c.IsEffectivelyVisible)?.Focus();
    }

    private void NavigationButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string page } button || !WorkspaceBody.IsVisible) return;
        ShowPage(page, button);
        Dispatcher.UIThread.Post(() =>
        {
            if (_selectedButton == button && WorkspaceBody.IsVisible) FocusPage();
        }, DispatcherPriority.Loaded);
    }

    private void ShowPage(string page, Button button)
    {
        if (_selectedButton == button) return;
        if (!_pages.TryGetValue(button, out var content))
        {
            content = page switch
            {
                "native" => _native == null ? null : new NativeSitesView { DataContext = _native },
                "sites" => new WebServerSitesPageView(),
                "settings" => _createSettings?.Invoke() is { } settings ? new ScrollViewer
                {
                    HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                    Content = settings
                } : null,
                _ => new WebServerInstancesPageView()
            };
            if (content is null) return;
            _pages.Add(button, content);
        }
        _selectedButton?.Classes.Remove("nav-selected");
        _selectedButton = button;
        button.Classes.Add("nav-selected");
        _titleBinding?.Dispose();
        _titleBinding = CompactTitle.Bind(TextBlock.TextProperty, new Binding(nameof(Button.Content)) { Source = button });
        ContentHost.Content = content;
        if (page == "native" && _native != null) _ = _native.DiscoverAsync();
    }
}
