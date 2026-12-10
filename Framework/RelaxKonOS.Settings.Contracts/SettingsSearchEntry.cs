namespace RelaxKonOS.Settings.Contracts;

public sealed record SettingsSearchEntry(string SettingId, string Route, string Title, string Category,
    string Scope, string Reason, string SearchText);
