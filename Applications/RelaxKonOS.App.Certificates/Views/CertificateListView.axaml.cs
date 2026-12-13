using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.Input;
using RelaxKonOS.Protocol.Certificates;

namespace RelaxKonOS.App.Certificates.Views;

public partial class CertificateListView : UserControl
{
    private readonly Action _showRenewalHistory;
    private readonly Func<Task> _showRequestCertificate;
    private readonly Func<Task> _showCreateSelfSignedCertificate;

    public CertificateListView(Func<Task> showRequestCertificate, Func<Task> showCreateSelfSignedCertificate, Action showRenewalHistory)
    {
        _showRequestCertificate = showRequestCertificate;
        _showCreateSelfSignedCertificate = showCreateSelfSignedCertificate;
        _showRenewalHistory = showRenewalHistory;
        InitializeComponent();
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.L && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta &&
                SelectedDomain.IsEffectivelyVisible && SelectedDomain.Focus(NavigationMethod.Directional))
            {
                SelectedDomain.SelectAll();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None &&
                (SelectedDomain.IsKeyboardFocusWithin || SelectedFingerprint.IsKeyboardFocusWithin))
                e.Handled = CertificatesGrid.Focus(NavigationMethod.Directional);
        }, RoutingStrategies.Tunnel);
        // Keep the grid virtualized and let short windows scroll to the selection actions.
        ListScroll.SizeChanged += (_, e) =>
        {
            ListBody.Height = Math.Max(e.NewSize.Height, e.NewSize.Width < 500 ? 560 : 440);
            CertificatesGrid.Columns[0].Width = new DataGridLength(Math.Clamp(e.NewSize.Width - 136, 120, 260));
        };
        foreach (var column in CertificatesGrid.Columns.OfType<DataGridTextColumn>()
            .Where(column => column.SortMemberPath is nameof(CertificateDto.Kind) or nameof(CertificateDto.Status) or nameof(CertificateDto.ChallengeType)))
        {
            column.Binding = new MultiBinding
            {
                Converter = CertificateEnumTextConverter.Instance,
                Bindings =
                {
                    new Binding(column.SortMemberPath),
                    new Binding($"DataContext.{nameof(CertificateManagerViewModel.CurrentLanguage)}") { Source = this },
                },
            };
        }
    }

    internal void FocusSelection()
    {
        CertificatesGrid.Focus();
        if (CertificatesGrid.SelectedItem is { } row)
            CertificatesGrid.ScrollIntoView(row, CertificatesGrid.Columns[0]);
    }

    private void RenewalHistory_Click(object? sender, RoutedEventArgs e) => _showRenewalHistory();
    private async void RequestCertificate_Click(object? sender, RoutedEventArgs e) => await _showRequestCertificate();
    private async void CreateSelfSignedCertificate_Click(object? sender, RoutedEventArgs e) => await _showCreateSelfSignedCertificate();
}
