using Avalonia.Controls;

namespace RelaxKonOS.App.Settings.Views;

public partial class AppPermissionDialogView : UserControl
{
    public AppPermissionDialogView()
    {
        InitializeComponent();
        PermissionSearch.TextChanged += (_, _) => PermissionScroll.Offset = default;
        PermissionSearch.KeyDown += (_, e) =>
        {
            if (e.Key != Avalonia.Input.Key.Escape || e.KeyModifiers != Avalonia.Input.KeyModifiers.None ||
                string.IsNullOrEmpty(PermissionSearch.Text)) return;
            ClearSearch(this, e);
            e.Handled = true;
        };
    }

    private void ClearSearch(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        PermissionSearch.Clear();
        PermissionSearch.Focus();
    }
}
