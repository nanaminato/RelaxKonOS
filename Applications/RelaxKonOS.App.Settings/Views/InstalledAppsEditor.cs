using System.Windows.Input;
using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Settings.Contracts;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.App.Settings.Views;

/// <summary>Installed applications and the detail view for one selected application.</summary>
internal sealed partial class InstalledAppsEditor : ObservableObject, ISettingsInstalledAppsEditor
{
    private readonly ISettingsInstalledAppsSource _source;
    private readonly ISystemLanguage _language;
    private readonly Func<string, string, string> _localize;
    private bool _disposed;
    private BrowserSettingsDto? _browserSettings;

    public InstalledAppsEditor(ISettingsInstalledAppsSource source, ISystemLanguage language, Func<string, string, string> localize)
    {
        _source = source;
        _language = language;
        _localize = localize;
        _source.RegistryChanged += OnRegistryChanged;
        _language.LanguageChanged += OnLanguageChanged;
        RefreshApplications();
    }

    private string T(string key, string fallback) => _localize(key, fallback);

    public Func<string, string> Labels => key => T(key, key);
    IReadOnlyList<ISettingsAppEntry> IAppsPage.RegisteredApps => RegisteredApps;
    object? IAppsPage.ActionStatus => ActionStatus;
    ICommand IAppsPage.ClearSelectedAppDataCommand => ClearSelectedAppDataCommand;
    ICommand IAppsPage.EditSelectedPermissionsCommand => EditSelectedPermissionsCommand;
    ICommand IAppsPage.OpenSelectedAppCommand => OpenSelectedAppCommand;
    ICommand IAppsPage.ShowAppDetailsCommand => ShowAppDetailsCommand;
    ICommand IAppsPage.UninstallSelectedAppCommand => UninstallSelectedAppCommand;

