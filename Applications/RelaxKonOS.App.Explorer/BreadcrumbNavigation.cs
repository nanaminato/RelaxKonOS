using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace RelaxKonOS.App.Explorer;

internal static class BreadcrumbNavigation
{
    internal static void Attach(ScrollViewer scroll)
    {
        scroll.SizeChanged += (_, _) => RevealLocation(scroll);
        scroll.AddHandler(InputElement.KeyDownEvent, (_, e) => BreadcrumbKeyDown(scroll, e), RoutingStrategies.Tunnel);
        scroll.AddHandler(InputElement.PointerWheelChangedEvent, (_, e) => BreadcrumbWheel(scroll, e), RoutingStrategies.Tunnel);
    }

    private static void BreadcrumbWheel(ScrollViewer scroll, PointerWheelEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Delta.X != 0 || e.Delta.Y == 0) return;
        var range = scroll.Extent.Width - scroll.Viewport.Width;
        if (range <= 0) return;
        scroll.Offset = new Vector(Math.Clamp(scroll.Offset.X - e.Delta.Y * 60, 0, range), 0);
        e.Handled = true;
    }

    private static void BreadcrumbKeyDown(ScrollViewer scroll, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Home or Key.End or Key.Left or Key.Right)) return;
        var buttons = scroll.GetVisualDescendants().OfType<Button>().ToArray();
        var current = Array.FindIndex(buttons, button => button.IsFocused);
        if (current < 0) return;
        var next = e.Key switch
        {
            Key.Home => 0,
            Key.End => buttons.Length - 1,
            Key.Left => Math.Max(0, current - 1),
            _ => Math.Min(buttons.Length - 1, current + 1),
        };
        buttons[next].Focus(NavigationMethod.Directional);
        buttons[next].BringIntoView();
        e.Handled = true;
    }

    internal static void RevealLocation(ScrollViewer scroll) => Dispatcher.UIThread.Post(() =>
    {
        if (scroll.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button.IsFocused) is { } focused)
            focused.BringIntoView();
        else
            scroll.Offset = new Vector(Math.Max(0, scroll.Extent.Width - scroll.Viewport.Width), 0);
    }, DispatcherPriority.Loaded);
}
