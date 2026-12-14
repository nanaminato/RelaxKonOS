using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.ViewModels.Login;
using RelaxKonOS.Client.Views.Login;
using RelaxKonOS.Protocol.ServerCenter;

await UsageMemoryChecks.RunAsync(Check);

AppBuilder.Configure<PickerTestApp>().UseHeadless(new AvaloniaHeadlessPlatformOptions()).SetupWithoutStarting();
LoginWindowLifetimeChecks.Run(Check);
var directory = Path.Combine(Path.GetTempPath(), "rk-login-selection-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(directory);
try
{
    var targets = new HostTargetStore(directory);
    var keys = new SshHostKeyTrustStore(directory);
    var store = new LoginTunnelStore(directory);
    var tunnel = SshLoginTunnelProfile.Create("192.168.1.2", 22, "ssh-user", "https://127.0.0.1:5000");
    store.Save(tunnel);
    var credentials = DispatchProxy.Create<ISshCredentialStore, PickerCredentials>();
    var lookup = (PickerCredentials)(object)credentials;
    var vm = new LoginViewModel(DispatchProxy.Create<IAuthSession, SelectionAuthStub>(),
        new LoginLocalizationService(new LocalLanguageStore()),
        new ServerEndpointResolver(new HttpClient(), new ServerCertificateTrust(directory)),
        new SshDesktopSession(null!, new RelaxKonOS.Client.Services.ShellSettings(null!)), targets, keys, credentials,
        new ServerCenterConnectionResolver(keys, targets, new SshNetServerCenterTransportFactory()), store);
    var tunnelLogin = new SavedLoginProfile(tunnel.ServiceId, "server-user", "server-password", DateTimeOffset.UtcNow) { DisplayName = tunnel.DisplayText };
    var directLogin = new SavedLoginProfile("https://192.168.1.2:5000", "direct-user", null, DateTimeOffset.UtcNow);
    vm.SavedProfiles.Add(tunnelLogin);
    vm.SavedProfiles.Add(directLogin);
    var view = new LoginView { DataContext = vm };
    var window = new Window { Content = view, Width = 700, Height = 900 };
    window.Show();
    Dispatcher.UIThread.RunJobs();
    var picker = view.FindControl<ComboBox>("SavedServerPicker")!;
    var address = view.FindControl<TextBox>("ServerAddressInput")!;
    Check(!picker.IsEditable, "Saved records do not write display summaries into the address editor.");
    picker.SelectedItem = tunnelLogin;
    Dispatcher.UIThread.RunJobs();
    Check(vm.UseLoginTunnel && address.Text == tunnel.RemoteUrl && vm.ServerUrl == tunnel.RemoteUrl,
        "Selecting a tunnel login fills its remote URL in the actual address control.");
    Check(vm.Identifier == "server-user" && vm.TunnelUserName == "ssh-user" && vm.TunnelHost == "192.168.1.2" && vm.TunnelPort == "22",
        "Server and SSH accounts are filled independently.");
    vm.IsPasswordVisible = true;
    picker.SelectedItem = directLogin;
    Check(!vm.IsPasswordVisible && vm.ShowOptions && !vm.CanToggleCredentials,
        "A passwordless profile stays editable and resets password visibility.");
    Dispatcher.UIThread.RunJobs();
    Check(!vm.UseLoginTunnel && address.Text == directLogin.DirectServerUrl && vm.Identifier == "direct-user",
        "Selecting a direct login restores its address and account.");
    picker.SelectedItem = tunnelLogin;
    Dispatcher.UIThread.RunJobs();
    Check(vm.UseLoginTunnel && address.Text == tunnel.RemoteUrl && ReferenceEquals(vm.SelectedProfile, tunnelLogin),
        "Repeated selection retains the selected profile and remote URL.");
    address.Text = "https://127.0.0.1:5001";
    Dispatcher.UIThread.RunJobs();
    Check(vm.ServerUrl == address.Text && vm.UseLoginTunnel, "Manual remote-address edits remain editable without clearing tunnel mode.");
    var reuse = view.FindControl<CheckBox>("ReuseServerCredentialsToggle")!;
    var separate = view.FindControl<StackPanel>("SeparateSshCredentials")!;
    var keyMode = view.FindControl<CheckBox>("TunnelPrivateKeyToggle")!;
    var secret = view.FindControl<TextBox>("TunnelSecretInput")!;
    var passwordHint = secret.PlaceholderText;
    secret.Text = "test-password";
    Dispatcher.UIThread.RunJobs();
    Check(vm.TunnelSecret == "test-password", "SSH password input updates the form.");
    keyMode.IsChecked = true;
    Dispatcher.UIThread.RunJobs();
    Check(secret.AcceptsReturn && secret.PlaceholderText != passwordHint && string.IsNullOrEmpty(secret.Text),
        "Private key mode clears the password and changes the input hint.");
    secret.Text = string.Concat(Enumerable.Repeat("key-line\n", 40));
    vm.TunnelPassphrase = "test-passphrase";
    Dispatcher.UIThread.RunJobs();
    Check(vm.TunnelSecret.Contains('\n') && secret.MaxHeight == 120, "Multiline keys use a bounded editor.");
    keyMode.IsChecked = false;
    Dispatcher.UIThread.RunJobs();
    Check(!secret.AcceptsReturn && secret.PlaceholderText == passwordHint && string.IsNullOrEmpty(secret.Text)
        && vm.TunnelPassphrase.Length == 0, "Password mode discards both key and passphrase.");
    keyMode.IsChecked = true;
    vm.TunnelSecret = "key";
    reuse.IsChecked = true;
    Dispatcher.UIThread.RunJobs();
    Check(vm.UseServerCredentialsForTunnel && !vm.TunnelUsePrivateKey && vm.ShowOptions && !separate.IsVisible && vm.TunnelSecret.Length == 0,
        "Credential reuse hides separate SSH fields and makes Server credentials editable.");
    reuse.IsChecked = false;
    Dispatcher.UIThread.RunJobs();
    Check(!vm.UseServerCredentialsForTunnel && separate.IsVisible,
        "Turning reuse off shows the independent SSH credential fields.");
    var remembered = new SavedLoginProfile("https://first.example:5000", "saved-user", "saved-secret", DateTimeOffset.UtcNow);
    vm.SavedProfiles.Add(remembered);
    picker.SelectedItem = remembered;
    Dispatcher.UIThread.RunJobs();
    var editCredentials = view.FindControl<Button>("EditCredentials")!;
    Check(editCredentials.IsVisible && !vm.ShowOptions && !vm.IsPasswordVisible, "A saved direct connection starts collapsed.");
    vm.ToggleOptionsCommand.Execute(null);
    vm.IsPasswordVisible = true;
    vm.ToggleOptionsCommand.Execute(null);
    Check(!vm.ShowOptions && !vm.IsPasswordVisible, "Collapsing credentials also masks the password.");
    address.Text = "https://FIRST.example:5000/";
    Dispatcher.UIThread.RunJobs();
    Check(vm.SelectedProfile == remembered && vm.Password == "saved-secret",
        "Equivalent URL normalization preserves the saved credential binding.");
    address.Text = "https://second.example:5000";
    Dispatcher.UIThread.RunJobs();
    Check(vm.SelectedProfile is null && vm.Password.Length == 0 && !vm.RememberPassword && vm.ShowOptions && picker.SelectedItem is null,
        "Editing the target detaches the old saved record and clears its hidden password.");
    picker.SelectedItem = remembered;
    Dispatcher.UIThread.RunJobs();
    vm.Identifier = "different-user";
    Dispatcher.UIThread.RunJobs();
    Check(vm.SelectedProfile is null && vm.Password.Length == 0 && !vm.RememberPassword,
        "Changing the account cannot reuse another saved account's password.");
    vm.Password = "manual-secret";
    address.Text = "https://third.example:5000";
    Dispatcher.UIThread.RunJobs();
    Check(vm.Password == "manual-secret", "Unbound manually entered credentials remain editable when correcting an address.");
    var ssh = new SavedSshLoginProfile("host.invalid", 2222, "review", DateTimeOffset.UtcNow);
    var saved = new SshCredentialRecord(ssh.Host, ssh.Port, ssh.UserName, SshCredentialKind.Password,
        "fixture-only", null, DateTimeOffset.UtcNow);
    vm.UseSshLogin = true;
    vm.SavedSshHosts.Add(ssh);
    lookup.Response = Task.FromResult<SshCredentialRecord?>(saved);
    vm.SelectedSshHost = ssh;
    Dispatcher.UIThread.RunJobs();
    Check(vm.Password == saved.Secret && vm.RememberPassword, "SSH selection fills its own saved password.");
    vm.UseSshLogin = false;
    Check(vm.Password.Length == 0, "Leaving SSH clears the saved password.");
    vm.UseSshLogin = true;
    Dispatcher.UIThread.RunJobs();
    Check(vm.Password == saved.Secret, "Returning to SSH retains a synchronously restored password.");
    vm.IsPasswordVisible = true;
    vm.Identifier = "another-user";
    Check(vm.Password.Length == 0 && !vm.RememberPassword && !vm.IsPasswordVisible,
        "Editing the SSH account clears and masks the saved password.");
    vm.SelectedSshHost = null;
    vm.SelectedSshHost = ssh;
    Check(vm.Password == saved.Secret, "Reselecting the SSH login fills it again.");
    vm.ServerUrl = "host.invalid:2223";
    Check(vm.Password.Length == 0 && !vm.RememberPassword, "Changing only the SSH port detaches the password.");
    vm.Password = "manual";
    vm.ServerUrl = "other.invalid:22";
    Check(vm.Password == "manual", "Correcting an unbound SSH draft keeps manual input.");
    var pending = new TaskCompletionSource<SshCredentialRecord?>();
    lookup.Response = pending.Task;
    vm.SelectedSshHost = null;
    vm.SelectedSshHost = ssh;
    vm.Password = "temporary";
    vm.Password = "";
    pending.SetResult(saved);
    Dispatcher.UIThread.RunJobs();
    Check(vm.Password.Length == 0 && !vm.RememberPassword, "Late SSH lookup cannot undo a deliberate clear.");
    var afterClose = new TaskCompletionSource<SshCredentialRecord?>();
    lookup.Response = afterClose.Task;
    vm.SelectedSshHost = null;
    vm.SelectedSshHost = ssh;
    vm.CancelWindowOperations();
    afterClose.SetResult(saved);
    Dispatcher.UIThread.RunJobs();
    Check(vm.Password.Length == 0, "Closing login prevents late SSH password restoration.");
    window.Close();
}
finally { Directory.Delete(directory, true); }

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
    Console.WriteLine("PASS: " + message);
}
class PickerTestApp : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());
}
class SelectionAuthStub : DispatchProxy
{
    protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
    {
        "add_StateChanged" or "remove_StateChanged" => null,
        "get_State" => AuthSessionState.Unauthenticated,
        _ => throw new NotSupportedException(method?.Name)
    };
}

class PickerCredentials : DispatchProxy
{
    public Task<SshCredentialRecord?> Response { get; set; } = Task.FromResult<SshCredentialRecord?>(null);
    protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
    {
        nameof(ISshCredentialStore.FindAsync) => Response,
        _ => throw new NotSupportedException(method?.Name)
    };
}
