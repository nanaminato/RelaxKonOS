using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Data;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.FileServices.Views;

public partial class FileServicesWorkspace : UserControl
{
    public void AttachWindowHeader(ManagedWindow window)
    {
        Header.DataContext = DataContext;
        Header.Attach(window, HeaderActions);
    }

    private readonly FileServicesViewModel _viewModel;
    private readonly Func<Control>? _createSettings;
    private Button? _selectedButton;

    public FileServicesWorkspace(FileServicesViewModel viewModel, Func<Control>? createSettings = null)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _createSettings = createSettings;
        DataContext = viewModel;
        SettingsButton.IsVisible = createSettings is not null;
        CompactWorkspaceNavigation.Install(this, WorkspaceGrid, new Binding(nameof(FileServicesViewModel.NavigationText)));
        ShowPage("overview", OverviewButton);
        SizeChanged += (_, _) => ApplyResponsiveLayout();
        AttachedToVisualTree += (_, _) =>
        {
            _viewModel.PropertyChanged += ViewModel_PropertyChanged;
            EnsureAvailablePage();
            UpdateStatusBar();
            ApplyResponsiveLayout();
        };
        DetachedFromVisualTree += (_, _) => _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
    }

    private void ApplyResponsiveLayout()
    {
        var compact = Bounds.Width < 720;
        RootGrid.Margin = compact ? new Avalonia.Thickness(12) : new Avalonia.Thickness(20);
    }

    private void UpdateStatusBar() =>
        StatusBar.IsVisible = _selectedButton != OverviewButton || !_viewModel.ShowingRuntimeStatus || _viewModel.IsBusy;

    private void ViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FileServicesViewModel.SupportsSambaCredentials)) EnsureAvailablePage();
        UpdateStatusBar();
    }

    private void EnsureAvailablePage()
    {
        if (!_viewModel.SupportsSambaCredentials && _selectedButton == UsersButton) ShowPage("overview", OverviewButton);
    }

    private void Navigation_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string page } button) ShowPage(page, button);
    }

    private void ShowPage(string page, Button button)
    {
        if (_selectedButton == button) return;
        if (page == "users" && !_viewModel.SupportsSambaCredentials) return;
        _selectedButton?.Classes.Remove("nav-selected");
        _selectedButton = button;
        button.Classes.Add("nav-selected");
        Control pageContent = page switch
        {
            "shares" => new FileServicesSharesView(),
            "users" => new FileServicesUsersView(),
            "settings" => new ScrollViewer
            {
                Content = _createSettings?.Invoke(),
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            },
            _ => new FileServicesOverviewView()
        };
        ContentHost.Content = pageContent;
        UpdateStatusBar();
    }
}
