using Avalonia.Controls;
using Avalonia.Input;

namespace RelaxKonOS.App.ComponentCenter;

public partial class ComponentCenterNavigationView : UserControl
{
    public ComponentCenterNavigationView()
    {
        InitializeComponent();
        SizeChanged += (_, args) =>
        {
            // Keep at least a category and one component visible below the page selector.
            var compact = args.NewSize.Height < 400;
            if (compact == CompactPage.IsVisible) return;
            var restore = PageNavigation.IsKeyboardFocusWithin || CompactPage.IsKeyboardFocusWithin;
            if (!compact) CompactPage.IsDropDownOpen = false;
            PageList.IsVisible = !compact;
            CompactPage.IsVisible = compact;
            if (restore)
            {
                if (compact) CompactPage.Focus(NavigationMethod.Directional);
                else PageNavigation.Focus(NavigationMethod.Directional);
            }
        };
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
