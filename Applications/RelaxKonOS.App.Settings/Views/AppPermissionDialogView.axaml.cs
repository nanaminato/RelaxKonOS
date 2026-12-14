using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace RelaxKonOS.App.Settings.Views;

public partial class AppPermissionDialogView : UserControl
{
    public AppPermissionDialogView()
    {
        InitializeComponent();
        PermissionSearch.TextChanged += (_, _) => PermissionScroll.Offset = default;
        PermissionSearch.AddHandler(KeyDownEvent, NavigateSearch, RoutingStrategies.Tunnel);
        PermissionScroll.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None &&
                e.Source is ComboBox { IsFocused: true, IsDropDownOpen: false } &&
                PermissionSearch.IsEffectivelyVisible && PermissionSearch.Focus(NavigationMethod.Directional))
            {
                PermissionSearch.SelectAll();
                PermissionSearch.BringIntoView();
                e.Handled = true;
            }
        }, RoutingStrategies.Tunnel);
    }

    private void NavigateSearch(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None) return;
        if (e.Key == Key.Escape && !string.IsNullOrEmpty(PermissionSearch.Text))
        {
            ClearSearch(this, e);
            e.Handled = true;
            return;
        }
        if (e.Key is not (Key.Down or Key.Up or Key.Enter)) return;
        e.Handled = true;
        var choices = PermissionScroll.GetVisualDescendants().OfType<ComboBox>()
            .Where(choice => choice.IsEffectivelyVisible && choice.IsEffectivelyEnabled);
        var target = e.Key == Key.Up ? choices.LastOrDefault() : choices.FirstOrDefault();
        if (target?.Focus(NavigationMethod.Directional) == true)
            target.BringIntoView();
    }

    private void ClearSearch(object? sender, RoutedEventArgs args)
    {
        PermissionSearch.Clear();
        PermissionSearch.Focus();
    }
}
