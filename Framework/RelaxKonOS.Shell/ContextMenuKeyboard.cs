using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace RelaxKonOS.Shell;

internal static class ContextMenuKeyboard
{
    internal static bool IsShortcut(KeyEventArgs args) =>
        (args.Key == Key.F10 && args.KeyModifiers == KeyModifiers.Shift) ||
        (args.Key == Key.Apps && args.KeyModifiers == KeyModifiers.None);

    internal static void HandleRelease(ContextMenu menu)
    {
        // The menu already opened on key down. Do not let the matching release dismiss it.
        menu.AddHandler(InputElement.KeyUpEvent, (_, e) =>
        {
            if (e.Key == Key.Apps && e.KeyModifiers == KeyModifiers.None) e.Handled = true;
        }, RoutingStrategies.Tunnel);
    }
}
