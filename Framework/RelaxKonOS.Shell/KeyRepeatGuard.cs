using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace RelaxKonOS.Shell;

/// <summary>Prevents a held key from acting on a newly focused control.</summary>
public static class KeyRepeatGuard
{
    public static void UntilRelease(Control origin, Key held)
    {
        if (TopLevel.GetTopLevel(origin) is not { } host) return;
        void IgnoreRepeat(object? sender, KeyEventArgs key)
        {
            if (key.Key == held) key.Handled = true;
        }
        void Release(object? sender, KeyEventArgs key)
        {
            if (key.Key == held) Reset();
        }
        void Cancel(object? sender, EventArgs args) => Reset();
        void Reset()
        {
            host.RemoveHandler(InputElement.KeyDownEvent, IgnoreRepeat);
            host.RemoveHandler(InputElement.KeyUpEvent, Release);
            origin.DetachedFromVisualTree -= Cancel;
            if (host is Window window) window.Deactivated -= Cancel;
        }
        host.AddHandler(InputElement.KeyDownEvent, IgnoreRepeat, RoutingStrategies.Tunnel);
        host.AddHandler(InputElement.KeyUpEvent, Release, RoutingStrategies.Tunnel, handledEventsToo: true);
        origin.DetachedFromVisualTree += Cancel;
        if (host is Window window) window.Deactivated += Cancel;
    }
}
