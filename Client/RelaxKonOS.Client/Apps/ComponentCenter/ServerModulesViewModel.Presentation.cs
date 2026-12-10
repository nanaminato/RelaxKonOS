using RelaxKonOS.AppSDK;
using Microsoft.Extensions.DependencyInjection;
using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Client.Apps.ComponentCenter;

/// <summary>One selectable catalog row. Presentation lives here so the list template
/// stays a statement of facts instead of repeating server-side enum names.</summary>
public sealed partial class ServerModuleSelection(ServerModuleDto fact, Action changed) : ObservableObject, IServerModuleSelection
{
    string IServerModuleSelection.Title => Title.Resolve();
    string IServerModuleSelection.StateText => StateText.Resolve();

    public ServerModuleDto Fact { get; } = fact;
    [ObservableProperty] private bool _isSelected;
    partial void OnIsSelectedChanged(bool value) => changed();

    public LocalizedStatus Title => ServerModulesViewModel.ModuleDisplayName(Fact);
    public string Id => Fact.Id;
    public string VersionText => ServerModulesViewModel.VersionOf(Fact);
    public LocalizedStatus StateText => ServerModulesViewModel.DescribeModule(Fact).Text;
    public bool ToneOk => ServerModulesViewModel.DescribeModule(Fact).Tone == "ok";
    public bool ToneWarn => ServerModulesViewModel.DescribeModule(Fact).Tone == "warn";
    public bool ToneBad => ServerModulesViewModel.DescribeModule(Fact).Tone == "bad";
    public bool ToneIdle => ServerModulesViewModel.DescribeModule(Fact).Tone == "idle";
    public bool NeedsRestart => Fact.RestartRequired;
}

public enum ServerModuleFilter { All, Enabled, Disabled, PendingRestart }

public sealed record ServerModuleFilterChoice(ServerModuleFilter Filter, LocalizedStatus Label) : IServerModuleFilterChoice
{
    string IServerModuleFilterChoice.Label => Label.Resolve();
}

public enum ServerModulesTab { Modules, Packages, Store, Security }

public sealed record ServerModulesTabItem(ServerModulesTab Tab, LocalizedStatus Label) : IServerModulesTabItem
{
    string IServerModulesTabItem.Label => Label.Resolve();
}

/// <summary>A single action the interface may preview. <see cref="Allowed"/> mirrors the
/// command's own CanExecute so a blocked action keeps its reason instead of disappearing.</summary>
public sealed record ServerModuleActionRow(
    ServerModuleAction Action, LocalizedStatus Label, LocalizedStatus Hint, bool Allowed, ICommand Command) : IServerModuleActionRow
{
    string IServerModuleActionRow.Label => Label.Resolve();
    string IServerModuleActionRow.Hint => Hint.Resolve();
    public bool HasHint => !Hint.IsEmpty;
}

public sealed record ServerModuleHealthRow(ServerModuleHealthModuleDto Fact) : IServerModuleHealthRow
{
    string IServerModuleHealthRow.StatusText => StatusText.Resolve();
    string IServerModuleHealthRow.ProblemText => ProblemText.Resolve();

    public string ModuleId => Fact.ModuleId;
    public string VersionText => Fact.Version ?? "—";
    public LocalizedStatus EnabledText => LocalizedStatus.Key(Fact.Enabled
        ? "server_modules.health.module_enabled" : "server_modules.health.module_disabled");
    public LocalizedStatus StatusText => ServerModulesViewModel.StatusLabel(Fact.Status);
    public bool HasProblem => !string.IsNullOrWhiteSpace(Fact.ProblemCode);
    public LocalizedStatus ProblemText => ServerModulesViewModel.ExplainProblem(Fact.ProblemCode);
    public bool ToneOk => !HasProblem;
    public bool ToneBad => HasProblem;
}

