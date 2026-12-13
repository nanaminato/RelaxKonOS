using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace RelaxKonOS.Shell;

/// <summary>Incremental title lookup for windows, desktop icons and taskbar buttons. Never activates a match.</summary>
public sealed class WindowTitleSearch
{
    private string _query = string.Empty;
    private long _lastInput;

    public void Reset() => _query = string.Empty;

    internal void ResetOnNavigation(Control items)
    {
        items.AddHandler(InputElement.PointerPressedEvent, (_, _) => Reset(), RoutingStrategies.Tunnel);
        items.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown
                or Key.Escape or Key.Tab or Key.Enter or Key.Space or Key.F6 || e.KeyModifiers.HasFlag(KeyModifiers.Control))
                Reset();
        }, RoutingStrategies.Tunnel);
    }

    public int Find<T>(string text, IReadOnlyList<T> windows, Func<T, string> title)
    {
        var now = Environment.TickCount64;
        _query = now - _lastInput > 1000 ? text : _query + text;
        _lastInput = now;
        var partial = -1;
        for (var index = 0; index < windows.Count; index++)
        {
            var value = title(windows[index]);
            if (value.StartsWith(_query, StringComparison.CurrentCultureIgnoreCase)) return index;
            if (partial < 0 && value.Contains(_query, StringComparison.CurrentCultureIgnoreCase)) partial = index;
        }
        if (partial < 0) Reset();
        return partial;
    }

    public bool Matches(string title) =>
        _query.Length > 0 && title.Contains(_query, StringComparison.CurrentCultureIgnoreCase);

    public int FindNext<T>(IReadOnlyList<T> windows, Func<T, string> title, int current, bool previous)
    {
        if (_query.Length == 0 || current < 0 || current >= windows.Count) return -1;
        for (var step = 1; step < windows.Count; step++)
        {
            var index = (current + (previous ? -step : step) + windows.Count) % windows.Count;
            if (Matches(title(windows[index]))) return index;
        }
        return -1;
    }

    public string RevealMatch(string title)
    {
        var start = title.IndexOf(_query, StringComparison.CurrentCultureIgnoreCase);
        return start > 0 ? "…" + title[start..] : title;
    }
}
