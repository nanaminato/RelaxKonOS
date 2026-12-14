using Avalonia.Controls;
using Avalonia.Input;

namespace RelaxKonOS.App.ComponentCenter;

public partial class ComponentCenterNavigationView : UserControl
{
    public ComponentCenterNavigationView()
    {
        InitializeComponent();
        Search.TextChanging += (_, _) => ClearSearch.IsVisible = !string.IsNullOrEmpty(Search.Text);
        ClearSearch.Click += (_, _) => ClearQuery();
    }

    internal bool EditingSearch => SearchRow.IsKeyboardFocusWithin;

    internal void ClearQuery()
    {
        Search.Focus(NavigationMethod.Directional);
        Search.Clear();
    }

    public void FocusSearch()
    {
        Search.Focus(NavigationMethod.Directional);
        Search.SelectAll();
    }
}
