using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;

namespace RelaxKonOS.Client.Apps.Settings.ViewModels;

/// <summary>One deliberately small, one-permission approval prompt bound to an application window.</summary>
public sealed partial class AppPermissionRequestDialogViewModel : ObservableObject, IDisposable
{
    private readonly ApplicationInfo _app;
    private bool _finished;
    private readonly AppPermissionDefinition _permission;
    private readonly LocalizationService _localization;
    private readonly Action<AppPermissionStatus?> _complete;

    public AppPermissionRequestDialogViewModel(
        ApplicationInfo app,
        AppPermissionDefinition permission,
        LocalizationService localization,
        Action<AppPermissionStatus?> complete)
    {
        _app = app;
        _permission = permission;
        _localization = localization;
        _complete = complete;
        RefreshLocalizedText();
        _localization.LanguageChanged += OnLanguageChanged;
    }

    public string AppId => _app.Id.Value;
    [ObservableProperty] private string _appName = string.Empty;
    [ObservableProperty] private string _prompt = string.Empty;
    [ObservableProperty] private string _permissionName = string.Empty;
    [ObservableProperty] private string _permissionDescription = string.Empty;
    [ObservableProperty] private string _deferredHint = string.Empty;
    [ObservableProperty] private string _allowText = string.Empty;
    [ObservableProperty] private string _denyText = string.Empty;
    [ObservableProperty] private string _laterText = string.Empty;

    [RelayCommand] private void Allow() => Complete(AppPermissionStatus.Granted);
    [RelayCommand] private void Deny() => Complete(AppPermissionStatus.Denied);
    [RelayCommand] private void Later() => Complete(null);

    private void Complete(AppPermissionStatus? decision)
    {
        if (_finished) return;
        Dispose();
        _complete(decision);
    }

    public void Dispose()
    {
        _finished = true;
        _localization.LanguageChanged -= OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => RefreshLocalizedText();

    private void RefreshLocalizedText()
    {
        AppName = _localization.Get($"application.{AppId}.display_name",
            _app.GetLocalizedMetadata(_localization.CurrentLanguage).DisplayName);
        Prompt = LocalizedText.Get("permission.request.prompt", "Allow this access?");
        PermissionName = PermissionText.DisplayName(_permission);
        PermissionDescription = PermissionText.Description(_permission);
        DeferredHint = LocalizedText.Get("permission.request.later_hint", "Later keeps the current setting. You can change it in Settings.");
        AllowText = LocalizedText.Get("permission.request.allow", "Allow");
        DenyText = LocalizedText.Get("permission.request.deny", "Deny");
        LaterText = LocalizedText.Get("permission.request.later", "Later");
    }
}
