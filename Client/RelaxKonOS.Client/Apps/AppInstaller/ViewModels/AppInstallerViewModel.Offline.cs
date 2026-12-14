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

    [ObservableProperty] private string? _offlineSearch;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(NoOfflineMatches))]
    private IReadOnlyList<OfflineAppListing> _visibleOfflineApps = [];
    public bool NoOfflineMatches => OfflineApps.Count > 0 && VisibleOfflineApps.Count == 0;

    partial void OnOfflineAppsChanged(IReadOnlyList<OfflineAppListing> value) => FilterOffline();
    partial void OnOfflineSearchChanged(string? value) => FilterOffline();

    private string? _offlineSelectionBeforeEmpty;

    private void FilterOffline()
    {
        var id = SelectedOfflineApp?.Id ?? _offlineSelectionBeforeEmpty;
        var terms = SearchTerms(OfflineSearch);
        VisibleOfflineApps = terms.Length == 0 ? OfflineApps
            : OfflineApps.Where(row => MatchesApp(row.Id, row.DisplayName, terms)).ToArray();
        SelectedOfflineApp = VisibleOfflineApps.FirstOrDefault(row => row.Id == id) ?? VisibleOfflineApps.FirstOrDefault();
        _offlineSelectionBeforeEmpty = VisibleOfflineApps.Count == 0 && id != null && OfflineApps.Any(row => row.Id == id)
            ? id : null;
    }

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
            var catalog = await _installer.BrowseOfflineAsync(path, _storeLifetime.Token);
            if (_offlineCatalog?.Path != catalog.Path)
            {
                _offlineSelectionBeforeEmpty = null;
                OfflineSearch = null;
            }
            _offlineCatalog = catalog;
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
        OfflineSearch = null;
        Status = default;
        RefreshOfflineRows();
    }

    private void RefreshOfflineRows()
    {
        OfflineApps = _offlineCatalog is { } catalog
            ? _installer.OfflineReleases(catalog).Select(row => new OfflineAppListing(row)).ToArray()
            : [];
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
    public string Id => Release.AppId;
    public string DisplayName => Release.Release?.DisplayName ?? Release.AppId;
    public string AvailableVersion => Release.Release?.Version ?? "";
    public string InstalledText => Release.Installed is { } installed ? LocalizedText.Format("app_installer.current_version", installed.Version)
        : LocalizedText.Get("app_installer.not_installed");
    public string Availability => Release.Problem is { } problem ? LocalizedText.Get(problem)
        : LocalizedText.Get(Release.Installed is null ? "app_installer.offline.available" : "app_installer.offline.update_available");
}
