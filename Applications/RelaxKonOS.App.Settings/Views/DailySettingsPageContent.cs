using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.App.Settings.Views;

public sealed partial class DailySettingsPageContent : ObservableObject, ISettingsDevicePageContent
{
    private readonly IDailySettingsPreferences _preferences;
    private readonly IDailySettingsPreferences? _sshPreferences;
    private readonly Func<string, string, string> _localize;

    public DailySettingsPageContent(IDailySettingsPreferences preferences, IDailySettingsPreferences? sshPreferences,
        Func<string, string, string> localize)
    {
        _preferences = preferences;
        _sshPreferences = sshPreferences;
        _localize = localize;
        _preferences.PropertyChanged += OnPreferencesChanged;
        if (_sshPreferences is not null) _sshPreferences.PropertyChanged += OnPreferencesChanged;
    }

    public bool NotificationsEnabled
    {
        get => _preferences.DailySettings.NotificationsEnabled;
        set => _preferences.DailySettings = _preferences.DailySettings with { NotificationsEnabled = value };
    }

    public string NotificationHint => Text(NotificationsEnabled && DoNotDisturb
        ? "settings.device.notifications_paused" : "settings.device.notifications_hint");

    public string DoNotDisturbHint => Text(NotificationsEnabled
        ? "settings.device.dnd_hint" : "settings.device.dnd_requires_notifications");

    public bool DoNotDisturb
    {
        get => _preferences.DailySettings.DoNotDisturb;
        set => _preferences.DailySettings = _preferences.DailySettings with { DoNotDisturb = value };
    }

    public bool RestoreTerminals
    {
        get => _preferences.DailySettings.RestoreTerminals;
        set => _preferences.DailySettings = _preferences.DailySettings with { RestoreTerminals = value };
    }

    public bool KeepConnectionBarVisible
    {
        get => _preferences.DailySettings.KeepConnectionBarVisible;
        set => _preferences.DailySettings = _preferences.DailySettings with { KeepConnectionBarVisible = value };
    }

    public bool IsSshDesktop => _sshPreferences is not null;
    public bool OpenTerminalOnSshLogin
    {
        get => _sshPreferences?.OpenTerminalOnSshLogin ?? true;
        set { if (_sshPreferences is not null) _sshPreferences.OpenTerminalOnSshLogin = value; }
    }

    public bool SaveFailed => _preferences.SaveFailed || _sshPreferences?.SaveFailed == true;
    private bool _retried;
    public string SaveStatus => SaveFailed
        ? _localize("settings.device.save_failed", "Settings applied but not saved on this device.")
        : _retried ? _localize("settings.device.saved", "Saved on this device") : "";

    private DailySettingsOptions Defaults => new(true, false, IsSshDesktop ? RestoreTerminals : true, false);
    private bool CanReset() => _preferences.DailySettings != Defaults || !OpenTerminalOnSshLogin;
    private bool CanRetry() => SaveFailed;

    public Func<string, string> Labels => Text;

    [RelayCommand(CanExecute = nameof(CanReset))]
    private void ResetDailySettings()
    {
        _preferences.DailySettings = Defaults;
        if (IsSshDesktop) OpenTerminalOnSshLogin = true;
    }

    [RelayCommand(CanExecute = nameof(CanRetry))]
    private void RetrySave()
    {
        if (!SaveFailed) return;
        if (_preferences.SaveFailed) _preferences.Save();
        if (_sshPreferences?.SaveFailed == true) _sshPreferences.Save();
        _retried = !SaveFailed;
        OnPropertyChanged(nameof(SaveStatus));
    }

    public void RefreshLanguage() => OnPropertyChanged(string.Empty);
    public void Dispose()
    {
        _preferences.PropertyChanged -= OnPreferencesChanged;
        if (_sshPreferences is not null) _sshPreferences.PropertyChanged -= OnPreferencesChanged;
    }

    private string Text(string key) => _localize(key, key);
    private void OnPreferencesChanged(object? sender, PropertyChangedEventArgs e)
    {
        _retried = false;
        ResetDailySettingsCommand.NotifyCanExecuteChanged();
        RetrySaveCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(string.Empty);
    }
}
