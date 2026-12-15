using Avalonia.Input;

namespace RelaxKonOS.Shell;

/// <summary>Keep the starting icon fixed while Shift navigation moves either end of a selection.</summary>
public sealed class DesktopSelectionRange<T> where T : class
{
    private T? _anchor;
    private T? _end;

    private HashSet<T>? _baseline;

    private static bool IsRangeModifier(Key key) =>
        key is Key.LeftCtrl or Key.RightCtrl or Key.LWin or Key.RWin or Key.LeftShift or Key.RightShift;

    public void HandleKeyDown(KeyEventArgs e)
    {
        // Pressing Ctrl before Shift must not discard the last Ctrl-click anchor.
        if (IsRangeModifier(e.Key)) return;
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift)) Reset();
    }

    public void HandleKeyUp(object? sender, KeyEventArgs e)
    {
        if (_baseline is not null && IsRangeModifier(e.Key))
            Reset(_end);
    }

    public void Reset(T? item = null)
    {
        _anchor = _end = item;
        _baseline = null;
    }

    public IEnumerable<T> ExtendTo(IList<T> items, T target, Func<T, bool> selected, bool additive)
    {
        var current = _end is not null && items.Contains(_end) && selected(_end)
            ? _end : items.FirstOrDefault(selected) ?? target;
        return Extend(items, current, target, selected, additive);
    }

    public IEnumerable<T> Extend(IList<T> items, T current, T target, Func<T, bool> selected, bool additive)
    {
        if (!ReferenceEquals(current, _end) || _anchor is null || !selected(current) ||
            !selected(_anchor) || !items.Contains(_anchor))
            Reset(current);
        // Keep only the selection from before the additive gesture when the range contracts.
        if (additive) _baseline ??= items.Where(selected).ToHashSet();
        else _baseline = null;
        _end = target;
        var start = items.IndexOf(_anchor);
        var end = items.IndexOf(target);
        var span = items.Skip(Math.Min(start, end)).Take(Math.Abs(start - end) + 1);
        return _baseline is { } initial ? span.Union(items.Where(initial.Contains)) : span;
    }
}
