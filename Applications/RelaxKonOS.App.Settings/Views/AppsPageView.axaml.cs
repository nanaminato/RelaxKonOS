using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace RelaxKonOS.App.Settings.Views;

public partial class AppsPageView : UserControl
{
    public AppsPageView()
    {
        InitializeComponent();
        AppSearch.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape || string.IsNullOrEmpty(AppSearch.Text)) return;
            ClearFilter(this, e);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }

    private void ClearFilter(object? sender, RoutedEventArgs e)
    {
        AppSearch.Clear();
        AppSearch.Focus();
    }
}