public sealed record ServerPackageOperationRow(ServerPackageOperationDto Fact) : IServerPackageOperationRow
{
    string IServerPackageOperationRow.Title => Title.Resolve();
    string IServerPackageOperationRow.ProblemText => ProblemText.Resolve();
    string IServerPackageOperationRow.StateText => StateText.Resolve();
    public LocalizedStatus Title => LocalizedStatus.Format("server_modules.package.operation_row",
        ServerModulesViewModel.PackageActionText(Fact.Action), Fact.ModuleId, Fact.Version);
    public LocalizedStatus StateText => ServerModulesViewModel.StatusLabel(Fact.State);
    public bool HasProblem => !string.IsNullOrWhiteSpace(Fact.ProblemCode);
    public LocalizedStatus ProblemText => ServerModulesViewModel.ExplainProblem(Fact.ProblemCode);
    public string TimeText => Fact.CreatedAt.ToLocalTime().ToString("g", CultureInfo.CurrentCulture);
    public bool ToneOk => !HasProblem && Fact.State is "succeeded" or "applied";
    public bool ToneWarn => !ToneOk && !ToneBad;
    public bool ToneBad => HasProblem || Fact.State is "failed" or "interrupted";
}

public sealed record ServerModuleStoreSourceRow(ServerModuleStoreSourceDto Fact) : IServerModuleStoreSourceRow
{
    string IServerModuleStoreSourceRow.StatusText => StatusText.Resolve();
    string IServerModuleStoreSourceRow.CountText => CountText.Resolve();
    string IServerModuleStoreSourceRow.ProblemText => ProblemText.Resolve();
    public string? SourceId => Fact.SourceId;
    public LocalizedStatus StatusText => ServerModulesViewModel.StoreSourceStatus(Fact.Status);
    public LocalizedStatus CountText => LocalizedStatus.Format("server_modules.store.releases",
        Fact.ReleaseCount, Fact.RevokedCount);
    public bool HasProblem => !string.IsNullOrWhiteSpace(Fact.ProblemCode);
    public LocalizedStatus ProblemText => ServerModulesViewModel.ExplainProblem(Fact.ProblemCode);
}

public sealed partial class ServerModulesViewModel
{
    IReadOnlyList<IServerModuleFilterChoice> IServerModuleCatalogViewModel.Filters => Filters;
    IEnumerable<IServerModuleSelection> IServerModuleCatalogViewModel.VisibleModules => VisibleModules;
    string IServerModuleCatalogViewModel.ListEmptyText => ListEmptyText.Resolve();
    string IServerModuleCatalogViewModel.SelectionText => SelectionText.Resolve();
    ICommand IServerModuleCatalogViewModel.ClearSelectionCommand => ClearSelectionCommand;
    string IServerModuleCatalogViewModel.PlanPendingText => PlanPendingText.Resolve();
    ICommand IServerModuleCatalogViewModel.ReviewPlanCommand => ReviewPlanCommand;
    ICommand IServerModuleCatalogViewModel.DiscardPlanCommand => DiscardPlanCommand;
    string IServerModuleCatalogViewModel.SelectedTitle => SelectedTitle.Resolve();
    string IServerModuleCatalogViewModel.SelectedStatusText => SelectedStatusText.Resolve();
    string IServerModuleCatalogViewModel.SelectedPackagingText => SelectedPackagingText.Resolve();
    string IServerModuleCatalogViewModel.SelectedTrustText => SelectedTrustText.Resolve();
    string IServerModuleCatalogViewModel.SelectedOwnerText => SelectedOwnerText.Resolve();
    string IServerModuleCatalogViewModel.SelectedReleaseLevelText => SelectedReleaseLevelText.Resolve();
    string IServerModuleCatalogViewModel.SelectedResidencyStateText => SelectedResidencyStateText.Resolve();
    string IServerModuleCatalogViewModel.SelectedReleasableText => SelectedReleasableText.Resolve();
    string IServerModuleCatalogViewModel.SelectedBlockedText => SelectedBlockedText.Resolve();
    string IServerModuleCatalogViewModel.SelectedFailureText => SelectedFailureText.Resolve();
    string IServerModuleCatalogViewModel.SelectedDesiredPolicyText => SelectedDesiredPolicyText.Resolve();
    string IServerModuleCatalogViewModel.SelectedEffectivePolicyText => SelectedEffectivePolicyText.Resolve();
    ICommand IServerModuleCatalogViewModel.OpenPolicyCommand => OpenPolicyCommand;
    string IServerModuleCatalogViewModel.PolicyHint => PolicyHint.Resolve();
    string IServerModuleCatalogViewModel.ActionTargetText => ActionTargetText.Resolve();
    IReadOnlyList<IServerModuleActionRow> IServerModuleCatalogViewModel.ActionRows => ActionRows;
    IServerModuleFilterChoice IServerModuleCatalogViewModel.SelectedFilter
    {
        get => SelectedFilter;
        set
        {
            if (value is ServerModuleFilterChoice filter)
                SelectedFilter = filter;
        }
    }
    IServerModuleSelection? IServerModuleCatalogViewModel.SelectedRow
    {
        get => SelectedRow;
        set => SelectedRow = (ServerModuleSelection?)value;
    }

