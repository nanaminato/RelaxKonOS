namespace RelaxKonOS.Settings.Contracts;

public enum SettingsPageSelection { Opened, Missing, Blocked }

public sealed record SettingsNavigationLocation(string Route, string SearchQuery)
{
    public string? SettingId { get; init; }
}

/// <summary>Window-local search and navigation state supplied by the Settings package.</summary>
public interface ISettingsNavigationState
{
    bool CanGoBack { get; }
    void Remember(SettingsNavigationLocation location);
    bool CanGoForward { get; }
    SettingsNavigationLocation? Move(bool forward, SettingsNavigationLocation current,
        Func<string, SettingsPageSelection> selectPage);
    void ClearHistory();
    SettingsSearchEntry? FindTarget(string route, string settingId);
    void ReplaceSearchEntries(IEnumerable<SettingsSearchEntry> entries);
    IReadOnlyList<SettingsSearchEntry> Search(string query);
}
