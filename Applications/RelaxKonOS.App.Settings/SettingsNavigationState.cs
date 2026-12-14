using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.App.Settings;

public sealed class SettingsNavigationState : ISettingsNavigationState
{
    private readonly Stack<SettingsNavigationLocation> _history = new();
    private readonly Stack<SettingsNavigationLocation> _forward = new();
    private SettingsSearchEntry[] _entries = [];

    public bool CanGoBack => _history.Count > 0;
    public bool CanGoForward => _forward.Count > 0;

    public void Remember(string route, string searchQuery)
    {
        _history.Push(new(route, searchQuery));
        _forward.Clear();
    }

    public SettingsNavigationLocation Back(SettingsNavigationLocation current)
    {
        var target = _history.Pop();
        _forward.Push(current);
        return target;
    }

    public SettingsNavigationLocation Forward(SettingsNavigationLocation current)
    {
        var target = _forward.Pop();
        _history.Push(current);
        return target;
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
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (terms.Length == 0) return Array.Empty<SettingsSearchEntry>();
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        var phrase = string.Join(' ', terms);
        int Rank(SettingsSearchEntry entry)
        {
            if (entry.Title.Equals(phrase, comparison) || entry.SettingId.Equals(phrase, comparison)) return 0;
            if (entry.Title.StartsWith(phrase, comparison)) return 1;
            if (entry.Title.Contains(phrase, comparison)) return 2;
            var rank = 3;
            foreach (var term in terms)
            {
                if (entry.Title.Contains(term, comparison)) continue;
                if (entry.Category.Contains(term, comparison)) rank = Math.Max(rank, 4);
                else if (entry.SearchText.Contains(term, comparison)) rank = 5;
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