    string IServerModulePackages.PackagePlanPendingText => PackagePlanPendingText.Resolve();
    ICommand IServerModulePackages.ReopenPackagePlanCommand => ReopenPackagePlanCommand;
    ICommand IServerModulePackages.DiscardPackagePlanCommand => DiscardPackagePlanCommand;
    ICommand IServerModulePackages.OpenStorePageCommand => OpenStorePageCommand;
    string IServerModulePackages.PackageStatusText => PackageStatusText.Resolve();
    string IServerModulePackages.SelectedVersionStateText => SelectedVersionStateText.Resolve();
    ICommand IServerModulePackages.RollbackPackageCommand => RollbackPackageCommand;
    IReadOnlyList<IServerPackageOperationRow> IServerModulePackages.PackageOperationRows => PackageOperationRows;
    void IServerModulePackages.ReportPackageUnavailable() => PackageStatus = "server_modules.packages_unavailable";

    ICommand IServerModuleStore.RefreshCatalogsCommand => RefreshCatalogsCommand;
    IReadOnlyList<IServerModuleStoreSourceRow> IServerModuleStore.StoreSourceRows => StoreSourceRows;
    ICommand IServerModuleStore.SearchStoreCommand => SearchStoreCommand;
    string IServerModuleStore.StoreStatusText => StoreStatusText.Resolve();
    string IServerModuleStore.SelectedStoreTrustText => SelectedStoreTrustText.Resolve();
    string IServerModuleStore.SelectedStoreCompatibilityText => SelectedStoreCompatibilityText.Resolve();
    string IServerModuleStore.SelectedStoreBlockedText => SelectedStoreBlockedText.Resolve();
    ICommand IServerModuleStore.InstallStoreItemCommand => InstallStoreItemCommand;

    ICommand IServerModulesHeader.RefreshCommand => RefreshCommand;
    ICommand IServerModulesHeader.RestoreAllCommand => RestoreAllCommand;
    string IServerModulesHeader.StatusText => StatusText.Resolve();
    IReadOnlyList<IServerModulesTabItem> IServerModulesHeader.VisibleTabs => VisibleTabs;
    IServerModulesTabItem? IServerModulesHeader.SelectedTab
    {
        get => SelectedTab;
        set => SelectedTab = (ServerModulesTabItem?)value;
    }

    IEnumerable<IServerModuleHealthRow> IServerModuleSecurity.HealthRows => HealthRows;
    string IServerModuleSecurity.HealthSummaryText => HealthSummaryText.Resolve();
    string IServerModuleSecurity.HealthCheckedText => HealthCheckedText.Resolve();
    string IServerModuleSecurity.PrivilegeStateText => PrivilegeStateText.Resolve();
    string IServerModuleSecurity.ConsentCountText => ConsentCountText.Resolve();
    ICommand IServerModuleSecurity.CheckHealthCommand => CheckHealthCommand;
    ICommand IServerModuleSecurity.OpenPrivilegeReviewCommand => OpenPrivilegeReviewCommand;
    ICommand IServerModuleSecurity.OpenConsentEditorCommand => OpenConsentEditorCommand;

