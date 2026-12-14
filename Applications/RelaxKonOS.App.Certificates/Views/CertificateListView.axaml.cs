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
            if (e.Key == Key.F && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta)
            {
                CertificateSearch.Focus(NavigationMethod.Directional);
                CertificateSearch.SelectAll();
                CertificateSearch.BringIntoView();
                e.Handled = true;
            }
            else if (e.Key == Key.Down && e.KeyModifiers == KeyModifiers.None && CertificateSearch.IsFocused &&
                     DataContext is CertificateManagerViewModel { VisibleCertificates.Count: > 0 } model)
            {
                CertificatesGrid.SelectedItem = model.VisibleCertificates.GetItemAt(0);
                FocusSelection();
                e.Handled = true;
            }
            else if (e.Key == Key.L && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta &&
                SelectedDomain.IsEffectivelyVisible && SelectedDomain.Focus(NavigationMethod.Directional))
            {
                SelectedDomain.SelectAll();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None &&
                (SelectedDomain.IsKeyboardFocusWithin || SelectedFingerprint.IsKeyboardFocusWithin))
                e.Handled = CertificatesGrid.Focus(NavigationMethod.Directional);
            else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None &&
                     DataContext is CertificateManagerViewModel { HasCertificateFilter: true })
            {
                ClearSearch();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
        // Keep the grid virtualized and let short windows scroll to the selection actions.
        ListScroll.SizeChanged += (_, e) =>
        {
            ListBody.Height = Math.Max(e.NewSize.Height, e.NewSize.Width < 500 ? 560 : 440);
            CertificatesGrid.Columns[0].Width = new DataGridLength(Math.Clamp(e.NewSize.Width - 136, 120, 260));
        };
        ((DataGridTextColumn)CertificatesGrid.Columns[0]).Binding = new MultiBinding
        {
            Converter = new DomainLabelConverter(),
            Bindings =
            {
                new Binding("."),
                new Binding("DataContext.CertificateFilter") { Source = this },
            },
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

    private sealed class DomainLabelConverter : Avalonia.Data.Converters.IMultiValueConverter
    {
        public object Convert(IList<object?> values, Type targetType, object? parameter, System.Globalization.CultureInfo culture)
        {
            if (values is not [CertificateDto row, string query]) return string.Empty;
            foreach (var term in query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                if (row.PrimaryDomain.Contains(term, StringComparison.OrdinalIgnoreCase)) continue;
                var alias = row.SubjectAlternativeNames.FirstOrDefault(name => name.Contains(term, StringComparison.OrdinalIgnoreCase));
                if (alias != null) return $"{alias} · {row.PrimaryDomain}";
            }
            return row.PrimaryDomain;
        }
    }

    private void ClearSearch_Click(object? sender, RoutedEventArgs e) => ClearSearch();

    private void ClearSearch()
    {
        CertificateSearch.Focus(NavigationMethod.Directional);
        if (DataContext is CertificateManagerViewModel model) model.CertificateFilter = string.Empty;
        CertificateSearch.BringIntoView();
    }

    internal void FocusSelection()
    {
        if (!CertificatesGrid.IsVisible)
        {
            CertificateSearch.Focus(NavigationMethod.Directional);
            CertificateSearch.SelectAll();
            return;
        }
        CertificatesGrid.Focus();
        if (CertificatesGrid.SelectedItem is { } row)
            CertificatesGrid.ScrollIntoView(row, CertificatesGrid.Columns[0]);
    }

    private void RenewalHistory_Click(object? sender, RoutedEventArgs e) => _showRenewalHistory();
    private async void RequestCertificate_Click(object? sender, RoutedEventArgs e) => await _showRequestCertificate();
    private async void CreateSelfSignedCertificate_Click(object? sender, RoutedEventArgs e) => await _showCreateSelfSignedCertificate();
}
