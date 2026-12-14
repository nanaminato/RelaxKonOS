using Avalonia.Controls;
using Avalonia.Interactivity;

namespace RelaxKonOS.App.Certificates.Views;

public partial class CertificateOverviewView : UserControl
{
    private readonly Func<Task> _showRequestCertificate;
    private readonly Func<Task> _showCreateSelfSignedCertificate;

    private readonly Action _showList;

    public CertificateOverviewView(Func<Task> showRequestCertificate, Func<Task> showCreateSelfSignedCertificate, Action showList)
    {
        _showRequestCertificate = showRequestCertificate;
        _showCreateSelfSignedCertificate = showCreateSelfSignedCertificate;
        _showList = showList;
        InitializeComponent();
    }

    private void ShowList_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is CertificateManagerViewModel model)
            model.CertificateFilter = string.Empty;
        _showList();
    }

    private void OpenCertificate_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: CertificateExpiryRow row } ||
            DataContext is not CertificateManagerViewModel model ||
            !model.Certificates.Contains(row.Certificate)) return;
        model.RevealCertificate(row.Certificate);
        _showList();
    }

    private async void RequestCertificate_Click(object? sender, RoutedEventArgs e) => await _showRequestCertificate();
    private async void CreateSelfSignedCertificate_Click(object? sender, RoutedEventArgs e) => await _showCreateSelfSignedCertificate();
}
