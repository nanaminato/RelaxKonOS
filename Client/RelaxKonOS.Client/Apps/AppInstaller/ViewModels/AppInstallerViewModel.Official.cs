using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services.Developer;
using RelaxKonOS.Client.Services.Installation;

namespace RelaxKonOS.Client.Apps.AppInstaller.ViewModels;

public sealed partial class AppInstallerViewModel
{
    private readonly CancellationTokenSource _storeLifetime = new();
    private IReadOnlyList<OfficialDesktopRelease> _officialReleases = [];
    private IReadOnlyDictionary<string, string> _profileMinimumVersions = new Dictionary<string, string>();
    private bool _disposed;

    public Func<DeveloperAppInfo, Task<bool>>? ConfirmUninstallAsync { get; set; }
    internal BundledApplicationProvisioner? ProfileChoices { get; init; }
    public bool ShowOfficialStore => AllowPackageSelection && !HasPackage && !HasOfflineCatalog;
    internal bool CanCloseWindow => !IsBusy || RefreshOfficialCommand.IsRunning || DownloadOfficialCommand.IsRunning;
    public bool ShowPackageSecurityWarning => CurrentPackage is { } package
        && !OfficialDesktopPackages.IsExternalOfficialId(package.Manifest.Id);
    public string OfficialActionLabel => LocalizedText.Get(SelectedOfficialApp?.Installed is null
        ? "app_installer.store.download"
        : SelectedOfficialApp.Installed.Version == SelectedOfficialApp.Release?.Version
            ? "app_installer.action.repair" : "app_installer.store.download_update");

