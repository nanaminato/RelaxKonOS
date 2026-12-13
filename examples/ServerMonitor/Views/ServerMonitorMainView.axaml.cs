using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.Examples.ServerMonitor.Controls;
using RelaxKonOS.Examples.ServerMonitor.ViewModels;

namespace RelaxKonOS.Examples.ServerMonitor.Views;

public partial class ServerMonitorMainView : UserControl
{
    public ServerMonitorMainView()
    {
        InitializeComponent();
        ChartsGrid.LostFocus += (_, _) =>
        {
            // Let the next chart take focus before deciding whether inspection ended.
            if (DataContext is not ServerMonitorViewModel model) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (!ChartsGrid.IsKeyboardFocusWithin && ReferenceEquals(DataContext, model))
                    model.SampleIndex = -1;
            }, DispatcherPriority.Input);
        };
        ChartsGrid.GotFocus += (_, e) =>
        {
            if (e.Source is not HistoryChart chart || e.NavigationMethod == NavigationMethod.Pointer) return;
            chart.GetVisualAncestors().OfType<Border>().FirstOrDefault(border => border.Classes.Contains("card"))?.BringIntoView();
        };
        ChartsGrid.SizeChanged += (_, change) =>
        {
            if (!change.WidthChanged || !ChartsGrid.IsKeyboardFocusWithin) return;
            // The scroll extent still reflects the previous layout during SizeChanged.
            Dispatcher.UIThread.Post(() =>
                ChartsGrid.Children.FirstOrDefault(card => card.IsKeyboardFocusWithin)?.BringIntoView(),
                DispatcherPriority.Loaded);
        };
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
