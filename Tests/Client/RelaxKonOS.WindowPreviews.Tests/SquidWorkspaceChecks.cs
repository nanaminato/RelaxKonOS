using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.App.Squid.Views;
using RelaxKonOS.App.Squid;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Core.Applications;
using IServerSquid = RelaxKonOS.AppSDK.IServerSquid;
using Avalonia.LogicalTree;
using Avalonia.Controls;
using System.Reflection;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Workspace;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.Client.Apps.Squid;
using RelaxKonOS.Protocol.GatewayProxy;
using RelaxKonOS.Protocol.Proxy;

internal static class SquidWorkspaceChecks
{
    public static async Task VerifyCapabilityAsync()
    {
        await SquidObservationChecks.RunAsync();
        var id = new AppId("relaxkonos.squid");
        var permissions = new CertificateCapabilityChecks.Permission(id.Value);
        var session = DispatchProxy.Create<IAuthSession, SquidCapabilityAuthFixture>();
        var auth = (EventAlertsAuthFixture)(object)session;
        var memory = new UsageMemoryStore(Path.Combine(AppContext.BaseDirectory, "preview-qa", "squid-sdk-memory.json"));
        var transport = new SquidClientStub();
        var opened = 0;
        using var lifetime = new CancellationTokenSource();
        IServerSquid squid = new ServerSquidCapability(id, permissions, new ExternalServerConnection(memory.Capture(session)),
            () => { opened++; return transport; }, lifetime.Token);
        var request = new SquidLifecycleRequest(SquidServiceAction.Reload);

        permissions.Granted.Add(AppPermissions.ServerProxyRead);
        await RejectAsync<UnauthorizedAccessException>(() => squid.ReadAsync(default));
        Check(opened == 0, "Proxy permission cannot initialize the Squid transport.");
        permissions.Granted.Add(AppPermissions.ServerSquidRead);
        transport.OnRead = () => permissions.Revision++;
        await RejectAsync<UnauthorizedAccessException>(() => squid.ReadAsync(default));
        transport.OnRead = null;
        await squid.ReadAsync(default);
        Console.WriteLine("PASS Squid discarded the response after a grant revision change.");
        await RejectAsync<UnauthorizedAccessException>(() => squid.RunLifecycleAsync(request, "request-key", default));
        permissions.Granted.Add(AppPermissions.ServerSquidManage);
        var accepted = await squid.RunLifecycleAsync(request, "request-key", default);
        await squid.OperationAsync(accepted.OperationId, default);
        transport.OperationKind = "proxy.configuration.apply";
        await RejectAsync<InvalidDataException>(() => squid.OperationAsync(accepted.OperationId, default));
        Check(opened == 1 && transport.Submissions is [("request-key", SquidLifecycleRequest)],
            "Only the authorized request may reach the captured transport.");

        var login = WorkspaceRecoveryChecks.Login();
        var credentials = (WorkspaceLoginFixture)(object)login;
        using var handler = new SquidHttpStub();
        using var http = new HttpClient(handler);
        var scoped = new ServerSquidCapability(id, permissions, new ExternalServerConnection(memory.Capture(login)),
            () => new RemoteSquidClient(http, login), lifetime.Token);
        credentials.OnToken = () => permissions.Revision++;
        await RejectAsync<UnauthorizedAccessException>(() => scoped.RunLifecycleAsync(request, "revoked", default));
        Check(handler.Calls == 0, "A grant revoked during token renewal must stop dispatch.");
        await scoped.RunLifecycleAsync(request, "fresh", default);
        Check(handler.Calls == 1 && handler.LastKey == "fresh", "Revocation must not leak into a fresh request.");
        Console.WriteLine("PASS Squid grant changed during token acquisition blocked dispatch and allowed a fresh request.");

        auth.ServiceId = "http://replacement.invalid";
        auth.NotifyStateChanged();
        await RejectAsync<InvalidOperationException>(() => squid.ReadAsync(default));
        lifetime.Cancel();
        await RejectAsync<OperationCanceledException>(() => squid.ReadAsync(default));
        Console.WriteLine("Squid SDK grants, operation scope, and session lifetime checks passed.");

        static async Task RejectAsync<T>(Func<Task> operation) where T : Exception
        {
            try { await operation(); }
            catch (T) { return; }
            throw new InvalidOperationException($"Expected {typeof(T).Name}.");
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern nint SendMessageW(nint hwnd, uint message, nuint key, nint flags);

    internal static async Task VerifyNativeAsync()
    {
        using var appearance = new RelaxKonOS.Client.Services.Theming.AppearanceService(Avalonia.Application.Current!,
            new RelaxKonOS.Client.Services.Theming.SystemStyleRegistry());
        var settings = new ShellSettings(appearance);
        var language = new LocalizationService(settings, new RelaxKonOS.Client.Services.ServerCenter.SshDesktopSession(null!, settings));
        using var services = new ServiceCollection().AddSingleton(language).BuildServiceProvider();
        typeof(RelaxKonOS.Client.App).GetProperty("Services")!.SetValue(null, services);
        var fake = new SquidClientStub();
        fake.Accounts.Add(new(new string('W', 64), true));
        using var vm = new SquidViewModel(fake, (key, fallback) => SquidLocalization.Resolve(language, key, fallback))
            { CanRead = true, CanManage = true };
        await vm.RefreshCommand.ExecuteAsync(null);
        var view = new SquidWorkspace(vm);
        var canvas = new Canvas { Width = 960, Height = 720 };
        var host = new Window { Content = canvas, Width = 960, Height = 720, Title = "Squid keyboard acceptance" };
        host.Show();
        try
        {
            var hwnd = host.TryGetPlatformHandle()!.Handle;
            static async Task WaitForAsync(Func<bool> ready)
            {
                var deadline = Environment.TickCount64 + 3000;
                while (!ready() && Environment.TickCount64 < deadline) await Task.Delay(20);
            }
            void Press(nuint key)
            {
                SendMessageW(hwnd, 0x100, key, 1);
                SendMessageW(hwnd, 0x101, key, unchecked((int)0xc0000001));
            }
            var manager = new RelaxKonOS.WindowManager.WindowManager();
            manager.Attach(canvas);
            var owner = manager.Create(new RelaxKonOS.WindowManager.WindowCreateOptions(new("test.squid"), "Squid", view,
                new RelaxKonOS.Core.Primitives.Rect(0, 0, 960, 720)));
            view.ShowEditorAsync = async (title, editor) =>
            {
                SquidEditorDialog? panel = null;
                try
                {
                    await manager.ShowDialogAsync<bool>(owner, title, modal => panel = new SquidEditorDialog(editor, modal),
                        new RelaxKonOS.Core.Primitives.Rect(240, 120, 440, 400));
                }
                finally { panel?.DetachEditor(); }
            };
            view.FindControl<Button>("PageButton5")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            foreach (var (culture, dark) in new[] { ("zh-CN", false), ("en-US", true), ("ja-JP", false) })
            {
                settings.Language = culture;
                settings.Appearance = settings.Appearance with { Mode = dark ? RelaxKonOS.Protocol.Desktop.ThemeKind.Dark : RelaxKonOS.Protocol.Desktop.ThemeKind.Light };
                vm.RefreshLanguage();
                foreach (var create in new[] { true, false })
                {
                    if (!create) vm.SelectedAccount = vm.Accounts.Single();
                    await Task.Delay(100);
                    var trigger = view.GetLogicalDescendants().OfType<Button>().Single(button =>
                        Equals(button.Tag, create ? "AccountEditor:new" : "AccountEditor"));
                    Check(trigger.Focus(), "The account trigger must receive focus.");
                    Press(13);
                    var field = view.FindControl<TextBox>(create ? "AccountNameBox" : "AccountPasswordBox")!;
                    await WaitForAsync(() => field.IsFocused);
                    Check(field.IsFocused, $"Expected {field.Name}, found {host.FocusManager?.GetFocusedElement()}.");
                    if (create)
                    {
                        Press(9);
                        await WaitForAsync(() => view.FindControl<TextBox>("AccountPasswordBox")!.IsFocused);
                        Check(view.FindControl<TextBox>("AccountPasswordBox")!.IsFocused, "Tab reaches password.");
                    }
                    var modalView = manager.Windows.Single(w => w != owner).View;
                    host.UpdateLayout();
                    var output = Path.Combine(AppContext.BaseDirectory, "preview-qa");
                    Directory.CreateDirectory(output);
                    using (var frame = new Avalonia.Media.Imaging.RenderTargetBitmap(
                        new Avalonia.PixelSize((int)modalView.Bounds.Width, (int)modalView.Bounds.Height)))
                    {
                        frame.Render(modalView);
                        frame.Save(Path.Combine(output, $"squid-account-native-{(create ? "create" : "edit")}-{culture}.png"),
                            Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                    }
                    Press(27);
                    await WaitForAsync(() => trigger.IsFocused && manager.Windows.Count == 1);
                    Check(trigger.IsFocused && manager.Windows.Count == 1, "Escape closes the editor and restores the opener.");
                    Console.WriteLine($"PASS native Squid {culture} create={create} scale={host.RenderScaling}");
                }
            }
        }
        finally { host.Close(); }
    }

    public static void Run(ShellSettings settings, LocalizationService language)
    {
        string Label(string key, string fallback) => SquidLocalization.Resolve(language, key, fallback);
        string Text(string key) => Label(key, key);
        // The Server answers the gateway contract on every platform, so the manifest must not narrow
        // itself back to Linux: that would hide the only window in which a Windows host can explain
        // itself, and the application must not borrow another application's icon either.
        var manifest = new SquidPackageApp().Manifest;
        Check(manifest.Server.SupportedPlatforms.Count == 0
            && manifest.Server.RequiredCapabilities.SequenceEqual([ServerCapabilities.GatewayProxy]),
            "Squid must reach every host that advertises gateway-proxy regardless of platform.");
        Check(manifest.IconPath == "avares://RelaxKonOS.App.Squid/Assets/squid.png",
            "Squid must render its own icon instead of the proxy manager icon.");

        VerifyObservation(settings, language);
        VerifyHttpContract();
        var updates = new SquidClientStub();
        using (var refreshed = new SquidViewModel(updates, Label) { CanRead = true, CanManage = true })
        {
            void RefreshPort(int port)
            {
                updates.Snapshot = updates.Snapshot with
                {
                    State = updates.Snapshot.State with { Configuration = new SquidConfiguration { Port = port } }
                };
                Complete(refreshed.RefreshCommand.ExecuteAsync(null));
            }
            RefreshPort(8123);
            Complete(refreshed.PreviewCommand.ExecuteAsync(null));
            RefreshPort(8123);
            Check(refreshed.HasPreview, "A status-only refresh preserves the current preview.");
            RefreshPort(8124);
            Check(refreshed.Port == "8124" && !refreshed.HasUnsavedChanges && !refreshed.HasPreview && !refreshed.HasDetail,
                "A clean form follows a changed server configuration without retaining old diagnostics.");
            refreshed.BindAddress = "::1";
            Check(refreshed.ListenerSummary.Resolve() == "[::1]:8124", "An IPv6 listener separates the host from the port.");
            refreshed.BindAddress = "127.0.0.1";
            refreshed.AllowRemoteClients = true;
            RefreshPort(8125);
            Check(refreshed.AllowRemoteClients && refreshed.Port == "8124" && refreshed.HasUnsavedChanges,
                "A loopback opt-in edit survives refresh even when the rendered file is unchanged.");
            refreshed.AllowRemoteClients = false;
            refreshed.Port = "8125";
            Check(!refreshed.HasUnsavedChanges, "The latest saved configuration becomes the comparison baseline.");
            updates.FailRead = true;
            Complete(refreshed.RefreshCommand.ExecuteAsync(null));
            Check(refreshed.IsUnavailable && !refreshed.HasUnsavedChanges && refreshed.DraftStateText.Resolve() == "—",
                "A read failure neither compares to factory defaults nor claims the configuration is up to date.");
            refreshed.Port = "invalid";
            updates.FailRead = false;
            RefreshPort(8126);
            Check(refreshed.Port == "invalid" && refreshed.HasUnsavedChanges, "Recovery preserves incomplete edits.");
        }
        var fake = new SquidClientStub();
        using var vm = new SquidViewModel(fake, Label);
        Check(!vm.RefreshCommand.CanExecute(null), "Permission decisions must precede requests.");
        vm.CanRead = true;
        Complete(vm.RefreshCommand.ExecuteAsync(null));
        Check(fake.Reads == 1 && vm.BindAddress == "127.0.0.1" && !vm.StartCommand.CanExecute(null), "Read-only users can read without enabling writes.");
        vm.CanManage = true;
        vm.Port = "8080"; vm.AllowedDomains = ".example.org\nexample.net"; vm.UpstreamHost = "127.0.0.1";
        Check(vm.BuildConfiguration() is { Port: 8080, AllowedDomains.Length: 2, Upstream.Port: 7890 }, "Editor fields must produce the current structured contract.");
        Complete(vm.RefreshCommand.ExecuteAsync(null));
        Check(vm.Port == "8080" && vm.HasUnsavedChanges, "Refreshing service facts must preserve unsaved edits.");
        fake.Snapshot = fake.Snapshot with { Status = fake.Snapshot.Status with { RecoveryRequired = true } };
        Complete(vm.RefreshCommand.ExecuteAsync(null));
        Check(!vm.StartCommand.CanExecute(null)
            && vm.StopCommand.CanExecute(null) && vm.DisableCommand.CanExecute(null) && vm.ValidateCommand.CanExecute(null), "Recovery permits only safe lifecycle actions and native validation.");
        vm.ConfirmReloadAsync = () => Task.FromResult(true);
        Complete(vm.LoadStoredCommand.ExecuteAsync(null));
        Check(vm.Port == "1270" && !vm.HasUnsavedChanges, "Explicit reload must restore saved structured state.");
        Check(!vm.LoadStoredCommand.CanExecute(null), "Nothing is offered to load while the draft matches the saved configuration.");
        vm.Port = "1271";
        Check(vm.LoadStoredCommand.CanExecute(null), "A dirty draft can be replaced by the saved configuration.");
        vm.Port = "1270";

        // Credentials live outside configuration drafts and are never returned by account reads.
        fake.Snapshot = fake.Snapshot with { Status = fake.Snapshot.Status with { RecoveryRequired = false, Managed = true } };
        Complete(vm.RefreshCommand.ExecuteAsync(null));
        vm.AccessModeIndex = (int)SquidAccessMode.Password;
        vm.AllowedNetworks = "";
        Check(vm.IsConfigurationValid && !vm.CanApply && vm.ShowNoEnabledAccounts,
            "Password-only drafts do not require networks but cannot publish before an account is enabled.");
        vm.NewAccountName = "desktop-test"; vm.AccountPassword = "test-only-Password!92";
        vm.CanManage = false;
        Complete(vm.CreateAccountCommand.ExecuteAsync(null));
        Check(!vm.CanCreateAccount, "Read-only users cannot submit account mutations.");
        vm.CanManage = true;
        Check(vm.CanCreateAccount && vm.HasAccountDraft, "A valid proxy account can be created and its unsubmitted password participates in the close guard.");
        Complete(vm.CreateAccountCommand.ExecuteAsync(null));
        Check(vm.AccountPassword.Length == 0 && !vm.HasAccountDraft && vm.Accounts.Single().Username == "desktop-test" && vm.CanApply,
            "Account creation clears the password field, refreshes metadata and unlocks password-mode publishing.");
        Check(!SquidConfigurationRenderer.Preview(vm.BuildConfiguration()).Configuration!.Contains("test-only-Password!92"),
            "Configuration previews never contain submitted account passwords.");
        vm.SelectedAccount = vm.Accounts.Single();
        vm.NewAccountName = "different";
        vm.AccountPassword = "test-only-NewPass!93";
        Check(!vm.CanCreateAccount && vm.CanResetAccountPassword, "Editing an account cannot create another user.");
        Check(vm.IsLastEnabledAccountProtected, "An unpublished password draft protects the last account.");
        Complete(vm.ResetAccountPasswordCommand.ExecuteAsync(null));
        Check(fake.Submissions.Last().Body is SquidAccountMutation { Action: SquidAccountAction.SetPassword } && vm.AccountPassword.Length == 0,
            "Password reset is a separate typed mutation and clears the input.");
        fake.Snapshot = fake.Snapshot with { State = fake.Snapshot.State with { Configuration = new SquidConfiguration { AccessMode = SquidAccessMode.Password } } };
        Complete(vm.RefreshCommand.ExecuteAsync(null));
        vm.SelectedAccount = vm.Accounts.Single();
        Check(!vm.CanToggleAccount && !vm.CanRemoveSelectedAccount, "Active authentication protects the last enabled account.");
        fake.Snapshot = fake.Snapshot with { State = fake.Snapshot.State with { Configuration = new SquidConfiguration { Port = 1270 } } };
        Complete(vm.RefreshCommand.ExecuteAsync(null));
        vm.SelectedAccount = vm.Accounts.Single();
        vm.AccessModeIndex = (int)SquidAccessMode.IpWhitelist;
        Complete(vm.ToggleAccountCommand.ExecuteAsync(null));
        Check(!vm.Accounts.Single().Enabled, "An account can be disabled while IP mode is active.");
        Complete(vm.ToggleAccountCommand.ExecuteAsync(null));
        Check(vm.Accounts.Single().Enabled, "A disabled account can be enabled again.");
        vm.ConfirmDeleteAccountAsync = _ => Task.FromResult(false);
        var beforeDelete = fake.Submissions.Count;
        Complete(vm.DeleteAccountCommand.ExecuteAsync(null));
        Check(fake.Submissions.Count == beforeDelete, "Cancelling account deletion preserves the account.");
        vm.ConfirmDeleteAccountAsync = _ => Task.FromResult(true);
        Complete(vm.DeleteAccountCommand.ExecuteAsync(null));
        Check(vm.Accounts.Count == 0, "Confirmed deletion refreshes account metadata.");
        vm.AccessModeIndex = (int)SquidAccessMode.IpWhitelist;
        vm.AllowedNetworks = "127.0.0.1/32";

        // The lifecycle buttons follow the observed service state instead of offering every action.
        fake.Snapshot = fake.Snapshot with { Status = fake.Snapshot.Status with { RecoveryRequired = false, Managed = true, Running = true, Enabled = true } };
        Complete(vm.RefreshCommand.ExecuteAsync(null));
        Check(!vm.StartCommand.CanExecute(null) && vm.StopCommand.CanExecute(null)
            && vm.RestartCommand.CanExecute(null) && vm.ReloadCommand.CanExecute(null)
            && !vm.EnableCommand.CanExecute(null) && vm.DisableCommand.CanExecute(null),
            "A running, enabled service offers stop, restart, reload and disable only.");
        var serviceRequests = fake.Submissions.Count;
        Complete(vm.StopCommand.ExecuteAsync(null));
        Check(fake.Submissions.Count == serviceRequests, "Stop requires a confirmation host.");
        vm.ConfirmServiceAsync = action =>
        {
            Check(action == SquidServiceAction.Stop && vm.IsBusy && !vm.RestartCommand.CanExecute(null),
                "Stop confirmation blocks a competing restart.");
            return Task.FromResult(false);
        };
        Complete(vm.StopCommand.ExecuteAsync(null));
        Check(fake.Submissions.Count == serviceRequests && !vm.IsBusy, "Cancelling stop leaves the service unchanged.");
        vm.ConfirmServiceAsync = action =>
        {
            vm.CanManage = false;
            return Task.FromResult(true);
        };
        Complete(vm.RestartCommand.ExecuteAsync(null));
        Check(fake.Submissions.Count == serviceRequests, "Losing management permission during confirmation prevents restart.");
        vm.CanManage = true;
        foreach (var action in new[] { SquidServiceAction.Restart, SquidServiceAction.Stop })
        {
            vm.ConfirmServiceAsync = requested => Task.FromResult(requested == action);
            var reads = fake.Reads;
            if (action == SquidServiceAction.Stop)
                fake.Snapshot = fake.Snapshot with { Status = fake.Snapshot.Status with { Running = false } };
            Complete((action == SquidServiceAction.Stop ? vm.StopCommand : vm.RestartCommand).ExecuteAsync(null));
            serviceRequests++;
            Check(fake.Submissions.Count == serviceRequests && fake.Submissions.Last().Body is SquidLifecycleRequest request
                && request.Action == action && fake.Reads > reads && vm.IsRunning == fake.Snapshot.Status.Running,
                $"Confirmed {action} submits once and reads the observed service state.");
        }
        var bootLabelWhenEnabled = vm.BootActionText.ToString();
        fake.Snapshot = fake.Snapshot with { Status = fake.Snapshot.Status with { Running = false, Enabled = false } };
        Complete(vm.RefreshCommand.ExecuteAsync(null));
        Check(vm.StartCommand.CanExecute(null) && vm.EnableCommand.CanExecute(null)
            && !vm.StopCommand.CanExecute(null) && !vm.RestartCommand.CanExecute(null) && !vm.ReloadCommand.CanExecute(null),
            "A stopped service offers start and enable only.");
        Check(vm.ToggleBootCommand.CanExecute(null) && vm.BootActionText.ToString() != bootLabelWhenEnabled,
            "The single boot control states the action the next click performs.");

        // Lifecycle actions need a managed file; the host refuses them, so the window must not offer them.
        fake.Snapshot = fake.Snapshot with { Status = fake.Snapshot.Status with { Managed = false } };
        Complete(vm.RefreshCommand.ExecuteAsync(null));
        Check(vm.ShowAdoptionRequired && vm.NeedsAdoption && !vm.StartCommand.CanExecute(null),
            "An unmanaged squid.conf blocks start until ownership is selected.");
        vm.AdoptExistingConfiguration = false;

        // A host without Squid still opens the window; it must explain the host instead of offering
        // a configuration or a lifecycle action that the Helper would reject anyway.
        fake.Snapshot = fake.Snapshot with { Status = fake.Snapshot.Status with { Supported = false, Installed = false, Managed = false, Running = false, Enabled = false } };
        Complete(vm.RefreshCommand.ExecuteAsync(null));
        Check(vm.ShowUnsupported && !vm.CanEdit && !vm.StartCommand.CanExecute(null)
            && !vm.ValidateCommand.CanExecute(null) && !vm.ToggleBootCommand.CanExecute(null),
            "An unsupported host shows the platform notice, offers no editable draft and disables every host action.");
        fake.Snapshot = fake.Snapshot with { Status = fake.Snapshot.Status with { Supported = true } };
        Complete(vm.RefreshCommand.ExecuteAsync(null));

        fake.Snapshot = fake.Snapshot with { Status = fake.Snapshot.Status with { PackageManagementSupported = false } };
        Complete(vm.RefreshCommand.ExecuteAsync(null));
        Check(vm.ShowPackageUnsupported,
            "A Linux host without supported package management explains the package limitation instead of offering an action.");
        var packageRequests = fake.Submissions.Count;
        Check(typeof(SquidViewModel).GetProperty("InstallCommand") is null
            && typeof(SquidViewModel).GetProperty("UninstallCommand") is null
            && typeof(SquidViewModel).GetProperty("CanInstall") is null
            && typeof(SquidViewModel).GetProperty("CanUninstall") is null,
            "Squid no longer exposes installation or removal; both belong to Component Center.");
        var navigations = new List<string>();
        using (var dependency = new RelaxKonOS.Client.Apps.ComponentCenter.ComponentDependencySettingsViewModel(
            "relaxkonos.squid", null, null, null!, () => 0, componentId => navigations.Add(componentId)))
        {
            Check(dependency.Components.Count == 1 && dependency.Components[0].ComponentId == "squid",
                "Squid settings observes the catalog's squid component dependency.");
            dependency.Components[0].ManageCommand.Execute(null);
        }
        Check(navigations.Count == 1 && navigations[0] == "squid" && fake.Submissions.Count == packageRequests,
            "Squid dependency settings navigate to Component Center without a package mutation.");
        fake.Snapshot = fake.Snapshot with { Status = fake.Snapshot.Status with { PackageManagementSupported = true } };
        Complete(vm.RefreshCommand.ExecuteAsync(null));

        // Draft problems are reported in the card that owns the field, and they gate every publish action.
        vm.Port = "999";
        Check(!vm.IsConfigurationValid && vm.ListenerProblems.Count == 1
            && !vm.PreviewCommand.CanExecute(null) && !vm.ValidateCommand.CanExecute(null),
            "An invalid port is reported in place and disables preview and validate.");
        vm.Port = "1270"; vm.AllowedNetworks = "";
        Check(vm.SourceProblems.Count == 1 && !vm.IsConfigurationValid, "An empty source list is reported on the listener card.");
        vm.AllowedNetworks = "127.0.0.1/32";
        Check(vm.IsConfigurationValid && vm.SourceProblems.Count == 0 && vm.ListenerProblems.Count == 0,
            "Correcting the draft clears the reported problems.");

        // A rendered file must never look current after the draft changed underneath it.
        Complete(vm.PreviewCommand.ExecuteAsync(null));
        Check(vm.HasPreview && !vm.IsPreviewStale, "Preview renders the current draft.");
        vm.AllowedDomains = "example.net";
        Check(vm.IsPreviewStale, "Editing after a preview marks the rendered file stale.");

        vm.CanManage = false;
        Check(vm.ShowReadOnly && !vm.CanEdit && !vm.PreviewCommand.CanExecute(null),
            "Observers get the read-only notice and no editable draft.");
        vm.CanManage = true;

        fake.Snapshot = fake.Snapshot with { Status = fake.Snapshot.Status with { Managed = true, Running = true, Enabled = true } };
        Complete(vm.RefreshCommand.ExecuteAsync(null));
        Complete(vm.PreviewCommand.ExecuteAsync(null));

        // Presentation must follow the same facts the actions do, and a closed editor must not be the
        // only place the current draft can be read.
        fake.Snapshot = fake.Snapshot with { Status = fake.Snapshot.Status with { Supported = true, Installed = false, Running = false, Enabled = false } };
        Complete(vm.RefreshCommand.ExecuteAsync(null));
        Check(vm.ShowInstallRequired && !vm.HasServiceState && !vm.StatePillOk && vm.StatePillNeutral
            && vm.StatePillText.Resolve() == Text("squid.state.not_installed"),
            "A supported host without the package says so instead of showing a running pill over dashes.");
        Check(vm.ServiceControlReasonText.Resolve() == Text("squid.control_reason.not_installed")
            && !vm.CanStart && !vm.CanToggleBoot,
            "The lifecycle card names the missing package as the reason its actions are unavailable.");
        Check(!vm.CanOpenComponentCenter, "Without a component dependency area no installation shortcut is offered.");
        fake.Snapshot = fake.Snapshot with { Status = fake.Snapshot.Status with { Installed = true, Managed = true, Running = false, Enabled = false } };
        Complete(vm.RefreshCommand.ExecuteAsync(null));
        Check(vm.StatePillWarn && vm.StatePillText.Resolve() == Text("squid.stopped")
            && vm.ServiceControlReasonText.Resolve() == Text("squid.control_reason.stopped"),
            "A stopped service is a warning pill and states why restart and reload are missing.");

        // The host proved the listener cannot bind; the window must name the address and the fix.
        vm.BindAddress = "192.168.1.4"; vm.Port = "3128"; vm.AllowRemoteClients = true;
        fake.OperationFailed = true; fake.FailureCode = SquidFailureClassifier.AddressUnavailable;
        Complete(vm.StartCommand.ExecuteAsync(null));
        var bindSentence = string.Format(Text("squid.code.address_unavailable"), "127.0.0.1", "1270");
        Check(vm.OutcomeFailed && vm.OutcomeText.Resolve().Contains(bindSentence, StringComparison.Ordinal),
            "A bind rejection is reported as the listener address problem, naming the address and the way out.");
        Check(!vm.OutcomeText.Resolve().Contains(SquidFailureClassifier.AddressUnavailable, StringComparison.Ordinal),
            "The raw host code must not leak into the sentence shown to the operator.");
        Check(!vm.OutcomeText.Resolve().Contains("192.168.1.4"), "Starting the service must not diagnose the unsubmitted draft.");
        fake.Snapshot = fake.Snapshot with { MatchesPublishedConfiguration = false };
        Complete(vm.RefreshCommand.ExecuteAsync(null));
        fake.FailureCode = SquidFailureClassifier.PortInUse;
        Complete(vm.StartCommand.ExecuteAsync(null));
        Check(vm.OutcomeText.Resolve().Contains(Text("squid.code.port_unconfirmed")),
            "An unconfirmed listener keeps the diagnosis without guessing the port.");
        fake.Snapshot = fake.Snapshot with { MatchesPublishedConfiguration = true };
        fake.FailureCode = "squid.port.unknown_failure";
        Complete(vm.StartCommand.ExecuteAsync(null));
        Check(vm.OutcomeText.Resolve().Contains("squid.port.unknown_failure", StringComparison.Ordinal),
            "An unrecognized host code keeps its raw form so it can be searched in the server log.");
        fake.OperationFailed = false;
        fake.Snapshot = fake.Snapshot with { Status = fake.Snapshot.Status with { Running = true, Enabled = true } };
        Complete(vm.RefreshCommand.ExecuteAsync(null));
        Check(vm.StatePillOk && vm.StatePillText.Resolve() == Text("squid.running"),
            "A running service is the only green pill.");

        vm.BindAddress = "127.0.0.1"; vm.Port = "8080"; vm.AllowedNetworks = "127.0.0.1/32\n10.0.0.0/8";
        Check(vm.ListenerSummary.Resolve() == "127.0.0.1:8080" && vm.NetworksSummary.Resolve().Contains('2'),
            "The listener page reads the draft back instead of hiding every value in the dialog.");
        vm.AllowedDomains = ""; vm.DeniedDomains = ".example.org";
        Check(vm.AllowedDomainsSummary.Resolve() == Text("squid.summary.all_allowed")
            && vm.DeniedDomainsSummary.Resolve().Contains('1'),
            "Domain counts are shown per list, and an empty allow list says what it means.");
        vm.UpstreamHost = ""; Check(vm.UpstreamSummary.Resolve() == Text("squid.summary.direct"),
            "An empty upstream is reported as a direct connection rather than a blank field.");
        vm.AccessModeIndex = (int)SquidAccessMode.IpWhitelist;
        Check(vm.AccessModeSummary.Resolve() == Text("squid.mode_ip"),
            "The access page names the active mode outside the editor.");
        Check(vm.DraftStateText.Resolve() == Text("squid.draft.dirty"),
            "The runtime card reports an unsaved draft without opening the action bar notice.");
        Check(!vm.CanEditSelectedAccount, "Editing an account needs a selection; an empty form is never opened.");

        // Password mode without an enabled account is the classic silent refusal: name it up front.
        vm.AccessModeIndex = (int)SquidAccessMode.Password; vm.AllowedNetworks = "";
        Check(vm.IsConfigurationValid && !vm.IsReadyToApply
            && vm.ApplyReadinessText.Resolve().Contains(Text("squid.blocker.accounts"), StringComparison.Ordinal),
            "The publishing card states which gate keeps apply disabled.");
        vm.AccessModeIndex = (int)SquidAccessMode.IpWhitelist; vm.AllowedNetworks = "127.0.0.1/32";
        Check(vm.IsReadyToApply && vm.ApplyReadinessText.Resolve() == Text("squid.ready.apply"),
            "With every gate open the publishing card says the configuration can be applied.");

        var view = new SquidWorkspace(vm);
        var window = new Window { Width = 960, Height = 760, Content = view };
        window.Show(); Dispatcher.UIThread.RunJobs();
        var previewDirectory = Path.Combine(AppContext.BaseDirectory, "preview-qa"); Directory.CreateDirectory(previewDirectory);
        using (var image = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(960, 760)))
        { image.Render(view); image.Save(Path.Combine(previewDirectory, "squid.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default); }
        view.FindControl<Button>("PageButton5")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Check(view.FindControl<StackPanel>("Page5")!.IsVisible && !view.FindControl<StackPanel>("AccessEditor")!.IsVisible && view.FindControl<TextBox>("AccountPasswordBox")!.PasswordChar != default,
            "Access control lists accounts while keeping masked editing fields inside a closed modal.");
        using (var image = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(960, 760)))
        { image.Render(view); image.Save(Path.Combine(previewDirectory, "squid-access.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default); }
        foreach (var workspace in new UserControl[] { (UserControl)view, new RelaxKonOS.App.ProxyServer.Views.ProxyServerWorkspace() })
        {
            foreach (var field in workspace.GetLogicalDescendants().OfType<TextBox>().Where(field => !field.IsReadOnly))
                Check(field.GetLogicalAncestors().OfType<StackPanel>().Any(panel => panel.Name?.EndsWith("Editor", StringComparison.Ordinal) == true && !panel.IsVisible), "Editable text fields belong to an unopened editor, not the main workspace.");
        }
        var openedAccount = 0;
        var longName = new string('W', 64);
        vm.Accounts.Add(new SquidAccount(longName, true));
        view.ShowEditorAsync = (_, editor) =>
        {
            var creating = openedAccount++ == 0;
            Check(view.FindControl<StackPanel>("NewAccountFields")!.IsVisible == creating &&
                view.FindControl<Button>("CreateAccount")!.IsVisible == creating &&
                view.FindControl<StackPanel>("ExistingAccountActions")!.IsVisible != creating,
                "Account editor exposes only the requested mode.");
            if (creating)
            {
                vm.NewAccountName = "-invalid";
                vm.AccountPassword = "short";
                Check(vm.InvalidAccountName && vm.InvalidAccountPassword, "Field errors explain invalid account input.");
                vm.NewAccountName = longName;
                vm.AccountPassword = "test-only-password";
                Check(vm.DuplicateAccountName && !vm.CanCreateAccount, "Duplicate usernames cannot be submitted.");
            }
            else Check(vm.SelectedAccount?.Username == longName, "Editing retains the chosen identity.");
            var canvas = new Canvas { Width = 800, Height = 620 };
            var host = new Window { Content = canvas, Width = 800, Height = 620 };
            host.Show();
            var manager = new RelaxKonOS.WindowManager.WindowManager();
            manager.Attach(canvas);
            var owner = manager.Create(new RelaxKonOS.WindowManager.WindowCreateOptions(new("test.squid"), "Squid", new TextBlock(),
                new RelaxKonOS.Core.Primitives.Rect(0, 0, 800, 620)));
            var originalLanguage = settings.Language;
            var originalAppearance = settings.Appearance;
            try
            {
                foreach (var (culture, dark, width) in new[] { ("zh-CN", false, 360), ("en-US", true, 360), ("ja-JP", false, 440) })
                {
                    settings.Language = culture;
                    settings.Appearance = originalAppearance with { Mode = dark ? RelaxKonOS.Protocol.Desktop.ThemeKind.Dark : RelaxKonOS.Protocol.Desktop.ThemeKind.Light };
                    vm.RefreshLanguage();
                    SquidEditorDialog? wrapper = null;
                    RelaxKonOS.WindowManager.ModalDialog<bool>? modal = null;
                    var task = manager.ShowDialogAsync<bool>(owner, Text(creating ? "squid.account_create" : "squid.edit_account_title"), dialog =>
                    {
                        modal = dialog;
                        return wrapper = new SquidEditorDialog(editor, dialog);
                    }, new RelaxKonOS.Core.Primitives.Rect(20, 20, width, 400));
                    Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                    var panel = wrapper!;
                    Check(panel.Bounds.Width > 0 && !panel.FindControl<TextBlock>("DraftHint")!.IsVisible,
                        "Account dialogs omit configuration draft instructions.");
                    var fields = panel.GetVisualDescendants().OfType<TextBox>().Where(box => box.IsEffectivelyVisible).ToArray();
                    Check(fields.Length == (creating ? 2 : 1) && fields.All(box => box.Bounds.Width > 100),
                        "Only editable fields occupy the account dialog.");
                    var feedback = panel.FindControl<TextBlock>("EditorOutcome")!;
                    Check(vm.HasOutcome && !feedback.IsVisible, "The previous operation stays on the workspace.");
                    var path = Path.Combine(previewDirectory, $"squid-account-{(creating ? "create" : "edit")}-{culture}.png");
                    var surface = modal!.Window!.View;
                    using var frame = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize((int)surface.Bounds.Width, (int)surface.Bounds.Height));
                    frame.Render(surface);
                    frame.Save(path, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                    var previous = vm.OutcomeText;
                    vm.OutcomeText = new SquidMessage(() => "Account operation failed");
                    Dispatcher.UIThread.RunJobs();
                    Check(feedback.IsEffectivelyVisible && feedback.Text == "Account operation failed",
                        "The current editor shows its own result.");
                    vm.OutcomeText = default;
                    Check(!feedback.IsVisible, "Starting another operation clears editor feedback.");
                    panel.DetachEditor();
                    vm.OutcomeText = previous;
                    Check(!feedback.IsVisible, "A detached editor stops receiving outcomes.");
                    modal.Close(true);
                    Dispatcher.UIThread.RunJobs();
                    Complete(task);
                }
            }
            finally
            {
                settings.Language = originalLanguage;
                settings.Appearance = originalAppearance;
                vm.RefreshLanguage();
                host.Close();
            }
            return Task.CompletedTask;
        };
        foreach (var tag in new[] { "AccountEditor:new", "AccountEditor" })
        {
            if (tag == "AccountEditor") vm.SelectedAccount = vm.Accounts.Single();
            view.GetLogicalDescendants().OfType<Button>().Single(button => Equals(button.Tag, tag))
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Check(!vm.HasAccountDraft && vm.NewAccountName.Length == 0, "Closing clears account input.");
        }
        Check(openedAccount == 2, "Both account entry points open their editor.");
        vm.SelectedAccount = null;
        vm.Accounts.Clear();
        var editorOwner = view.FindControl<StackPanel>("AccessEditor")!.Parent;
        Complete(RelaxKonOS.WindowManager.WorkspaceEditorContent.OpenAsync((UserControl)view, "AccessEditor", "Access", (title, editor) =>
        {
            Check(editor.IsVisible && editor.Parent is null && ReferenceEquals(editor.DataContext, vm), "Opening detaches the same draft and keeps its binding owner.");
            var wrapper = new RelaxKonOS.Client.Controls.WorkspaceEditorDialogView { DataContext = vm };
            wrapper.FindControl<ContentControl>("EditorHost")!.Content = editor;
            var dialogWindow = new Window { Content = wrapper, Width = 420, Height = 640 };
            dialogWindow.Show(); Dispatcher.UIThread.RunJobs();
            Check(view.FindControl<ComboBox>("AccessModeBox")!.Bounds.Height > 0, "The modal measures its editor at compact width.");
            using (var image = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(420, 640)))
            { image.Render(dialogWindow); image.Save(Path.Combine(previewDirectory, "squid-access-editor.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default); }
            wrapper.FindControl<ContentControl>("EditorHost")!.Content = null; dialogWindow.Close();
            return Task.CompletedTask;
        }));
        Check(!view.FindControl<StackPanel>("AccessEditor")!.IsVisible && ReferenceEquals(view.FindControl<StackPanel>("AccessEditor")!.Parent, editorOwner), "Closing restores the hidden editor for a later edit without duplicating controls.");
        view.FindControl<Button>("PageButton0")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        var boxes = new[] { "BindAddressBox", "PortBox", "NetworksBox", "AllowedDomainsBox", "DeniedDomainsBox", "UpstreamHostBox", "UpstreamPortBox", "PreviewBox", "DetailBox" }.Select(name => view.FindControl<TextBox>(name)!).ToList();
        Check(boxes.Count == 9, "The workspace renders seven editor fields plus the preview and detail panes.");
        Check(boxes.Count(box => box.IsReadOnly) == 2, "Only the rendered file and its details are read-only.");
        var overview = view.FindControl<StackPanel>("Page0")!;
        Check(overview.IsVisible && !view.FindControl<StackPanel>("Page4")!.IsVisible, "The workspace starts on the runtime overview.");
        view.FindControl<Button>("PageButton2")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Check(!overview.IsVisible && view.FindControl<StackPanel>("Page2")!.IsVisible, "Navigation shows the selected page while retaining draft controls.");
        window.Height = 1080; Dispatcher.UIThread.RunJobs();
        using (var image = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(960, 1080)))
        { image.Render(view); image.Save(Path.Combine(previewDirectory, "squid-tall.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default); }
        window.Height = 760; Dispatcher.UIThread.RunJobs();
        window.Width = 420; Dispatcher.UIThread.RunJobs();
        var failure = view.FindControl<SelectableTextBlock>("FailureMessage")!;
        var priorOutcome = vm.OutcomeText;
        vm.OutcomeText = new SquidMessage(() => string.Join(" ", Enumerable.Repeat(bindSentence, 12)));
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        var feedbackScroll = view.FindControl<ScrollViewer>("FailureViewport")!;
        Check(failure.IsEffectivelyVisible && failure.Text == vm.OutcomeText.Resolve() &&
            feedbackScroll.Extent.Height > feedbackScroll.Viewport.Height && feedbackScroll.Bounds.Height <= 64,
            "Compact operation errors remain selectable and scroll without displacing the command bar.");
        feedbackScroll.ScrollToEnd();
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        Check(feedbackScroll.Offset.Y > 0, "Long operation details can be read to the end.");
        vm.OutcomeText = new SquidMessage(() => string.Join(" ", Enumerable.Repeat(bindSentence, 15)));
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        Check(feedbackScroll.Offset.Y == 0, "A new operation starts at the beginning of the message.");
        vm.OutcomeText = priorOutcome;
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        using (var image = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(420, 760)))
        { image.Render(view); image.Save(Path.Combine(previewDirectory, "squid-compact.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default); }
        Check(view.Bounds.Width > 0, "The scrollable editor must remain renderable at compact width.");
        Check(view.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "CompactWorkspaceMenu").IsVisible,
            "A narrow workspace provides compact page navigation.");
        vm.AllowedDomains = "example.org";
        Complete(vm.PreviewCommand.ExecuteAsync(null));
        Dispatcher.UIThread.RunJobs();
        Check(vm.HasPreview && !vm.IsPreviewStale, "Previewing from the pinned action bar renders the edited draft and clears the stale mark.");
        Check(view.FindControl<StackPanel>("Page4")!.IsVisible,
            "A preview requested from the pinned bar opens the configuration publishing page.");
        using (var image = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(420, 760)))
        { image.Render(view); image.Save(Path.Combine(previewDirectory, "squid-preview-scroll.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default); }
        window.Close();
        vm.InvalidateSession();
        Check(!vm.CanRead && !vm.CanManage && vm.AllowedDomains == "" && vm.Snapshot is null, "A changed login must clear old host facts and disable writes.");

        // Blocking host states get their own band so the reason an action is missing is visible.
        fake.Snapshot = fake.Snapshot with { Status = new SquidStatus(true, true, true, true, false, "hash", true, true) };
        using (var noticeVm = new SquidViewModel(fake, Label) { CanRead = true, CanManage = false })
        {
            Complete(noticeVm.RefreshCommand.ExecuteAsync(null));
            Check(noticeVm.ShowRecoveryRequired && noticeVm.ShowReadOnly && noticeVm.ShowAdoptionRequired && !noticeVm.CanEdit,
                "Recovery, ownership and read-only states render as notices and disable the draft.");
            var noticeView = new SquidWorkspace(noticeVm);
            var noticeWindow = new Window { Width = 960, Height = 520, Content = noticeView };
            noticeWindow.Show(); Dispatcher.UIThread.RunJobs();
            using (var image = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(960, 520)))
            { image.Render(noticeView); image.Save(Path.Combine(previewDirectory, "squid-notices.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default); }
            noticeWindow.Close();
        }
        Console.WriteLine("Squid workspace permissions, draft preservation, replacement confirmation, idempotent recovery, lifecycle and layout checks passed.");
    }
    private static void VerifyHttpContract()
    {
        var session = WorkspaceRecoveryChecks.Login();
        var state = (WorkspaceLoginFixture)(object)session;
        state.AccessToken = "access";
        using var handler = new SquidHttpStub();
        using var http = new HttpClient(handler);
        var client = new RemoteSquidClient(http, session);
        var preview = client.PreviewAsync(new SquidConfiguration(), default); Complete(preview);
        Check(!preview.Result.Valid && preview.Result.Errors.Single() == "invalid", "HTTP 200 invalid previews must deserialize without losing structured errors.");
        var validation = client.ValidateAsync(new SquidConfiguration(), default); Complete(validation);
        Check(!validation.Result.Valid && validation.Result.Diagnostics == "parse error", "Native validation diagnostics must survive the HTTP client boundary.");
        Complete(client.RunLifecycleAsync(new SquidLifecycleRequest(SquidServiceAction.Reload), "retained-key", default));
        Check(handler.LastKey == "retained-key" && handler.LastBearer == "access" && handler.LastPath == GatewayProxyRoutes.Lifecycle,
            "The client must send the login bearer, closed route and retained idempotency key.");
        using var body = JsonDocument.Parse(handler.LastBody!);
        Check(body.RootElement.GetProperty("action").GetString() == "reload", "Lifecycle must use the shared Squid enum contract.");
        var before = handler.Calls;
        state.OnToken = () => state.Role = DeviceRole.Observer;
        try { Complete(client.RunLifecycleAsync(new SquidLifecycleRequest(SquidServiceAction.Stop), "lost", default)); throw new Exception("Lost control was allowed."); }
        catch (InvalidOperationException) { }
        try { Complete(client.OperationAsync(Guid.NewGuid(), default)); throw new Exception("Observer operation query was allowed."); }
        catch (InvalidOperationException) { }
        Check(!client.CanManage && handler.Calls == before, "Control lost during token acquisition must prevent dispatch.");
        Complete(client.ReadAccountsAsync(default));
        state.Role = DeviceRole.Controller;
        handler.OnReply = () => state.Role = DeviceRole.Observer;
        try { Complete(client.ValidateAsync(new SquidConfiguration(), default)); throw new Exception("Stale response was delivered."); }
        catch (InvalidOperationException) { }
        handler.OnReply = null;
        state.Role = DeviceRole.Controller;
        handler.Redirect = true;
        try { Complete(client.ReadAccountsAsync(default)); throw new Exception("Redirect was accepted."); }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Redirect) { }
        Check(handler.Calls == before + 3, "Unexpected Squid replay.");
        before = handler.Calls;
        Console.WriteLine("PASS Squid observer reads, operation denial, pre-send and response control loss, redirect refusal.");
        state.Login = state.Login! with { Id = Guid.NewGuid() };
        try { Complete(client.RunLifecycleAsync(new SquidLifecycleRequest(SquidServiceAction.Stop), "new-key", default)); throw new Exception("Stale login was allowed."); }
        catch (InvalidOperationException) { }
        Check(handler.Calls == before, "A stale application window must never mutate the newly selected host.");
    }
    private sealed class ObservationClient : RelaxKonOS.AppSDK.IServerSquidObservation
    {
        public bool Current = true;
        public bool Manage;
        public bool CanPreview(RelaxKonOS.AppSDK.SquidWorkspaceObservation observation) => Manage && IsCurrent(observation);
        public Task<SquidListenerReview> PreviewAsync(RelaxKonOS.AppSDK.SquidWorkspaceObservation observation, int desiredPort, CancellationToken ct)
        {
            var config = observation.Configuration!;
            return Task.FromResult(new SquidListenerReview(new(config.InstanceRef!, config.Directives.Items[0].ResourceKey,
                config.Revision!, desiredPort), 3128, false, DateTimeOffset.UtcNow.AddMinutes(1), new('D', 64)));
        }
        public int Submissions;
        public Task<SquidListenerReceipt> PublishAsync(SquidListenerSubmission submission, CancellationToken ct)
        {
            submission.OnDeserialized();
            Submissions++;
            throw new IOException("Reply lost");
        }
        public Task<SquidListenerReceipt> ReceiptAsync(Guid operationId, CancellationToken ct) =>
            Task.FromResult(new SquidListenerReceipt(operationId,
                new(SquidCommitState.Published, SquidPublishOutcome.ConfigurationOnly)));
        public TaskCompletionSource? ValidationDelay;
        public async Task<SquidListenerReport> ValidateAsync(SquidListenerReview review, CancellationToken ct)
        {
            if (ValidationDelay != null) await ValidationDelay.Task;
            return new SquidListenerReport(review, SquidParseOutcome.Accepted, new('E', 64));
        }
        public RelaxKonOS.AppSDK.SquidWorkspaceObservation Result = new(SquidObservationChecks.Configuration(), SquidObservationChecks.Runtime());
        public TaskCompletionSource<RelaxKonOS.AppSDK.SquidWorkspaceObservation>? Pending;
        public bool IsCurrent(RelaxKonOS.AppSDK.SquidWorkspaceObservation observation) => Current && ReferenceEquals(Result, observation);
        public Task<RelaxKonOS.AppSDK.SquidWorkspaceObservation> ObserveAsync(CancellationToken ct) => Pending?.Task ?? Task.FromResult(Result);
    }

    private static void VerifyObservation(ShellSettings settings, LocalizationService language)
    {
        var client = new ObservationClient();
        using var model = new SquidObservationViewModel(client, language);
        var view = new SquidObservationView { DataContext = model };
        var window = new Window { Content = view, Width = 480, Height = 720 };
        var original = settings.Language;
        try
        {
            window.Show();
            Complete(model.RefreshCommand.ExecuteAsync(null));
            var locations = new HashSet<string>();
            foreach (var culture in new[] { "zh-CN", "en-US", "ja-JP" })
            {
                settings.Language = culture;
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Check(model.Rows is [{ Order: 1, Declaration: "http_port · 3128" }, { Order: 2, Declaration: "ACL #1 · src" },
                    { Order: 3, Declaration: "http_access deny !ACL #1" }, { Order: 4, Declaration: "access_log" }], "Native Squid order, listener or negation lost");
                locations.Add(model.Rows[0].Location);
                var visible = view.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).ToArray();
                Check(visible.Any(t => t.Text == model.Service) && visible.Any(t => t.Text == model.Recovery) &&
                    model.Recovery.Contains(model.Labels("squid.observe.file.Diverged")) &&
                    !visible.Any(t => t.Text?.Contains("squid.observe.") == true), "Squid recovery or localization lost");
                Check(view.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.Command != null)
                    .All(b => b.Command == model.RefreshCommand) && !view.GetVisualDescendants().OfType<TextBox>().Any(t => t.IsEffectivelyVisible),
                    "Read-only observation exposed editing controls");
            }
            Check(locations.Count == 3, "Squid row labels did not track the language");
            client.Manage = true;
            Complete(model.RefreshCommand.ExecuteAsync(null));
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            var input = view.GetVisualDescendants().OfType<TextBox>().Single(t => t.IsEffectivelyVisible);
            input.Text = "3128";
            Check(!model.PreviewCommand.CanExecute(null) && model.PortProblem.Length > 0, "Unchanged listener accepted");
            input.Text = "80";
            Check(!model.PreviewCommand.CanExecute(null), "Privileged listener accepted");
            input.Text = "12345";
            Check(model.PreviewCommand.CanExecute(null) && !model.ValidateCommand.CanExecute(null), "Listener bypassed preview");
            Complete(model.PreviewCommand.ExecuteAsync(null));
            Check(model.Difference.Contains("3128 → 12345") && model.ValidateCommand.CanExecute(null),
                "Missing scoped listener preview");
            Complete(model.ValidateCommand.ExecuteAsync(null));
            Check(model.Validation == model.Labels("squid.observe.validation.Accepted") && !model.ValidateCommand.CanExecute(null),
                "Validation evidence missing or reusable");
            input.Text = "12346";
            Check(!model.HasReview && model.Validation == "" && !model.ValidateCommand.CanExecute(null), "Draft edit retained result");
            Complete(model.PreviewCommand.ExecuteAsync(null));
            var delay = client.ValidationDelay = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var validating = model.ValidateCommand.ExecuteAsync(null);
            Check(!validating.IsCompleted && !model.CanEnterPort, "Duplicate validation not blocked");
            model.DesiredPort = "23456";
            delay.SetResult();
            Complete(validating);
            Check(!model.HasReview && model.Validation == "" && !model.ValidateCommand.CanExecute(null),
                "Late validation restored an edited draft");
            Complete(model.PreviewCommand.ExecuteAsync(null));
            Complete(model.ValidateCommand.ExecuteAsync(null));
            Check(model.CanSubmit && client.Submissions == 0, "Validation ran a publication");
            Complete(model.SubmitCommand.ExecuteAsync(null));
            Check(client.Submissions == 1 && !model.CanSubmit && model.HasSubmission && !model.CanEnterPort &&
                model.LookupCommand.CanExecute(null), "Lost publication response allowed a duplicate");
            Complete(model.LookupCommand.ExecuteAsync(null));
            Check(client.Submissions == 1 && model.CanEnterPort && model.Publication.Contains(
                model.Labels("squid.observe.publish.ConfigurationOnly")), "Original receipt not recovered");
            model.DesiredPort = "23456";
            Complete(model.PreviewCommand.ExecuteAsync(null));
            client.Current = false;
            model.CheckScope();
            Check(!model.HasSubmission && !model.ShowListener && !model.HasReview && model.DesiredPort == "", "Revoked scope retained draft");
            client.Current = true;
            client.Manage = false;
            Console.WriteLine("PASS Squid listener preview, explicit validation and draft invalidation.");
            var configured = client.Result.Configuration!;
            var partial = ObservationSummary.Create(DateTimeOffset.UtcNow,
                [new("squid.service", ObservationSourceStatus.Succeeded, []),
                new("squid.configuration", ObservationSourceStatus.Failed, [new("squid.configuration", "denied", false)])]);
            client.Result = new(configured with { Revision = null, Authentication = SquidAuthenticationSource.Unknown,
                Directives = new(partial, []) }, null);
            Complete(model.RefreshCommand.ExecuteAsync(null));
            Check(model.HasEvidence && model.Rows.Count == 0 && model.Coverage != model.Labels("squid.observe.empty") &&
                model.Recovery == model.Labels("squid.unavailable"), "Partial Squid scan presented as empty or recovered");
            client.Result = new(null, SquidObservationChecks.Runtime());
            Complete(model.RefreshCommand.ExecuteAsync(null));
            Check(model.Rows.Count == 0 && model.Coverage == model.Labels("squid.unavailable") &&
                model.Recovery.Contains(model.Labels("squid.observe.file.Diverged")), "Unavailable configuration hid independent evidence");
            client.Current = false;
            model.CheckScope();
            Check(!model.HasEvidence && model.Rows.Count == 0 && !model.Recovery.Contains(model.Labels("squid.observe.file.Diverged")),
                "Old scope retained recovery information");
            client.Current = true;
            client.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var late = model.RefreshCommand.ExecuteAsync(null);
            window.Close();
            client.Pending.SetResult(client.Result);
            Complete(late);
            Check(!model.HasEvidence && !model.RefreshCommand.CanExecute(null), "Closed Squid window accepted late data");
        }
        finally
        {
            if (window.IsVisible) window.Close();
            settings.Language = original;
        }
        Console.WriteLine("PASS Squid native workspace localization, ordered rows, recovery gaps and scope retirement.");
    }

    private static void Complete(Task task)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!task.IsCompleted && DateTime.UtcNow < deadline) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(1); }
        if (!task.IsCompleted) throw new TimeoutException("Squid workspace check timed out.");
        task.GetAwaiter().GetResult();
    }
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    internal sealed class SquidClientStub : IServerSquid
    {
        public SquidConfigurationSnapshot Snapshot = new(new(new SquidConfiguration { Port = 1270 }, 1, 1, "hash", null), new(true, true, true, true, true, "hash", true), true);
        public bool CanManage => true;
        public int Reads; public int OperationReads; public bool LoseFirstResponse; public bool OperationFailed;
        public string OperationKind = "squid.configuration.apply";
        public string FailureCode = "squid.package.install_failed";
        public List<(string Key, object Body)> Submissions = [];
        private readonly Guid _id = Guid.NewGuid();
        private SquidAccountMutation? _pendingAccount;
        public List<SquidAccount> Accounts = [];
        public Task<SquidAccount[]> ReadAccountsAsync(CancellationToken ct) => Task.FromResult(Accounts.ToArray());
        public Action? OnRead;
        public bool FailRead;
        public Task<SquidConfigurationSnapshot> ReadAsync(CancellationToken ct)
        {
            Reads++;
            OnRead?.Invoke();
            if (FailRead) throw new HttpRequestException("Offline");
            return Task.FromResult(Snapshot);
        }
        public Task<SquidConfigurationPreview> PreviewAsync(SquidConfiguration configuration, CancellationToken ct) => Task.FromResult(SquidConfigurationRenderer.Preview(configuration));
        public Task<SquidNativeValidation> ValidateAsync(SquidConfiguration configuration, CancellationToken ct) => Task.FromResult(new SquidNativeValidation(true, null, "parsed"));
        public Task<ProxyOperationAcceptedDto> ChangeAccountAsync(SquidAccountMutation request, string key, CancellationToken ct) => SubmitAsync(request, key);
        public Task<ProxyOperationAcceptedDto> RunLifecycleAsync(SquidLifecycleRequest request, string key, CancellationToken ct) => SubmitAsync(request, key);
        private Task<ProxyOperationAcceptedDto> SubmitAsync(object body, string key)
        {
            Submissions.Add((key, body));
            if (body is SquidAccountMutation mutation) _pendingAccount = mutation;
            if (LoseFirstResponse) { LoseFirstResponse = false; throw new HttpRequestException("response lost"); }
            return Task.FromResult(new ProxyOperationAcceptedDto(_id));
        }
        public Task<ProxyOperationDto> OperationAsync(Guid id, CancellationToken ct)
        {
            if (!OperationFailed && _pendingAccount is { } mutation)
            {
                var existing = Accounts.FindIndex(x => x.Username == mutation.Username);
                if (mutation.Action == SquidAccountAction.Create) Accounts.Add(new(mutation.Username, true));
                else if (mutation.Action == SquidAccountAction.Delete && existing >= 0) Accounts.RemoveAt(existing);
                else if (mutation.Action == SquidAccountAction.SetEnabled && existing >= 0) Accounts[existing] = Accounts[existing] with { Enabled = mutation.Enabled!.Value };
                _pendingAccount = null;
            }
            OperationReads++; return Task.FromResult(new ProxyOperationDto(id, OperationKind, OperationFailed ? ProxyOperationState.Failed : ProxyOperationState.Succeeded, "completed", OperationFailed ? FailureCode : "", null, DateTimeOffset.UtcNow));
        }
    }
}

public class SquidCapabilityAuthFixture : EventAlertsAuthFixture
{
    protected override object? Invoke(MethodInfo? method, object?[]? args) =>
        method?.Name == "get_AssignedRole" ? DeviceRole.Controller : base.Invoke(method, args);
}

internal sealed class SquidHttpStub : HttpMessageHandler
{
    public int Calls;
    public Action? OnReply;
    public bool Redirect;
    public string? LastKey, LastBearer, LastPath, LastBody;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Calls++; LastKey = request.Headers.TryGetValues("Idempotency-Key", out var keys) ? keys.Single() : null;
        LastBearer = request.Headers.Authorization?.Parameter; LastPath = request.RequestUri!.AbsolutePath;
        LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        OnReply?.Invoke();
        if (Redirect) return new(HttpStatusCode.Redirect);
        object value = LastPath switch
        {
            GatewayProxyRoutes.Accounts => Array.Empty<SquidAccount>(),
            GatewayProxyRoutes.Preview => new SquidConfigurationPreview(false, null, ["invalid"]),
            GatewayProxyRoutes.Validate => new SquidNativeValidation(false, "squid.configuration.parse_failed", "parse error"),
            GatewayProxyRoutes.Lifecycle => new ProxyOperationAcceptedDto(Guid.NewGuid()),
            _ => throw new InvalidOperationException(LastPath)
        };
        return new(HttpStatusCode.OK) { Content = JsonContent.Create(value, options: RelaxKonOsJsonOptions.Default) };
    }
}
