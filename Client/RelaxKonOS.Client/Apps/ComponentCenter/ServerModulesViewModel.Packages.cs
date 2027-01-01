using RelaxKonOS.AppSDK;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Client.Apps.ComponentCenter;

public sealed partial class ServerModulesViewModel
{
    /// <summary>The store is a browse surface of its own; the packages page only needs a way in.</summary>
    [RelayCommand] private void OpenStorePage() =>
        SelectedTab = Tabs.First(item => item.Tab == ServerModulesTab.Store);
    [RelayCommand] private async Task LoadStoreSourcesAsync()
    {
        if (Busy || !CanManage) return;
        // A failed preload is store news, not a page-level failure: opening a tab must not paint
        // the whole module page as unreadable.
        try
        {
            var sources = await client.StoreSourcesAsync();
            StoreSources = sources.Sources;
            CatalogRevision = sources.CatalogRevision;
            _sourcesLoaded = true;
            if (!Busy) await ReadStoreItemsAsync();
        }
        catch (Exception error) when (error is InvalidOperationException or HttpRequestException
            or System.Text.Json.JsonException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            StoreStatus = "server_modules.store_unavailable";
        }
        OnPropertyChanged(nameof(ShowStoreFirstRun));
        OnPropertyChanged(nameof(ShowStoreSearchHint));
        OnPropertyChanged(nameof(ShowStoreSourcesEmpty));
    }

    [ObservableProperty] private IReadOnlyList<ServerInstalledModuleDto> _installedPackages = [];
    [ObservableProperty] private IReadOnlyList<ServerInstalledModuleDto> _selectedVersions = [];
    [ObservableProperty] private ServerInstalledModuleDto? _selectedPackageVersion;
    [ObservableProperty] private IReadOnlyList<ServerPackageOperationDto> _packageOperations = [];
    [ObservableProperty] private IReadOnlyList<ServerPackageOperationRow> _packageOperationRows = [];
    [ObservableProperty] private string _packageStatus = "";
    [ObservableProperty] private ServerModulePackagePlanDto? _packagePlan;
    [ObservableProperty] private string _storeQuery = "";
    [ObservableProperty] private string _storeStatus = "";
    [ObservableProperty] private IReadOnlyList<ServerModuleStoreItemDto> _storeItems = [];
    [ObservableProperty] private IReadOnlyList<ServerModuleStoreSourceDto> _storeSources = [];
    [ObservableProperty] private string _catalogRevision = "uninitialized";
    [ObservableProperty] private ServerModuleStoreItemDto? _selectedStoreItem;

    private bool _storeSearched;
    private bool _sourcesLoaded;

    public bool HasPackagePlan => PackagePlan is not null;
    public bool CanApplyPackagePlan => PackagePlan is { } plan && plan.ExpiresAt > DateTimeOffset.UtcNow && !Busy && CanManage;
    public bool CanRollbackPackage => !Busy && CanManage && SelectedPackageVersion is { Active: false } version
        && !Modules.Any(module => module.Id == version.ModuleId && module.EffectiveEnabled && module.ResourceReleaseLevel == "process");
    public bool CanInstallStoreItem => !Busy && CanManage
        && SelectedStoreItem is { Revoked: false, RidCompatible: true, HostApiCompatible: true, BlockedBy.Count: 0 };
    private int _versionRequest;

    private async Task RefreshPackageFactsAsync()
    {
        try
        {
            var installed = await client.InstalledPackagesAsync();
            var operations = await client.PackageOperationsAsync();
            InstalledPackages = installed.Items;
            PackageOperations = operations.Items;
            PackageStatus = "";
            await RefreshSelectedVersionsAsync();
        }
        catch (Exception error) when (error is InvalidOperationException or HttpRequestException
            or System.Text.Json.JsonException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            InstalledPackages = []; SelectedVersions = []; PackageOperations = []; PackageOperationRows = [];
            PackageStatus = "server_modules.packages_unavailable";
        }
    }

