using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.ModuleHost.Protocol;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Client.Apps.ComponentCenter;

public sealed partial class ServerModulesViewModel
{
    [ObservableProperty] private string _privilegePlanId = "";
    [ObservableProperty] private string _privilegeAdministrator = "";
    [ObservableProperty] private string _privilegePassword = "";
    [ObservableProperty] private string _privilegeText = "";
    [ObservableProperty] private ModulePrivilegePlan? _privilegePlan;
    partial void OnPrivilegePlanIdChanged(string value)
    {
        PrivilegePlan = null; PrivilegeText = "";
        OnPropertyChanged(nameof(CanLoadPrivilege));
        LoadPrivilegeCommand.NotifyCanExecuteChanged();
    }
    partial void OnPrivilegePlanChanged(ModulePrivilegePlan? value)
    {
        OnPropertyChanged(nameof(HasPrivilegePlan));
        OnPropertyChanged(nameof(PrivilegeStateText));
        OnPropertyChanged(nameof(CanApprovePrivilege));
        OnPropertyChanged(nameof(CanCancelPrivilege));
        ApprovePrivilegeCommand.NotifyCanExecuteChanged();
        CancelPrivilegeCommand.NotifyCanExecuteChanged();
    }
    public bool HasPrivilegePlan => PrivilegePlan is not null;
    public bool CanLoadPrivilege => !Busy && CanManage && !string.IsNullOrWhiteSpace(PrivilegePlanId);
    public bool CanApprovePrivilege => !Busy && CanManage && PrivilegePlan is { State: "AwaitingConfirmation" } plan
        && plan.ExpiresAt > DateTimeOffset.UtcNow;
    public bool CanCancelPrivilege => !Busy && CanManage && PrivilegePlan is not null;

    [RelayCommand(CanExecute = nameof(CanLoadPrivilege))] private Task LoadPrivilegeAsync() => Run(async () =>
    {
        if (!Guid.TryParse(PrivilegePlanId, out var id)) throw new InvalidOperationException("module.privilege_plan_not_found");
        var plan = await client.PrivilegePlanAsync(id);
        PrivilegePlan = plan;
        PrivilegeText = $"{plan.ModuleId} · {plan.Version} · {plan.PublisherId}\n{plan.ArtifactSha256}\n{plan.Kind} · {plan.Action} · {plan.Target}\n{plan.Reason}\n"
            + (plan.Package is { } package ? DescribeFrozenPackage(package) + "\n" : "")
            + (plan.File is { } file ? DescribeFrozenFile(file) + "\n" : "")
            + (plan.Data is { } data ? DescribeFrozenData(data) + "\n" : "")
            + (plan.Application is { } application ? DescribeFrozenApplication(application) + "\n" : "")
            + string.Join("\n", plan.Effects.Concat(plan.Warnings)) + $"\n{plan.State} · {plan.ExpiresAt}";
    });
    /// <summary>Show exactly what the Host froze. The dependency closure is part of the confirmed identity,
    /// so it is listed rather than summarized as a count.</summary>
    private static string DescribeFrozenPackage(ModulePackagePlanIdentity package) =>
        $"package: {package.Package} {package.Version} {package.Architecture}\n"
        + $"source: {package.SourceRef}\nrepository: {package.Repository}\n"
        + $"artifact: {package.ArtifactFileName} sha256:{package.Sha256} ({package.Bytes} bytes)\n"
        + $"dependencies ({package.Dependencies.Length}): " + string.Join(", ", package.Dependencies.Select(dependency => dependency.FileName));
    /// <summary>The content body is not part of the plan; only the path and the exact before/after state
    /// are displayed so the user never confirms hidden bytes.</summary>
    private static string DescribeFrozenFile(ModuleFilePlanIdentity file) =>
        $"file: {file.Path} ({file.Action})\nroot: {file.Root}\n"
        + $"before: {file.BeforeKind} {FormatDigest(file.BeforeSha256)} ({file.BeforeBytes} bytes)\n"
        + $"after: {file.AfterKind} {FormatDigest(file.AfterSha256)} ({file.AfterBytes} bytes) mode:{Convert.ToString(file.Mode, 8)}";
    /// <summary>A data plan carries a structural digest of the exact declared root, never file names or
    /// content. The backup reference is an opaque module-scoped name, not a path on this host.</summary>
    private static string DescribeFrozenData(ModuleDataPlanIdentity data) =>
        $"data: {data.Root} ({data.Action})\nbefore: {data.BeforeKind} {data.BeforeFiles} files {data.BeforeBytes} bytes\n"
        + $"digest: {data.BeforeDigest}" + (data.BackupRef.Length > 0 ? $"\nbackup: {data.BackupRef}" : "");
    private static string FormatDigest(string digest) => digest.Length == 0 ? "none" : "sha256:" + digest;
    /// <summary>The database password and its path are never part of the plan. Only the instance,
    /// account, server version and opaque secret revision are displayed.</summary>
    private static string DescribeFrozenApplication(ModuleApplicationPlanIdentity application) =>
        $"database: {application.Instance} ({application.Protocol}, {application.Action})\n"
        + $"account: {application.Account}@{application.AccountHost}\n"
        + $"server: {application.ServerVersion}\nsecret-revision: {application.SecretRevision}";
    [RelayCommand(CanExecute = nameof(CanApprovePrivilege))] private Task ApprovePrivilegeAsync() => Run(async () =>
    {
        if (PrivilegePlan is not { State: "AwaitingConfirmation" } plan || plan.ExpiresAt <= DateTimeOffset.UtcNow)
            throw new InvalidOperationException("module.privilege_plan_expired");
        try
        {
            var result = await client.ApprovePrivilegeAsync(plan.PlanId,
                new ModulePrivilegeApproval(plan.PlanHash, plan.ConfirmationToken, PrivilegeAdministrator, PrivilegePassword));
            PrivilegeText += $"\n{result.State} · {result.ProblemCode}";
            PrivilegePlan = null;
        }
        finally { PrivilegePassword = ""; }
    });
    [RelayCommand(CanExecute = nameof(CanCancelPrivilege))] private Task CancelPrivilegeAsync() => Run(async () =>
    {
        if (PrivilegePlan is not { } plan) return;
        var result = await client.CancelPrivilegeAsync(plan.PlanId);
        PrivilegeText += $"\n{result.State}";
        PrivilegePlan = null;
        PrivilegePassword = "";
    });

    [ObservableProperty] private ServerModuleHealthPageDto? _healthReport;
    [ObservableProperty] private IReadOnlyList<ServerModuleHealthRow> _healthRows = [];

    [RelayCommand] private async Task CheckHealthAsync() => await Run(async () =>
    {
        var report = await client.CheckHealthAsync();
        HealthReport = report;
    });

    public bool HasHealthReport => HealthReport is not null;
    public LocalizedStatus HealthSummaryText => HealthReport is { } report
        ? LocalizedStatus.Key(report.Healthy ? "server_modules.health.healthy" : "server_modules.health.unhealthy")
        : LocalizedStatus.Key("server_modules.health.not_checked");
    public LocalizedStatus HealthCheckedText => HealthReport is { } report
        ? LocalizedStatus.Format("server_modules.health.checked_at", FormatTime(report.CheckedAt)) : LocalizedStatus.Literal("");
    public bool HealthToneOk => HealthReport?.Healthy == true;
    public bool HealthToneBad => HealthReport?.Healthy == false;
}
