using Avalonia.Threading;
using Avalonia;
using RelaxKonOS.App.Certificates;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace RelaxKonOS.App.Certificates.Views;

/// <summary>Certificate Manager shell. Layout lives in AXAML; this class only attaches the view model.</summary>
public partial class CertificateManagerWorkspace : UserControl
{
    public void AttachWindowHeader(RelaxKonOS.WindowManager.ManagedWindow window)
    {
        Header.DataContext = DataContext;
        Header.Attach(window);
    }

    private readonly Func<Task> _showRequestCertificate;
    private readonly Func<Task> _showCreateSelfSignedCertificate;
    private readonly Action _showRenewalHistory;
    private Button? _selectedButton;
    private CertificateListView? _list;
    private CertificateOverviewView? _overview;

    private CertificateManagerWorkspace(Func<Task> showRequestCertificate, Func<Task> showCreateSelfSignedCertificate, Action showRenewalHistory)
    {
        _showRequestCertificate = showRequestCertificate;
        _showCreateSelfSignedCertificate = showCreateSelfSignedCertificate;
        _showRenewalHistory = showRenewalHistory;
        InitializeComponent();
        RelaxKonOS.WindowManager.CompactWorkspaceNavigation.Install(this, WorkspaceBody,
            (Avalonia.Data.Binding)new LocExtension("certificates.view").ProvideValue(null!));
        SizeChanged += (_, e) => ContentHost.Margin = e.NewSize.Width < 620 ? new Thickness(12, 4, 12, 12) : new Thickness(20, 16);
        ShowPage("overview", OverviewButton);
    }

    public static CertificateManagerWorkspace Create(CertificateManagerViewModel viewModel, Func<Task> showRequestCertificate, Func<Task> showCreateSelfSignedCertificate, Action showRenewalHistory)
    {
        var view = new CertificateManagerWorkspace(showRequestCertificate, showCreateSelfSignedCertificate, showRenewalHistory)
        {
            DataContext = viewModel,
        };
        return view;
    }

    private void NavigationButton_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string section } button)
            ShowPage(section, button);
    }

    private void ShowPage(string section, Button button)
    {
        if (_selectedButton is not null)
        {
            _selectedButton.Classes.Remove("nav-selected");
        }

        _selectedButton = button;
        button.Classes.Add("nav-selected");
        if (section == "certificates")
        {
            // Detaching an inherited data context clears DataGrid.SelectedItem through its two-way binding.
            var list = _list ??= new CertificateListView(_showRequestCertificate, _showCreateSelfSignedCertificate, _showRenewalHistory)
            {
                DataContext = DataContext
            };
            ContentHost.Content = list;
            Dispatcher.UIThread.Post(() =>
            {
                if (ContentHost.Content == list) list.FocusSelection();
            }, DispatcherPriority.Loaded);
        }
        else if (section == "renewal-runs")
        {
            ContentHost.Content = new CertificateRenewalRunsView();
            if (DataContext is CertificateManagerViewModel vm)
                _ = vm.RefreshRenewalRunsCommand.ExecuteAsync(null);
        }
        else
        {
            ContentHost.Content = _overview ??= new CertificateOverviewView(_showRequestCertificate,
                _showCreateSelfSignedCertificate, () => ShowPage("certificates", ListButton));
        }
    }
}
