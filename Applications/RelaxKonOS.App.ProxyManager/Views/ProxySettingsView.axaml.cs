using Avalonia.LogicalTree;
using Avalonia.Controls;

namespace RelaxKonOS.App.ProxyManager.Views;

internal partial class ProxySettingsView : UserControl
{
    public ProxySettingsView()
    {
        InitializeComponent();
        ProxySettingsLayout.Attach(FormScroll);
    }

    public ProxySettingsView(Control? dependencySettings) : this() => DependencySettingsHost.Content = dependencySettings;
}

internal static class ProxySettingsLayout
{
    public static void Attach(ScrollViewer scroll)
    {
        var fields = scroll.GetLogicalDescendants().OfType<Grid>().Where(grid => grid.Classes.Contains("adaptive-field")).ToArray();
        var compact = false;
        scroll.SizeChanged += (_, e) =>
        {
            var stack = e.NewSize.Width < 440;
            if (stack == compact) return;
            compact = stack;
            foreach (var grid in fields)
            {
                var value = grid.Children[1];
                if (value is ToggleSwitch) continue;
                grid.ColumnDefinitions = new ColumnDefinitions(stack ? "*" : "*,Auto");
                grid.RowDefinitions = new RowDefinitions(stack ? "Auto,Auto" : "Auto");
                grid.RowSpacing = 6;
                Grid.SetColumn(value, stack ? 0 : 1);
                Grid.SetRow(value, stack ? 1 : 0);
            }
        };
    }
}
