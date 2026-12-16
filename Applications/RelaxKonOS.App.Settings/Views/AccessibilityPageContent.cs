using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.App.Settings.Views;

public sealed partial class AccessibilityPageContent : ObservableObject, ISettingsDevicePageContent
{
    private readonly IAccessibilityPreferences _preferences;
    private readonly Func<string, string, string> _localize;

    public AccessibilityPageContent(IAccessibilityPreferences preferences, Func<string, string, string> localize)
    {
        _preferences = preferences;
        _localize = localize;
        _preferences.PropertyChanged += OnPreferencesChanged;
    }

    public IReadOnlyList<int> ScaleChoices => _preferences.ScaleChoices;
    public int InterfaceScale
    {
        get => _preferences.Accessibility.InterfaceScale;
        set => _preferences.Accessibility = _preferences.Accessibility with { InterfaceScale = value };
    }

    public bool ReducedMotion
    {
        get => _preferences.Accessibility.ReducedMotion;
        set => _preferences.Accessibility = _preferences.Accessibility with { ReducedMotion = value };
    }

    public bool HighContrast
    {
        get => _preferences.Accessibility.HighContrast;
        set => _preferences.Accessibility = _preferences.Accessibility with { HighContrast = value };
    }

    private static readonly AccessibilityOptions Defaults = new(100, false, false);
    private bool _retried;
    public Func<PreferenceResetIntent, Task<bool>>? ConfirmResetAsync { get; set; }
    private bool _disposed;
    private bool CanReset() => !_disposed && !WriteBlocked && !SaveFailed && _preferences.Accessibility != Defaults;
    private bool CanRetry() => SaveFailed;
    public bool SaveFailed => _preferences.SaveFailed;
    public bool WriteBlocked => _preferences.WriteBlocked;
    public string SaveStatus => WriteBlocked
        ? _localize("settings.device.write_blocked", "Device preferences changed or could not be read. Saving is blocked.")
        : SaveFailed
        ? _localize("settings.device.save_failed", "Settings applied but not saved on this device.")
        : _retried ? _localize("settings.device.saved", "Saved on this device") : "";

    public Func<string, string> Labels => Text;

    [RelayCommand(CanExecute = nameof(CanReset))]
    private async Task ResetAccessibilityAsync()
    {
        if (!CanReset() || ConfirmResetAsync is not { } confirm) return;
        var revision = _preferences.Revision;
        var before = _preferences.Accessibility;
        var changes = new List<PreferenceResetChange>();
        if (before.InterfaceScale != Defaults.InterfaceScale)
            changes.Add(new("settings.device.scale", $"{before.InterfaceScale}%", $"{Defaults.InterfaceScale}%"));
        if (before.ReducedMotion)
            changes.Add(new("settings.device.motion", Text("settings.device.enabled"), Text("settings.device.disabled")));
        if (before.HighContrast)
            changes.Add(new("settings.device.contrast", Text("settings.device.enabled"), Text("settings.device.disabled")));
        if (await confirm(new(PreferenceResetGroup.Accessibility, revision, changes)) &&
            CanReset() && _preferences.Revision == revision)
            _preferences.Accessibility = Defaults;
    }

    [RelayCommand(CanExecute = nameof(CanRetry))]
    private void RetrySave()
    {
        if (!SaveFailed) return;
        _preferences.Save();
        _retried = !SaveFailed;
        OnPropertyChanged(nameof(SaveStatus));
    }

    public void RefreshLanguage() => OnPropertyChanged(string.Empty);
    public void Dispose()
    {
        _disposed = true;
        ConfirmResetAsync = null;
        _preferences.PropertyChanged -= OnPreferencesChanged;
    }

    private string Text(string key) => _localize(key, key);
    private void OnPreferencesChanged(object? sender, PropertyChangedEventArgs e)
    {
        _retried = false;
        ResetAccessibilityCommand.NotifyCanExecuteChanged();
        RetrySaveCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(string.Empty);
    }
}
