using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Client.Apps.ComponentCenter;

public sealed partial class ServerModulesViewModel
{
    // ── Actions and plan ─────────────────────────────────────────────────────────────────────
    public IReadOnlyList<ServerModuleActionRow> ActionRows { get; private set; } = [];
    public LocalizedStatus ActionTargetText => _rows.Any(row => row.IsSelected)
        ? LocalizedStatus.Format("server_modules.detail.selection_target", SelectedCount)
        : Selected is { } module ? LocalizedStatus.Format("server_modules.detail.current_module", ModuleDisplayName(module))
        : LocalizedStatus.Key("server_modules.action.select_first");

    private IReadOnlyList<ServerModuleDto> Targets => _rows.Any(row => row.IsSelected)
        ? _rows.Where(row => row.IsSelected).Select(row => row.Fact).ToArray()
        : Selected is { } module ? [module] : [];

    public Func<string, IReadOnlyList<string>>? InstalledApplicationDependents { get; init; }

    private string[] RequiredByApplications(ServerModuleAction action, IEnumerable<string> ids) =>
        action is ServerModuleAction.Disable or ServerModuleAction.Remove && InstalledApplicationDependents is { } find
            ? ids.SelectMany(find).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray() : [];

    public bool CanEnable => CanPreview(ServerModuleAction.Enable) && Targets.Any(module => !module.DesiredEnabled);
    public bool CanDisable => CanPreview(ServerModuleAction.Disable) && Targets.Any(module => module.DesiredEnabled);
    public bool CanRemove => Targets.Count == 1 && CanPreview(ServerModuleAction.Remove);
    public bool CanWake => CanPreview(ServerModuleAction.Wake);
    public bool CanSleep => CanPreview(ServerModuleAction.TrySleep);
    public bool CanStop => Targets.Count == 1 && CanPreview(ServerModuleAction.Stop);
    public bool CanRestart => Targets.Count == 1 && CanPreview(ServerModuleAction.Restart);
    private bool CanPreview(ServerModuleAction action) => !Busy && client.IsCurrent && Targets.Count > 0
        && RequiredByApplications(action, Targets.Select(module => module.Id)).Length == 0
        && Targets.All(module => module.AllowedActions?.Any(item => item.Action == action && item.Allowed) == true);

    public bool CanManage => Modules.Count > 0 && !IsReadOnly && client.IsCurrent;
    public bool IsReadOnly => Modules.Count > 0 && Modules.All(IsOnlyForbidden);

    public bool HasPlan => Plan is not null;
    public bool PlanIsRemoval => Plan?.Target.Action == ServerModuleAction.Remove;
    public bool PlanRequiresRestart => Plan?.RestartRequired == true;
    public LocalizedStatus PlanActionText => Plan is { } plan ? ActionText(plan.Target.Action) : LocalizedStatus.Literal("");
    public LocalizedStatus PlanTargetText => Plan is { } plan ? ModuleNames(plan.Target.ModuleIds) : LocalizedStatus.Literal("");
    public LocalizedStatus PlanAddedText => Plan is { } plan ? ModuleNames(plan.Added) : LocalizedStatus.Literal("");
    public LocalizedStatus PlanRemovedText => Plan is { } plan ? ModuleNames(plan.Removed) : LocalizedStatus.Literal("");
    public LocalizedStatus PlanRestartText => LocalizedStatus.Key(Plan?.RestartRequired == true
        ? "server_modules.plan.restart_yes" : "server_modules.plan.restart_no");
    public LocalizedStatus PlanExpiresText => Plan is { } plan
        ? LocalizedStatus.Format("server_modules.plan.expires", FormatTime(plan.ExpiresAt)) : LocalizedStatus.Literal("");
    public bool HasPlanBlockers => Plan is { BlockedBy.Count: > 0 };
    public LocalizedStatus PlanBlockedText => Plan is { BlockedBy.Count: > 0 } plan
        ? LocalizedStatus.Join(" · ", plan.BlockedBy.Select(blocker => ExplainProblem(blocker.ProblemCode, blocker.ModuleId)))
        : LocalizedStatus.Literal("");
    public string PlanServiceText => Plan?.ServiceId ?? "";
    public bool CanApply => !Busy && client.IsCurrent && references is not null && connectionId is not null
        && Plan is { BlockedBy.Count: 0 } plan && plan.ExpiresAt > DateTimeOffset.UtcNow
        && RequiredByApplications(plan.Target.Action, plan.Target.ModuleIds).Length == 0;
    public bool HasOperation => !string.IsNullOrWhiteSpace(OperationText);

