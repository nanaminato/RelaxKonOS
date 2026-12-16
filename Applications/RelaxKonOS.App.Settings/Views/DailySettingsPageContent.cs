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
    public bool WriteBlocked => _preferences.WriteBlocked || _sshPreferences?.WriteBlocked == true;
    public string SaveStatus => WriteBlocked
        ? _localize("settings.device.write_blocked", "Device preferences changed or could not be read. Saving is blocked.")
        : SaveFailed
        ? _localize("settings.device.save_failed", "Settings applied but not saved on this device.")
        : _retried ? _localize("settings.device.saved", "Saved on this device") : "";

    private DailySettingsOptions Defaults => new(true, false, IsSshDesktop ? RestoreTerminals : true, false);
    public Func<PreferenceResetIntent, Task<bool>>? ConfirmResetAsync { get; set; }
    private bool _disposed;
    private bool CanReset() => !_disposed && !WriteBlocked && !SaveFailed && (_preferences.DailySettings != Defaults || !OpenTerminalOnSshLogin);
    private bool CanRetry() => SaveFailed;

    public Func<string, string> Labels => Text;

    [RelayCommand(CanExecute = nameof(CanReset))]
    private async Task ResetDailySettingsAsync()
    {
        if (!CanReset() || ConfirmResetAsync is not { } confirm) return;
        var revision = _preferences.Revision;
        var sshRevision = _sshPreferences?.Revision;
        var before = _preferences.DailySettings;
        var defaults = Defaults;
        string State(bool value) => Text(value ? "settings.device.enabled" : "settings.device.disabled");
        var changes = new List<PreferenceResetChange>();
        void Compare(string key, bool value, bool target)
        {
            if (value != target) changes.Add(new(key, State(value), State(target)));
        }
        Compare("settings.device.notifications", before.NotificationsEnabled, defaults.NotificationsEnabled);
        Compare("settings.device.dnd", before.DoNotDisturb, defaults.DoNotDisturb);
        Compare("settings.device.restore", before.RestoreTerminals, defaults.RestoreTerminals);
        Compare("settings.device.connection_bar", before.KeepConnectionBarVisible, defaults.KeepConnectionBarVisible);
        if (changes.Count > 0)
        {
            if (!await confirm(new(PreferenceResetGroup.Daily, revision, changes)) ||
                !CanReset() || _preferences.Revision != revision) return;
            _preferences.DailySettings = defaults;
        }
        if (sshRevision is { } original && _sshPreferences?.Revision == original && !OpenTerminalOnSshLogin && CanReset())
        {
            var ssh = new PreferenceResetIntent(PreferenceResetGroup.SshStartup, original,
                [new("settings.device.ssh_terminal", State(false), State(true))]);
            if (await confirm(ssh) && CanReset() && _sshPreferences.Revision == original)
                OpenTerminalOnSshLogin = true;
        }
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
        _disposed = true;
        ConfirmResetAsync = null;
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
