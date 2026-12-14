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
            else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None &&
                     (input.IsFocused || ClearWindowsFilter.IsFocused || ClearHostFilter.IsFocused) && !string.IsNullOrEmpty(model.Filter))
            {
                ClearFilter(model);
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
    }

    private void ClearFilter_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is EnvironmentPageViewModel model) ClearFilter(model);
    }

    private void ClearFilter(EnvironmentPageViewModel model)
    {
        (model.IsWindowsEnvironment ? WindowsFilter : HostFilter).Focus();
        model.Filter = "";
    }
}