    public ObservableCollection<SettingsAppEntry> RegisteredApps { get; } = new();

    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasFilter))]
    private string _appFilter = "";
    public bool HasFilter => !string.IsNullOrEmpty(AppFilter);
    public IReadOnlyList<ISettingsAppEntry> VisibleApps { get; private set; } = [];
    public bool HasVisibleApps => VisibleApps.Count > 0;
    partial void OnAppFilterChanged(string value) => FilterApps();

    private void FilterApps()
    {
        var query = SettingsSearchText.Fold(AppFilter ?? "").Trim();
        VisibleApps = string.IsNullOrEmpty(query) ? RegisteredApps :
            RegisteredApps.Where(entry => SettingsSearchText.Fold(entry.DisplayName).Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || SettingsSearchText.Fold(entry.Id.Value).Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        OnPropertyChanged(nameof(VisibleApps));
        OnPropertyChanged(nameof(HasVisibleApps));
    }

    /// <summary>Provided by Settings to open the selected application's permission page.</summary>
    public Func<ApplicationInfo, Task>? RequestPermissionEditorAsync { get; set; }
    public Action<string>? RequestDetailsNavigation { get; set; }
    public Action? RequestApplicationsNavigation { get; set; }
    /// <summary>Provided by Settings so an uninstall always has an explicit confirmation step.</summary>
    public Func<ApplicationInfo, Task<bool>>? RequestUninstallConfirmationAsync { get; set; }
    /// <summary>Provided by Settings to choose and clear one application's data categories.</summary>
    public Func<ApplicationInfo, Func<bool>, Task<SettingsAppDataClearResult?>>? RequestClearDataAsync { get; set; }

    [ObservableProperty] private AppsSubpage _subpage = AppsSubpage.InstalledApps;
    [ObservableProperty] private ApplicationInfo? _selectedApp;
    private StatusMessage? _actionStatus;
    public string ActionStatus => _actionStatus?.Resolve(_localize) ?? "";
    private void SetActionStatus(StatusMessage? status)
    {
        _actionStatus = status;
        OnPropertyChanged(nameof(ActionStatus));
        OnPropertyChanged(nameof(HasActionStatus));
    }
    [ObservableProperty] private bool _isUninstalling;
    [ObservableProperty] private bool _isClearingData;
    private long _browserGeneration;
    private long _selectionRevision;
    private bool _browserBusy;
    public bool CanEditBrowserTarget => !_browserBusy && _browserSettings is not null && IsBrowserSettingsVisible;
    [ObservableProperty] private bool _browserRetryVisible;
    ICommand IAppsPage.RetryBrowserCommand => RetryBrowserCommand;
    private StatusMessage? _browserSettingsStatus;
    public string BrowserSettingsStatus => _browserSettingsStatus?.Resolve(_localize) ?? "";
    private void SetBrowserStatus(StatusMessage? status)
    {
        _browserSettingsStatus = status;
        OnPropertyChanged(nameof(BrowserSettingsStatus));
        OnPropertyChanged(nameof(HasBrowserSettingsStatus));
    }
    [ObservableProperty] private BrowserLinkOpenTarget _browserLinkOpenTarget = BrowserLinkOpenTarget.BuiltInBrowser;

    public bool IsInstalledApps => Subpage == AppsSubpage.InstalledApps;
    public bool IsAppDetails => Subpage == AppsSubpage.AppDetails;
    public bool HasSelectedAppPermissions => SelectedApp?.Permissions.Count > 0;
    [ObservableProperty] private IImage? _selectedAppIconImage;
    public bool HasSelectedAppIconImage => SelectedAppIconImage is not null;
    public bool HasActionStatus => !string.IsNullOrWhiteSpace(ActionStatus);
    public bool CanUninstallSelectedApp => !IsUninstalling && SelectedApp is not null
        && _source.CanUninstall(SelectedApp.Id);
    public bool IsBrowserSettingsVisible => SelectedApp?.Id.Value == "relaxkonos.browser";
    public bool OpenBrowserLinksInBuiltInBrowser
    {
        get => BrowserLinkOpenTarget == BrowserLinkOpenTarget.BuiltInBrowser;
        set { if (value) ChooseBrowserTarget(BrowserLinkOpenTarget.BuiltInBrowser); }
    }
    public bool OpenBrowserLinksOnHost
    {
        get => BrowserLinkOpenTarget == BrowserLinkOpenTarget.HostBrowser;
        set { if (value) ChooseBrowserTarget(BrowserLinkOpenTarget.HostBrowser); }
    }
    public bool HasBrowserSettingsStatus => !string.IsNullOrWhiteSpace(BrowserSettingsStatus);
    public string SelectedAppPermissionSummary => SelectedApp is null || SelectedApp.Permissions.Count == 0
        ? T("settings.apps.no_permissions", "No permissions requested.")
        : string.Format(CultureInfo.CurrentCulture,
            T("settings.apps.permissions_requested", "Requested permissions: {0}"),
            SelectedApp.Permissions.Count);
    public string UninstallAvailabilityText => SelectedApp is { } app && !_source.CanUninstall(app.Id)
        ? T("settings.apps.built_in", "Uninstall unavailable here.") : "";

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _source.RegistryChanged -= OnRegistryChanged;
        _language.LanguageChanged -= OnLanguageChanged;
        SelectedAppIconImage = null;
        foreach (var entry in RegisteredApps) entry.Dispose();
        RegisteredApps.Clear();
    }

    private void OnRegistryChanged(object? sender, EventArgs eventArgs) => Dispatcher.UIThread.Post(RefreshApplications);
    private void OnLanguageChanged(object? sender, SystemLanguageChangedEventArgs eventArgs)
    {
        OnPropertyChanged(string.Empty);
        OnPropertyChanged(nameof(Labels));
        Dispatcher.UIThread.Post(RefreshApplications);
    }

    private void RefreshApplications()
    {
        if (_disposed) return;
        var previous = RegisteredApps.ToArray();
        var apps = _source.Registered.Select(Localize).Select(app => new SettingsAppEntry(app)).ToArray();
        Replace(RegisteredApps, apps);
        FilterApps();
        if (SelectedApp is not null)
            SelectedApp = apps.FirstOrDefault(app => app.Id == SelectedApp.Id)?.App;
        foreach (var entry in previous) entry.Dispose();
    }

    [RelayCommand]
    private void ShowAppDetails(ApplicationInfo app)
    {
        RequestDetailsNavigation?.Invoke(app.Id.Value);
    }
    public void SelectList() => Subpage = AppsSubpage.InstalledApps;

    public bool SelectApplication(string appId)
    {
        var app = RegisteredApps.FirstOrDefault(entry => entry.Id.Value.Equals(appId, StringComparison.OrdinalIgnoreCase))?.App;
        if (app is null) return false;
        var changedApplication = SelectedApp?.Id != app.Id;
        SelectedApp = app;
        SetActionStatus(null);
        Subpage = AppsSubpage.AppDetails;
        if (IsBrowserSettingsVisible && (changedApplication || !_browserBusy && !BrowserRetryVisible))
            _ = UpdateBrowserAsync(null);
        return true;
    }

    [RelayCommand(CanExecute = nameof(CanOpenSelectedApp))]
    private void OpenSelectedApp()
    {
        if (SelectedApp is null) return;
        SetActionStatus(_source.Launch(SelectedApp.Id)
            ? Ref("settings.apps.opened", "Opened {0}.", SelectedApp.DisplayName)
            : Ref("settings.apps.not_launchable", "This application is no longer available to launch."));
    }

    [RelayCommand]
    public async Task EditSelectedPermissionsAsync()
    {
        if (SelectedApp is not null && RequestPermissionEditorAsync is not null)
            await RequestPermissionEditorAsync(SelectedApp);
        RefreshApplications();
    }

    /// <summary>Used only by the host activation route after it has selected this page.</summary>
    public async Task OpenPermissionsAsync(string appId)
    {
        var app = RegisteredApps.FirstOrDefault(candidate =>
            candidate.Id.Value.Equals(appId, StringComparison.OrdinalIgnoreCase));
        if (app is null) return;
        RequestDetailsNavigation?.Invoke(app.Id.Value);
        await EditSelectedPermissionsAsync();
    }

    [RelayCommand(CanExecute = nameof(CanUninstallSelectedApp))]
    private async Task UninstallSelectedAppAsync()
    {
        if (SelectedApp is not { } selected || !CanUninstallSelectedApp || RequestUninstallConfirmationAsync is not { } confirm) return;

        IsUninstalling = true;
        try
        {
            if (!await confirm(selected) || SelectedApp?.Id != selected.Id || _disposed) return;
            var displayName = selected.DisplayName;
            if (await _source.UninstallAsync(selected.Id))
            {
                SelectedApp = null;
                Subpage = AppsSubpage.InstalledApps;
                RequestApplicationsNavigation?.Invoke();
                SetActionStatus(Ref("settings.apps.uninstalled", "Uninstalled {0}.", displayName));
            }
            else
                SetActionStatus(Ref("settings.apps.already_uninstalled", "This application has already been uninstalled or does not support uninstallation."));
        }
        catch (Exception exception)
        {
            SetActionStatus(Ref("settings.apps.uninstall_failed", "Uninstall failed: {0}", exception.Message));
        }
        finally { IsUninstalling = false; }
    }

    private bool CanOpenSelectedApp() => SelectedApp is not null;

    [RelayCommand]
    private async Task ClearSelectedAppDataAsync()
    {
        if (SelectedApp is null || IsClearingData || RequestClearDataAsync is null)
            return;

        var selected = SelectedApp;
        var revision = _selectionRevision;
        bool Current() => !_disposed && revision == _selectionRevision && IsAppDetails && SelectedApp?.Id == selected.Id;
        IsClearingData = true;
        try
        {
            var result = await RequestClearDataAsync(selected, Current);
            if (result is null || !Current())
                return;
            SetActionStatus(result.ServerDataCleared && result.PermissionDecisionsCleared
                ? Ref("settings.apps.clear_data.complete_all", "Local data, server data and permission decisions cleared.")
                : result.ServerDataCleared
                ? Ref("settings.apps.clear_data.complete_server", "Local and server data cleared.")
                : result.PermissionDecisionsCleared
                    ? Ref("settings.apps.clear_data.complete_permissions", "Application data and selected permission decisions were cleared.")
                    : Ref("settings.apps.clear_data.complete_local", "Local application data was cleared."));
        }
        catch (Exception exception)
        {
            if (Current()) SetActionStatus(Ref("settings.apps.clear_data.failed", "Could not clear application data: {0}", exception.Message));
        }
        finally { IsClearingData = false; }
    }

    private void ChooseBrowserTarget(BrowserLinkOpenTarget target)
    {
        if (!CanEditBrowserTarget || target == BrowserLinkOpenTarget) return;
        BrowserLinkOpenTarget = target;
        if (_browserSettings?.LinkOpenTarget == target)
        {
            BrowserRetryVisible = false;
            SetBrowserStatus(null);
            return;
        }
        _ = UpdateBrowserAsync(target);
    }

    [RelayCommand]
    private Task RetryBrowserAsync() => BrowserRetryVisible
        ? UpdateBrowserAsync(_browserSettings is null ? null : BrowserLinkOpenTarget)
        : Task.CompletedTask;

    private async Task UpdateBrowserAsync(BrowserLinkOpenTarget? target)
    {
        if (_disposed || !IsBrowserSettingsVisible || _browserBusy) return;
        var generation = ++_browserGeneration;
        bool Current() => !_disposed && generation == _browserGeneration && IsBrowserSettingsVisible;
        _browserBusy = true;
        BrowserRetryVisible = false;
        OnPropertyChanged(nameof(CanEditBrowserTarget));
        SetBrowserStatus(null);
        try
        {
            // Only the target belongs to this page. Preserve changes to the home page made in Browser.
            var settings = await _source.GetBrowserSettingsAsync();
            if (!Current()) return;
            if (target is { } choice)
            {
                settings = await _source.SaveBrowserSettingsAsync(settings with { LinkOpenTarget = choice });
                if (!Current()) return;
                SetBrowserStatus(Ref("settings.apps.browser.link_open_target_saved", "Link opening preference saved."));
            }
            _browserSettings = settings;
            BrowserLinkOpenTarget = settings.LinkOpenTarget;
        }
        catch (Exception exception)
        {
            if (!Current()) return;
            BrowserRetryVisible = true;
            SetBrowserStatus(target is null
                ? Ref("settings.apps.browser.link_open_target_load_failed", "Could not load the link opening preference: {0}", exception.Message)
                : Ref("settings.apps.browser.link_open_target_save_failed", "Could not save the link opening preference: {0}", exception.Message));
        }
        finally
        {
            if (Current())
            {
                _browserBusy = false;
                OnPropertyChanged(nameof(CanEditBrowserTarget));
            }
        }
    }

    partial void OnSubpageChanged(AppsSubpage value)
    {
        OnPropertyChanged(nameof(IsInstalledApps));
        OnPropertyChanged(nameof(IsAppDetails));
    }

    partial void OnSelectedAppChanged(ApplicationInfo? oldValue, ApplicationInfo? newValue)
    {
        if (oldValue?.Id != newValue?.Id)
        {
            _selectionRevision++;
            _browserGeneration++;
            _browserBusy = false;
            _browserSettings = null;
            BrowserRetryVisible = false;
            SetBrowserStatus(null);
            OnPropertyChanged(nameof(CanEditBrowserTarget));
        }
        SelectedAppIconImage = _disposed ? null : AppIconImageLoader.Load(newValue?.IconPath);
        OnPropertyChanged(nameof(HasSelectedAppPermissions));
        OnPropertyChanged(nameof(CanUninstallSelectedApp));
        OnPropertyChanged(nameof(SelectedAppPermissionSummary));
        OnPropertyChanged(nameof(UninstallAvailabilityText));
        OnPropertyChanged(nameof(IsBrowserSettingsVisible));
        OpenSelectedAppCommand.NotifyCanExecuteChanged();
        UninstallSelectedAppCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsUninstallingChanged(bool value)
    {
        OnPropertyChanged(nameof(CanUninstallSelectedApp));
        OnPropertyChanged(nameof(UninstallAvailabilityText));
        UninstallSelectedAppCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsClearingDataChanged(bool value) => OnPropertyChanged(nameof(CanUninstallSelectedApp));

    partial void OnSelectedAppIconImageChanged(IImage? value) => OnPropertyChanged(nameof(HasSelectedAppIconImage));
    partial void OnSelectedAppIconImageChanged(IImage? oldValue, IImage? newValue) => (oldValue as IDisposable)?.Dispose();
    partial void OnBrowserLinkOpenTargetChanged(BrowserLinkOpenTarget value)
    {
        OnPropertyChanged(nameof(OpenBrowserLinksInBuiltInBrowser));
        OnPropertyChanged(nameof(OpenBrowserLinksOnHost));
    }

    private ApplicationInfo Localize(ApplicationInfo app)
    {
        var metadata = app.GetLocalizedMetadata(_language.CurrentLanguage);
        return app with
        {
            DisplayName = T($"application.{app.Id.Value}.display_name", metadata.DisplayName),
            Description = metadata.Description is null
                ? null
                : T($"application.{app.Id.Value}.description", metadata.Description),
        };
    }

    private static StatusMessage Ref(string key, string fallback, params object?[] arguments) => new(key, fallback, arguments);

    private sealed record StatusMessage(string Key, string Fallback, object?[] Arguments)
    {
        public string Resolve(Func<string, string, string> localize)
        {
            var text = localize(Key, Fallback);
            return Arguments.Length == 0 ? text : string.Format(CultureInfo.CurrentCulture, text, Arguments);
        }
    }

    private static void Replace<T>(ObservableCollection<T> destination, IEnumerable<T> source)
    {
        destination.Clear();
        foreach (var item in source) destination.Add(item);
    }
}

internal enum AppsSubpage
{
    InstalledApps,
    AppDetails,
}

/// <summary>Presentation data for an installed app; image loading matches desktop and start-menu entries.</summary>
internal sealed class SettingsAppEntry : IDisposable, ISettingsAppEntry
{
    private bool _disposed;
    public SettingsAppEntry(ApplicationInfo app)
    {
        App = app;
        IconImage = AppIconImageLoader.Load(app.IconPath);
    }

    public ApplicationInfo App { get; }
    public AppId Id => App.Id;
    public string DisplayName => App.DisplayName;
    public string? IconGlyph => App.IconGlyph;
    public string? Description => App.Description;
    public string Version => App.Version;
    public IImage? IconImage { get; }
    public bool HasIconImage => IconImage is not null;
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        (IconImage as IDisposable)?.Dispose();
    }
}
