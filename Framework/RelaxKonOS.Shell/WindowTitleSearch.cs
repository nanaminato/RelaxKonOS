using System.Globalization;
using static RelaxKonOS.Core.Input.SearchText;
using static RelaxKonOS.Shell.LauncherInteraction;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace RelaxKonOS.Shell;

/// <summary>Incremental title lookup for windows, desktop icons and taskbar buttons. Never activates a match.</summary>
public sealed class WindowTitleSearch
{
    public static string?[] DuplicateNumbers(IReadOnlyList<string> titles)
    {
        var numbers = new string?[titles.Count];
        foreach (var group in Enumerable.Range(0, titles.Count)
            .GroupBy(index => titles[index], StringComparer.OrdinalIgnoreCase))
        {
            if (group.Count() < 2) continue;
            var number = 0;
            foreach (var index in group) numbers[index] = $"#{++number}";
        }
        return numbers;
    }

    public static HashSet<string> DistinctFileTitles(IEnumerable<string> titles, Dictionary<string, string> excerpts)
    {
        // Sibling files need their names. Duplicate names need the distinguishing part of the path.
        var paths = titles.Select(title =>
        {
            var split = Math.Max(title.LastIndexOf('/'), title.LastIndexOf('\\')) + 1;
            return (Title: title, Directory: title[..split], Name: title[split..]);
        }).ToArray();
        var directories = paths.CountBy(path => path.Directory, StringComparer.Ordinal).ToDictionary();
        var tails = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in paths.GroupBy(path => path.Name, StringComparer.OrdinalIgnoreCase))
        {
            var first = group.First();
            if (first.Name.Length == 0) continue;
            if (group.Count() == 1)
            {
                if (first.Directory.Length > 0 && directories[first.Directory] > 1) tails.Add(first.Title);
                continue;
            }

            // Compare each directory with its closest neighbours. A third copy on a
            // different drive must not hide the difference between North and South.
            var folders = group.Select(path => path.Directory).Distinct(StringComparer.Ordinal).ToArray();
            if (folders.Length < 2) continue;
            var starts = SharedLengths(folders);
            var ends = SharedLengths(folders.Select(folder => new string(folder.Reverse().ToArray())).ToArray());
            var useTail = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < folders.Length; i++)
                if (starts[i] > ends[i] + first.Name.Length) useTail.Add(folders[i]);
            foreach (var path in group)
                if (useTail.Contains(path.Directory)) tails.Add(path.Title);

