using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace RelaxKonOS.UI.FileBrowser;

public static class BreadcrumbNavigation
{
    public static void Attach(ScrollViewer scroll)
    {
        Button? keyboardTip = null;
        void CloseTip()
        {
            if (keyboardTip is null) return;
            ToolTip.SetIsOpen(keyboardTip, false);
            keyboardTip = null;
        }
        scroll.AddHandler(InputElement.GotFocusEvent, (_, e) =>
        {
            if (e.NavigationMethod is not (NavigationMethod.Tab or NavigationMethod.Directional) ||
                e.Source is not Button button) return;
            // Wait until BringIntoView has positioned the button at its final width.
            Dispatcher.UIThread.Post(() =>
            {
                if (!button.IsFocused || !button.IsEffectivelyVisible || ToolTip.GetTip(button) is null ||
                    !button.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                        label.TextLayout.TextLines.Any(line => line.HasCollapsed))) return;
                keyboardTip = button;
                ToolTip.SetIsOpen(button, true);
            }, DispatcherPriority.Loaded);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        scroll.AddHandler(InputElement.LostFocusEvent, (_, _) => CloseTip(), RoutingStrategies.Bubble, handledEventsToo: true);
        scroll.AddHandler(InputElement.PointerPressedEvent, (_, _) => CloseTip(), RoutingStrategies.Tunnel);
        scroll.AddHandler(InputElement.PointerWheelChangedEvent, (_, _) => CloseTip(), RoutingStrategies.Tunnel);
        scroll.DetachedFromVisualTree += (_, _) => CloseTip();
        scroll.SizeChanged += (_, _) =>
        {
            CloseTip();
            RevealLocation(scroll);
        };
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

    public static void RevealLocation(ScrollViewer scroll) => Dispatcher.UIThread.Post(() =>
    {
        if (scroll.GetVisualDescendants().OfType<Button>().FirstOrDefault(button => button.IsFocused) is { } focused)
            focused.BringIntoView();
        else
            scroll.Offset = new Vector(Math.Max(0, scroll.Extent.Width - scroll.Viewport.Width), 0);
    }, DispatcherPriority.Loaded);
}
