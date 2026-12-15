using RelaxKonOS.Shell;
using RelaxKonOS.Client.Apps.ComponentCenter;
using Avalonia.Threading;
using RelaxKonOS.Client.Services.Auth;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Core.VirtualSystemDrive;

namespace RelaxKonOS.Client.ViewModels.Shell;

public partial class DesktopShellViewModel
{
    /// <summary>Populate desktop + start menu from registered applications. Call after DI registration.</summary>
    public void PopulateDesktop()
    {
        var previousEntries = _allApplications.ToDictionary(entry => entry.Id);
        var compatibleEntries = _applications.Registered
            // An app that needs a connected Linux Server must not be advertised on a Windows
            // Server desktop or Start menu. Launch still performs the same check for defense in depth.
            .Where(application => _applications.GetManifest(application.Id) is { } manifest
                && _applications.EvaluateCompatibility(manifest).IsCompatible
                && (_sshDesktop.IsConnected
                    ? IsSshDesktopApplication(application.Id.Value)
                    : application.Id.Value is not ("relaxkonos.server-center" or "relaxkonos.ssh-files")))
            .Select(i =>
            {
                var info = Localize(i);
                var requiresAvailability = _applications.GetManifest(info.Id) is { } manifest
                    && (_availability?.RequiresCheck(manifest) ?? ComponentCatalog.LaunchGate(info.Id.Value) is not null);
                var entry = previousEntries.TryGetValue(info.Id, out var existing) && existing.Matches(info, requiresAvailability)
                    ? existing : new AppEntryViewModel(info, _applications, requiresAvailability);
                entry.RefreshAvailability(_availability?.GetCached(entry.Id));
                return entry;
            })
            .ToList();

        _allApplications = compatibleEntries;
        var visibleApplications = compatibleEntries.Where(ShouldShowApplication).ToList();
        // Readiness filtering affects launch lists, never registry membership or pinned shortcuts.
        StartApps.Clear();
        foreach (var entry in visibleApplications.OrderBy(entry => entry.DisplayName, StringComparer.CurrentCultureIgnoreCase))
            StartApps.Add(entry);
        _launcherPins = _settings.PinnedAppIds.Distinct(StringComparer.Ordinal)
            .Join(StartApps, id => id, app => app.Id.Value, (_, app) => app).ToArray();
        if (_launcherPins.Count == 0) _showPinnedApps = false;
        RefreshStartSearchResults(catalogRefresh: true);

        // ── 桌面图标：根据桌面显示配置过滤 ──
        DesktopIcons.Clear();
        if (_settings.ShowBuiltInApps)
        {
            // 当 VisibleAppIds 为空时显示全部；否则仅显示列表中的
            var visibleSet = new HashSet<string>(_settings.VisibleAppIds, StringComparer.Ordinal);
            var filteredForDesktop = visibleSet.Count == 0
                ? visibleApplications
                : visibleApplications.Where(vm => visibleSet.Contains(vm.Id.Value)).ToList();

            foreach (var entry in filteredForDesktop)
                DesktopIcons.Add(entry);
        }

        ResetDesktopOwner(CurrentDesktopOwner);
        RefreshDesktopItems();
        // Both desktop and start-menu bindings now point at the new entries. Release only
        // replaced/removed images; unchanged entries retain their selection and decoded icon.
        var retained = compatibleEntries.ToHashSet();
        foreach (var entry in previousEntries.Values)
            if (!retained.Contains(entry)) entry.Dispose();
        var shortcutGeneration = ++_shortcutLoadGeneration;
        if (!_sshDesktop.IsConnected) _ = RefreshDesktopShortcutsAsync(shortcutGeneration);
        RefreshTaskbarGroups();
        _ = LoadDesktopFilesAsync();
        _ = RefreshApplicationAvailabilityAsync(force: false);
    }

    private bool ShouldShowApplication(AppEntryViewModel entry) => !_settings.OnlyReadyApplications || entry.IsReady
        || entry.Id.Value is "relaxkonos.component-center" or "relaxkonos.settings" or "relaxkonos.server-center" or "relaxkonos.appinstaller";

