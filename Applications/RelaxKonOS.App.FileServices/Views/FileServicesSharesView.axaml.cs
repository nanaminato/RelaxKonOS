using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace RelaxKonOS.App.FileServices.Views;

internal partial class FileServicesSharesView : UserControl
{
    public FileServicesSharesView()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.L && e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta &&
                SelectedPath.IsEffectivelyVisible && SelectedPath.Focus(NavigationMethod.Directional))
            {
                SelectedPath.SelectAll();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && SelectedPath.IsKeyboardFocusWithin)
                e.Handled = ShareList.Focus(NavigationMethod.Directional);
        }, RoutingStrategies.Tunnel);
    }
}
