using Avalonia.Controls;
using Avalonia.Input;

namespace RelaxKonOS.App.ProxyManager.Views;

internal partial class ProxyLogsView : UserControl
{
    public ProxyLogsView()
    {
        InitializeComponent();
        LogGrid.SizeChanged += (_, e) => LogGrid.Columns[2].IsVisible = e.NewSize.Width >= 540;
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
            {
                FilterInput.Focus();
                FilterInput.SelectAll();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && FilterInput.IsFocused && !string.IsNullOrEmpty(FilterInput.Text))
            {
                FilterInput.Text = string.Empty;
                e.Handled = true;
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }
}