    private async Task RefreshSelectedVersionsAsync()
    {
        var moduleId = Selected?.Id;
        var request = ++_versionRequest;
        if (moduleId is null) { SelectedVersions = []; return; }
        try
        {
            var versions = await client.PackageVersionsAsync(moduleId);
            if (request == _versionRequest && Selected?.Id == moduleId) SelectedVersions = versions.Items;
        }
        catch (Exception error) when (error is InvalidOperationException or HttpRequestException
            or System.Text.Json.JsonException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            if (request == _versionRequest) SelectedVersions = [];
        }
    }

    public async Task InstallPackageAsync(Stream content, long length)
    {
        await Run(async () =>
        {
            PackageStatus = LocalizedText.Get("server_modules.package_uploading");
            var upload = await client.UploadPackageAsync(content, length);
            PackagePlan = await client.AutoPlanPackageAsync(upload.UploadId);
            PackageStatus = LocalizedText.Get("server_modules.package_plan_ready");
        });
        await ReviewPackagePlanAsync();
    }
    /// <summary>A validated package is not installed until its frozen plan is confirmed.</summary>
    private async Task ReviewPackagePlanAsync()
    {
        if (PackagePlan is not null && PackagePlanReviewRequested is not null) await PackagePlanReviewRequested();
    }

    [RelayCommand(CanExecute = nameof(CanApplyPackagePlan))]
    private async Task ApplyPackagePlanAsync() => await Run(async () =>
    {
        if (PackagePlan is not { } plan) return;
        if (plan.ExpiresAt <= DateTimeOffset.UtcNow) throw new InvalidOperationException("module-plan-expired");
        var result = await client.ApplyPackagePlanAsync(plan.PlanId);
        PackagePlan = null;
        await RefreshPackageFactsAsync();
        var operation = PackageOperations.FirstOrDefault(item => item.OperationId == result.OperationId);
        OperationText = PackageActionText(operation?.Action ?? "install").Resolve()
            + $" · {result.OperationId} · {result.Record.ModuleId} {result.Record.Version}";
        PackageStatus = operation?.State switch
        {
            "Succeeded" => "server_modules.package_activated",
            "Failed" => operation.ProblemCode ?? "module-host-update-failed",
            "AwaitingRestart" => "server_modules.package_installed_restart",
            _ => PackageStatus,
        };
    });

    [RelayCommand(CanExecute = nameof(CanRollbackPackage))]
    private async Task RollbackPackageAsync() => await Run(async () =>
    {
        if (SelectedPackageVersion is not { Active: false } target) return;
        var result = await client.RollbackPackageAsync(target.ModuleId, target.Version);
        await RefreshPackageFactsAsync();
        await RefreshSelectedVersionsAsync();
        OperationText = LocalizedText.Get("server_modules.package_action.rollback")
            + $" · {result.OperationId} · {result.Record.ModuleId} {result.Record.Version}";
        PackageStatus = LocalizedText.Get("server_modules.package_rolled_back");
    });

    private async Task ReadStoreItemsAsync()
    {
        var query = StoreQuery;
        var items = new List<ServerModuleStoreItemDto>();
        for (int? offset = 0; offset is { } position;)
        {
            if (position > 2048) throw new InvalidOperationException("deployment-module-catalog-limit");
            var page = await client.SearchStoreAsync(query, offset: position);
            items.AddRange(page.Items);
            offset = page.NextOffset;
        }
        // The host sorts versions numerically. Prioritize installable releases without hiding blocked ones.
        StoreItems = items.OrderByDescending(item => item.RidCompatible && item.HostApiCompatible
            && !item.Revoked && item.BlockedBy.Count == 0).ToArray();
        SelectedStoreItem = StoreItems.FirstOrDefault();
        _storeSearched = true;
        _sourcesLoaded = true;
        OnPropertyChanged(nameof(ShowStoreEmpty));
        OnPropertyChanged(nameof(ShowStoreSourcesEmpty));
        OnPropertyChanged(nameof(ShowStoreFirstRun));
        OnPropertyChanged(nameof(ShowStoreSearchHint));
    }