    [ObservableProperty] private IReadOnlyList<OfficialAppListing> _officialApps = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanShowUninstall))]
    private OfficialAppListing? _selectedOfficialApp;
    public bool CanShowUninstall => SelectedOfficialApp?.Installed is not null && ConfirmUninstallAsync is not null;
    [ObservableProperty] private LocalizedStatus _storeStatus = LocalizedText.Ref("app_installer.store.loading");

    [ObservableProperty] private string? _officialSearch;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(NoOfficialMatches))]
    private IReadOnlyList<OfficialAppListing> _visibleOfficialApps = [];
    public bool NoOfficialMatches => OfficialApps.Count > 0 && VisibleOfficialApps.Count == 0;

    partial void OnOfficialAppsChanged(IReadOnlyList<OfficialAppListing> value) => FilterOfficial();
    partial void OnOfficialSearchChanged(string? value) => FilterOfficial();

    private string? _officialSelectionBeforeEmpty;

    private void FilterOfficial()
    {
        var id = SelectedOfficialApp?.Id ?? _officialSelectionBeforeEmpty;
        var terms = SearchTerms(OfficialSearch);
        VisibleOfficialApps = terms.Length == 0 ? OfficialApps
            : OfficialApps.Where(row => MatchesApp(row.Id, row.DisplayName, terms)).ToArray();
        SelectedOfficialApp = VisibleOfficialApps.FirstOrDefault(row => row.Id == id) ?? VisibleOfficialApps.FirstOrDefault();
        _officialSelectionBeforeEmpty = VisibleOfficialApps.Count == 0 && id != null && OfficialApps.Any(row => row.Id == id)
            ? id : null;
    }

    private static string[] SearchTerms(string? query) =>
        query?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) ?? [];

    private static bool MatchesApp(string id, string name, string[] terms) =>
        terms.All(term => id.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            name.Contains(term, StringComparison.CurrentCultureIgnoreCase));

    private bool CanRefreshOfficial() => ShowOfficialStore && !IsBusy && !_disposed;
    private bool CanDownloadOfficial() => CanRefreshOfficial() && SelectedOfficialApp is { } row
        && !row.ProfileReleaseUnavailable
        && row.Release is { } release && AppPackageInstallerService.CanInstallRelease(release, row.Installed);
    private bool CanUninstallOfficial() => CanRefreshOfficial() && SelectedOfficialApp?.Installed is not null
        && ConfirmUninstallAsync is not null;

    [RelayCommand(CanExecute = nameof(CanRefreshOfficial))]
    private async Task RefreshOfficialAsync()
    {
        await LoadOfficialAsync(includeOnline: true);
        await RecoverArchivesAsync();
    }

    private async Task LoadOfficialAsync(bool includeOnline)
    {
        IsBusy = true;
        StoreStatus = LocalizedText.Ref("app_installer.store.loading");
        try
        {
            if (ProfileChoices is { } profiles)
                _profileMinimumVersions = (await profiles.ReadInteractiveChoicesAsync(_storeLifetime.Token))
                    .ToDictionary(entry => entry.AppId, entry => entry.MinimumVersion, StringComparer.Ordinal);
            var catalog = await _installer.BrowseOfficialAsync(_storeLifetime.Token, includeOnline);
            _officialReleases = catalog.Releases;
            RefreshOfficialRows();
            StoreStatus = catalog.OnlineUnavailable ? LocalizedText.Ref("app_installer.store.unavailable")
                : OfficialApps.Count == 0 ? LocalizedText.Ref("app_installer.store.empty") : default;
        }
        catch (OperationCanceledException) when (_disposed) { }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanDownloadOfficial), IncludeCancelCommand = true)]
    private async Task DownloadOfficialAsync(CancellationToken cancellationToken)
    {
        if (SelectedOfficialApp is not { Release: { } release, ProfileReleaseUnavailable: false }) return;
        IsBusy = true;
        Status = LocalizedText.Ref("app_installer.status.downloading");
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(_storeLifetime.Token, cancellationToken);
        try
        {
            var candidate = await _installer.StageOfficialAsync(release, stopping.Token);
            if (_disposed) _installer.Discard(candidate);
            else
            {
                _pending.Enqueue(candidate);
                ShowNext();
            }
        }
        catch (OperationCanceledException) when (_disposed) { }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Status = LocalizedText.Ref("app_installer.store.download_cancelled");
        }
        catch (Exception error) when (AppPackageInstallerService.IsStoreFailure(error))
        {
            Status = LocalizedText.Ref("app_installer.store.download_failed");
        }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanUninstallOfficial))]
    private async Task UninstallOfficialAsync()
    {
        if (SelectedOfficialApp is not { Installed: { } installed } row || ConfirmUninstallAsync is null) return;
        IsBusy = true;
        try
        {
            if (!await ConfirmUninstallAsync(installed) || _disposed ||
                SelectedOfficialApp?.Id != row.Id || SelectedOfficialApp.Installed != installed) return;
            if (await _installer.UninstallOfficialAsync(installed))
                Status = LocalizedText.Ref("app_installer.store.uninstalled", installed.DisplayName);
        }
        catch (Exception error) when (AppPackageInstallerService.IsStoreFailure(error))
        {
            Status = LocalizedText.Ref("app_installer.store.uninstall_failed", error.Message);
        }
        finally
        {
            RefreshOfficialRows();
            IsBusy = false;
        }
    }

    private void RefreshOfficialRows()
    {
        if (!AllowPackageSelection || _disposed) return;
        var installed = _installer.InstalledOfficial.ToDictionary(app => app.Id, StringComparer.Ordinal);
        var latest = _officialReleases.GroupBy(release => release.AppId).ToDictionary(group => group.Key,
            group => group.OrderByDescending(item => Version.Parse(item.Version)).First(), StringComparer.Ordinal);
        OfficialApps = latest.Keys.Union(installed.Keys, StringComparer.Ordinal).Union(_profileMinimumVersions.Keys, StringComparer.Ordinal)
            .Select(id =>
            {
                var release = latest.GetValueOrDefault(id);
                var currentInstallation = installed.GetValueOrDefault(id);
                var selectedByProfile = _profileMinimumVersions.TryGetValue(id, out var minimum)
                    && (currentInstallation is null || !BundledApplicationProvisioner.MeetsVersion(currentInstallation.Version, minimum));
                return new OfficialAppListing(id, release, currentInstallation)
                {
                    SelectedByProfile = selectedByProfile,
                    ProfileMinimumVersion = selectedByProfile ? minimum : null,
                };
            })
            .OrderByDescending(item => item.SelectedByProfile).ThenBy(item => item.ProfileReleaseUnavailable)
            .ThenByDescending(item => item.UpdateAvailable)
            .ThenBy(item => item.DisplayName, StringComparer.CurrentCulture).ToArray();
    }

    partial void OnSelectedOfficialAppChanged(OfficialAppListing? value) => NotifyOfficialActions();

    private void NotifyOfficialActions()
    {
        OnPropertyChanged(nameof(OfficialActionLabel));
        RefreshOfficialCommand.NotifyCanExecuteChanged();
        DownloadOfficialCommand.NotifyCanExecuteChanged();
        UninstallOfficialCommand.NotifyCanExecuteChanged();
        NotifyOfflineActions();
    }
}

public sealed class OfficialAppListing
{
    internal OfficialAppListing(string id, OfficialDesktopRelease? release, DeveloperAppInfo? installed)
    {
        Id = id;
        Release = release;
        Installed = installed;
    }

    internal OfficialDesktopRelease? Release { get; }
    internal DeveloperAppInfo? Installed { get; }
    public string Id { get; }
    public bool SelectedByProfile { get; init; }
    internal string? ProfileMinimumVersion { get; init; }
    public bool ProfileReleaseUnavailable => ProfileMinimumVersion is { } minimum
        && (Release is null || !BundledApplicationProvisioner.MeetsVersion(Release.Version, minimum));
    public string ProfileStatus => ProfileReleaseUnavailable
        ? LocalizedText.Format("app_installer.store.profile_release_missing", ProfileMinimumVersion!)
        : LocalizedText.Get("app_installer.store.profile_selection");
    public string DisplayName => Release?.DisplayName ?? Installed?.DisplayName ?? Id;
    public string AvailableVersion => Release?.Version ?? "";
    public bool UpdateAvailable => Installed is not null && Release is not null && !ProfileReleaseUnavailable
        && Installed.Version != Release.Version && AppPackageInstallerService.CanInstallRelease(Release, Installed);
    public string Description => Release?.Description ?? "";
    public string InstalledText => Installed is null ? LocalizedText.Get("app_installer.not_installed")
        : LocalizedText.Format("app_installer.current_version", Installed.Version);
}
