using RelaxKonOS.AppSDK;
using CommunityToolkit.Mvvm.ComponentModel;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services.Modules;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Client.Apps.ComponentCenter;

/// <summary>
/// Server-module management. The page separates four questions that used to share one raw text
/// block: what is installed, what the current process runs (residency), what may be changed, and
/// how a frozen plan will be submitted. Every command still goes through the same frozen-plan
/// protocol; this type owns presentation and the exact same recovery bookkeeping as before.
/// </summary>
public sealed partial class ServerModulesViewModel(ServerModuleManagementClient client,
    ServerModuleReferenceStore? references = null, string? connectionId = null, Guid actor = default) : ObservableObject, IServerModulePlanReview, IServerModulePrivilegeReview, IServerModuleConsentReview, IServerModulePolicyEditor, IServerModuleSecurity, IServerModulesHeader, IServerModuleStore, IServerModulePackages, IServerModuleCatalogViewModel
{
    private static readonly ServerModuleFilterChoice[] FilterItems =
    [
        new(ServerModuleFilter.All, LocalizedStatus.Key("server_modules.filter.all")),
        new(ServerModuleFilter.Enabled, LocalizedStatus.Key("server_modules.filter.enabled")),
        new(ServerModuleFilter.Disabled, LocalizedStatus.Key("server_modules.filter.disabled")),
        new(ServerModuleFilter.PendingRestart, LocalizedStatus.Key("server_modules.filter.pending")),
    ];
    private static readonly ServerModulesTabItem[] TabItems =
    [
        new(ServerModulesTab.Modules, LocalizedStatus.Key("server_modules.tab.modules")),
        new(ServerModulesTab.Packages, LocalizedStatus.Key("server_modules.tab.packages")),
        new(ServerModulesTab.Store, LocalizedStatus.Key("server_modules.tab.store")),
        new(ServerModulesTab.Security, LocalizedStatus.Key("server_modules.tab.security")),
    ];

    public IReadOnlyList<ServerModuleFilterChoice> Filters => FilterItems;
    public IReadOnlyList<ServerModulesTabItem> Tabs => TabItems;
    /// <summary>Package, store and security surfaces are manager-only on the server. A read-only
    /// account sees the catalog facts, not three tabs whose actions it cannot use.</summary>
    public IReadOnlyList<ServerModulesTabItem> VisibleTabs => IsReadOnly ? [TabItems[0]] : TabItems;
    [ObservableProperty] private ServerModuleFilterChoice _selectedFilter = FilterItems[0];
    [ObservableProperty] private ServerModulesTabItem? _selectedTab = TabItems[0];
    partial void OnSelectedFilterChanged(ServerModuleFilterChoice value)
    {
        OnPropertyChanged(nameof(VisibleModules));
        OnPropertyChanged(nameof(HasVisibleModules));
        OnPropertyChanged(nameof(IsFilteredEmpty));
        OnPropertyChanged(nameof(ShowListEmpty));
        OnPropertyChanged(nameof(ListEmptyText));
        SyncSelectedRow();
    }
    partial void OnSelectedTabChanged(ServerModulesTabItem? value)
    {
        OnPropertyChanged(nameof(IsModulesTab));
        OnPropertyChanged(nameof(IsPackagesTab));
        OnPropertyChanged(nameof(IsStoreTab));
        OnPropertyChanged(nameof(IsSecurityTab));
        // The store page is useful only with its sources named, so the first visit reads them.
        // Releases stay behind an explicit search: a catalog can be large.
        if (value?.Tab == ServerModulesTab.Store && !_sourcesLoaded && !Busy && CanManage)
            _ = LoadStoreSourcesCommand.ExecuteAsync(null);
    }
    public bool IsModulesTab => SelectedTab?.Tab == ServerModulesTab.Modules;
    public bool IsPackagesTab => SelectedTab?.Tab == ServerModulesTab.Packages;
    public bool IsStoreTab => SelectedTab?.Tab == ServerModulesTab.Store;
    public bool IsSecurityTab => SelectedTab?.Tab == ServerModulesTab.Security;
    [ObservableProperty] private IReadOnlyList<ServerModuleDto> _modules = [];
    [ObservableProperty] private ServerModuleDto? _selected;
    [ObservableProperty] private ServerModuleSelection? _selectedRow;
    private IReadOnlyList<ServerModuleSelection> _rows = [];
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private ServerModulePlanDto? _plan;
    [ObservableProperty] private string _operationText = "";
    public IReadOnlyList<ServerModulePolicyChoice> PolicyChoices { get; } = [new("KeepLoaded", LocalizedText.Get), new("IdleDelayed", LocalizedText.Get), new("ReleaseOnLogout", LocalizedText.Get)];
    [ObservableProperty] private ServerModulePolicyChoice _policyChoice = new("IdleDelayed", LocalizedText.Get);
    [ObservableProperty] private decimal _idleGraceSeconds = 300;
    public bool CanSetPolicy => CanPreview(ServerModuleAction.SetResidencyPolicy) && IdleGraceSeconds is >= 0 and <= 604800
        && decimal.Truncate(IdleGraceSeconds) == IdleGraceSeconds;
    public bool CanEditPolicy => CanManage
        && Selected?.AllowedActions?.Any(action => action.Action == ServerModuleAction.SetResidencyPolicy && action.Allowed) == true;
    partial void OnPolicyChoiceChanged(ServerModulePolicyChoice value) { Plan = null; Notify(); }
    partial void OnIdleGraceSecondsChanged(decimal value) { Plan = null; Notify(); }
    private Guid? _operationId;
    private bool _operationPending;
    private string? _requestedModuleId;
    private bool _suppressSelectionNotify;
    public bool IsCurrent => client.IsCurrent;

    public void Invalidate()
    {
        InvalidateConsents();
        PrivilegePlan = null; PrivilegePassword = ""; PrivilegeAdministrator = ""; PrivilegeText = ""; PrivilegePlanId = "";
        Modules = []; Selected = null; Plan = null; OperationText = ""; InstalledPackages = []; SelectedVersions = [];
        SelectedPackageVersion = null; PackageOperations = []; PackageOperationRows = []; PackagePlan = null;
        StoreItems = []; StoreSources = []; CatalogRevision = "uninitialized"; SelectedStoreItem = null; StoreStatus = "";
        _storeSearched = false; _sourcesLoaded = false;
        HealthReport = null; HealthRows = []; PackageStatus = "module-session-changed";
        Status = "module-session-changed";
        Notify();
    }

    private async Task Run(Func<Task> action)
    {
        if (Busy) return;
        Busy = true; Status = "";
        try { await action(); }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or System.Text.Json.JsonException or TaskCanceledException or IOException or UnauthorizedAccessException)
        { Status = ex is InvalidOperationException ? ex.Message : "module-state-unavailable"; if (!client.IsCurrent) Invalidate(); }
        finally { Busy = false; }
    }

    // ── Consent projections ─────────────────────────────────────────────────────────────────
    public LocalizedStatus ConsentModuleText => Selected is { } module
        ? LocalizedStatus.Format("server_modules.consent.module_value", ModuleDisplayName(module), module.Id)
        : LocalizedStatus.Key("server_modules.consent.none_selected");
    public bool CanPrepareConsent => !Busy && CanManage && Selected is not null;
    public bool CanApproveConsent => !Busy && CanManage && ConsentPlan is { State: "AwaitingConfirmation" } plan
        && plan.ExpiresAt > DateTimeOffset.UtcNow;
    public bool CanRevokeConsent => !Busy && CanManage && SelectedConsent is not null;
}
