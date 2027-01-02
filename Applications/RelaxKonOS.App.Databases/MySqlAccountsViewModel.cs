using RelaxKonOS.AppSDK;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Databases;

namespace RelaxKonOS.App.Databases;

public sealed record MySqlGrantChoice(MySqlGrant Value, DatabaseStatus Label);

public sealed partial class MySqlViewModel
{
    public InstallationTaskViewModel? AccountInstallation { get; set; }
    public Func<Task<bool>>? AuthorizeAccountsAsync { get; set; }
    private InstallationTaskViewModel? _submissionTask;
    [ObservableProperty] private string _databaseName = "";
    [ObservableProperty] private string _userName = "";
    [ObservableProperty] private string _accountPassword = "";
    [ObservableProperty] private string? _selectedDatabase;
    [ObservableProperty] private MySqlAccount? _selectedAccount;
    [ObservableProperty] private MySqlGrantChoice _selectedGrant = new(MySqlGrant.ReadOnly, DatabaseStatus.Key("database.permission.ReadOnly"));
    public IReadOnlyList<string> Databases => State?.Databases ?? [];
    public IReadOnlyList<MySqlAccount> Accounts => State?.Accounts ?? [];
    public IReadOnlyList<MySqlGrantChoice> Grants { get; } = Enum.GetValues<MySqlGrant>()
        .Select(value => new MySqlGrantChoice(value, DatabaseStatus.Key("database.permission." + value))).ToArray();
    public bool CanManageAccounts => Writable && AccountInstallation is { IsActive: false } && State is { Running: true, Verified: true };

    [RelayCommand] private Task CreateDatabaseAsync() => SubmitAccountAsync(MySqlAction.CreateDatabase);
    [RelayCommand] private Task CreateAccountAsync() => SubmitAccountAsync(MySqlAction.CreateAccount);
    [RelayCommand] private Task SetGrantAsync() => SubmitAccountAsync(MySqlAction.SetGrant);
    [RelayCommand] private Task ChangePasswordAsync() => SubmitAccountAsync(MySqlAction.ChangePassword);

    private async Task SubmitAccountAsync(MySqlAction action)
    {
        if (!CanManageAccounts || State is not { InstanceId: { } instance } snapshot) return;
        var secret = action is MySqlAction.CreateAccount or MySqlAction.ChangePassword ? AccountPassword : null;
        var reference = secret is not null ? Guid.NewGuid() : (Guid?)null;
        var account = action switch
        {
            MySqlAction.CreateDatabase => new MySqlAccountCommand(instance, DatabaseName.Trim()),
            MySqlAction.CreateAccount => new MySqlAccountCommand(instance, SelectedDatabase ?? "", UserName.Trim(), "localhost", SelectedGrant?.Value, reference),
            _ when SelectedAccount is { } target => new MySqlAccountCommand(instance, target.Database, target.User, target.Host,
                action == MySqlAction.SetGrant ? SelectedGrant?.Value : null, reference),
            _ => null
        };
        if (account?.Valid(action) != true || secret is not null && !MySqlAccountCommand.Password(secret))
        {
            Notice = DatabaseStatus.Key("database.mysql_account_invalid");
            return;
        }
        bool Current() => !_invalid && connection.IsCurrent && State == snapshot && CanManage &&
            AccountInstallation is { IsActive: false } && !Installation.IsActive && _submission is null &&
            (secret is null || AccountPassword == secret);
        Busy = true;
        try
        {
            if (ConfirmAccountAsync is null || !await ConfirmAccountAsync(action, account) || !Current()) return;
            if (reference is { } id && !await StageAccountSecretAsync(new PostgreSqlCredentialRequest(id, instance, secret!), Current)) return;
            if (!Current()) return;
            _submission = new MySqlRequest(true, action, snapshot.Revision, Account: account);
            _submissionTask = AccountInstallation;
            await SendAsync();
        }
        catch (Exception error) when (error is InstallationApiException or HttpRequestException or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException)
        { Notice = DatabaseStatus.Key("database.credential_unavailable"); }
        finally
        {
            AccountPassword = "";
            Busy = false;
        }
    }

    public Func<MySqlAction, MySqlAccountCommand, Task<bool>>? ConfirmAccountAsync { get; set; }

    private async Task<bool> StageAccountSecretAsync(PostgreSqlCredentialRequest value, Func<bool> current)
    {
        try { await client.StageCredentialAsync(value, _lifetime.Token); }
        catch (InstallationApiException error) when (error.ProblemCode == "elevation-required")
        {
            if (!current() || AuthorizeAccountsAsync is null || !await AuthorizeAccountsAsync() || !current()) return false;
            await client.StageCredentialAsync(value, _lifetime.Token);
        }
        return true;
    }
}
