namespace RelaxKonOS.Shell;

/// <summary>Incremental title lookup for an open group of windows. Never activates a match.</summary>
public sealed class WindowTitleSearch
{
    private string _query = string.Empty;
    private long _lastInput;

    public void Reset() => _query = string.Empty;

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

    public string RevealMatch(string title)
    {
        var start = title.IndexOf(_query, StringComparison.CurrentCultureIgnoreCase);
        return start > 0 ? "…" + title[start..] : title;
    }
}
