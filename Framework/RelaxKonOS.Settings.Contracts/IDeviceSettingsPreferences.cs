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

public interface ISettingsDevicePageContent : IDisposable
{
    void RefreshLanguage();
}
