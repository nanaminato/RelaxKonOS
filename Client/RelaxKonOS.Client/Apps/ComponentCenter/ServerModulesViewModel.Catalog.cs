using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Client.Apps.ComponentCenter;

public sealed partial class ServerModulesViewModel
{
    // ── Counts and catalog ───────────────────────────────────────────────────────────────────
    public int InstalledCount => Modules.Count;
    public int EnabledCount => Modules.Count(module => module.EffectiveEnabled);
    public int LoadedCount => Modules.Count(module => module.Residency?.State is "active" or "resident" or "loading");
    public int PendingRestartCount => Modules.Count(module => module.RestartRequired);
    public bool HasModules => Modules.Count > 0;
    public LocalizedStatus StatusText => StatusMessage(Status);
    public bool HasStatus => !string.IsNullOrWhiteSpace(Status);
    public string ServiceIdText => Modules.Select(module => module.ServiceId).FirstOrDefault(id => !string.IsNullOrEmpty(id)) ?? "—";
    public bool HasServiceId => ServiceIdText != "—";
    public bool IsHostRecovery => Modules.Any(module => module.RecoveryState == "host-recovery");

    public IEnumerable<ServerModuleSelection> VisibleModules => _rows.Where(Matches);
    public bool HasVisibleModules => VisibleModules.Any();
    public bool IsFilteredEmpty => _rows.Count > 0 && !VisibleModules.Any();
    private bool Matches(ServerModuleSelection row)
    {
        var fact = row.Fact;
        var query = Search.Trim();
        if (query.Length > 0
            && !fact.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
            && !(fact.Name?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
            && !ModuleDisplayName(fact).Resolve().Contains(query, StringComparison.OrdinalIgnoreCase)) return false;
        return SelectedFilter.Filter switch
        {
            ServerModuleFilter.Enabled => fact.DesiredEnabled,
            ServerModuleFilter.Disabled => !fact.DesiredEnabled,
            ServerModuleFilter.PendingRestart => fact.RestartRequired,
            _ => true,
        };
    }
    public LocalizedStatus ListEmptyText => Busy && !HasModules
        ? LocalizedStatus.Key("server_modules.list.loading")
        : !HasModules ? LocalizedStatus.Key("server_modules.list.empty")
        : IsFilteredEmpty ? LocalizedStatus.Key("server_modules.list.empty_filtered")
        : LocalizedStatus.Literal("");
    public bool ShowListEmpty => !string.IsNullOrEmpty(ListEmptyText.Resolve());
    private void SyncSelectedRow()
    {
        var row = _rows.FirstOrDefault(candidate => candidate.Fact.Id == Selected?.Id && Matches(candidate));
        if (!ReferenceEquals(SelectedRow, row)) SelectedRow = row;
    }
    partial void OnSearchChanged(string value)
    {
        OnPropertyChanged(nameof(VisibleModules));
        OnPropertyChanged(nameof(HasVisibleModules));
        OnPropertyChanged(nameof(IsFilteredEmpty));
        OnPropertyChanged(nameof(ShowListEmpty));
        OnPropertyChanged(nameof(ListEmptyText));
        SyncSelectedRow();
    }

    public int SelectedCount => _rows.Count(row => row.IsSelected);
    public bool HasSelection => SelectedCount > 0;
    [RelayCommand] private void ClearSelection()
    {
        _suppressSelectionNotify = true;
        try { foreach (var row in _rows) row.IsSelected = false; }
        finally { _suppressSelectionNotify = false; }
        Plan = null;
        Notify();
    }
    public LocalizedStatus SelectionText => LocalizedStatus.Format("server_modules.selected_count", SelectedCount);

    public void LocateModule(string? moduleId)
    {
        _requestedModuleId = moduleId;
        Search = ""; SelectedFilter = FilterItems[0];
        if (moduleId is not null) SelectedRow = _rows.FirstOrDefault(x => x.Fact.Id == moduleId);
        if (!Busy) _ = RefreshCommand.ExecuteAsync(null);
    }

    // ── Selected module facts ────────────────────────────────────────────────────────────────
    public bool HasSelectedModule => Selected is not null;
    public LocalizedStatus SelectedTitle => Selected is { } module ? ModuleDisplayName(module) : LocalizedStatus.Key("server_modules.select_module");
    public string SelectedId => Selected?.Id ?? "";
    public LocalizedStatus SelectedStatusText => Selected is { } module ? DescribeModule(module).Text : LocalizedStatus.Literal("");
    private string SelectedTone => Selected is { } module ? DescribeModule(module).Tone : "";
    public bool SelectedToneOk => SelectedTone == "ok";
    public bool SelectedToneWarn => SelectedTone == "warn";
    public bool SelectedToneBad => SelectedTone == "bad";
    public string SelectedVersionText => Selected is { } module ? VersionOf(module) : "—";
    public bool SelectedReadOnly => Selected is { } module && IsOnlyForbidden(module);
    public bool ShowSelectedReadOnly => SelectedReadOnly && !IsReadOnly;

    public string SelectedInstalledVersionText => Selected?.InstalledVersion ?? "—";
    public string SelectedDesiredVersionText => Selected?.DesiredVersion ?? "—";
    public string SelectedEffectiveVersionText => Selected?.EffectiveVersion ?? "—";
    public LocalizedStatus SelectedPackagingText => Selected is { } module ? PackagingText(module.Packaging) : LocalizedStatus.Literal("—");
    public string SelectedSourceText => Selected?.SourceId ?? "—";
    public LocalizedStatus SelectedTrustText => Selected is { } module ? TrustText(module.TrustState) : LocalizedStatus.Literal("—");
    public LocalizedStatus SelectedOwnerText => Selected is { } module
        ? module.ConfigurationWritable ? OwnerText(module.ConfigurationOwner)
            : LocalizedStatus.Format("server_modules.owner.read_only_value", OwnerText(module.ConfigurationOwner))
        : LocalizedStatus.Literal("—");
    public string SelectedGenerationText => Selected?.ProcessGeneration ?? "—";
    public string SelectedRidText => Selected?.Rid ?? "—";
    public string SelectedHostApiText => Selected?.HostApiRequirement ?? "—";
    public LocalizedStatus SelectedReleaseLevelText => Selected is { } module ? ReleaseLevelText(module.ResourceReleaseLevel) : LocalizedStatus.Literal("—");

    public IReadOnlyList<string> SelectedCapabilities => Selected?.Capabilities ?? [];
    public bool HasSelectedCapabilities => SelectedCapabilities.Count > 0;
    public IReadOnlyList<string> SelectedRequires => Selected?.Requires ?? [];
    public bool HasSelectedRequires => SelectedRequires.Count > 0;
    public IReadOnlyList<string> SelectedRequiredBy => Selected?.RequiredBy ?? [];
    public bool HasSelectedRequiredBy => SelectedRequiredBy.Count > 0;
    public IReadOnlyList<string> SelectedOrphanedWork => Selected?.OrphanedWork ?? [];
    public bool HasSelectedOrphanedWork => SelectedOrphanedWork.Count > 0;

    public bool SelectedHasResidency => Selected?.Residency is not null;
    public LocalizedStatus SelectedResidencyStateText => Selected?.Residency is { } residency
        ? ResidencyStateText(residency.State)
        : LocalizedStatus.Key(Selected?.EffectiveEnabled == true ? "server_modules.residency.unknown" : "server_modules.residency.disabled");
    public bool SelectedResidencyToneOk => Selected?.Residency?.State is "active" or "resident";
    public bool SelectedResidencyToneWarn => Selected?.Residency?.State is "loading" or "draining" or "unloading";
    public bool SelectedResidencyToneBad => Selected?.Residency?.State == "faulted";
    public bool SelectedResidencyToneIdle => Selected?.Residency is null || Selected?.Residency?.State is "dormant";
    public string SelectedLeasesText => (Selected?.Residency?.ActiveLeases ?? 0).ToString(CultureInfo.CurrentCulture);
    public LocalizedStatus SelectedReleasableText => LocalizedStatus.Key(Selected?.Residency?.Releasable == true
        ? "server_modules.residency.releasable" : "server_modules.residency.not_releasable");
    public string SelectedLastUsedText => FormatTime(Selected?.Residency?.LastUsedAt);
    public string SelectedLastReleasedText => FormatTime(Selected?.Residency?.LastReleasedAt);
    public string SelectedWakeText => Selected?.Residency?.LastWakeMilliseconds is { } milliseconds
        ? string.Format(CultureInfo.CurrentCulture, "{0:0} ms", milliseconds) : "—";
    public bool HasSelectedBlocked => !string.IsNullOrWhiteSpace(Selected?.Residency?.BlockedBy);
    public LocalizedStatus SelectedBlockedText => ExplainProblem(Selected?.Residency?.BlockedBy);
    public bool HasSelectedFailure => !string.IsNullOrWhiteSpace(Selected?.Residency?.Failure);
    public LocalizedStatus SelectedFailureText => ExplainProblem(Selected?.Residency?.Failure);

    public LocalizedStatus SelectedDesiredPolicyText => PolicyValue(Selected?.DesiredResidencyPolicy);
    public LocalizedStatus SelectedEffectivePolicyText => PolicyValue(Selected?.EffectiveResidencyPolicy);
    public LocalizedStatus PolicyHint
    {
        get
        {
            if (!CanManage) return LocalizedStatus.Key("server_modules.action.read_only");
            var admission = Selected?.AllowedActions?.FirstOrDefault(action => action.Action == ServerModuleAction.SetResidencyPolicy);
            if (admission is { Allowed: true }) return LocalizedStatus.Key("server_modules.policy_hint");
            var blocker = admission?.BlockedBy.FirstOrDefault();
            return blocker is null ? LocalizedStatus.Key("server_modules.action.admission_unknown")
                : ExplainProblem(blocker.ProblemCode, blocker.ModuleId);
        }
    }

    [RelayCommand] private async Task RefreshAsync() => await Run(async () =>
    {
        // Clear before reading: failed refreshes show unknown instead of stale successful facts.
        var selectedId = Selected?.Id;
        Modules = []; Selected = null; Plan = null;
        Modules = await client.ReadAsync();
        Selected = Modules.FirstOrDefault(x => x.Id == (_requestedModuleId ?? selectedId))
            ?? (_requestedModuleId is null ? Modules.FirstOrDefault() : null);
        if (_requestedModuleId is not null && Selected is null) Status = "module-not-found";
        if (Selected is not null) _requestedModuleId = null;
        SelectedRow = _rows.FirstOrDefault(x => x.Fact.Id == Selected?.Id);
        if (Modules.Count > 0 && Modules.All(module => module.AllowedActions?.All(action => action.BlockedBy.Any(reason => reason.ProblemCode == "module-forbidden")) == true))
            OperationText = "";
        else
        {
            var history = await client.HistoryAsync();
            OperationText = string.Join("\n", history.Items.Select(x =>
                $"{x.OperationId} · {LocalizedText.Get("server_modules.operation.state." + x.State)}"
                + (x.ProblemCode is null ? "" : " · " + ExplainProblem(x.ProblemCode).Resolve())));
        }
        if (references is not null && connectionId is not null && Modules.Count > 0)
            foreach (var original in references.Read(connectionId, actor))
            {
                if (original.ServiceId != Modules[0].ServiceId) throw new InvalidOperationException("module-server-mismatch");
                var result = await client.PlanStatusAsync(original.PlanId);
                if (System.Text.Json.JsonSerializer.Serialize(result.Plan.Target, RelaxKonOSJsonOptions.Default)
                    != System.Text.Json.JsonSerializer.Serialize(original.Target, RelaxKonOSJsonOptions.Default))
                    throw new InvalidOperationException("module-response-invalid");
                if (result.Operation is { } recovered)
                {
                    OperationText += "\n" + DescribeOperation(recovered);
                    if (Pending(recovered)) { _operationId = recovered.OperationId; _operationPending = true; }
                    switch (recovered.State)
                    {
                        case ServerModuleOperationState.Failed:
                        case ServerModuleOperationState.Succeeded when MatchesTarget(original, recovered):
                            references.Resolve(connectionId, actor, original.PlanId);
                            break;
                        case ServerModuleOperationState.Succeeded:
                            Status = "module-effective-target-mismatch";
                            break;
                    }
                }
                else OperationText += $"\n{original.PlanId} · {LocalizedText.Get("server_modules.unsubmitted")}";
            }
        if (_operationId is { } id)
        {
            var operation = await client.OperationAsync(id);
            OperationText = $"{id} · {LocalizedText.Get("server_modules.operation.state." + operation.State)}" + "\n" + OperationText;
        }
        await RefreshPackageFactsAsync();
        Notify();
    });
}
