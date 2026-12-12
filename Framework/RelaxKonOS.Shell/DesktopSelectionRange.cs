namespace RelaxKonOS.Shell;

/// <summary>Keep the starting icon fixed while Shift navigation moves either end of a selection.</summary>
public sealed class DesktopSelectionRange<T> where T : class
{
    private T? _anchor;
    private T? _end;

    public void Reset() => _anchor = _end = null;

    public IEnumerable<T> Extend(IList<T> items, T current, T target, Func<T, bool> selected)
    {
        if (!ReferenceEquals(current, _end) || _anchor is null || !selected(current) ||
            !selected(_anchor) || !items.Contains(_anchor))
            _anchor = current;
        _end = target;
        var start = items.IndexOf(_anchor);
        var end = items.IndexOf(target);
        return items.Skip(Math.Min(start, end)).Take(Math.Abs(start - end) + 1);
    }
}
