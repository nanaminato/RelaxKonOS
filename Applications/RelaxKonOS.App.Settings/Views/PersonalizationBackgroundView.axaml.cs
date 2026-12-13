using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace RelaxKonOS.App.Settings.Views;

public partial class PersonalizationBackgroundView : UserControl
{
    public PersonalizationBackgroundView()
    {
        InitializeComponent();
        WallpaperGrid.AddHandler(KeyDownEvent, NavigateWallpaper, RoutingStrategies.Tunnel);
    }

    private void NavigateWallpaper(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None ||
            e.Key is not (Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End)) return;

        // The non-virtualized WrapPanel reflows with the available settings pane width.
        var tiles = WallpaperGrid.GetRealizedContainers().OfType<ListBoxItem>()
            .OrderBy(tile => tile.Bounds.Y).ThenBy(tile => tile.Bounds.X).ToArray();
        var current = tiles.FirstOrDefault(tile => tile.IsKeyboardFocusWithin);
        if (current is null) return;
        var row = tiles.Where(tile => tile.Bounds.Y == current.Bounds.Y);
        var next = e.Key switch
        {
            Key.Home => tiles[0],
            Key.End => tiles[^1],
            Key.Left => row.LastOrDefault(tile => tile.Bounds.X < current.Bounds.X),
            Key.Right => row.FirstOrDefault(tile => tile.Bounds.X > current.Bounds.X),
            _ => tiles.Where(tile => e.Key == Key.Down ? tile.Bounds.Y > current.Bounds.Y : tile.Bounds.Y < current.Bounds.Y)
                .OrderBy(tile => Math.Abs(tile.Bounds.Y - current.Bounds.Y))
                .ThenBy(tile => Math.Abs(tile.Bounds.X - current.Bounds.X)).FirstOrDefault()
        };
        e.Handled = true;
        if (next is null || !next.Focus(NavigationMethod.Directional)) return;
        WallpaperGrid.SelectedIndex = WallpaperGrid.IndexFromContainer(next);
        next.BringIntoView();
    }
}