    public bool CanDiscardPlan => !Busy && HasPlan;
    public bool CanDiscardPackagePlan => !Busy && HasPackagePlan;
    [RelayCommand(CanExecute = nameof(CanDiscardPlan))] private void DiscardPlan() => Plan = null;
    [RelayCommand(CanExecute = nameof(CanDiscardPackagePlan))] private void DiscardPackagePlan() => PackagePlan = null;

    // ── Review surfaces ─────────────────────────────────────────────────────────────────────
    // The page owns the frozen decision; the application owns windows. A plan is reviewed in a
    // modal dialog instead of a card appended below a long detail column, where the user had to
    // scroll to find the decision they had just asked for. Hooks stay null in headless checks, in
    // which case the plan simply stays pending and the page offers the same decision as a row.
    public Func<Task>? PlanReviewRequested { get; set; }
    public Func<Task>? PackagePlanReviewRequested { get; set; }
    public Func<Task>? PolicyEditorRequested { get; set; }
    public Func<Task>? PrivilegeReviewRequested { get; set; }
    public Func<Task>? ConsentEditorRequested { get; set; }

    /// <summary>One line stating that a frozen plan is waiting, so closing a dialog never silently
    /// loses the fact that an unsubmitted plan exists.</summary>
    public LocalizedStatus PlanPendingText => LocalizedStatus.Join(" · ",
        [LocalizedStatus.Key("server_modules.plan.pending_label"), PlanActionText, PlanTargetText]);
    /// <summary>A validated package waits for the same kind of decision as a module change, and its
    /// uploaded artifact must not be thrown away just because the review dialog was closed.</summary>
    public LocalizedStatus PackagePlanPendingText => LocalizedStatus.Join(" · ",
        [LocalizedStatus.Key("server_modules.plan.pending_label"),
         LocalizedStatus.Literal(PackagePlan?.ModuleId ?? "—"),
         LocalizedStatus.Literal(PackagePlan?.Version ?? "—")]);

    [RelayCommand(CanExecute = nameof(HasPlan))] private Task ReviewPlanAsync() =>
        PlanReviewRequested?.Invoke() ?? Task.CompletedTask;
    [RelayCommand(CanExecute = nameof(HasPackagePlan))] private Task ReopenPackagePlanAsync() =>
        PackagePlanReviewRequested?.Invoke() ?? Task.CompletedTask;
    [RelayCommand(CanExecute = nameof(CanReviewPolicy))] private Task OpenPolicyAsync() =>
        PolicyEditorRequested?.Invoke() ?? Task.CompletedTask;
    [RelayCommand] private Task OpenPrivilegeReviewAsync() =>
        PrivilegeReviewRequested?.Invoke() ?? Task.CompletedTask;
    [RelayCommand] private Task OpenConsentEditorAsync() =>
        ConsentEditorRequested?.Invoke() ?? Task.CompletedTask;

    /// <summary>The policy editor is a draft: leaving it without a preview must not leave edited
    /// values behind in the read-only policy facts.</summary>
    public bool CanReviewPolicy => CanManage && Selected is not null;
    public void ResetPolicyFromSelection()
    {
        if (Selected?.DesiredResidencyPolicy is not { } policy) return;
        PolicyChoice = PolicyChoices.FirstOrDefault(choice => choice.Value == policy.Strategy) ?? PolicyChoices[1];
        IdleGraceSeconds = policy.IdleGraceSeconds;
    }

