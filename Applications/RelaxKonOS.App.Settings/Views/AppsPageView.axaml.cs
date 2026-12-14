using Avalonia;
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

    internal void RestoreApplicationFocus()
    {
        if (DataContext is not IAppsPage { IsInstalledApps: true } page) return;
        var target = page.SelectedApp?.Id;
        var row = ResultRows().FirstOrDefault(button =>
            button.DataContext is ISettingsAppEntry entry && entry.App.Id == target);
        FocusAndReveal(row is null ? AppSearch : row);
    }

    private Button[] ResultRows() => AppResults.GetVisualDescendants().OfType<Button>()
        .Where(row => row.IsEffectivelyVisible && row.IsEffectivelyEnabled).ToArray();

    private static bool FocusAndReveal(Control control)
    {
        if (!control.Focus(NavigationMethod.Directional)) return false;
        // Include the focus outline and breathing room at either viewport edge.
        control.BringIntoView(new Rect(control.Bounds.Size).Inflate(new Thickness(0, 8)));
        return true;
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

        var rows = ResultRows();
        if (rows.Length == 0) return;
        var index = fromSearch ? -1 : Array.FindIndex(rows, row => row.IsFocused);
        if (!fromSearch && index < 0) return;
        var target = e.Key == Key.Up ? (fromSearch ? rows.Length - 1 : index - 1) : index + 1;
        Control next = target < 0 || target >= rows.Length ? AppSearch : rows[target];
        e.Handled = FocusAndReveal(next);
    }

    private void ClearFilter(object? sender, RoutedEventArgs e)
    {
        AppSearch.Clear();
        AppSearch.Focus();
    }
}
