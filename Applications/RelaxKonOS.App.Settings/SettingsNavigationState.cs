using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.App.Settings;

public sealed class SettingsNavigationState : ISettingsNavigationState
{
    private readonly Stack<SettingsNavigationLocation> _history = new();
    private SettingsSearchEntry[] _entries = [];

    public bool CanGoBack => _history.Count > 0;
    public void Remember(string route, string searchQuery) => _history.Push(new(route, searchQuery));
    public SettingsNavigationLocation Back() => _history.Pop();
    public void ClearHistory() => _history.Clear();
    public void ReplaceSearchEntries(IEnumerable<SettingsSearchEntry> entries) => _entries = entries.ToArray();

    public IReadOnlyList<SettingsSearchEntry> Search(string query)
    {
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (terms.Length == 0) return Array.Empty<SettingsSearchEntry>();
        return _entries.Where(entry => terms.All(term => entry.SearchText.Contains(term, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(entry => entry.Title.StartsWith(query.Trim(), StringComparison.OrdinalIgnoreCase))
            .ThenBy(entry => entry.Category, StringComparer.CurrentCulture)
            .ThenBy(entry => entry.Title, StringComparer.CurrentCulture).ToArray();
    }
}
