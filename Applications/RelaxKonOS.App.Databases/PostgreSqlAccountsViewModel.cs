using RelaxKonOS.AppSDK;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Databases;
using RelaxKonOS.Protocol.Installations;

namespace RelaxKonOS.App.Databases;

public sealed record PostgreSqlPermissionChoice(PostgreSqlPermission Value, DatabaseStatus Label);
public sealed partial class PostgreSqlAccountsViewModel(IServerPostgreSql client, InstallationTaskViewModel installation) : ObservableObject, IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private bool _invalid;
    private PostgreSqlAccountCommand? _pending;
    private PostgreSqlCredentialRequest? _pendingSecret;
    public InstallationTaskViewModel Installation { get; } = installation;
    public bool CanManage { get; set; }
    public Func<bool>? LifecycleBusy { get; set; }
    public bool HasPendingRequest => _pending is not null;
    public Func<PostgreSqlAccountCommand, Task<bool>>? ConfirmAsync { get; set; }
    public Func<Task<bool>>? AuthorizeAsync { get; set; }
    public Func<Task<bool>>? ConfirmRecoveryAsync { get; set; }
    [ObservableProperty] private PostgreSqlState? _snapshot;
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private string _newDatabase = "";
    [ObservableProperty] private string _newAccount = "";
    [ObservableProperty] private string _password = "";
    [ObservableProperty] private string _passwordAgain = "";
    [ObservableProperty] private PostgreSqlDatabase? _selectedDatabase;
    [ObservableProperty] private PostgreSqlAccount? _selectedAccount;
    [ObservableProperty] private DatabaseStatus _notice = DatabaseStatus.Literal("");
    public IReadOnlyList<PostgreSqlPermissionChoice> Permissions { get; } = Enum.GetValues<PostgreSqlPermission>()
        .Select(x => new PostgreSqlPermissionChoice(x, DatabaseStatus.Key("database.permission." + x))).ToArray();
    [ObservableProperty] private PostgreSqlPermissionChoice? _selectedPermission;
    public IReadOnlyList<PostgreSqlDatabase> Databases => Snapshot?.Databases ?? [];
    public IReadOnlyList<PostgreSqlAccount> Accounts => Snapshot?.Accounts?.Where(x => x.Database == SelectedDatabase?.Name).ToArray() ?? [];
    public bool Ready => LifecycleBusy?.Invoke() != true && !_invalid && !Busy && _pending is null && !Installation.IsActive && CanManage
        && Snapshot is { Running: true, Managed: true, ConnectionVerified: true, PendingOperationId: null, ProblemCode: null };
    public bool CanCreateDatabase => Ready && PostgreSqlAccountValidation.Name(NewDatabase);
    private bool ValidPassword => PostgreSqlAccountValidation.Password(Password) && Password == PasswordAgain;
    public bool CanCreateAccount => Ready && SelectedDatabase is not null && PostgreSqlAccountValidation.Name(NewAccount) && ValidPassword && SelectedPermission is not null;
    public bool CanChangePassword => Ready && SelectedAccount is not null && ValidPassword;
    public bool CanSetGrant => Ready && SelectedAccount is not null && SelectedPermission is not null && SelectedPermission.Value != SelectedAccount.Permission;
    public bool CanResume => !_invalid && !Busy && CanManage && _pending is not null && !Installation.IsActive;
    public bool CanRecover => !_invalid && !Busy && CanManage && _pending is null && !Installation.IsActive && Snapshot?.PendingAccount is not null;
    public bool ApplicationsNeedUpdate => SelectedAccount?.ApplicationsNeedUpdate == true;
    public string ConnectionInfo => SelectedAccount is { } a ? $"127.0.0.1:{Snapshot?.Port}  /  {a.Database}  /  {a.Name}" : "—";
    public string OwnerRole => SelectedDatabase?.Owner ?? "—";
    partial void OnSnapshotChanged(PostgreSqlState? value)
    {
        var db = SelectedDatabase?.Name; var account = SelectedAccount?.Name;
        SelectedDatabase = Databases.FirstOrDefault(x => x.Name == db) ?? Databases.FirstOrDefault();
        SelectedAccount = Accounts.FirstOrDefault(x => x.Name == account);
        SelectedPermission ??= Permissions[0]; Notify();
    }
    partial void OnSelectedDatabaseChanged(PostgreSqlDatabase? value) { SelectedAccount = null; Notify(); }
    partial void OnSelectedAccountChanged(PostgreSqlAccount? value) { if (value is not null) SelectedPermission = Permissions.Single(x => x.Value == value.Permission); Notify(); }
    partial void OnSelectedPermissionChanged(PostgreSqlPermissionChoice? value) => Notify();
    partial void OnPasswordChanged(string value) => Notify();
    partial void OnPasswordAgainChanged(string value) => Notify();
    partial void OnNewAccountChanged(string value) => Notify();
    partial void OnNewDatabaseChanged(string value) => Notify();
    partial void OnBusyChanged(bool value) => Notify();
    public void Notify()
    {
        foreach (var name in new[] { nameof(HasPendingRequest), nameof(Databases), nameof(Accounts), nameof(Ready), nameof(CanCreateDatabase), nameof(CanCreateAccount), nameof(CanSetGrant), nameof(CanChangePassword), nameof(CanResume), nameof(CanRecover), nameof(ApplicationsNeedUpdate), nameof(ConnectionInfo), nameof(OwnerRole) }) OnPropertyChanged(name);
    }
    [RelayCommand] private Task CreateDatabaseAsync() => SubmitAsync(PostgreSqlAccountAction.CreateDatabase, CanCreateDatabase);
    [RelayCommand] private Task CreateAccountAsync() => SubmitAsync(PostgreSqlAccountAction.CreateAccount, CanCreateAccount);
    [RelayCommand] private Task SetGrantAsync() => SubmitAsync(PostgreSqlAccountAction.SetGrant, CanSetGrant);
    [RelayCommand] private Task ChangePasswordAsync() => SubmitAsync(PostgreSqlAccountAction.ChangePassword, CanChangePassword);
    private async Task SubmitAsync(PostgreSqlAccountAction action, bool allowed)
    {
        if (!allowed || Snapshot?.InstanceId is not { } instance) return;
        Busy = true;
        try
        {
            var reference = action is PostgreSqlAccountAction.CreateAccount or PostgreSqlAccountAction.ChangePassword ? Guid.NewGuid() : (Guid?)null;
            var command = new PostgreSqlAccountCommand(action, instance, Snapshot.Revision,
                action == PostgreSqlAccountAction.CreateDatabase ? NewDatabase : SelectedDatabase!.Name,
                action == PostgreSqlAccountAction.CreateDatabase ? null : action == PostgreSqlAccountAction.CreateAccount ? NewAccount : SelectedAccount!.Name,
                action is PostgreSqlAccountAction.CreateAccount or PostgreSqlAccountAction.SetGrant ? SelectedPermission!.Value : null, reference);
            var reviewed = Snapshot;
            var password = reference.HasValue ? Password : null;
            if (ConfirmAsync is null || !await ConfirmAsync(command) || _invalid || !CanManage || Snapshot != reviewed ||
                Installation.IsActive || LifecycleBusy?.Invoke() == true ||
                password is not null && (Password != password || PasswordAgain != password)) return;
            _pending = command;
            if (reference is { } id) _pendingSecret = new PostgreSqlCredentialRequest(id, instance, password!);
            Password = ""; PasswordAgain = "";
            await RunPendingAsync();
        }
        finally { Busy = false; }
    }
    private async Task RunPendingAsync()
    {
        try
        {
            if (_pendingSecret is { } secret)
            {
                bool Current()
                {
                    if (!_invalid && CanManage && !Installation.IsActive && _pending is { } command &&
                        Snapshot is { Managed: true, Running: true, ConnectionVerified: true, PendingOperationId: null, ProblemCode: null } state &&
                        state.InstanceId == command.InstanceId && state.Revision == command.ExpectedRevision) return true;
                    _pending = null;
                    _pendingSecret = null;
                    Notice = DatabaseStatus.Key("database.credential_unavailable");
                    return false;
                }
                if (!Current()) return;
                try { await client.StageCredentialAsync(secret, _lifetime.Token); }
                catch (InstallationApiException ex) when (ex.ProblemCode == "elevation-required")
                {
                    if (!Current() || AuthorizeAsync is null || !await AuthorizeAsync() || !Current()) return;
                    await client.StageCredentialAsync(secret, _lifetime.Token);
                }
                if (!Current()) return;
                _pendingSecret = null;
            }
            if (_invalid || _pending is null) return;
            await Installation.SubmitAsync(InstallationOperationKind.Configure, new PostgreSqlInstallationRequest(true, AccountCommand: _pending));
            if (!Installation.HasPendingSubmission) _pending = null;
            Notice = DatabaseStatus.Literal("");
        }
        catch (InstallationApiException ex)
        {
            Notice = DatabaseStatus.Key(ex.ProblemCode);
            if (ex.Status is System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.Conflict) { _pending = null; _pendingSecret = null; }
        }
        catch (OperationCanceledException) { }
        catch { Notice = DatabaseStatus.Key("database.account_request_pending"); }
        finally { Notify(); }
    }
    [RelayCommand] private async Task ResumeAsync() { if (!CanResume) return; Busy = true; try { await RunPendingAsync(); } finally { Busy = false; } }
    [RelayCommand] private async Task RecoverAsync()
    {
        if (!CanRecover || Snapshot?.PendingOperationId is not { } original) return;
        Busy = true;
        try
        {
            var reviewed = Snapshot;
            if (ConfirmRecoveryAsync is null || !await ConfirmRecoveryAsync() || _invalid || !CanManage ||
                Snapshot != reviewed || Installation.IsActive) return;
            await Installation.SubmitAsync(InstallationOperationKind.Repair, new PostgreSqlInstallationRequest(true, RecoverOperationId: original));
        }
        finally { Busy = false; }
    }
    public void Invalidate() { _invalid = true; _lifetime.Cancel(); Password = ""; PasswordAgain = ""; _pendingSecret = null; _pending = null; Snapshot = null; Notify(); }
    public void Dispose() { Invalidate(); _lifetime.Dispose(); Installation.Dispose(); }
}