    public async Task RefreshApplicationAvailabilityAsync(bool force)
    {
        if (_availability is null || _sshDesktop.IsConnected || _session.State != AuthSessionState.Authenticated) return;
        if (_availabilityRefreshRunning) { _availabilityRefreshRequested = true; return; }
        _availabilityRefreshRunning = true;
        _lastAvailabilityRefresh = Environment.TickCount64;
        try
        {
            foreach (var entry in _allApplications.ToArray())
            {
                if (_applications.GetManifest(entry.Id) is not { } manifest || !_availability.RequiresCheck(manifest)) continue;
                if (!force && _availability.GetCached(entry.Id) is not null) continue;
                await _availability.RefreshAsync(manifest);
            }
        }
        finally
        {
            _availabilityRefreshRunning = false;
            if (_availabilityRefreshRequested)
            {
                _availabilityRefreshRequested = false;
                Dispatcher.UIThread.Post(() => _ = RefreshApplicationAvailabilityAsync(force: false));
            }
        }
    }

    private ApplicationInfo Localize(ApplicationInfo app)
    {
        var metadata = app.GetLocalizedMetadata(_localization.CurrentLanguage);
        return app with
        {
            DisplayName = T($"application.{app.Id.Value}.display_name", metadata.DisplayName),
            Description = metadata.Description is null
                ? null
                : T($"application.{app.Id.Value}.description", metadata.Description),
        };
    }

    [RelayCommand]
    private void ToggleStart() => IsStartOpen = !IsStartOpen;

    [RelayCommand]
    private void CloseStart() => IsStartOpen = false;

    [RelayCommand]
    private void Launch(AppId id)
    {
        if (_sshDesktop.IsConnected && !IsSshDesktopApplication(id.Value)) return;
        _applications.Launch(id);
        IsStartOpen = false;
    }

    partial void OnStartSearchQueryChanged(string value) => RefreshStartSearchResults();

    public bool HasFilteredMatches { get; private set; }
    public bool IsLauncherCatalogEmpty => string.IsNullOrWhiteSpace(StartSearchQuery) && StartSearchResults.Count == 0;
    public bool HasNoSearchMatches => !HasFilteredMatches && !string.IsNullOrWhiteSpace(StartSearchQuery) && StartSearchResults.Count == 0;

    private IReadOnlyList<AppEntryViewModel> _launcherPins = [];
    private bool _showPinnedApps;
    public bool CanShowPinnedApps => !_showPinnedApps && _launcherPins.Count > 0 && string.IsNullOrWhiteSpace(StartSearchQuery);
    public bool CanShowAllApps => _showPinnedApps && string.IsNullOrWhiteSpace(StartSearchQuery);

    public void ShowLauncherPins(bool pinned)
    {
        _showPinnedApps = pinned && _launcherPins.Count > 0;
        RefreshStartSearchResults();
    }

    partial void OnIsStartOpenChanged(bool value)
    {
        if (!value && _showPinnedApps) ShowLauncherPins(false);
        if (!value && !string.IsNullOrEmpty(StartSearchQuery))
            StartSearchQuery = string.Empty;
    }

    internal bool HasReadinessFilteredMatches(string query) =>
        IsWorkspaceDesktop && _settings.OnlyReadyApplications && !string.IsNullOrWhiteSpace(query)
        && LauncherInteraction.Search(_allApplications.Where(app => !ShouldShowApplication(app)), query,
            app => app.DisplayName, app => app.Id.Value, app => app.Description).Any();

    internal event Action<bool, bool>? LauncherContentChanging;
    internal event Action? LauncherContentChanged;

    private void RefreshStartSearchResults(bool catalogRefresh = false)
    {
        var entries = (_showPinnedApps && string.IsNullOrWhiteSpace(StartSearchQuery)
            ? _launcherPins
            : LauncherInteraction.Search(StartApps, StartSearchQuery,
                app => app.DisplayName, app => app.Id.Value, app => app.Description)).ToArray();

        var replacingResults = !StartSearchResults.SequenceEqual(entries);
        LauncherContentChanging?.Invoke(replacingResults, catalogRefresh);
        OnPropertyChanged(nameof(CanShowPinnedApps));
        OnPropertyChanged(nameof(CanShowAllApps));
        if (replacingResults)
        {
            if (catalogRefresh) ReconcileEntries(StartSearchResults, entries);
            else
            {
                StartSearchResults.Clear();
                foreach (var entry in entries) StartSearchResults.Add(entry);
            }
        }
        // A query can match the entire catalog without replacing any tiles.
        LauncherContentChanged?.Invoke();
        HasFilteredMatches = entries.Length == 0 && HasReadinessFilteredMatches(StartSearchQuery);
        OnPropertyChanged(nameof(HasFilteredMatches));
        OnPropertyChanged(nameof(HasNoSearchMatches));
        OnPropertyChanged(nameof(IsLauncherCatalogEmpty));
    }

