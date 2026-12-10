using RelaxKonOS.AppSDK;
using System.Net;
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
        Busy = true;
        try
        {
            if (ConfirmAccountAsync is null || !await ConfirmAccountAsync(action, account) || _invalid) return;
            if (reference is { } id && !await StageAccountSecretAsync(new PostgreSqlCredentialRequest(id, instance, secret!))) return;
            if (_invalid || !connection.IsCurrent) return;
            _submission = new MySqlRequest(true, action, snapshot.Revision, Account: account);
            _submissionTask = AccountInstallation;
            await SendAsync();
        }
        catch (Exception error) when (error is HttpRequestException or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException)
        { Notice = DatabaseStatus.Key("database.credential_unavailable"); }
        finally
        {
            AccountPassword = "";
            Busy = false;
        }
    }

    public Func<MySqlAction, MySqlAccountCommand, Task<bool>>? ConfirmAccountAsync { get; set; }

    private async Task<bool> StageAccountSecretAsync(PostgreSqlCredentialRequest value)
    {
        Task<HttpStatusCode> Stage() => _invalid || !connection.IsCurrent
            ? Task.FromResult(HttpStatusCode.Unauthorized)
            : client.StageCredentialAsync(value, _lifetime.Token);
        var status = await Stage();
        if (status == HttpStatusCode.Forbidden && AuthorizeAccountsAsync is not null && await AuthorizeAccountsAsync())
            status = await Stage();
        if ((int)status is >= 200 and < 300) return true;
        Notice = DatabaseStatus.Key("database.credential_unavailable");
        return false;
    }
}
