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
public sealed partial class ServerModulesViewModel(ServerModuleManagementClient client, IServerModulesBrowseState browseState,
    ServerModuleReferenceStore? references = null, string? connectionId = null, Guid actor = default) : ObservableObject, IServerModulePlanReview, IServerModulePrivilegeReview, IServerModuleConsentReview, IServerModulePolicyEditor, IServerModuleSecurity, IServerModulesHeader, IServerModuleStore, IServerModulePackages, IServerModuleCatalogViewModel
{
    internal IServerModulesBrowseState BrowseState { get; } = browseState;
    public IReadOnlyList<IServerModuleFilterChoice> Filters => BrowseState.Filters;
    public IReadOnlyList<IServerModulesTabItem> Tabs => BrowseState.Tabs;

    /// <summary>Package, store and security surfaces require the host's management grant.</summary>
    public IReadOnlyList<IServerModulesTabItem> VisibleTabs => IsReadOnly ? [Tabs[0]] : Tabs;

    public IServerModuleFilterChoice SelectedFilter
    {
        get => BrowseState.SelectedFilter;
        set
        {
            if (ReferenceEquals(BrowseState.SelectedFilter, value) || !Filters.Contains(value)) return;
            BrowseState.SelectedFilter = value;
            RefreshVisibleModules();
            OnPropertyChanged();
        }
    }

    public IServerModulesTabItem? SelectedTab
    {
        get => BrowseState.SelectedTab;
        set
        {
            if (ReferenceEquals(BrowseState.SelectedTab, value) || value is not null && !Tabs.Contains(value)) return;
            BrowseState.SelectedTab = value;
            OnSelectedTabChanged(value);
            OnPropertyChanged();
        }
    }

    public string Search
    {
        get => BrowseState.Search;
        set
        {
            value ??= "";
            if (BrowseState.Search == value) return;
            BrowseState.Search = value;
            RefreshVisibleModules();
            OnPropertyChanged();
        }
    }

    private void OnSelectedTabChanged(IServerModulesTabItem? value)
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
