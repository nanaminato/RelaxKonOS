using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.App.Settings.Views;

public partial class AppsPageView : UserControl
{
    public AppsPageView()
    {
        InitializeComponent();
        AppSearch.AddHandler(KeyDownEvent, NavigateApps, RoutingStrategies.Tunnel);
        AppResults.AddHandler(KeyDownEvent, NavigateApps, RoutingStrategies.Tunnel);
    }

    private void NavigateApps(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || DataContext is not IAppsPage page) return;
        if (e.Key == Key.Escape && page.HasFilter)
        {
            ClearFilter(this, e);
            e.Handled = true;
            return;
        }

        var fromSearch = sender == AppSearch;
        if (fromSearch && e.Key == Key.Enter && !string.IsNullOrWhiteSpace(AppSearch.Text))
        {
            e.Handled = true;
            if (page.VisibleApps.Count == 1)
            {
                var app = page.VisibleApps[0].App;
                if (page.ShowAppDetailsCommand.CanExecute(app)) page.ShowAppDetailsCommand.Execute(app);
                return;
            }
        }
        else if (e.Key is not (Key.Up or Key.Down)) return;

        var rows = AppResults.GetVisualDescendants().OfType<Button>()
            .Where(row => row.IsEffectivelyVisible && row.IsEffectivelyEnabled).ToArray();
        if (rows.Length == 0) return;
        var index = fromSearch ? -1 : Array.FindIndex(rows, row => row.IsFocused);
        if (!fromSearch && index < 0) return;
        var target = e.Key == Key.Up ? (fromSearch ? rows.Length - 1 : index - 1) : index + 1;
        Control next = target < 0 || target >= rows.Length ? AppSearch : rows[target];
        if (!next.Focus(NavigationMethod.Directional)) return;
        next.BringIntoView();
        e.Handled = true;
    }

    private void ClearFilter(object? sender, RoutedEventArgs e)
    {
        AppSearch.Clear();
        AppSearch.Focus();
    }
}