    [RelayCommand] private async Task SearchStoreAsync() => await Run(async () =>
    {
        var sources = await client.StoreSourcesAsync();
        StoreSources = sources.Sources;
        CatalogRevision = sources.CatalogRevision;
        await ReadStoreItemsAsync();
        StoreStatus = StoreItems.Count == 0 ? LocalizedText.Get("server_modules.store_empty") : "";
    });

    [RelayCommand] private async Task RefreshCatalogsAsync() => await Run(async () =>
    {
        var page = await client.StoreSourcesAsync();
        var revision = page.CatalogRevision;
        var refreshed = 0;
        foreach (var source in page.Sources.Where(source => source.CatalogUriConfigured))
        {
            try
            {
                var receipt = await client.RefreshCatalogAsync(source.SourceId, revision,
                    "ui-refresh-" + Guid.NewGuid().ToString("N"));
                revision = receipt.Revision;
                refreshed++;
            }
            catch (InvalidOperationException) { }
        }
        var current = await client.StoreSourcesAsync();
        StoreSources = current.Sources;
        CatalogRevision = current.CatalogRevision;
        await ReadStoreItemsAsync();
        StoreStatus = refreshed == 0
            ? LocalizedText.Get("server_modules.store_refresh_none")
            : LocalizedText.Get("server_modules.store_refreshed");
    });

    [RelayCommand(CanExecute = nameof(CanInstallStoreItem))]
    private async Task InstallStoreItemAsync()
    {
        await Run(async () =>
        {
            if (SelectedStoreItem is not { } item) return;
            StoreStatus = LocalizedText.Get("server_modules.store_downloading");
            PackagePlan = await client.PreparePackageAsync(item);
            PackageStatus = LocalizedText.Get("server_modules.package_plan_ready");
        });
        await ReviewPackagePlanAsync();
    }

    // ── Package/version/store projections ────────────────────────────────────────────
    public bool HasInstalledPackages => InstalledPackages.Count > 0;
    public bool HasSelectedVersions => SelectedVersions.Count > 0;
    public bool HasSelectedVersion => SelectedPackageVersion is not null;
    public LocalizedStatus SelectedVersionStateText => LocalizedStatus.Key(SelectedPackageVersion?.Active == true
        ? "server_modules.package.active" : "server_modules.package.installed");
    public string SelectedVersionReleaseText => SelectedPackageVersion?.ReleaseId ?? "—";
    public string SelectedVersionDigestText => ShortDigest(SelectedPackageVersion?.ArtifactSha256);
    public string SelectedVersionInstalledAtText => FormatTime(SelectedPackageVersion?.InstalledAt);
    public bool HasPackageOperations => PackageOperationRows.Count > 0;
    public LocalizedStatus PackageStatusText => StatusMessage(PackageStatus);
    public bool HasPackageStatus => !string.IsNullOrWhiteSpace(PackageStatus);
    public bool HasPackagePlanPrivileges => PackagePlan is { Privileges.Count: > 0 };
    public string PackagePlanTitle => PackagePlan?.Name ?? "";
    public string PackagePlanSummary => PackagePlan?.Summary ?? "";
    public string PackagePlanModuleText => PackagePlan?.ModuleId ?? "—";
    public string PackagePlanVersionText => PackagePlan?.Version ?? "—";
    public string PackagePlanPublisherText => PackagePlan?.PublisherId ?? "—";
    public string PackagePlanRuntimeText => PackagePlan is { } plan
        ? LocalizedText.Get("app_installer.deployment.runtime." + plan.Runtime)
        : "—";
    public string PackagePlanReleaseText => PackagePlan?.ReleaseId ?? "—";
    public string PackagePlanDigestText => ShortDigest(PackagePlan?.ArtifactSha256);
    public string PackagePlanExpiresText => FormatTime(PackagePlan?.ExpiresAt);
    public string PackagePlanPrivilegesText => PackagePlan is { } plan && plan.Privileges.Count > 0
        ? string.Join("\n", plan.Privileges.Select(privilege =>
            $"{privilege.Kind} · {string.Join(',', privilege.Platforms)}"
            + (privilege.Executable ? "" : " · unsupported")
            + $"\n  {string.Join("\n  ", privilege.Resources)}")) : "—";