    public Func<string, string> Labels => key => LocalizedText.Get(key, $"[missing: {key}]");
    public RelaxKonOS.AppSDK.ISystemLanguage Language => App.Services.GetRequiredService<Services.LocalizationService>();
    Task IServerModulePlanReview.ApplyPlanAsync() => ApplyCommand.ExecuteAsync(null);
    Task IServerModulePlanReview.ApplyPackagePlanAsync() => ApplyPackagePlanCommand.ExecuteAsync(null);
    ICommand IServerModulePlanReview.DiscardPlanCommand => DiscardPlanCommand;
    ICommand IServerModulePlanReview.DiscardPackagePlanCommand => DiscardPackagePlanCommand;
    string IServerModulePlanReview.PlanActionText => PlanActionText.Resolve();
    string IServerModulePlanReview.PlanAddedText => PlanAddedText.Resolve();
    string IServerModulePlanReview.PlanBlockedText => PlanBlockedText.Resolve();
    string IServerModulePlanReview.PlanExpiresText => PlanExpiresText.Resolve();
    string IServerModulePlanReview.PlanRemovedText => PlanRemovedText.Resolve();
    string IServerModulePlanReview.PlanRestartText => PlanRestartText.Resolve();
    string IServerModulePlanReview.PlanTargetText => PlanTargetText.Resolve();
    string IServerModuleReview.StatusText => StatusText.Resolve();

    ICommand IServerModulePrivilegeReview.LoadPrivilegeCommand => LoadPrivilegeCommand;
    ICommand IServerModulePrivilegeReview.ApprovePrivilegeCommand => ApprovePrivilegeCommand;
    ICommand IServerModulePrivilegeReview.CancelPrivilegeCommand => CancelPrivilegeCommand;
    ICommand IServerModuleConsentReview.PrepareConsentCommand => PrepareConsentCommand;
    ICommand IServerModuleConsentReview.ApproveConsentCommand => ApproveConsentCommand;
    ICommand IServerModuleConsentReview.RefreshConsentsCommand => RefreshConsentsCommand;
    ICommand IServerModuleConsentReview.RevokeConsentCommand => RevokeConsentCommand;
    string IServerModuleConsentReview.ConsentCountText => ConsentCountText.Resolve();
    string IServerModuleConsentReview.ConsentModuleText => ConsentModuleText.Resolve();

    string IServerModulePolicyEditor.ActionTargetText => ActionTargetText.Resolve();
    string IServerModulePolicyEditor.PolicyHint => PolicyHint.Resolve();
    string IServerModulePolicyEditor.SelectedDesiredPolicyText => SelectedDesiredPolicyText.Resolve();
    string IServerModulePolicyEditor.SelectedEffectivePolicyText => SelectedEffectivePolicyText.Resolve();

