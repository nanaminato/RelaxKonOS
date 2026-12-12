using Avalonia.Controls;

namespace RelaxKonOS.Examples.ServerMonitor.Views;

public partial class ServerMonitorMainView : UserControl
{
    public ServerMonitorMainView()
    {
        InitializeComponent();
        SizeChanged += (_, change) =>
        {
            var narrow = change.NewSize.Width < 680;
            ArrangeCards(MetricsGrid, narrow ? 1 : 3);
            ArrangeCards(ChartsGrid, narrow ? 1 : 2);
            ArrangeCards(ResourcesGrid, narrow ? 1 : 2);
            ArrangeSetting(RefreshSetting, narrow);
            ArrangeSetting(HistorySetting, narrow);
        };
    }

    private static void ArrangeCards(Grid grid, int columns)
    {
        if (grid.ColumnDefinitions.Count == columns) return;
        grid.ColumnDefinitions = new ColumnDefinitions(string.Join(",", Enumerable.Repeat("*", columns)));
        var rows = (grid.Children.Count + columns - 1) / columns;
        grid.RowDefinitions = new RowDefinitions(string.Join(",", Enumerable.Repeat("Auto", rows)));
        for (var i = 0; i < grid.Children.Count; i++)
        {
            Grid.SetColumn(grid.Children[i], i % columns);
            Grid.SetRow(grid.Children[i], i / columns);
        }
    }

    private static void ArrangeSetting(Grid grid, bool narrow)
    {
        if ((grid.ColumnDefinitions.Count == 1) == narrow) return;
        grid.ColumnDefinitions = new ColumnDefinitions(narrow ? "*" : "*,Auto");
        grid.RowDefinitions = new RowDefinitions(narrow ? "Auto,Auto" : "Auto");
        Grid.SetColumn(grid.Children[1], narrow ? 0 : 1);
        Grid.SetRow(grid.Children[1], narrow ? 1 : 0);
    }
}
