using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services.Installation;
using RelaxKonOS.ManagedRuntimes;

namespace RelaxKonOS.Client.Apps.AppInstaller.ViewModels;

public sealed partial class AppInstallerViewModel
{
    private OfflineAppCatalog? _offlineCatalog;
    public Func<Task<string?>>? RequestOfflineBundleAsync { get; set; }
    public bool HasOfflineCatalog => _offlineCatalog is not null;
    public bool ShowOfflineCatalog => HasOfflineCatalog && !HasPackage;
    public string OfflineFileName => Path.GetFileName(_offlineCatalog?.Path) ?? "";
    public string OfflineAction => LocalizedText.Get(SelectedOfflineApp?.Release.Installed is null
        ? "app_installer.offline.review_install" : "app_installer.offline.review_update");

    [ObservableProperty] private IReadOnlyList<OfflineAppListing> _offlineApps = [];
    [ObservableProperty] private OfflineAppListing? _selectedOfflineApp;

    private bool CanChooseOffline() => AllowPackageSelection && !HasPackage && !IsBusy && !_disposed;
    private bool CanReviewOffline() => CanChooseOffline() && HasOfflineCatalog && SelectedOfflineApp?.Release.Problem is null
        && SelectedOfflineApp?.Release.Release is not null;
    private bool CanCloseOffline() => CanChooseOffline() && HasOfflineCatalog;

    [RelayCommand(CanExecute = nameof(CanChooseOffline))]
    private async Task ChooseOfflineAsync()
    {
        if (RequestOfflineBundleAsync is null) return;
        IsBusy = true;
        try
        {
            if (await RequestOfflineBundleAsync() is not { } path) return;
            _offlineCatalog = await _installer.BrowseOfflineAsync(path, _storeLifetime.Token);
            Status = default;
            RefreshOfflineRows();
        }
        catch (Exception error) when (IsOfflineFailure(error)) { Status = OfflineFailure(error); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanReviewOffline))]
    private async Task ReviewOfflineAsync()
    {
        if (_offlineCatalog is not { } catalog || SelectedOfflineApp is not { } selected) return;
        IsBusy = true;
        try
        {
            _pending.Enqueue(await _installer.StageOfflineAsync(catalog, selected.Release, _storeLifetime.Token));
            ShowNext();
        }
        catch (Exception error) when (IsOfflineFailure(error))
        {
            Status = OfflineFailure(error);
            RefreshOfflineRows();
        }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanCloseOffline))]
    private void CloseOffline()
    {
        _offlineCatalog = null;
        Status = default;
        RefreshOfflineRows();
    }

    private void RefreshOfflineRows()
    {
        var selected = SelectedOfflineApp?.Release.AppId;
        OfflineApps = _offlineCatalog is { } catalog
            ? _installer.OfflineReleases(catalog).Select(row => new OfflineAppListing(row)).ToArray()
            : [];
        SelectedOfflineApp = OfflineApps.FirstOrDefault(row => row.Release.AppId == selected) ?? OfflineApps.FirstOrDefault();
        OnPropertyChanged(nameof(HasOfflineCatalog));
        OnPropertyChanged(nameof(OfflineFileName));
        OnPropertyChanged(nameof(ShowOfficialStore));
        NotifyOfficialActions();
    }

    partial void OnSelectedOfflineAppChanged(OfflineAppListing? value) => NotifyOfflineActions();

    private void NotifyOfflineActions()
    {
        OnPropertyChanged(nameof(ShowOfflineCatalog));
        OnPropertyChanged(nameof(OfflineAction));
        ChooseOfflineCommand.NotifyCanExecuteChanged();
        ReviewOfflineCommand.NotifyCanExecuteChanged();
        CloseOfflineCommand.NotifyCanExecuteChanged();
    }

    private static bool IsOfflineFailure(Exception error) =>
        error is RuntimePolicyException || AppPackageInstallerService.IsStoreFailure(error);

    private static LocalizedStatus OfflineFailure(Exception error) => error.Message switch
    {
        "app_installer.offline.dependencies" or "app_installer.offline.platform" => LocalizedText.Ref(error.Message),
        "component.catalog_source_unknown" or "component.catalog_source_disabled" => LocalizedText.Ref("app_installer.offline.source_required"),
        _ => LocalizedText.Ref("app_installer.offline.failed", error.Message),
    };
}

public sealed class OfflineAppListing
{
    internal OfflineAppListing(OfflineAppRelease release) => Release = release;
    internal OfflineAppRelease Release { get; }
    public string DisplayName => Release.Release?.DisplayName ?? Release.AppId;
    public string AvailableVersion => Release.Release?.Version ?? "";
    public string InstalledText => Release.Installed is { } installed ? LocalizedText.Format("app_installer.current_version", installed.Version)
        : LocalizedText.Get("app_installer.not_installed");
    public string Availability => Release.Problem is { } problem ? LocalizedText.Get(problem)
        : LocalizedText.Get(Release.Installed is null ? "app_installer.offline.available" : "app_installer.offline.update_available");
}