    // ── Formatting helpers (shared with row records) ────────────────────────────────────────
    internal static LocalizedStatus ModuleDisplayName(ServerModuleDto module) => module.Id switch
    {
        "relaxkonos.terminal" => LocalizedStatus.Key("server_modules.module.terminal"),
        "relaxkonos.firewall" => LocalizedStatus.Key("server_modules.module.firewall"),
        "relaxkonos.system-performance" => LocalizedStatus.Key("server_modules.module.system_performance"),
        "relaxkonos.git" => LocalizedStatus.Key("server_modules.module.git"),
        "relaxkonos.tailscale" => LocalizedStatus.Key("server_modules.module.tailscale"),
        "relaxkonos.docker" => LocalizedStatus.Key("server_modules.module.docker"),
        "relaxkonos.certificates" => LocalizedStatus.Key("server_modules.module.certificates"),
        "relaxkonos.webserver" => LocalizedStatus.Key("server_modules.module.web_server"),
        "relaxkonos.proxy" => LocalizedStatus.Key("server_modules.module.proxy"),
        _ => string.IsNullOrWhiteSpace(module.Name) ? LocalizedStatus.Literal(module.Id) : LocalizedStatus.Literal(module.Name),
    };
    internal static string VersionOf(ServerModuleDto module) =>
        module.InstalledVersion ?? module.EffectiveVersion ?? module.DesiredVersion ?? "—";
    internal static (LocalizedStatus Text, string Tone) DescribeModule(ServerModuleDto module)
    {
        if (module.RecoveryState == "host-recovery") return (LocalizedStatus.Key("server_modules.state.recovery"), "warn");
        switch (module.DesiredEnabled)
        {
            case false when !module.EffectiveEnabled:
                return (LocalizedStatus.Key("server_modules.state.disabled"), "idle");
            case true when !module.EffectiveEnabled:
                return (LocalizedStatus.Key("server_modules.state.pending_enable"), "warn");
            case false when module.EffectiveEnabled:
                return (LocalizedStatus.Key("server_modules.state.pending_disable"), "warn");
        }

        if (module.RestartRequired) return (LocalizedStatus.Key("server_modules.state.pending_restart"), "warn");
        return module.Residency?.State switch
        {
            "active" => (LocalizedStatus.Key("server_modules.state.loaded"), "ok"),
            "resident" => (LocalizedStatus.Key("server_modules.state.resident"), "ok"),
            "loading" => (LocalizedStatus.Key("server_modules.state.loading"), "warn"),
            "draining" => (LocalizedStatus.Key("server_modules.state.draining"), "warn"),
            "unloading" => (LocalizedStatus.Key("server_modules.state.unloading"), "warn"),
            "dormant" => (LocalizedStatus.Key("server_modules.state.dormant"), "idle"),
            "faulted" => (LocalizedStatus.Key("server_modules.state.faulted"), "bad"),
            null => (LocalizedStatus.Key("server_modules.state.unknown"), "idle"),
            _ => (LocalizedStatus.Literal(module.Residency!.State), "idle"),
        };
    }
    internal static LocalizedStatus ResidencyStateText(string state) => state switch
    {
        "active" => LocalizedStatus.Key("server_modules.state.loaded"),
        "resident" => LocalizedStatus.Key("server_modules.state.resident"),
        "loading" => LocalizedStatus.Key("server_modules.state.loading"),
        "draining" => LocalizedStatus.Key("server_modules.state.draining"),
        "unloading" => LocalizedStatus.Key("server_modules.state.unloading"),
        "dormant" => LocalizedStatus.Key("server_modules.state.dormant"),
        "faulted" => LocalizedStatus.Key("server_modules.state.faulted"),
        _ => LocalizedStatus.Literal(state),
    };
    internal static LocalizedStatus StatusLabel(string? status) => string.IsNullOrWhiteSpace(status)
        ? LocalizedStatus.Literal("—")
        : LocalizedStatus.Key("server_modules.status." + status, status);
    internal static LocalizedStatus StoreSourceStatus(string? status) => string.IsNullOrWhiteSpace(status)
        ? LocalizedStatus.Literal("—")
        : LocalizedStatus.Key("server_modules.store_source." + status, status);
    internal static LocalizedStatus PackageActionText(string action) => action switch
    {
        "install" => LocalizedStatus.Key("server_modules.package_action.install"),
        "update" => LocalizedStatus.Key("server_modules.package_action.update"),
        "rollback" => LocalizedStatus.Key("server_modules.package_action.rollback"),
        _ => LocalizedStatus.Literal(action),
    };
    internal static LocalizedStatus PackagingText(string value) => value switch
    {
        "bundled" => LocalizedStatus.Key("server_modules.packaging.bundled"),
        "independent" => LocalizedStatus.Key("server_modules.packaging.independent"),
        _ => LocalizedStatus.Literal(value),
    };
    internal static LocalizedStatus OwnerText(string value) => value switch
    {
        "managed" => LocalizedStatus.Key("server_modules.owner.managed"),
        "deployment" => LocalizedStatus.Key("server_modules.owner.deployment"),
        _ => LocalizedStatus.Literal(value),
    };
    internal static LocalizedStatus TrustText(string value) => value switch
    {
        "host" => LocalizedStatus.Key("server_modules.trust.host"),
        "developer" => LocalizedStatus.Key("server_modules.trust.developer"),
        _ => LocalizedStatus.Literal(value),
    };
    internal static LocalizedStatus ReleaseLevelText(string value) => value switch
    {
        "objects" => LocalizedStatus.Key("server_modules.release.objects"),
        "process" => LocalizedStatus.Key("server_modules.release.process"),
        "none" => LocalizedStatus.Key("server_modules.release.none"),
        _ => LocalizedStatus.Literal(value),
    };
    private static LocalizedStatus PolicyValue(ServerModuleResidencyPolicyDto? policy) => policy is null
        ? LocalizedStatus.Literal("—")
        : LocalizedStatus.Format("server_modules.residency.policy_value",
            LocalizedStatus.Key("server_modules.strategy." + policy.Strategy, policy.Strategy), policy.IdleGraceSeconds);
    private static string FormatTime(DateTimeOffset? value) =>
        value?.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) ?? "—";
    private static string ShortDigest(string? digest) =>
        string.IsNullOrWhiteSpace(digest) ? "—" : digest.Length <= 16 ? digest : digest[..16];
    private static LocalizedStatus StatusMessage(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return LocalizedStatus.Literal("");
        return value.StartsWith("server_modules.", StringComparison.Ordinal)
            ? LocalizedStatus.Key(value) : ExplainProblem(value);
    }
    private static bool IsOnlyForbidden(ServerModuleDto module) =>
        module.AllowedActions is { Count: > 0 } actions
        && actions.All(action => !action.Allowed && action.BlockedBy.Count > 0
            && action.BlockedBy.All(blocker => blocker.ProblemCode == "module-forbidden"));

    internal static LocalizedStatus ExplainProblem(string? code, string? moduleId = null)
    {
        if (string.IsNullOrWhiteSpace(code)) return LocalizedStatus.Literal("");
        var text = code switch
        {
            "module-bundled-not-removable" => LocalizedStatus.Key("server_modules.problem.module_bundled_not_removable"),
            "module-package-install-required" => LocalizedStatus.Key("server_modules.problem.module_package_install_required"),
            "module-remove-disable-first" => LocalizedStatus.Key("server_modules.problem.module_remove_disable_first"),
            "module-remove-restart-required" => LocalizedStatus.Key("server_modules.problem.module_remove_restart_required"),
            "module-remove-recovery-required" => LocalizedStatus.Key("server_modules.problem.module_remove_recovery_required"),
            "module-package-plan-target-changed" => LocalizedStatus.Key("server_modules.problem.module_package_plan_target_changed"),
            "module-forbidden" => LocalizedStatus.Key("server_modules.problem.module_forbidden"),
            "module-configuration-read-only" => LocalizedStatus.Key("server_modules.problem.module_configuration_read_only"),
            "module-recovery-mode" => LocalizedStatus.Key("server_modules.problem.module_recovery_mode"),
            "module-recovery-blocked" => LocalizedStatus.Key("server_modules.problem.module_recovery_blocked"),
            "module-host-update-rolled-back" => LocalizedStatus.Key("server_modules.problem.module_host_update_rolled_back"),
            "module-host-rollback-start-failed" => LocalizedStatus.Key("server_modules.problem.module_host_rollback_start_failed"),
            "module-host-cleanup-unconfirmed" => LocalizedStatus.Key("server_modules.problem.module_host_cleanup_unconfirmed"),
            "module-active-work" => LocalizedStatus.Key("server_modules.problem.module_active_work"),
            "module-policy-keeps-loaded" => LocalizedStatus.Key("server_modules.problem.module_policy_keeps_loaded"),
            "module-resident-work-owner" => LocalizedStatus.Key("server_modules.problem.module_resident_work_owner"),
            "module-resident-dependent" => LocalizedStatus.Key("server_modules.problem.module_resident_dependent"),
            "module-disabled" => LocalizedStatus.Key("server_modules.problem.module_disabled"),
            "module-pending-disable" => LocalizedStatus.Key("server_modules.problem.module_pending_disable"),
            "module-desktop-dependency-blocked" => LocalizedStatus.Key("server_modules.problem.module_desktop_dependency_blocked"),
            "module-dependency-blocked" => LocalizedStatus.Key("server_modules.problem.module_dependency_blocked"),
            "module-action-unsupported" => LocalizedStatus.Key("server_modules.problem.module_action_unsupported"),
            "module-not-found" => LocalizedStatus.Key("server_modules.problem.module_not_found"),
            "module-state-unavailable" => LocalizedStatus.Key("server_modules.problem.module_state_unavailable"),
            "module-revision-conflict" => LocalizedStatus.Key("server_modules.problem.module_revision_conflict"),
            "module-plan-expired" => LocalizedStatus.Key("server_modules.problem.module_plan_expired"),
            "module-server-mismatch" => LocalizedStatus.Key("server_modules.problem.module_server_mismatch"),
            "module-effective-target-mismatch" => LocalizedStatus.Key("server_modules.problem.module_effective_target_mismatch"),
            "module-response-invalid" => LocalizedStatus.Key("server_modules.problem.module_response_invalid"),
            "module-reference-unavailable" => LocalizedStatus.Key("server_modules.problem.module_reference_unavailable"),
            "module-operation-interrupted" => LocalizedStatus.Key("server_modules.problem.module_operation_interrupted"),
            "module-idempotency-conflict" => LocalizedStatus.Key("server_modules.problem.module_idempotency_conflict"),
            "module.privilege_plan_expired" => LocalizedStatus.Key("server_modules.problem.module_privilege_plan_expired"),
            "module.privilege_plan_not_found" => LocalizedStatus.Key("server_modules.problem.module_privilege_plan_not_found"),
            "module.privilege_consent_invalid" => LocalizedStatus.Key("server_modules.problem.module_privilege_consent_invalid"),
            "module-session-changed" => LocalizedStatus.Key("server_modules.problem.module_session_changed"),
            "module-package-quarantined" => LocalizedStatus.Key("server_modules.problem.module_package_quarantined"),
            "module-host-code-trust-required" => LocalizedStatus.Key("server_modules.problem.module_host_code_trust_required"),
            "module-host-trust-revoked" => LocalizedStatus.Key("server_modules.problem.module_host_trust_revoked"),
            "module-package-trust-invalid" => LocalizedStatus.Key("server_modules.problem.module_package_trust_invalid"),
            "module-package-load-failed" => LocalizedStatus.Key("server_modules.problem.module_package_load_failed"),
            "module-package-source-not-accepted" => LocalizedStatus.Key("server_modules.problem.module_package_source_not_accepted"),
            "module-package-release-revoked" => LocalizedStatus.Key("server_modules.problem.module_package_release_revoked"),
            "module-package-rid-mismatch" => LocalizedStatus.Key("server_modules.problem.module_package_rid_mismatch"),
            "module-package-host-api-incompatible" => LocalizedStatus.Key("server_modules.problem.module_package_host_api_incompatible"),
            "module-package-module-id-conflict" or "module-package-execution-contract" or "module-package-database-runtime-files-missing" =>
                LocalizedStatus.Key("server_modules.problem.module_package_module_id_conflict"),
            "module-package-artifact-verification-required" => LocalizedStatus.Key("server_modules.problem.module_package_artifact_verification_required"),
            "module-package-dependency-verification-required" => LocalizedStatus.Key("server_modules.problem.module_package_dependency_verification_required"),
            "module-package-actions-unsupported" => LocalizedStatus.Key("server_modules.problem.module_package_actions_unsupported"),
            "module-packaging-bundled" => LocalizedStatus.Key("server_modules.problem.module_packaging_bundled"),
            "module-package-installer-api-unavailable" => LocalizedStatus.Key("server_modules.problem.module_package_installer_api_unavailable"),
            "module-wake-overloaded" => LocalizedStatus.Key("server_modules.problem.module_wake_overloaded"),
            "module-load-failed" => LocalizedStatus.Key("server_modules.problem.module_load_failed"),
            "module-wake-timeout" => LocalizedStatus.Key("server_modules.problem.module_wake_timeout"),
            "module-host-stopping" => LocalizedStatus.Key("server_modules.problem.module_host_stopping"),
            "module-release-blocked" => LocalizedStatus.Key("server_modules.problem.module_release_blocked"),
            "module-stream-cleanup-failed" => LocalizedStatus.Key("server_modules.problem.module_stream_cleanup_failed"),
            "module-background-work-failed" => LocalizedStatus.Key("server_modules.problem.module_background_work_failed"),
            _ => LocalizedStatus.Literal(code),
        };
        return moduleId is null ? text : LocalizedStatus.Format("server_modules.problem.with_module", text, moduleId);
    }
}
