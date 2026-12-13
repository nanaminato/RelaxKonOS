using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace RelaxKonOS.App.Certificates.Views;
public partial class CertificateRenewalRunsView : UserControl
{
    public CertificateRenewalRunsView()
    {
        InitializeComponent();
        // When the count columns extend offscreen, expose their values beside the selected ID.
        RunsGrid.LayoutUpdated += (_, _) =>
        {
            var width = RunsGrid.Columns.Sum(column => column.ActualWidth);
            RunSummary.IsVisible = RunsGrid.Bounds.Width < width + 20;
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            if (e.Key == Key.Enter && RunsGrid.IsKeyboardFocusWithin && RunsGrid.SelectedItem != null &&
                RunIdBox.Focus(NavigationMethod.Directional))
            {
                RunIdBox.SelectAll();
                RunIdBox.BringIntoView();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && RunIdBox.IsFocused)
                e.Handled = RunsGrid.Focus(NavigationMethod.Directional);
        }, RoutingStrategies.Tunnel);
    }
}
