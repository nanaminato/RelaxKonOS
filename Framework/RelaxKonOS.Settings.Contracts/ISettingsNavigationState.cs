namespace RelaxKonOS.Settings.Contracts;

public sealed record SettingsNavigationLocation(string Route, string SearchQuery)
{
    public string? SettingId { get; init; }
}

/// <summary>Window-local search and navigation state supplied by the Settings package.</summary>
public interface ISettingsNavigationState
{
    bool CanGoBack { get; }
    void Remember(string route, string searchQuery);
    bool CanGoForward { get; }
    SettingsNavigationLocation Back(SettingsNavigationLocation current);
    SettingsNavigationLocation Forward(SettingsNavigationLocation current);
    void ClearHistory();
    SettingsSearchEntry? FindTarget(string route, string settingId);
    void ReplaceSearchEntries(IEnumerable<SettingsSearchEntry> entries);
    IReadOnlyList<SettingsSearchEntry> Search(string query);
}