            // The first differing folder may itself repeat across projects (East/Dev, West/Dev).
            // Compare the paths up to that folder backwards to retain just enough parents.
            var roots = new List<(string Folder, string Root)>();
            for (var i = 0; i < folders.Length; i++)
            {
                var folder = folders[i];
                if (starts[i] == 0 || starts[i] >= folder.Length || ends[i] <= 1) continue;
                var end = folder.AsSpan(starts[i]).IndexOfAny('/', '\\');
                if (end < 0 || starts[i] + end >= folder.Length - 1) continue;
                roots.Add((folder, folder[..(starts[i] + end)]));
            }
            var shared = SharedLengths(roots.Select(path => new string(path.Root.Reverse().ToArray())).ToArray());
            var candidates = new Dictionary<string, string>(StringComparer.Ordinal);
            for (var i = 0; i < roots.Count; i++)
            {
                var (folder, root) = roots[i];
                if (shared[i] >= root.Length) continue;
                var split = root.AsSpan(0, root.Length - shared[i]).LastIndexOfAny('/', '\\');
                if (split < 0 || split == root.Length - 1) continue;
                var prefix = split == 0 ? root : "…" + root[split..];
                candidates[folder] = $"{prefix}{folder[^1]}…{folder[^1]}";
            }
            foreach (var path in group)
                if (candidates.TryGetValue(path.Directory, out var prefix))
                    excerpts[path.Title] = prefix + path.Name;
        }
        return tails;
    }

    // In ordinal order the longest common prefix occurs with an adjacent entry.
    private static int[] SharedLengths(string[] keys)
    {
        var lengths = new int[keys.Length];
        var previous = -1;
        foreach (var index in Enumerable.Range(0, keys.Length).OrderBy(i => keys[i], StringComparer.Ordinal))
        {
            if (previous >= 0)
            {
                var shared = keys[index].AsSpan().CommonPrefixLength(keys[previous]);
                lengths[previous] = Math.Max(lengths[previous], shared);
                lengths[index] = shared;
            }
            previous = index;
        }
        return lengths;
    }

    private string _query = string.Empty;
    private long _lastInput;
    private string _missedQuery = string.Empty;
    private const int InputTimeoutMs = 1000;

    public string Query => _query;
    public bool HasMissedQuery => _missedQuery.Length != 0;
    public bool IncludesWindowNumber => _query.Contains('#') || _query.Contains('＃');

    public bool IsCycleShortcut(Key key, KeyModifiers modifiers)
    {
        var chord = modifiers & ~KeyModifiers.Shift;
        return key == Key.F3 && chord == KeyModifiers.None ||
            key == Key.G && _query.Length > 0 && chord is KeyModifiers.Control or KeyModifiers.Meta;
    }
    public bool IsPersistent { get; init; }

    public void Reset() => _query = _missedQuery = string.Empty;

    public void RemoveLastElement()
    {
        if (_query.Length == 0) return;
        _query = _query[..StringInfo.ParseCombiningCharacters(_query)[^1]];
        _lastInput = Environment.TickCount64;
    }

    public bool TryCorrect<T>(IReadOnlyList<T> windows, Func<T, string> title, int current, out int match)
    {
        match = -1;
        if ((uint)current >= (uint)windows.Count || Environment.TickCount64 - _lastInput > InputTimeoutMs ||
            (_query.Length == 0 && _missedQuery.Length == 0)) return false;
        if (_missedQuery.Length != 0) _query = _missedQuery;
        _missedQuery = string.Empty;
        RemoveLastElement();
        // Keep the current match when shortening a name, even after cycling with F3.
        if (_query.Length > 0)
            match = Matches(title(windows[current])) ? current : FindMatch(windows, title);
        return true;
    }

    private bool _movingToMatch;

    internal void AttachButtonSearch(Control items, Func<Button[]> candidates, Func<Button, string> title,
        Control? wallpaper = null)
    {
        items.AddHandler(InputElement.GotFocusEvent, (_, _) =>
        {
            if (!_movingToMatch) Reset();
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        items.AddHandler(InputElement.TextInputEvent, FindButton, RoutingStrategies.Tunnel);
        wallpaper?.AddHandler(InputElement.TextInputEvent, FindButton, RoutingStrategies.Tunnel);

        void FindButton(object? sender, TextInputEventArgs e)
        {
            if (e.Handled || !items.IsEffectivelyVisible || string.IsNullOrWhiteSpace(e.Text) ||
                e.Text.Any(char.IsControl)) return;
            // The wallpaper can also contain application windows.
            if (sender == wallpaper && wallpaper != null)
            {
                if (e.Source != wallpaper || !wallpaper.IsFocused) return;
                Reset();
            }
            else if (e.Source is not Button { IsFocused: true }) return;
            var buttons = candidates();
            if (sender != wallpaper && !buttons.Contains(e.Source)) return;
            Reveal(buttons, Find(e.Text, buttons, title), e);
        }

        void Reveal(Button[] buttons, int index, RoutedEventArgs e)
        {
            if (index < 0) return;
            var target = buttons[index];
            _movingToMatch = true;
            try
            {
                if (!target.IsFocused && !target.Focus(NavigationMethod.Directional)) return;
            }
            finally { _movingToMatch = false; }
            target.BringIntoView();
            e.Handled = true;
        }

        items.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            var correcting = e.Key == Key.Back && e.KeyModifiers == KeyModifiers.None;
            if (e.Source is not Button { IsFocused: true } current) return;
            if (!correcting && (_query.Length == 0 || !IsCycleShortcut(e.Key, e.KeyModifiers))) return;
            var buttons = candidates();
            var index = Array.IndexOf(buttons, current);
            if (index < 0) return;
            if (correcting)
            {
                if (!TryCorrect(buttons, title, index, out var match)) return;
                e.Handled = true;
                if (match >= 0 && match != index) Reveal(buttons, match, e);
                return;
            }
            var next = FindNext(buttons, title, index, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            Reveal(buttons, next < 0 && Matches(title(current)) ? index : next, e);
        }, RoutingStrategies.Tunnel);

        items.AddHandler(InputElement.PointerPressedEvent, (_, _) => Reset(), RoutingStrategies.Tunnel);
        items.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (IsCycleShortcut(e.Key, e.KeyModifiers)) return;
            if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown
                or Key.Escape or Key.Tab or Key.Enter or Key.Space or Key.F6 || e.KeyModifiers.HasFlag(KeyModifiers.Control))
                Reset();
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    public int Find<T>(string text, IReadOnlyList<T> windows, Func<T, string> title)
    {
        var now = Environment.TickCount64;
        _missedQuery = string.Empty;
        _query = !IsPersistent && now - _lastInput > InputTimeoutMs ? text : _query + text;
        _lastInput = now;
        return FindMatch(windows, title);
    }

    // Rank and reveal the same occurrence, even when the directory also contains the query.
    private static (int Rank, int Start) MatchTitle(string title, string query)
    {
        const StringComparison comparison = StringComparison.CurrentCultureIgnoreCase;
        var value = FoldWidth(title);
        if (value.Equals(query, comparison)) return (0, 0);
        var first = value.IndexOf(query, comparison);
        if (first < 0) return (int.MaxValue, -1);
        var split = Math.Max(value.LastIndexOf('/'), value.LastIndexOf('\\')) + 1;
        var name = value.AsSpan(split);
        if (name.Equals(query.AsSpan(), comparison)) return (1, split);
        if (first == 0) return (2, 0);
        if (name.StartsWith(query.AsSpan(), comparison)) return (3, split);
        var word = FindWordStart(value, query, first);
        return word >= 0 ? (4, word) : (5, first);
    }

    private int FindMatch<T>(IReadOnlyList<T> windows, Func<T, string> title)
    {
        var query = FoldWidth(_query);
        var best = -1;
        var bestRank = int.MaxValue;
        for (var index = 0; index < windows.Count; index++)
        {
            var (rank, _) = MatchTitle(title(windows[index]), query);
            if (rank == 0) return index;
            if (rank >= bestRank) continue;
            bestRank = rank;
            best = index;
        }
        if (best < 0 && !IsPersistent)
        {
            // Only Backspace resumes a failed query. New text starts a fresh lookup.
            _missedQuery = _query;
            _query = string.Empty;
        }
        return best;
    }

    public bool Matches(string title) =>
        _query.Length > 0 && FoldWidth(title).Contains(FoldWidth(_query), StringComparison.CurrentCultureIgnoreCase);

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
        if (_query.Length == 0) return title;
        // Width folding preserves UTF-16 offsets for slicing the original title.
        var query = FoldWidth(_query);
        var matchStart = MatchTitle(title, query).Start;
        if (matchStart < 0) return title;

        var face = new Typeface(label.FontFamily, label.FontStyle, label.FontWeight, label.FontStretch);
        bool Fits(string candidate) => new FormattedText(candidate, CultureInfo.CurrentCulture, label.FlowDirection,
            face, label.FontSize, label.Foreground).Width <= label.Bounds.Width;

        var marker = matchStart == 0 ? "" : "…";
        var suffix = marker + title[matchStart..];
        var longTail = !Fits(suffix);
        if (!longTail && matchStart == 0) return title;

        // Identical matching tails need context before the match. Long shared directories
        // instead need the first distinguishing character after the match.
        var before = -1;
        var after = -1;
        foreach (var other in titles)
        {
            if (other == title) continue;
            var otherStart = MatchTitle(other, query).Start;
            if (otherStart < 0) continue;
            var shared = title.AsSpan(matchStart).CommonPrefixLength(other.AsSpan(otherStart));
            if (shared == title.Length - matchStart && shared == other.Length - otherStart)
                before = Math.Max(before, title.AsSpan().CommonPrefixLength(other));
            else if (longTail)
                after = Math.Max(after, matchStart + shared);
        }
        if (before < 0 && after < 0) return suffix;

        var context = title[..matchStart];
        var common = before;
        if (longTail)
        {
            var queryEnd = matchStart + _query.Length;
            var end = Array.Find(StringInfo.ParseCombiningCharacters(title), index => index >= queryEnd);
            if (end == 0) return suffix;
            if (before < 0)
            {
                if (after < end) return suffix;
                common = after - end;
                context = title[end..];
            }
            suffix = marker + title[matchStart..end] + "…";
        }
        var offsets = StringInfo.ParseCombiningCharacters(context);
        var difference = Math.Max(0, Array.FindLastIndex(offsets, index => index <= common));
        for (var length = Math.Min(12, offsets.Length); length > 0; length--)
        {
            var start = difference < length ? 0 : Math.Min(offsets.Length - length, difference - length / 2);
            var end = start + length < offsets.Length ? offsets[start + length] : context.Length;
            var excerpt = context[offsets[start]..end].Trim();
            if (excerpt.Length == 0) continue;
            var candidate = before < 0
                ? suffix + excerpt + (end < context.Length ? "…" : "")
                : (start > 0 ? "…" : "") + excerpt + suffix;
            if (Fits(candidate)) return candidate;
        }
        return suffix;
    }
}
