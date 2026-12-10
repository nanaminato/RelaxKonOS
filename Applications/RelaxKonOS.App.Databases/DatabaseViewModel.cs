using RelaxKonOS.AppSDK;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Avalonia.Controls;
using RelaxKonOS.Protocol.Databases;
using RelaxKonOS.Protocol.Installations;

namespace RelaxKonOS.App.Databases;

public sealed partial class DatabaseViewModel(IServerPostgreSql client) : ObservableObject, IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private bool _invalid;
    private bool _reading;
    private Guid? _activeInstance;
    [ObservableProperty] private PostgreSqlInstanceSummary? _selectedInstance;
    public IReadOnlyList<PostgreSqlInstanceSummary> Instances => Snapshot?.Instances ?? [];
    public bool CanSwitchInstance => !_invalid && !_reading && !Busy && !MaintenanceBusy && _submission is null
        && _adminSubmission is null && Installation?.IsActive != true && AdminRecoveryInstallation?.IsActive != true
        && AccountManager?.Busy != true && AccountManager?.HasPendingRequest != true && AccountManager?.Installation.IsActive != true
        && RemoteManager?.Busy != true && RemoteManager?.HasPending != true && RemoteManager?.Installation.IsActive != true;
    [RelayCommand] private async Task SwitchInstanceAsync()
    {
        if (!CanSwitchInstance || SelectedInstance is not { } selected || selected.Id == Snapshot?.InstanceId) return;
        _activeInstance = selected.Id;
        Busy = true;
        try
        {
            ClearInstanceDrafts();
            await RefreshAsync();
        }
        finally { Busy = false; }
    }

    private PostgreSqlInstallationRequest? _submission;
    private InstallationOperationKind _submissionKind;
    private void ClearInstanceDrafts()
    {
        if (AccountManager is { } accounts)
        {
            accounts.NewDatabase = accounts.NewAccount = accounts.Password = accounts.PasswordAgain = "";
            accounts.SelectedAccount = null;
            accounts.SelectedDatabase = null;
        }
        if (MaintenanceManager is { } maintenance)
        {
            maintenance.SelectedBackup = null;
            maintenance.DeleteConfirmation = "";
        }
        if (RemoteManager is { } remote)
        {
            remote.ListenAddress = remote.ServerName = remote.Sources = "";
            remote.SelectedAccount = null;
            remote.SelectedCertificate = null;
        }
        Snapshot = null;
    }
    [ObservableProperty] private PostgreSqlState? _snapshot;
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private DatabaseStatus _notice = DatabaseStatus.Literal("");
    public MySqlViewModel? MySql { get; set; }
    public InstallationTaskViewModel Installation { get; set; } = null!;
    public InstallationTaskViewModel? AdminRecoveryInstallation { get; set; }
    public Func<Task<bool>>? ConfirmAdminRecoveryAsync { get; set; }
    private PostgreSqlInstallationRequest? _adminSubmission;
    public Control? DependencySettings { get; set; }
    public bool CanManage { get; set; }
    public PostgreSqlAccountsViewModel? AccountManager { get; set; }
    public PostgreSqlMaintenanceViewModel? MaintenanceManager { get; set; }
    public bool MaintenanceBusy => MaintenanceManager?.Busy==true||MaintenanceManager?.HasPending==true||MaintenanceManager?.Installation.IsActive==true||MaintenanceManager?.ScheduleInstallation?.IsActive==true;
    public PostgreSqlRemoteViewModel? RemoteManager { get; set; }
    public Func<PostgreSqlAction, PostgreSqlState, Task<bool>>? ConfirmAsync { get; set; }
    public Func<Task<int?>>? ChoosePortAsync { get; set; }
    public Func<Guid, Task<bool>>? ConfirmRecoveryAsync { get; set; }
    public DatabaseStatus StateText => DatabaseStatus.Key(Snapshot is not { } s ? "database.state_unavailable" : !s.Supported ? "database.platform_unsupported"
        : s.PendingOperationId is not null ? "database.recovery_required" : s.PackageRemoved ? "database.package_retained" : !s.Installed ? "database.not_installed" : s.InstanceId is null ? "database.not_initialized"
        : s.Running ? "database.running" : "database.stopped");
    public DatabaseStatus ConnectionText => DatabaseStatus.Key(Snapshot?.ConnectionVerified == true ? "database.connection_verified" : "database.connection_unverified");
    public string Version => Snapshot?.Version ?? "—";
    public string Instance => Snapshot?.InstanceId?.ToString() ?? "—";
    public string Port => Snapshot?.Port.ToString(System.Globalization.CultureInfo.CurrentCulture) ?? "—";
    private bool Writable => !MaintenanceBusy && RemoteManager?.Busy != true && RemoteManager?.HasPending != true && RemoteManager?.Installation.IsActive != true && _adminSubmission is null && AdminRecoveryInstallation?.IsActive != true && AccountManager?.HasPendingRequest != true && AccountManager?.Busy != true && AccountManager?.Installation.IsActive != true && _submission is null && !_invalid && !Busy && Installation?.IsActive != true && CanManage && Snapshot is { Supported: true, Managed: true, PendingOperationId: null, ProblemCode: null };
    public bool CanInitialize => Writable && Snapshot is { Installed: true, RemoteAccess: null } state
        && (state.InstanceId is null || state.Instances?.Count == 1);
    public bool CanStart => Writable && Snapshot is { InstanceId: not null, Running: false };
    public bool CanStop => Writable && Snapshot?.Running == true;
    public bool CanVerify => CanStop;
    public bool CanResume => !_invalid && !Busy && CanManage && Installation?.IsActive != true && _submission is not null;
    public bool CanRecover => !MaintenanceBusy && Snapshot?.PendingMaintenance is null && Snapshot?.PendingRemoteAccess is null && Snapshot?.PendingAdminRecovery is null && Snapshot?.PendingAccount is null && _submission is null && !_invalid && !Busy && CanManage && Installation?.IsActive != true && Snapshot?.PendingOperationId is not null;
    partial void OnSnapshotChanged(PostgreSqlState? value) { if(MaintenanceManager is not null)MaintenanceManager.Snapshot=value; if (AccountManager is not null) AccountManager.Snapshot = value; if (RemoteManager is not null) RemoteManager.Snapshot = value; NotifyState(); }
    partial void OnBusyChanged(bool value) => NotifyState();
    public void NotifyState()
    {
        foreach (var name in new[] { nameof(StateText), nameof(ConnectionText), nameof(Version), nameof(Instance), nameof(Port),
            nameof(Instances), nameof(CanSwitchInstance), nameof(CanAdminRecovery), nameof(CanResumeAdminRecovery), nameof(CanInitialize), nameof(CanStart), nameof(CanStop), nameof(CanVerify), nameof(CanRecover), nameof(CanResume) }) OnPropertyChanged(name);
    }
    public bool CanAdminRecovery => !MaintenanceBusy && RemoteManager?.Busy != true && RemoteManager?.HasPending != true && RemoteManager?.Installation.IsActive != true && Snapshot?.RemoteAccess is null && !_invalid && !Busy && CanManage && Installation?.IsActive != true
        && AccountManager?.Busy != true && AccountManager?.Installation.IsActive != true && AccountManager?.HasPendingRequest != true
        && _submission is null && _adminSubmission is null && AdminRecoveryInstallation is { IsActive: false }
        && Snapshot is { Supported: true, Installed: true, InstanceId: not null } s
        && (s.PendingOperationId is null || s.PendingAdminRecovery is not null);
    public bool CanResumeAdminRecovery => !_invalid && !Busy && CanManage && _adminSubmission is not null && AdminRecoveryInstallation is { IsActive: false };
    [RelayCommand] private async Task AdminRecoveryAsync()
    {
        if (!CanAdminRecovery || Snapshot is not { InstanceId: { } instance } before) return;
        Busy = true;
        try
        {
            if (ConfirmAdminRecoveryAsync is null || !await ConfirmAdminRecoveryAsync() || _invalid) return;
            _adminSubmission = before.PendingAdminRecovery is not null
                ? new PostgreSqlInstallationRequest(true, RecoverOperationId: before.PendingOperationId)
                : new PostgreSqlInstallationRequest(true, AdminRecovery: new PostgreSqlAdminRecoveryCommand(instance, before.Revision));
            await SendAdminRecoveryAsync();
        }
        finally { Busy = false; }
    }
    [RelayCommand] private async Task ResumeAdminRecoveryAsync()
    {
        if (!CanResumeAdminRecovery) return;
        Busy = true;
        try { await SendAdminRecoveryAsync(); }
        finally { Busy = false; }
    }
    private async Task SendAdminRecoveryAsync()
    {
        var previous = AdminRecoveryInstallation!.Operation?.OperationId;
        await AdminRecoveryInstallation.SubmitAsync(_adminSubmission!.RecoverOperationId is null ? InstallationOperationKind.Configure : InstallationOperationKind.Repair, _adminSubmission);
        if (!AdminRecoveryInstallation.HasPendingSubmission || AdminRecoveryInstallation.Operation?.OperationId is { } accepted && accepted != previous) _adminSubmission = null;
        NotifyState();
    }
    [RelayCommand] public async Task RefreshAsync()
    {
        if (_invalid || _reading) return;
        _reading = true;
        try { Snapshot = await ReadCurrentInstanceAsync(); Notice = Snapshot.ProblemCode is { } code ? DatabaseStatus.Key(code) : DatabaseStatus.Literal(""); }
        catch (OperationCanceledException) { }
        catch { Snapshot = null; Notice = DatabaseStatus.Key("database.state_unavailable"); }
        finally { _reading = false; NotifyState(); }
    }
    private async Task<PostgreSqlState> ReadCurrentInstanceAsync()
    {
        try { return await client.ReadAsync(_lifetime.Token, _activeInstance); }
        catch (InstallationApiException error) when (_activeInstance is not null && error.ProblemCode == "database.instance_invalid")
        {
            _activeInstance = null;
            SelectedInstance = null;
            ClearInstanceDrafts();
            return await client.ReadAsync(_lifetime.Token);
        }
    }
    [RelayCommand] private Task InitializeAsync() => SubmitAsync(PostgreSqlAction.Initialize);
    [RelayCommand] private Task StartAsync() => SubmitAsync(PostgreSqlAction.Start);
    [RelayCommand] private Task StopAsync() => SubmitAsync(PostgreSqlAction.Stop);
    [RelayCommand] private Task VerifyAsync() => SubmitAsync(PostgreSqlAction.Verify);
    private async Task SubmitAsync(PostgreSqlAction action)
    {
        if (!Writable || Snapshot is not { } before) return;
        if (action == PostgreSqlAction.Initialize && !CanInitialize || action == PostgreSqlAction.Start && !CanStart
            || action == PostgreSqlAction.Stop && !CanStop || action == PostgreSqlAction.Verify && !CanVerify) return;
        Busy = true;
        try
        {
            var port = action == PostgreSqlAction.Initialize ? await (ChoosePortAsync?.Invoke() ?? Task.FromResult<int?>(null)) : before.Port;
            if (port is null || _invalid) return;
            if (ConfirmAsync is null || !await ConfirmAsync(action, before) || _invalid) return;
            await SendAsync(InstallationOperationKind.Configure, new PostgreSqlInstallationRequest(true,
                Command: new PostgreSqlCommand(action, action == PostgreSqlAction.Initialize ? Guid.NewGuid() : before.InstanceId!.Value, before.Revision, port.Value)));
        }
        finally { Busy = false; }
    }
    [RelayCommand] private async Task RecoverAsync()
    {
        if (!CanRecover || Snapshot?.PendingOperationId is not { } id) return;
        Busy = true;
        try
        {
            if (ConfirmRecoveryAsync is null || !await ConfirmRecoveryAsync(id) || _invalid) return;
            await SendAsync(InstallationOperationKind.Repair, new PostgreSqlInstallationRequest(true, RecoverOperationId: id));
        }
        finally { Busy = false; }
    }
    private async Task SendAsync(InstallationOperationKind kind, PostgreSqlInstallationRequest request)
    {
        _submission = request; _submissionKind = kind; NotifyState();
        var previous = Installation.Operation?.OperationId;
        await Installation.SubmitAsync(kind, request);
        if (!Installation.HasPendingSubmission || Installation.Operation?.OperationId is { } accepted && accepted != previous) _submission = null;
        NotifyState();
    }
    [RelayCommand] private async Task ResumeAsync()
    {
        if (!CanResume || _submission is not { } request) return;
        Busy = true;
        try { await SendAsync(_submissionKind, request); }
        finally { Busy = false; }
    }
    public void Invalidate() { MySql?.Invalidate(); _invalid = true; _lifetime.Cancel(); MaintenanceManager?.Invalidate(); AccountManager?.Invalidate(); RemoteManager?.Invalidate(); Snapshot = null; Notice = DatabaseStatus.Key("database.session_changed"); NotifyState(); }
    public void Dispose() { Invalidate(); MySql?.Dispose(); _lifetime.Dispose(); Installation?.Dispose(); AdminRecoveryInstallation?.Dispose(); MaintenanceManager?.Dispose(); AccountManager?.Dispose(); RemoteManager?.Dispose(); }
}