    public IReadOnlyList<ServerModuleStoreSourceRow> StoreSourceRows => StoreSources.Select(source => new ServerModuleStoreSourceRow(source)).ToArray();
    public bool HasStoreSources => StoreSources.Count > 0;
    /// <summary>Sources are read when the store page is first opened, so "none accepted" is a fact
    /// rather than a blank area.</summary>
    public bool ShowStoreSourcesEmpty => _sourcesLoaded && StoreSources.Count == 0;
    public bool ShowStoreFirstRun => !_sourcesLoaded && StoreSources.Count == 0;
    /// <summary>Guidance before the first search. A failed source read states its own reason, so
    /// the two lines never appear together.</summary>
    public bool ShowStoreSearchHint => !_storeSearched && string.IsNullOrWhiteSpace(StoreStatus);
    public bool HasCatalogRevision => CatalogRevision is not ("" or "uninitialized");
    public bool HasStoreItems => StoreItems.Count > 0;
    public bool ShowStoreEmpty => _storeSearched && StoreItems.Count == 0;
    public LocalizedStatus StoreStatusText => StatusMessage(StoreStatus);
    public bool HasStoreStatus => !string.IsNullOrWhiteSpace(StoreStatus);
    public bool HasSelectedStoreItem => SelectedStoreItem is not null;
    public string SelectedStoreModuleText => SelectedStoreItem?.ModuleId ?? "—";
    public string SelectedStoreVersionText
    {
        get
        {
            if (SelectedStoreItem is not { } item) return "—";
            var active = InstalledPackages.FirstOrDefault(p => p.Active && p.ModuleId == item.ModuleId && p.SourceId == item.SourceId);
            return active != null && Version.TryParse(active.Version, out var current)
                && Version.TryParse(item.Version, out var available) && available > current
                ? $"{active.Version} → {item.Version}" : item.Version;
        }
    }
    public string SelectedStoreSourceText => SelectedStoreItem?.SourceId ?? "—";
    public string SelectedStorePublisherText => SelectedStoreItem?.PublisherId ?? "—";
    public LocalizedStatus SelectedStoreTrustText => SelectedStoreItem is { } item ? TrustText(item.TrustState) : LocalizedStatus.Literal("—");
    public LocalizedStatus SelectedStoreCompatibilityText => LocalizedStatus.Key(SelectedStoreItem is { RidCompatible: true, HostApiCompatible: true }
        ? "server_modules.store.compatibility_ok" : "server_modules.store.compatibility_bad");
    public string SelectedStoreRidText => SelectedStoreItem is { } item ? $"{item.Rid} · API {item.HostApiMinimum}..<{item.HostApiMaximumExclusive}" : "—";
    public string SelectedStoreArchiveText => SelectedStoreItem is { } item ? string.Format(CultureInfo.CurrentCulture, "{0:N0} B", item.ArchiveBytes) : "—";
    public string SelectedStoreDigestText => ShortDigest(SelectedStoreItem?.ArtifactSha256);
    public string SelectedStoreDependenciesText => SelectedStoreItem is { } item && item.Dependencies.Count > 0
        ? string.Join(" · ", item.Dependencies.Select(dependency => $"{dependency.ModuleId} {dependency.MinimumVersion}..<{dependency.MaximumVersionExclusive}"))
        : "—";
    public string SelectedStoreCapabilitiesText => SelectedStoreItem is { } item && item.Capabilities.Count > 0
        ? string.Join(" · ", item.Capabilities) : "—";
    public bool HasSelectedStoreBlockers => SelectedStoreItem is { BlockedBy.Count: > 0 };
    public LocalizedStatus SelectedStoreBlockedText => SelectedStoreItem is { BlockedBy.Count: > 0 } item
        ? LocalizedStatus.Join(" · ", item.BlockedBy.Select(blocker => ExplainProblem(blocker.ProblemCode, blocker.ModuleId)))
        : LocalizedStatus.Literal("");
}
