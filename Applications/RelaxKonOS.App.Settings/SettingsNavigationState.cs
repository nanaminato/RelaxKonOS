using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.App.Settings;

internal static class SettingsSearchText
{
    // Keep UTF-16 offsets identical so document matches can select the original text.
    internal static string Fold(string value) =>
        RelaxKonOS.Core.Input.SearchText.FoldWidth(value).Replace('　', ' ');
}

public sealed class SettingsNavigationState : ISettingsNavigationState
{
    private readonly Stack<SettingsNavigationLocation> _history = new();
    private readonly Stack<SettingsNavigationLocation> _forward = new();
    private SettingsSearchEntry[] _entries = [];

    public bool CanGoBack => _history.Count > 0;
    public bool CanGoForward => _forward.Count > 0;

    public void Remember(SettingsNavigationLocation location)
    {
        _history.Push(location);
        _forward.Clear();
    }

    public SettingsNavigationLocation? Move(bool forward, SettingsNavigationLocation current,
        Func<string, SettingsPageSelection> selectPage)
    {
        var source = forward ? _forward : _history;
        var destination = forward ? _history : _forward;
        while (source.TryPeek(out var target))
        {
            var result = selectPage(target.Route);
            if (result == SettingsPageSelection.Blocked) return null;
            source.Pop();
            if (result == SettingsPageSelection.Missing) continue;
            destination.Push(current);
            return target;
        }
        return null;
    }

    public void ClearHistory()
    {
        _history.Clear();
        _forward.Clear();
    }

    public SettingsSearchEntry? FindTarget(string route, string settingId) =>
        _entries.FirstOrDefault(entry => entry.Route == route && entry.SettingId == settingId);

    public void ReplaceSearchEntries(IEnumerable<SettingsSearchEntry> entries) => _entries = entries.ToArray();

    public IReadOnlyList<SettingsSearchEntry> Search(string query)
    {
        var terms = SettingsSearchText.Fold(query).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (terms.Length == 0) return Array.Empty<SettingsSearchEntry>();
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        var phrase = string.Join(' ', terms);
        int Rank(SettingsSearchEntry entry)
        {
            var title = SettingsSearchText.Fold(entry.Title);
            if (title.Equals(phrase, comparison) || SettingsSearchText.Fold(entry.SettingId).Equals(phrase, comparison)) return 0;
            if (title.StartsWith(phrase, comparison)) return 1;
            if (title.Contains(phrase, comparison)) return 2;
            var category = SettingsSearchText.Fold(entry.Category);
            var keywords = SettingsSearchText.Fold(entry.SearchText);
            var rank = 3;
            foreach (var term in terms)
            {
                if (title.Contains(term, comparison)) continue;
                if (category.Contains(term, comparison)) rank = Math.Max(rank, 4);
                else if (keywords.Contains(term, comparison)) rank = 5;
                else return -1;
            }
            return rank;
        }

        return _entries.Select(entry => (Entry: entry, Rank: Rank(entry)))
            .Where(item => item.Rank >= 0)
            .OrderBy(item => item.Rank)
            .ThenBy(item => item.Entry.Category, StringComparer.CurrentCulture)
            .ThenBy(item => item.Entry.Title, StringComparer.CurrentCulture)
            .Select(item => item.Entry).ToArray();
    }
}
