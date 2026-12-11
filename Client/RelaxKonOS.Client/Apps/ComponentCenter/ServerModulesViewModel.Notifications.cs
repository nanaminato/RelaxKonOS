using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Client.Apps.ComponentCenter;

public sealed partial class ServerModulesViewModel
{
    public void Notify()
    {
        OnPropertyChanged(nameof(InstalledCount));
        OnPropertyChanged(nameof(EnabledCount));
        OnPropertyChanged(nameof(LoadedCount));
        OnPropertyChanged(nameof(PendingRestartCount));
        OnPropertyChanged(nameof(HasModules));
        OnPropertyChanged(nameof(ServiceIdText));
        OnPropertyChanged(nameof(HasServiceId));
        OnPropertyChanged(nameof(IsHostRecovery));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(HasStatus));
        OnPropertyChanged(nameof(IsReadOnly));
        if (IsReadOnly && SelectedTab?.Tab != ServerModulesTab.Modules) SelectedTab = Tabs[0];
        else if (SelectedTab is null) SelectedTab = Tabs[0];
        OnPropertyChanged(nameof(VisibleTabs));
        OnPropertyChanged(nameof(CanManage));
        OnPropertyChanged(nameof(HasSelectedModule));
        OnPropertyChanged(nameof(SelectedTitle));
        OnPropertyChanged(nameof(SelectedId));
        OnPropertyChanged(nameof(SelectedStatusText));
        OnPropertyChanged(nameof(SelectedToneOk));
        OnPropertyChanged(nameof(SelectedToneWarn));
        OnPropertyChanged(nameof(SelectedToneBad));
        OnPropertyChanged(nameof(SelectedVersionText));
        OnPropertyChanged(nameof(SelectedReadOnly));
        OnPropertyChanged(nameof(ShowSelectedReadOnly));
        OnPropertyChanged(nameof(SelectedInstalledVersionText));
        OnPropertyChanged(nameof(SelectedDesiredVersionText));
        OnPropertyChanged(nameof(SelectedEffectiveVersionText));
        OnPropertyChanged(nameof(SelectedPackagingText));
        OnPropertyChanged(nameof(SelectedSourceText));
        OnPropertyChanged(nameof(SelectedTrustText));
        OnPropertyChanged(nameof(SelectedOwnerText));
        OnPropertyChanged(nameof(SelectedGenerationText));
        OnPropertyChanged(nameof(SelectedRidText));
        OnPropertyChanged(nameof(SelectedHostApiText));
        OnPropertyChanged(nameof(SelectedReleaseLevelText));
        OnPropertyChanged(nameof(SelectedCapabilities));
        OnPropertyChanged(nameof(HasSelectedCapabilities));
        OnPropertyChanged(nameof(SelectedRequires));
        OnPropertyChanged(nameof(HasSelectedRequires));
        OnPropertyChanged(nameof(SelectedRequiredBy));
        OnPropertyChanged(nameof(HasSelectedRequiredBy));
        OnPropertyChanged(nameof(SelectedOrphanedWork));
        OnPropertyChanged(nameof(HasSelectedOrphanedWork));
        OnPropertyChanged(nameof(SelectedHasResidency));
        OnPropertyChanged(nameof(SelectedResidencyStateText));
        OnPropertyChanged(nameof(SelectedResidencyToneOk));
        OnPropertyChanged(nameof(SelectedResidencyToneWarn));
        OnPropertyChanged(nameof(SelectedResidencyToneBad));
        OnPropertyChanged(nameof(SelectedResidencyToneIdle));
        OnPropertyChanged(nameof(SelectedLeasesText));
        OnPropertyChanged(nameof(SelectedReleasableText));
        OnPropertyChanged(nameof(SelectedLastUsedText));
        OnPropertyChanged(nameof(SelectedLastReleasedText));
        OnPropertyChanged(nameof(SelectedWakeText));
        OnPropertyChanged(nameof(HasSelectedBlocked));
        OnPropertyChanged(nameof(SelectedBlockedText));
        OnPropertyChanged(nameof(HasSelectedFailure));
        OnPropertyChanged(nameof(SelectedFailureText));
        OnPropertyChanged(nameof(SelectedDesiredPolicyText));
        OnPropertyChanged(nameof(SelectedEffectivePolicyText));
        OnPropertyChanged(nameof(PolicyHint));
        OnPropertyChanged(nameof(ActionTargetText));
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(SelectionText));
        OnPropertyChanged(nameof(HasPlan));
        OnPropertyChanged(nameof(PlanRequiresRestart));
        OnPropertyChanged(nameof(PlanIsRemoval));
        OnPropertyChanged(nameof(PlanActionText));
        OnPropertyChanged(nameof(PlanTargetText));
        OnPropertyChanged(nameof(PlanAddedText));
        OnPropertyChanged(nameof(PlanRemovedText));
        OnPropertyChanged(nameof(PlanRestartText));
        OnPropertyChanged(nameof(PlanExpiresText));
        OnPropertyChanged(nameof(HasPlanBlockers));
        OnPropertyChanged(nameof(PlanBlockedText));
        OnPropertyChanged(nameof(PlanServiceText));
        OnPropertyChanged(nameof(PlanPendingText));
        OnPropertyChanged(nameof(PackagePlanPendingText));
        OnPropertyChanged(nameof(CanReviewPolicy));
        OnPropertyChanged(nameof(ShowStoreFirstRun));
        OnPropertyChanged(nameof(ShowStoreSearchHint));
        OnPropertyChanged(nameof(ShowStoreSourcesEmpty));
        OnPropertyChanged(nameof(HasOperation));
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(CanEnable));
        OnPropertyChanged(nameof(CanDisable));
        OnPropertyChanged(nameof(CanRemove));
        OnPropertyChanged(nameof(CanWake));
        OnPropertyChanged(nameof(CanSleep));
        OnPropertyChanged(nameof(CanSetPolicy));
        OnPropertyChanged(nameof(CanEditPolicy));
        OnPropertyChanged(nameof(CanApplyPackagePlan));
        OnPropertyChanged(nameof(CanDiscardPlan));
        OnPropertyChanged(nameof(CanDiscardPackagePlan));
        OnPropertyChanged(nameof(CanRollbackPackage));
        OnPropertyChanged(nameof(CanInstallStoreItem));
        OnPropertyChanged(nameof(CanRestoreAll));
        OnPropertyChanged(nameof(CanLoadPrivilege));
        OnPropertyChanged(nameof(CanApprovePrivilege));
        OnPropertyChanged(nameof(CanCancelPrivilege));
        OnPropertyChanged(nameof(CanPrepareConsent));
        OnPropertyChanged(nameof(CanApproveConsent));
        OnPropertyChanged(nameof(CanRevokeConsent));
        RebuildActionRows();
        EnableCommand.NotifyCanExecuteChanged(); DisableCommand.NotifyCanExecuteChanged(); ApplyCommand.NotifyCanExecuteChanged();
        WakeCommand.NotifyCanExecuteChanged(); SleepCommand.NotifyCanExecuteChanged(); RemoveCommand.NotifyCanExecuteChanged();
        SetPolicyCommand.NotifyCanExecuteChanged(); ApplyPackagePlanCommand.NotifyCanExecuteChanged();
        DiscardPlanCommand.NotifyCanExecuteChanged(); DiscardPackagePlanCommand.NotifyCanExecuteChanged();
        RollbackPackageCommand.NotifyCanExecuteChanged(); InstallStoreItemCommand.NotifyCanExecuteChanged();
        RestoreAllCommand.NotifyCanExecuteChanged();
        ReviewPlanCommand.NotifyCanExecuteChanged();
        ReopenPackagePlanCommand.NotifyCanExecuteChanged();
        OpenPolicyCommand.NotifyCanExecuteChanged();
        LoadPrivilegeCommand.NotifyCanExecuteChanged();
        ApprovePrivilegeCommand.NotifyCanExecuteChanged();
        CancelPrivilegeCommand.NotifyCanExecuteChanged();
        PrepareConsentCommand.NotifyCanExecuteChanged();
        ApproveConsentCommand.NotifyCanExecuteChanged();
        RevokeConsentCommand.NotifyCanExecuteChanged();
    }

    // ── Property change wiring ──────────────────────────────────────────────────────────────
    partial void OnSelectedChanged(ServerModuleDto? value)
    {
        ClearConsentReview();
        Plan = null;
        if (value?.DesiredResidencyPolicy is { } policy)
        {
            PolicyChoice = PolicyChoices.FirstOrDefault(choice => choice.Value == policy.Strategy) ?? PolicyChoices[1];
            IdleGraceSeconds = policy.IdleGraceSeconds;
        }
        var row = _rows.FirstOrDefault(x => x.Fact.Id == value?.Id);
        if (!ReferenceEquals(SelectedRow, row)) SelectedRow = row;
        Notify();
        _ = RefreshSelectedVersionsAsync();
    }
    partial void OnSelectedRowChanged(ServerModuleSelection? value)
    {
        // Filtering may remove the selected row from the list; keep the detail pane on the module
        // the user was reading instead of turning the search box into a context reset.
        if (value is not null && !ReferenceEquals(Selected, value.Fact)) Selected = value.Fact;
    }
    partial void OnModulesChanged(IReadOnlyList<ServerModuleDto> value)
    {
        _rows = value.Select(module => new ServerModuleSelection(module, () =>
        {
            if (_suppressSelectionNotify) return;
            Plan = null; Notify();
        })).ToArray();
        var keep = Selected?.Id;
        var next = keep is null ? null : value.FirstOrDefault(module => module.Id == keep);
        if (!ReferenceEquals(next, Selected)) Selected = next;
        SelectedRow = _rows.FirstOrDefault(x => x.Fact.Id == Selected?.Id);
        OnPropertyChanged(nameof(VisibleModules)); OnPropertyChanged(nameof(HasVisibleModules));
        OnPropertyChanged(nameof(IsFilteredEmpty)); OnPropertyChanged(nameof(ShowListEmpty));
        OnPropertyChanged(nameof(ListEmptyText));
        Notify();
    }
    partial void OnStatusChanged(string value)
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(HasStatus));
    }
    partial void OnBusyChanged(bool value) => Notify();
    partial void OnPlanChanged(ServerModulePlanDto? value) { Notify(); }
    partial void OnOperationTextChanged(string value) => OnPropertyChanged(nameof(HasOperation));
    partial void OnInstalledPackagesChanged(IReadOnlyList<ServerInstalledModuleDto> value)
    {
        OnPropertyChanged(nameof(HasInstalledPackages)); Notify();
    }
    partial void OnSelectedVersionsChanged(IReadOnlyList<ServerInstalledModuleDto> value)
    {
        OnPropertyChanged(nameof(HasSelectedVersions));
        if (SelectedPackageVersion is null || !value.Any(module => module.ModuleId == SelectedPackageVersion.ModuleId
                && module.Version == SelectedPackageVersion.Version))
            SelectedPackageVersion = value.FirstOrDefault(module => module.Active) ?? value.FirstOrDefault();
        Notify();
    }
    partial void OnSelectedPackageVersionChanged(ServerInstalledModuleDto? value)
    {
        OnPropertyChanged(nameof(HasSelectedVersion));
        OnPropertyChanged(nameof(SelectedVersionStateText));
        OnPropertyChanged(nameof(SelectedVersionReleaseText));
        OnPropertyChanged(nameof(SelectedVersionDigestText));
        OnPropertyChanged(nameof(SelectedVersionInstalledAtText));
        Notify();
    }
    partial void OnPackageOperationsChanged(IReadOnlyList<ServerPackageOperationDto> value)
    {
        PackageOperationRows = value.Select(operation => new ServerPackageOperationRow(operation)).ToArray();
        OnPropertyChanged(nameof(HasPackageOperations));
    }
    partial void OnPackagePlanChanged(ServerModulePackagePlanDto? value)
    {
        OnPropertyChanged(nameof(HasPackagePlan));
        OnPropertyChanged(nameof(PackagePlanTitle));
        OnPropertyChanged(nameof(PackagePlanSummary));
        OnPropertyChanged(nameof(PackagePlanModuleText));
        OnPropertyChanged(nameof(PackagePlanVersionText));
        OnPropertyChanged(nameof(PackagePlanPublisherText));
        OnPropertyChanged(nameof(PackagePlanRuntimeText));
        OnPropertyChanged(nameof(PackagePlanReleaseText));
        OnPropertyChanged(nameof(PackagePlanDigestText));
        OnPropertyChanged(nameof(PackagePlanExpiresText));
        OnPropertyChanged(nameof(PackagePlanPrivilegesText));
        OnPropertyChanged(nameof(HasPackagePlanPrivileges));
        OnPropertyChanged(nameof(PackagePlanPendingText));
        Notify();
    }
    partial void OnSelectedStoreItemChanged(ServerModuleStoreItemDto? value)
    {
        OnPropertyChanged(nameof(HasSelectedStoreItem));
        OnPropertyChanged(nameof(SelectedStoreModuleText));
        OnPropertyChanged(nameof(SelectedStoreVersionText));
        OnPropertyChanged(nameof(SelectedStoreSourceText));
        OnPropertyChanged(nameof(SelectedStorePublisherText));
        OnPropertyChanged(nameof(SelectedStoreTrustText));
        OnPropertyChanged(nameof(SelectedStoreCompatibilityText));
        OnPropertyChanged(nameof(SelectedStoreRidText));
        OnPropertyChanged(nameof(SelectedStoreArchiveText));
        OnPropertyChanged(nameof(SelectedStoreDigestText));
        OnPropertyChanged(nameof(SelectedStoreDependenciesText));
        OnPropertyChanged(nameof(SelectedStoreCapabilitiesText));
        OnPropertyChanged(nameof(HasSelectedStoreBlockers));
        OnPropertyChanged(nameof(SelectedStoreBlockedText));
        Notify();
    }
    partial void OnStoreSourcesChanged(IReadOnlyList<ServerModuleStoreSourceDto> value)
    {
        OnPropertyChanged(nameof(StoreSourceRows));
        OnPropertyChanged(nameof(HasStoreSources));
        OnPropertyChanged(nameof(ShowStoreSourcesEmpty));
        OnPropertyChanged(nameof(ShowStoreFirstRun));
    }
    partial void OnStoreItemsChanged(IReadOnlyList<ServerModuleStoreItemDto> value)
    {
        OnPropertyChanged(nameof(HasStoreItems));
        OnPropertyChanged(nameof(ShowStoreEmpty));
    }
    partial void OnCatalogRevisionChanged(string value) => OnPropertyChanged(nameof(HasCatalogRevision));
    partial void OnHealthReportChanged(ServerModuleHealthPageDto? value)
    {
        HealthRows = value?.Modules.Select(module => new ServerModuleHealthRow(module)).ToArray() ?? [];
        OnPropertyChanged(nameof(HasHealthReport));
        OnPropertyChanged(nameof(HealthSummaryText));
        OnPropertyChanged(nameof(HealthCheckedText));
        OnPropertyChanged(nameof(HealthToneOk));
        OnPropertyChanged(nameof(HealthToneBad));
    }
    partial void OnPackageStatusChanged(string value)
    {
        OnPropertyChanged(nameof(PackageStatusText));
        OnPropertyChanged(nameof(HasPackageStatus));
    }
    partial void OnStoreStatusChanged(string value)
    {
        OnPropertyChanged(nameof(StoreStatusText));
        OnPropertyChanged(nameof(HasStoreStatus));
        OnPropertyChanged(nameof(ShowStoreSearchHint));
    }
}
