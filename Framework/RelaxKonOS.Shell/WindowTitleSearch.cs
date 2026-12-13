using System.Globalization;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace RelaxKonOS.Shell;

/// <summary>Incremental title lookup for windows, desktop icons and taskbar buttons. Never activates a match.</summary>
public sealed class WindowTitleSearch
{
    private string _query = string.Empty;
    private long _lastInput;

    public string Query => _query;
    public bool IsPersistent { get; init; }

    public void Reset() => _query = string.Empty;

    public void RemoveLastElement()
    {
        if (_query.Length == 0) return;
        _query = _query[..StringInfo.ParseCombiningCharacters(_query)[^1]];
        _lastInput = Environment.TickCount64;
    }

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
        _query = !IsPersistent && now - _lastInput > 1000 ? text : _query + text;
        _lastInput = now;
        var partial = -1;
        for (var index = 0; index < windows.Count; index++)
        {
            var value = title(windows[index]);
            if (value.StartsWith(_query, StringComparison.CurrentCultureIgnoreCase)) return index;
            if (partial < 0 && value.Contains(_query, StringComparison.CurrentCultureIgnoreCase)) partial = index;
        }
        if (partial < 0 && !IsPersistent) Reset();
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

    public string RevealMatch(string title, IEnumerable<string> titles, TextBlock label)
    {
        var suffix = MatchSuffix(title);
        if (suffix == title) return title;
        // Skip a shared path so the excerpt includes the first distinguishing text element.
        var common = -1;
        foreach (var other in titles)
        {
            if (other == title || MatchSuffix(other) != suffix) continue;
            var i = 0;
            while (i < Math.Min(title.Length, other.Length) && title[i] == other[i]) i++;
            common = Math.Max(common, i);
        }
        if (common < 0) return suffix;

        var prefix = title[..(title.Length - suffix.Length + 1)];
        var offsets = StringInfo.ParseCombiningCharacters(prefix);
        var difference = Math.Max(0, Array.FindLastIndex(offsets, index => index <= common));
        var face = new Typeface(label.FontFamily, label.FontStyle, label.FontWeight, label.FontStretch);
        for (var length = Math.Min(12, offsets.Length); length > 0; length--)
        {
            var start = difference < length ? 0 : Math.Min(offsets.Length - length, difference - length / 2);
            var end = start + length < offsets.Length ? offsets[start + length] : prefix.Length;
            var excerpt = prefix[offsets[start]..end].Trim();
            if (excerpt.Length == 0) continue;
            var candidate = (start > 0 ? "…" : "") + excerpt + suffix;
            var measured = new FormattedText(candidate, CultureInfo.CurrentCulture, label.FlowDirection,
                face, label.FontSize, label.Foreground);
            if (measured.Width <= label.Bounds.Width) return candidate;
        }
        return suffix;
    }

    private string MatchSuffix(string title)
    {
        var start = title.IndexOf(_query, StringComparison.CurrentCultureIgnoreCase);
        return start > 0 ? "…" + title[start..] : title;
    }
}
