using HostSettingsConnection = RelaxKonOS.AppSDK.HostSettingsConnection;
using System.Reflection;
using RelaxKonOS.Client.Apps.Settings.ViewModels;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.HostSettings;
using RelaxKonOS.Protocol.Settings;

internal static class HostTimeCompletionChecks
{
    public static void Run(LocalizationService localization)
    {
        var service = DispatchProxy.Create<IHostTimeService, TimeCompletionServiceStub>();
        var stub = (TimeCompletionServiceStub)service;
        var clock = new HostAuthorizationClock();
        using var vm = new HostTimeEditorViewModel(service,
            DispatchProxy.Create<IAuthSession, LanguageSessionStub>(), localization, clock);
        vm.RequestAuthorizationAsync = _ => Task.FromResult(true);
        vm.ReloadCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(vm.ZoneLabels.Single(label => label.Contains("America/New_York")).StartsWith("UTC-04:00") &&
            vm.CurrentZoneLabel.StartsWith("UTC+08:00"), "Zone labels use the host summer observation");
        stub.ObservedAt = stub.ObservedAt.AddMonths(6);
        vm.ReloadCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(vm.ZoneLabels.Single(label => label.Contains("America/New_York")).StartsWith("UTC-05:00") &&
            vm.SelectedZone == vm.CurrentZone && !vm.HasDraft, "Winter refresh changes offsets without creating a draft");
        stub.NativeValue = "America/New_York";
        vm.ReloadCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(vm.CurrentZone == stub.NativeValue && !vm.HasDraft && !vm.CanApply, "Refresh must show the native value without a draft.");
        stub.Current = false;
        vm.ReloadCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(!vm.CanEdit && vm.CurrentZone == "" && vm.CanReload && stub.PlanId == Guid.Empty && stub.ApplyCalls == 0,
            "A stale read must discard editable state without creating or applying a plan.");
        stub.Current = true;
        stub.NativeValue = "Asia/Shanghai";
        vm.ReloadCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        vm.SelectedZone = "not-in-remote-catalog";
        Check(!vm.CanApply, "Only remote catalog values can be applied");
        vm.SelectedZone = "UTC";
        Check(vm.CanApply && vm.HasDraft && vm.ResetDraftCommand.CanExecute(null), "Changed value can be applied directly or reset");
        vm.ResetDraftCommand.Execute(null);
        Check(!vm.HasDraft && !vm.CanApply && vm.SelectedZone == vm.CurrentZone, "Reset draft to current value");
        vm.SelectedZone = "UTC";
        vm.RequestAuthorizationAsync = _ => { clock.Expired = true; return Task.FromResult(true); };
        vm.ApplyCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(stub.ApplyCalls == 0 && vm.HasDraft && vm.CanApply && !vm.CanQuery,
            "Expiry during authorization preserves the draft without submitting");
        var expiredId = stub.PlanId;
        clock.Expired = false;
        vm.RequestAuthorizationAsync = _ => Task.FromResult(false);
        vm.ApplyCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(stub.ApplyCalls == 0 && vm.HasDraft && vm.CanEdit && vm.CanApply, "Cancelled authorization preserves draft without writing");
        var preparedId = stub.PlanId;
        Check(preparedId != expiredId, "Retry prepares a fresh plan after expiration");
        Check(preparedId != Guid.Empty, "Cancelled authorization retained the prepared plan");
        vm.RequestAuthorizationAsync = _ => Task.FromResult(true);
        var applying = vm.ApplyCommand.ExecuteAsync(null);
        Check(stub.PlanId == preparedId && stub.ApplyCalls == 1, "Retry uses the prepared plan");
        Check(vm.IsBusy && !vm.CanEdit && !vm.CanReload && !vm.IsCompleted, "Apply progress cannot be discarded by reloading");
        stub.Pending.SetResult(stub.Result(SettingsOperationState.Applied, "r2"));
        applying.GetAwaiter().GetResult();
        Check(vm.IsCompleted && vm.CanEdit && !vm.ShowQueryAction
            && vm.SelectedZone == "UTC", "Confirmed completion");
        vm.SelectedZone = "Asia/Shanghai";
        vm.ResetDraftCommand.Execute(null);
        Check(!vm.HasDraft && vm.CanEdit, "Reset preserves completed operation");
        vm.SelectedZone = "Asia/Shanghai";
        stub.Pending = new();
        applying = vm.ApplyCommand.ExecuteAsync(null);
        Check(stub.Request!.ExpectedRevision == "r2", "Manual change uses confirmed revision");
        stub.Pending.SetResult(stub.Result(SettingsOperationState.Unknown, null));
        applying.GetAwaiter().GetResult();
        Check(!vm.CanEdit && !vm.CanReload && !vm.IsCompleted && vm.ShowQueryAction, "Unknown outcome locks edits and reload");
        Check(!vm.HasDraft && !vm.ResetDraftCommand.CanExecute(null), "Unknown submitted operation cannot be discarded as a draft");
        stub.WrongReceipt = true;
        vm.QueryCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(!vm.IsCompleted && vm.ShowQueryAction && !vm.CanEdit && vm.ProblemCode == "settings.operation_mismatch",
            "A receipt for another plan cannot complete the pending operation.");
        stub.WrongReceipt = false;
        vm.QueryCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(vm.CanEdit && vm.IsCompleted && !vm.ShowQueryAction, "Query-confirmed completion");
        stub.FailPreview = true;
        string? reported = null;
        vm.RequestReportProblemAsync = message => { reported = message; return Task.CompletedTask; };
        vm.SelectedZone = "UTC";
        Check(vm.HasDraft && vm.CanApply, "Confirmed completion leaves a new editable draft");
        vm.ApplyCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(reported is not null && reported.Contains("host time preview failed")
            && vm.HasDraft && vm.CanApply && vm.CanEdit,
            "A failed request reports one prompt and keeps the draft");
        stub.FailPreview = false;
        Console.WriteLine("PASS: Time zone completion, revision reuse, manual changes, unknown-outcome recovery and failure prompt.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}

public class TimeCompletionServiceStub : DispatchProxy
{
    private readonly HostSettingsConnection _connection = new("test", Guid.NewGuid(), Guid.NewGuid());
    private readonly SettingsTarget _target = new("test", SettingsScope.HostMachine);
    private SettingsPlan? _plan;
    public TaskCompletionSource<SettingsOperation> Pending = new();
    public DateTimeOffset ObservedAt = new(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);
    public TimeZonePreviewRequest? Request;
    public int ApplyCalls;
    public bool Current = true;
    public bool WrongReceipt;
    public string NativeValue = "Asia/Shanghai";
    public bool FailPreview;
    public string? RollbackRevision;
    public Guid RollbackId;
    public Guid PlanId => _plan?.PlanId ?? Guid.Empty;
    public SettingsOperation Result(SettingsOperationState state, string? revision) =>
        new(_plan!.PlanId, "host/time", _target, state, DateTimeOffset.UtcNow, revision);

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        switch (method!.Name)
        {
            case "CaptureConnection": return _connection;
            case "IsCurrent": return Current;
            case "ReadAsync": return Task.FromResult(new HostTimeSnapshot(
                new(NativeValue, ["Asia/Shanghai", "UTC", "America/New_York"], "r1", ObservedAt, "test"),
                _target, new(SettingsCapabilityState.Available)));
            case "PreviewAsync":
                if (FailPreview) return Task.FromException<SettingsPlan>(new InvalidOperationException("host time preview failed"));
                Request = (TimeZonePreviewRequest)args![1]!;
                _plan = new(Guid.NewGuid(), _target, Request.ExpectedRevision, DateTimeOffset.UtcNow.AddMinutes(5),
                    [new("host/time", "Asia/Shanghai", Request.Change.TimeZoneId)],
                    default, "test", SettingsEffectiveState.Immediate, "test-impact");
                return Task.FromResult(_plan);
            case "ApplyAsync": ApplyCalls++; return Pending.Task;
            case "GetOperationAsync":
                var result = Result(SettingsOperationState.Applied, "r4");
                return Task.FromResult(WrongReceipt ? result with { OperationId = Guid.NewGuid() } : result);
            case "RollbackAsync":
                RollbackId = (Guid)args![1]!;
                RollbackRevision = (string)args![2]!;
                return Task.FromResult(new SettingsOperation(RollbackId, "host/time", _target,
                    SettingsOperationState.RolledBack, DateTimeOffset.UtcNow, "r3"));
            default: throw new NotSupportedException(method.Name);
        }
    }
}

internal sealed class HostAuthorizationClock : TimeProvider
{
    public bool Expired { get; set; }
    public override DateTimeOffset GetUtcNow() => Expired ? DateTimeOffset.MaxValue : DateTimeOffset.UtcNow;
}