    [RelayCommand]
    private void OpenDesktopApp(AppEntryViewModel? app)
    {
        if (app is not null) app.LaunchCommand.Execute(null);
    }

    /// <summary>Shows an application's details through its existing Settings permission/details route.</summary>
    [RelayCommand]
    private void ShowDesktopAppDetails(AppEntryViewModel? app)
    {
        if (app is not null)
            _applications.Activate(new AppActivationRequest(RelaxKonOsActivationUris.SettingsAppPermissions(app.Id)));
    }

    [RelayCommand]
    private void OpenFileExplorer() => LaunchApplication(_sshDesktop.IsConnected ? "relaxkonos.ssh-files" : "relaxkonos.explorer");

    [RelayCommand]
    private void OpenTerminal() => LaunchApplication("relaxkonos.terminal");

    [RelayCommand]
    private void OpenNetworkSettings() => _applications.Activate(new AppActivationRequest(new Uri("relaxkonos://settings/network")));

    [RelayCommand]
    private void OpenSettings() => LaunchApplication("relaxkonos.settings");

    /// <summary>Opens Settings directly on its Personalization page.</summary>
    [RelayCommand]
    private void OpenPersonalization() =>
        _applications.Activate(new AppActivationRequest(RelaxKonOsActivationUris.SettingsPersonalization));

    [RelayCommand]
    private void OpenTimeLanguage() =>
        _applications.Activate(new AppActivationRequest(RelaxKonOsActivationUris.SettingsTimeLanguage));

    [RelayCommand]
    private void OpenTaskManager() => LaunchApplication("relaxkonos.taskmanager");

    /// <summary>Opens Help Center through its manifest-declared external <c>help://</c> scheme.</summary>
    [RelayCommand]
    private void OpenHelpCenter()
    {
        var language = Uri.EscapeDataString(_localization.CurrentLanguage);
        _applications.Activate(new AppActivationRequest(
            new Uri($"help://guide/docker/install?lang={language}")));
    }

    private static bool IsSshDesktopApplication(string id) =>
        id is "relaxkonos.terminal" or "relaxkonos.server-center" or "relaxkonos.ssh-files"
            or "relaxkonos.codeeditor" or "relaxkonos.imageviewer" or "relaxkonos.settings" or "relaxkonos.appinstaller";

    private void LaunchApplication(string id)
    {
        if (_sshDesktop.IsConnected && !IsSshDesktopApplication(id)) return;
        var appId = new AppId(id);
        if (id is "relaxkonos.terminal" or "relaxkonos.taskmanager" or "relaxkonos.ssh-files" or "relaxkonos.settings" or "relaxkonos.explorer" or "relaxkonos.server-center"
            && !_applications.IsRegistered(appId))
            appId = new AppId("relaxkonos.appinstaller");
        _applications.Launch(appId);
        IsStartOpen = false;
        OpenTaskbarGroup = null;
    }

    private async Task RefreshDesktopShortcutsAsync(int generation)
    {
        var owner = CurrentDesktopOwner;
        var shortcuts = await _shortcuts.ListAsync();
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (generation != _shortcutLoadGeneration || _sshDesktop.IsConnected || owner != CurrentDesktopOwner) return;
            var retained = DesktopShortcuts.DistinctBy(item => item.Shortcut).ToDictionary(item => item.Shortcut);
            DesktopShortcuts.Clear();
            foreach (var shortcut in shortcuts.Where(item =>
                item.Kind != RelaxKonOsShortcutKind.Application ||
                item.Target is not ("relaxkonos.server-center" or "relaxkonos.ssh-files")))
                DesktopShortcuts.Add(retained.TryGetValue(shortcut, out var existing) ? existing : new ShortcutEntryViewModel(shortcut, _shortcutRouter));
            RefreshDesktopItems();
        });
    }
}
