using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using RelaxKonOS.Client.Apps.Settings.ViewModels;

namespace RelaxKonOS.Client.Apps.Settings.Views.Pages;

public partial class EnvironmentPageView : UserControl
{
    public EnvironmentPageView()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (DataContext is not EnvironmentPageViewModel model) return;
            var input = model.IsWindowsEnvironment ? WindowsFilter : HostFilter;
            if (e.Key == Key.F && e.KeyModifiers == KeyModifiers.Control)
            {
                input.Focus();
                input.SelectAll();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && input.IsFocused && !string.IsNullOrEmpty(model.Filter))
            {
                model.Filter = "";
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
    }
}
