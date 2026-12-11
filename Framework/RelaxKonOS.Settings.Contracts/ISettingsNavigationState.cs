namespace RelaxKonOS.Settings.Contracts;

public sealed record SettingsNavigationLocation(string Route, string SearchQuery);

/// <summary>Window-local search and navigation state supplied by the Settings package.</summary>
public interface ISettingsNavigationState
{
    bool CanGoBack { get; }
    void Remember(string route, string searchQuery);
    SettingsNavigationLocation Back();
    void ClearHistory();
    void ReplaceSearchEntries(IEnumerable<SettingsSearchEntry> entries);
    IReadOnlyList<SettingsSearchEntry> Search(string query);
}
