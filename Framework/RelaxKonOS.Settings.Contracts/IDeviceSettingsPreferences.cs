using System.ComponentModel;

namespace RelaxKonOS.Settings.Contracts;

public readonly record struct AccessibilityOptions(int InterfaceScale, bool ReducedMotion, bool HighContrast);

public interface IAccessibilityPreferences : INotifyPropertyChanged
{
    IReadOnlyList<int> ScaleChoices { get; }
    AccessibilityOptions Accessibility { get; set; }
    long Revision { get; }
    bool WriteBlocked { get; }
    bool SaveFailed { get; }
    void Save();
}

public readonly record struct DailySettingsOptions(bool NotificationsEnabled, bool DoNotDisturb,
    bool RestoreTerminals, bool KeepConnectionBarVisible);

public interface IDailySettingsPreferences : INotifyPropertyChanged
{
    DailySettingsOptions DailySettings { get; set; }
    bool OpenTerminalOnSshLogin { get; set; }
    long Revision { get; }
    bool WriteBlocked { get; }
    bool SaveFailed { get; }
    void Save();
}

public enum PreferenceResetGroup { Accessibility, Daily, SshStartup, Background, Colors, Accent, Style, Layout }

public sealed record PreferenceResetChange(string LabelKey, string Before, string After);

/// <summary>Display-only differences. Only the originating page can apply its typed settings.</summary>
public sealed record PreferenceResetIntent(PreferenceResetGroup Group, long? Revision, IReadOnlyList<PreferenceResetChange> Changes);

public interface ISettingsDevicePageContent : IDisposable
{
    Func<PreferenceResetIntent, Task<bool>>? ConfirmResetAsync { get; set; }
    void RefreshLanguage();
}