    private void RebuildActionRows()
    {
        var targets = Targets;
        ActionRows =
        [
            new ServerModuleActionRow(ServerModuleAction.Enable, ActionText(ServerModuleAction.Enable), ActionHint(ServerModuleAction.Enable, CanEnable, targets), CanEnable, EnableCommand),
            new ServerModuleActionRow(ServerModuleAction.Disable, ActionText(ServerModuleAction.Disable), ActionHint(ServerModuleAction.Disable, CanDisable, targets), CanDisable, DisableCommand),
            new ServerModuleActionRow(ServerModuleAction.Remove, ActionText(ServerModuleAction.Remove), ActionHint(ServerModuleAction.Remove, CanRemove, targets), CanRemove, RemoveCommand),
            new ServerModuleActionRow(ServerModuleAction.Wake, ActionText(ServerModuleAction.Wake), ActionHint(ServerModuleAction.Wake, CanWake, targets), CanWake, WakeCommand),
            new ServerModuleActionRow(ServerModuleAction.TrySleep, ActionText(ServerModuleAction.TrySleep), ActionHint(ServerModuleAction.TrySleep, CanSleep, targets), CanSleep, SleepCommand),
        ];
        if (targets.Any(module => module.ResourceReleaseLevel == "process"))
            ActionRows =
            [
                .. ActionRows,
                new ServerModuleActionRow(ServerModuleAction.Stop, ActionText(ServerModuleAction.Stop), ActionHint(ServerModuleAction.Stop, CanStop, targets), CanStop, StopCommand),
                new ServerModuleActionRow(ServerModuleAction.Restart, ActionText(ServerModuleAction.Restart), ActionHint(ServerModuleAction.Restart, CanRestart, targets), CanRestart, RestartCommand),
            ];
        StopCommand.NotifyCanExecuteChanged();
        RestartCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(ActionRows));
    }
    private LocalizedStatus ActionHint(ServerModuleAction action, bool allowed, IReadOnlyList<ServerModuleDto> targets)
    {
        if (Busy) return LocalizedStatus.Key("server_modules.action.busy");
        if (!client.IsCurrent) return LocalizedStatus.Key("server_modules.action.session_changed");
        if (targets.Count == 0) return LocalizedStatus.Key("server_modules.action.select_first");
        // A page-wide read-only boundary is stated once above the tabs. Repeating it in four
        // action rows would turn the explanation back into the wall of identical lines this page
        // is meant to replace; the disabled commands and the notice carry the fact.
        if (IsReadOnly) return LocalizedStatus.Literal("");
        if (action == ServerModuleAction.Remove && targets.Count != 1)
            return LocalizedStatus.Key("server_modules.action.remove_single");
        var requiredBy = RequiredByApplications(action, targets.Select(module => module.Id));
        if (requiredBy.Length > 0)
            return LocalizedStatus.Format("server_modules.action.required_by_apps", string.Join(", ", requiredBy));
        switch (action)
        {
            case ServerModuleAction.Enable when targets.All(module => module.DesiredEnabled):
                return LocalizedStatus.Key("server_modules.action.already_enabled");
            case ServerModuleAction.Disable when targets.All(module => !module.DesiredEnabled):
                return LocalizedStatus.Key("server_modules.action.already_disabled");
            case ServerModuleAction.Wake when targets.All(module => module.Residency?.State is "active" or "resident"):
                return LocalizedStatus.Key("server_modules.action.already_loaded");
        }

        var admissions = targets.Select(module => module.AllowedActions?.FirstOrDefault(item => item.Action == action)).ToArray();
        if (admissions.Any(admission => admission is null))
            return LocalizedStatus.Key("server_modules.action.admission_unknown");
        var blocked = admissions.FirstOrDefault(admission => admission is { Allowed: false });
        if (blocked is not null)
        {
            var blocker = blocked.BlockedBy.FirstOrDefault();
            return blocker is null ? LocalizedStatus.Key("server_modules.action.unavailable")
                : ExplainProblem(blocker.ProblemCode, blocker.ModuleId);
        }
        return allowed ? LocalizedStatus.Key("server_modules.action." + ActionKey(action) + "_hint")
            : LocalizedStatus.Key("server_modules.action.unavailable");
    }
    private static string ActionKey(ServerModuleAction action) => action switch
    {
        ServerModuleAction.Enable => "enable",
        ServerModuleAction.Disable => "disable",
        ServerModuleAction.Wake => "wake",
        ServerModuleAction.TrySleep => "sleep",
        ServerModuleAction.SetResidencyPolicy => "policy",
        _ => action.ToString().ToLowerInvariant(),
    };
    private static LocalizedStatus ActionText(ServerModuleAction action) =>
        LocalizedStatus.Key("server_modules.action." + ActionKey(action), action.ToString());
    private LocalizedStatus ModuleNames(IReadOnlyList<string> ids)
    {
        if (ids.Count == 0) return LocalizedStatus.Key("server_modules.field.none");
        return LocalizedStatus.Join(", ", ids.Select(id => Modules.FirstOrDefault(module => module.Id == id) is { } module
            ? ModuleDisplayName(module) : LocalizedStatus.Literal(id)));
    }

    [RelayCommand(CanExecute = nameof(CanEnable))] private Task EnableAsync() => PreviewAsync(true);
    [RelayCommand(CanExecute = nameof(CanDisable))] private Task DisableAsync() => PreviewAsync(false);
    [RelayCommand(CanExecute = nameof(CanRemove))] private Task RemoveAsync() => ReviewPreviewAsync(async () =>
    {
        var targets = Targets;
        if (targets.Count != 1 || targets[0] is not { ServiceId: { } service, DesiredRevision: { } revision } target) return;
        Plan = await client.PreviewAsync(new ServerModulePlanRequest(service, ServerModuleAction.Remove, [target.Id],
            Modules.Where(module => module.DesiredEnabled && module.Id != target.Id).Select(module => module.Id).Order(StringComparer.Ordinal).ToArray(),
            revision, Guid.NewGuid().ToString("N")));
    });
    [RelayCommand(CanExecute = nameof(CanWake))] private Task WakeAsync() => PreviewRuntimeAsync(ServerModuleAction.Wake);
    [RelayCommand(CanExecute = nameof(CanSleep))] private Task SleepAsync() => PreviewRuntimeAsync(ServerModuleAction.TrySleep);
    [RelayCommand(CanExecute = nameof(CanStop))] private Task StopAsync() => PreviewRuntimeAsync(ServerModuleAction.Stop);
    [RelayCommand(CanExecute = nameof(CanRestart))] private Task RestartAsync() => PreviewRuntimeAsync(ServerModuleAction.Restart);
    [RelayCommand(CanExecute = nameof(CanSetPolicy))] private Task SetPolicyAsync() => ReviewPreviewAsync(async () =>
    {
        var targets = Targets;
        if (targets.FirstOrDefault() is not { ServiceId: { } service, DesiredRevision: { } revision }) return;
        Plan = await client.PreviewAsync(new ServerModulePlanRequest(service, ServerModuleAction.SetResidencyPolicy,
            targets.Select(x => x.Id).Order(StringComparer.Ordinal).ToArray(),
            Modules.Where(x => x.DesiredEnabled).Select(x => x.Id).Order(StringComparer.Ordinal).ToArray(), revision, Guid.NewGuid().ToString("N"),
            Strategy: PolicyChoice.Value, IdleGraceSeconds: decimal.ToInt32(IdleGraceSeconds)));
    });
    private Task PreviewRuntimeAsync(ServerModuleAction action) => ReviewPreviewAsync(async () =>
    {
        var targets = Targets;
        if (targets.FirstOrDefault() is not { ServiceId: { } service, DesiredRevision: { } revision }) return;
        Plan = await client.PreviewAsync(new ServerModulePlanRequest(service, action, targets.Select(x => x.Id).Order(StringComparer.Ordinal).ToArray(),
            Modules.Where(x => x.DesiredEnabled).Select(x => x.Id).Order(StringComparer.Ordinal).ToArray(), revision, Guid.NewGuid().ToString("N")));
    });
    [RelayCommand(CanExecute = nameof(CanRestoreAll))] private Task RestoreAllAsync() => ReviewPreviewAsync(async () =>
    {
        var modules = RecoveryCandidates.ToArray();
        if (modules.FirstOrDefault() is not { } first) return;
        var ids = modules.Select(module => module.Id).Order(StringComparer.Ordinal).ToArray();
        Plan = await client.PreviewAsync(new ServerModulePlanRequest(first.ServiceId!, ServerModuleAction.Enable, ids, ids, first.DesiredRevision!, Guid.NewGuid().ToString("N")));
    });
    private Task PreviewAsync(bool enabled) => ReviewPreviewAsync(async () =>
    {
        // The target set is the checked rows when any exist, so a batch change must not depend on
        // whichever row happens to be open in the detail pane.
        var targets = Targets;
        if (targets.FirstOrDefault() is not { ServiceId: { } service, DesiredRevision: { } revision }) return;
        var desired = Modules.Where(x => x.DesiredEnabled).Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var module in targets) { if (enabled) desired.Add(module.Id); else desired.Remove(module.Id); }
        Plan = await client.PreviewAsync(new ServerModulePlanRequest(service, enabled ? ServerModuleAction.Enable : ServerModuleAction.Disable,
            targets.Select(x => x.Id).Order(StringComparer.Ordinal).ToArray(), desired.Order(StringComparer.Ordinal).ToArray(), revision, Guid.NewGuid().ToString("N")));
    });
    /// <summary>
    /// A preview is not a decision: the frozen plan is submitted only from the review surface
    /// that was opened for it. Running the review after <see cref="Run"/> has released
    /// <see cref="Busy"/> is what makes the dialog's own commit command eligible.
    /// </summary>
    private async Task ReviewPreviewAsync(Func<Task> preview)
    {
        await Run(preview);
        if (Plan is not null && PlanReviewRequested is not null) await PlanReviewRequested();
    }
    [RelayCommand(CanExecute = nameof(CanApply))] private async Task ApplyAsync() => await Run(async () =>
    {
        if (Plan is not { } plan) return;
        var requiredBy = RequiredByApplications(plan.Target.Action, plan.Target.ModuleIds);
        if (requiredBy.Length > 0)
            throw new InvalidOperationException(LocalizedText.Format("server_modules.action.required_by_apps", string.Join(", ", requiredBy)));
        if (references is null || connectionId is null) throw new InvalidOperationException("module-reference-unavailable");
        references.Save(connectionId, actor, plan);
        // Keep the plan on transport failure: repeating Apply recovers its original receipt.
        OperationText = LocalizedText.Get("server_modules.waiting");
        var operation = await client.ApplyAsync(plan.PlanId);
        if (!operation.EnabledModuleIds.ToHashSet(StringComparer.Ordinal).SetEquals(plan.Target.EnabledModuleIds))
            throw new InvalidOperationException("module-response-invalid");
        _operationId = operation.OperationId;
        _operationPending = Pending(operation);
        OperationText = DescribeOperation(operation);
        Plan = null;
        var selectedId = Selected?.Id;
        Modules = await client.ReadAsync(); Selected = Modules.FirstOrDefault(x => x.Id == selectedId);
        if (plan.Target.Action == ServerModuleAction.Remove) await RefreshPackageFactsAsync();
        Notify();
    });

    // ── Lifecycle ───────────────────────────────────────────────────────────────────────────
    public bool ShouldObserveOperation => _operationPending && _operationId is not null && client.IsCurrent && !Busy;
    private static bool Pending(ServerModuleOperationDto operation) => operation.State is ServerModuleOperationState.Prepared
        or ServerModuleOperationState.Applying or ServerModuleOperationState.Verifying or ServerModuleOperationState.AwaitingRestart;
    private static string DescribeOperation(ServerModuleOperationDto operation) => $"{operation.OperationId} · "
        + LocalizedText.Get("server_modules.operation.state." + operation.State)
        + (operation.ProblemCode is null ? "" : " · " + ExplainProblem(operation.ProblemCode).Resolve()) + "\n"
        + string.Join("\n", operation.ModuleResults?.Select(result =>
            $"{result.ModuleId} · {LocalizedText.Get(result.Succeeded ? "server_modules.operation.member_ok" : "server_modules.operation.member_failed")}"
            + (result.ProblemCode is null ? "" : " · " + ExplainProblem(result.ProblemCode).Resolve())) ?? []);
    private bool MatchesTarget(ServerModulePlanDto original, ServerModuleOperationDto operation)
    {
        if (original.Target.Action is ServerModuleAction.Wake or ServerModuleAction.TrySleep or ServerModuleAction.Stop or ServerModuleAction.Restart) return true;
        if (!operation.EnabledModuleIds.ToHashSet(StringComparer.Ordinal).SetEquals(Modules.Where(x => x.EffectiveEnabled).Select(x => x.Id))) return false;
        return original.Target.Action != ServerModuleAction.SetResidencyPolicy || original.Target.ModuleIds.All(id =>
            Modules.SingleOrDefault(x => x.Id == id)?.EffectiveResidencyPolicy == new ServerModuleResidencyPolicyDto(original.Target.Strategy!, original.Target.IdleGraceSeconds!.Value));
    }
    public Task ObserveOperationAsync() => !ShouldObserveOperation ? Task.CompletedTask : Run(async () =>
    {
        var operation = await client.OperationAsync(_operationId!.Value);
        OperationText = DescribeOperation(operation);
        _operationPending = Pending(operation);
        if (!_operationPending && Plan is null)
        {
            var selectedId = Selected?.Id;
            Modules = await client.ReadAsync();
            Selected = Modules.FirstOrDefault(x => x.Id == selectedId);
        }
        Notify();
    });
    private IEnumerable<ServerModuleDto> RecoveryCandidates => Modules.Where(module => module is not { Packaging: "independent", InstalledVersion: null });
    public bool CanRestoreAll => IsHostRecovery && !Busy && client.IsCurrent && RecoveryCandidates.Any()
        && RecoveryCandidates.All(module => module.AllowedActions?.Any(action => action.Action == ServerModuleAction.Enable && action.Allowed) == true);
}
