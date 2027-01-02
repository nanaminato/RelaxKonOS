using RelaxKonOS.Protocol.Workspace;
using System.Reflection;
using System.Net;
using System.Net.Http.Json;
using RelaxKonOS.Client.Apps.Tunnels;
using RelaxKonOS.Protocol.Common;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using RelaxKonOS.App.Tunnels;
using RelaxKonOS.App.Tunnels.Views;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Tunnels;

internal static class TunnelCapabilityChecks
{
    public static void CheckEditor(ShellSettings settings, ISystemLanguage language)
    {
        var client = DispatchProxy.Create<IServerTunnels, TunnelCapabilityClient>();
        var calls = (TunnelCapabilityClient)(object)client;
        var now = DateTimeOffset.UtcNow;
        var server = new TunnelServerProfileDto(Guid.NewGuid(), "test", "example.test", 7000, default, false, default, default, null, 1, now, now);
        var original = new TunnelDefinitionDto(Guid.NewGuid(), server.Id, "existing", "frp", TunnelProtocol.Tcp,
            "localhost", 8080, 8081, null, true, false, false, 42, now, now);
        string Label(string key) => TunnelsLocalization.Resolve(language, key, key);
        CheckUninstall(server, original, Label);
        var missing = new TunnelDefinitionEditorViewModel(client, [server with { Id = Guid.NewGuid() }], original, Label);
        Check(missing.MissingProfile && !missing.CanSave, "A missing server was silently reassigned.");
        var savedLanguage = settings.Language;
        try
        {
            foreach (var culture in new[] { "zh-CN", "en-US", "ja-JP" })
            {
                settings.Language = culture;
                foreach (var key in new[] { "tunnels.login_required", "tunnels.unavailable", "tunnels.read_required" })
                {
                    var denied = key == "tunnels.read_required";
                    bool? restart = null;
                    var attempts = 0;
                    var notice = new TunnelLoginRequiredView(Label, language, key, value => restart = value,
                        denied ? () => ++attempts == 1 ? Task.FromException(new InvalidOperationException()) : Task.CompletedTask : null);
                    var accessHost = new Window { Content = notice, Width = 260, Height = 160 };
                    accessHost.Show();
                    try
                    {
                        Dispatcher.UIThread.RunJobs();
                        accessHost.UpdateLayout();
                        var message = notice.FindControl<TextBlock>("Notice")!;
                        Check(message.Text == Label(key) && message.Text != key && message.DesiredSize.Width <= 220,
                            "Missing or overflowing access notice.");
                        var permissionsButton = notice.FindControl<Button>("PermissionsButton")!;
                        var retry = notice.FindControl<Button>("ReopenButton")!;
                        var close = notice.FindControl<Button>("CloseButton")!;
                        Check((denied ? permissionsButton : retry).IsFocused && permissionsButton.IsVisible == denied && close.IsVisible != denied &&
                            retry.Parent is StackPanel actions && actions.DesiredSize.Width <= 236 &&
                            Equals(retry.Content, Label("tunnels.reopen")), "Narrow access actions must fit.");
                        if (denied)
                        {
                            permissionsButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                            Check(message.Text == Label("tunnels.permissions_failed") && permissionsButton.IsEnabled,
                                "Failed permission navigation remains retryable.");
                            permissionsButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                            Check(attempts == 2 && message.Text == Label(key) && restart == null,
                                "Opening permissions does not relaunch the window.");
                        }
                        retry.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                        Check(restart == true, "Reopen requests a fresh context.");
                        notice.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent,
                            Key = Avalonia.Input.Key.Escape });
                        Check(restart == false, "Escape only closes the notice.");
                    }
                    finally { accessHost.Close(); }
                }
                var vm = new TunnelDefinitionEditorViewModel(client, [server], original, Label);
                var view = new TunnelDefinitionEditorView { DataContext = vm };
                var window = new Window { Content = view, Width = 320, Height = 380 };
                window.Show();
                try
                {
                    Dispatcher.UIThread.RunJobs();
                    Check(!vm.CanSave && vm.CanCancel() && view.FindControl<Grid>("Fields")!.ColumnDefinitions.Count == 1,
                        "Unchanged or narrow tunnel form is inconsistent.");
                    var port = view.FindControl<TextBox>("LocalPortBox")!;
                    port.Text = "9x";
                    Check(vm.InvalidLocalPort && !vm.SaveCommand.CanExecute(null), "Invalid port reused the last valid value.");
                    port.Text = "65536";
                    Check(vm.InvalidLocalPort, "Oversize port accepted.");
                    port.Text = "9000";
                    vm.RemotePort = "";
                    Check(!vm.CanSave, "TCP accepted an empty remote port.");
                    vm.Protocol = TunnelProtocol.Https;
                    Check(!vm.CanSave, "HTTPS accepted an empty domain.");
                    vm.Domain = "host.example.test";
                    Check(vm.CanSave && !vm.CanCancel() && vm.ConfirmDiscard && !vm.CanEdit, "Dirty close skipped confirmation.");
                    Check(!vm.CanCancel() && vm.CanSave, "Esc did not return to the draft.");
                    vm.DeleteCommand.Execute(null);
                    Check(vm.ConfirmDelete && vm.ConfirmationText.Contains(original.Name) && !vm.CanSave, "Delete lost the original target.");
                    vm.KeepEditingCommand.Execute(null);
                    calls.PendingUpdate = new();
                    var save = vm.SaveCommand.ExecuteAsync(null);
                    Dispatcher.UIThread.RunJobs();
                    Check(!port.IsEffectivelyEnabled && !vm.CanCancel() && !vm.CanDelete && calls.Update is
                        { LocalPort: 9000, RemotePort: null, Domain: "host.example.test", ExpectedRevision: 42 },
                        "Pending save did not freeze the form or sent hidden fields.");
                    calls.PendingUpdate.SetException(new IOException("offline"));
                    Dispatcher.UIThread.RunJobs();
                    save.GetAwaiter().GetResult();
                    Check(vm.CanSave && vm.StatusText.Resolve().Length > 0 && vm.LocalPort == "9000" && vm.Domain == "host.example.test",
                        "Failed save lost the draft.");
                    window.Width = 650;
                    Dispatcher.UIThread.RunJobs();
                    Check(view.FindControl<Grid>("Fields")!.ColumnDefinitions.Count == 2, "Wide editor did not restore columns.");
                }
                finally { window.Close(); }
            }
        }
        finally { settings.Language = savedLanguage; }
        var closed = 0;
        var refreshed = 0;
        var editing = new TunnelDefinitionEditorViewModel(client, [server], original, Label)
        {
            RequestClose = () => closed++,
            SavedAsync = () => { refreshed++; return Task.CompletedTask; },
            Name = "renamed"
        };
        editing.DeleteCommand.Execute(null);
        Check(editing.ConfirmationText.Contains(original.Name) && !editing.ConfirmationText.Contains(editing.Name),
            "Delete should identify the saved tunnel, not its edited name.");
        editing.ConfirmCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(calls.Deleted == new ReviewTunnelRemovalRequest(original.Id, original.ServerProfileId, original.Revision, TunnelRemovalReview.Definition) &&
            calls.ConfirmedDataId == TunnelRemovalReview.Definition && closed == 1 && refreshed == 1, "Confirmed delete targeted the wrong tunnel.");
        var created = new TunnelDefinitionEditorViewModel(client, [server], null, Label)
        {
            RequestClose = () => closed++,
            SavedAsync = () => { refreshed++; return Task.CompletedTask; },
            Name = "new"
        };
        calls.PendingUpdate = new();
        calls.PendingUpdate.SetResult(original);
        created.SaveCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(closed == 2 && refreshed == 2 && calls.Update is { ExpectedRevision: null, Name: "new", RemotePort: 8080 },
            "New tunnel did not close and refresh after successful creation.");
        using var profileLifetime = new CancellationTokenSource();
        var profileEditor = new TunnelProfileEditorViewModel(client, null, Label, profileLifetime.Token);
        var profileView = new TunnelProfileEditorView { DataContext = profileEditor };
        var profileHost = new Window { Content = profileView, Width = 320, Height = 400 };
        profileHost.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var fields = profileView.FindControl<Grid>("Fields")!;
            Check(fields.ColumnDefinitions.Count == 1 && !profileEditor.SaveCommand.CanExecute(null), "Profile editor initial layout.");
            var savedProfile = server with { AuthKind = TunnelAuthKind.Token, Revision = 7 };
            calls.Profile = savedProfile;
            bool profileClosed = false;
            profileEditor.Complete = () => profileClosed = true;
            profileEditor.RequestDiscardAsync = () => Task.FromResult(false);
            profileEditor.Name = server.Name;
            profileEditor.Host = server.Host;
            profileEditor.Port = "invalid";
            profileEditor.Token = "fixture";
            void SaveProfile() => profileEditor.SaveCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            SaveProfile();
            Check(calls.ProfileCreates == 0 && !profileEditor.CanCancelAsync().Result &&
                profileEditor.StatusText.Resolve() == Label("tunnels.server.endpoint_invalid"), "Invalid profile port or discard guard.");
            profileEditor.Port = "7000";
            var token = new TaskCompletionSource();
            calls.TokenWrite = token.Task;
            var first = profileEditor.SaveCommand.ExecuteAsync(null);
            Check(!profileEditor.CanEdit && !profileEditor.CanCancelAsync().Result && !profileEditor.DeleteCommand.CanExecute(null),
                "Pending profile save can be interrupted.");
            token.SetException(new IOException());
            Dispatcher.UIThread.RunJobs();
            Check(first.IsCompletedSuccessfully && !profileClosed && profileEditor.IsEditing && profileEditor.Token == "fixture" &&
                profileEditor.StatusText.Resolve().Contains(Label("tunnels.status.failed")), "Partial profile failure lost draft.");
            calls.TokenWrite = Task.CompletedTask;
            SaveProfile();
            Check(profileClosed && calls.ProfileCreates == 1 && calls.ProfileUpdates == 0 && calls.TokenTargets.SequenceEqual(new[] { (server.Id, 7L), (server.Id, 7L) }),
                "Token retry recreated or rewrote the profile.");
            var existing = new TunnelProfileEditorViewModel(client, savedProfile with { Token = "fixture", TokenConfigured = true },
                Label, profileLifetime.Token);
            profileView.DataContext = existing;
            profileHost.Width = 620;
            Dispatcher.UIThread.RunJobs();
            Check(fields.ColumnDefinitions.Count == 2 && !existing.SaveCommand.CanExecute(null), "Existing profile appeared dirty.");
            existing.AuthKind = TunnelAuthKind.None;
            existing.ConfirmRemoveTokenAsync = () => Task.FromResult(false);
            existing.SaveCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(calls.ProfileUpdates == 0, "Declined token removal was submitted.");
            existing.AuthKind = TunnelAuthKind.Token;
            existing.Host = "updated.test";
            existing.SaveCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(calls.ProfileUpdates == 1 && calls.ProfileRequest?.ExpectedRevision == 7 && calls.TokenTargets.Count == 2,
                "Profile edit lost revision or overwrote unchanged token.");
            calls.UseOverview = true;
            calls.Profiles = [server with { Token = "fixture", TokenConfigured = true, AuthKind = TunnelAuthKind.Token }];
            using var manager = new TunnelManagerViewModel(client, true, Label);
            manager.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(manager.Profiles.Single() is { Token: null, TokenConfigured: true },
                "The manager kept a profile token outside the editor.");
            var selectedProfile = manager.Profiles.Single();
            manager.SelectedProfile = selectedProfile;
            bool opened = false;
            manager.OpenProfileEditorAsync = _ => { opened = true; return Task.CompletedTask; };
            manager.EditProfileCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(!opened && manager.SelectedProfile == selectedProfile && manager.StatusText.Resolve() == Label("tunnels.problem.tunnel.profile_not_found"),
                "Missing profile opened a new editor or cleared selection.");
            calls.Profiles = [server];
            using var registration = profileLifetime.Token.Register(existing.Invalidate);
            profileLifetime.Cancel();
            Check(existing.Token == "" && !existing.CanEdit && existing.CanCancelAsync().Result, "Disconnected profile retained token.");
        }
        finally { profileHost.Close(); }
        Console.WriteLine("PASS: Server profiles guard drafts and retry only failed token writes.");
        using var servers = new TunnelManagerViewModel(client, true, Label);
        var serverView = new TunnelServersView { DataContext = servers };
        var serverHost = new Window { Content = serverView, Width = 360, Height = 420 };
        serverHost.Show();
        try
        {
            void RefreshServers()
            {
                servers.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                Dispatcher.UIThread.RunJobs();
            }
            RefreshServers();
            var grid = serverView.FindControl<DataGrid>("ServersGrid")!;
            grid.SelectedItem = server;
            var latest = server with { Name = "changed", Revision = 2 };
            var other = server with { Id = Guid.NewGuid(), Name = "other" };
            calls.Profiles = [other, latest];
            RefreshServers();
            Check(ReferenceEquals(grid.SelectedItem, latest) && servers.EditProfileCommand.CanExecute(null), "Server selection lost on reorder.");
            calls.FailProfiles = true;
            RefreshServers();
            Check(servers.ProfilesFailed && ReferenceEquals(grid.SelectedItem, latest) && !servers.ApplySelectedCommand.CanExecute(null)
                && !servers.EditProfileCommand.CanExecute(null) && !servers.StopSelectedCommand.CanExecute(null), "Stale profile remained actionable.");
            calls.FailProfiles = false;
            RefreshServers();
            servers.RequestConfirmationAsync = (_, _) => { grid.SelectedItem = other; return Task.FromResult(true); };
            servers.StopSelectedCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(calls.StoppedProfile is null, "Stop followed a changed selection.");
            servers.RequestConfirmationAsync = (_, message) => Task.FromResult(message.Contains(other.Name));
            servers.StopSelectedCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(calls.StoppedProfile == other.Id && servers.StatusText.Resolve().Contains(other.Name), "Stop targeted wrong server or lost feedback.");
            using var reader = new TunnelManagerViewModel(client, false, Label);
            serverView.DataContext = reader;
            reader.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Dispatcher.UIThread.RunJobs();
            grid.SelectedItem = latest;
            TunnelServerProfileDto? logged = null;
            reader.OpenLogsWindowAsync = item => { logged = item; return Task.CompletedTask; };
            grid.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter });
            Check(logged == latest && !reader.EditProfileCommand.CanExecute(null), "Read-only Enter did not open selected logs.");
            calls.Profiles = [];
            reader.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(reader.ShowEmptyProfiles && reader.SelectedProfile is null && !reader.OpenLogsCommand.CanExecute(null), "Deleted server still selectable.");
        }
        finally { serverHost.Close(); }
        Console.WriteLine("PASS: Server list retains selection, guards stale operations and opens read-only logs.");
        using var shellModel = new TunnelManagerViewModel(client, true, Label);
        var input = new TextBox();
        int settingsCreated = 0;
        var shell = new TunnelManagerView
        {
            DataContext = shellModel,
            CreateDependencySettings = () => { settingsCreated++; return input; }
        };
        var shellHost = new Window { Content = shell, Width = 900, Height = 500 };
        shellHost.Show();
        try
        {
            var content = shell.FindControl<ContentControl>("ContentHost")!;
            var body = shell.FindControl<Grid>("WorkspaceBody")!;
            var menu = body.Children.OfType<Button>().Single(b => b.Name == "CompactWorkspaceMenu");
            var title = shell.FindControl<TextBlock>("CompactTitle")!;
            void Navigate(string name)
            {
                var button = shell.FindControl<Button>(name)!;
                button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Check(button.Classes.Contains("nav-selected"), "Navigation selection missing.");
            }
            void Cycle(Control source)
            {
                source.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent,
                    Key = Avalonia.Input.Key.F6 });
                Dispatcher.UIThread.RunJobs();
            }
            calls.UseOverview = true;
            shellHost.Width = 320;
            calls.FailList = true;
            shellModel.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Dispatcher.UIThread.RunJobs();
            var home = (TunnelOverviewView)((ScrollViewer)content.Content!).Content!;
            var entry = home.FindControl<Button>("TunnelsEntry")!;
            Check(shellModel.OverviewIncomplete && shellModel.TunnelSummary == "—" && shellModel.ProfileSummary == "0" &&
                entry.Bounds.Width is > 0 and <= 320, "Overview showed unavailable data as zero or overflowed.");
            calls.FailList = false;
            calls.Items = [original with { State = TunnelConnectionState.Connected },
                original with { Id = Guid.NewGuid(), State = TunnelConnectionState.SavedNotApplied }];
            shellModel.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(!shellModel.OverviewIncomplete && shellModel.TunnelSummary == string.Format(Label("tunnels.summary"), 2, 1, 1),
                "Overview totals did not recover.");
            entry.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Check(content.Content is TunnelDefinitionsView && title.Text == Label("tunnels.items"), "Overview shortcut missed navigation.");
            calls.Items = [];
            shellHost.Width = 900;
            Dispatcher.UIThread.RunJobs();
            Navigate("SettingsButton");
            input.Text = "draft";
            input.Focus();
            Cycle(input);
            Check(shell.FindControl<Button>("SettingsButton")!.IsFocused, "F6 failed to return to sidebar.");
            Navigate("TunnelsButton");
            var definitionsPage = content.Content;
            Navigate("TunnelsButton");
            Check(content.Content == definitionsPage && definitionsPage is TunnelDefinitionsView, "Repeated navigation rebuilt the page.");
            shellHost.Width = 320;
            shellHost.Height = 360;
            shellModel.IsOperationLogExpanded = true;
            Dispatcher.UIThread.RunJobs();
            Check(menu.IsVisible && title.IsVisible && title.Text == Label("tunnels.items") && content.Bounds.Height > 60,
                "Compact navigation or log layout lost the active page.");
            var flyout = (MenuFlyout)menu.Flyout!;
            flyout.ShowAt(menu);
            Dispatcher.UIThread.RunJobs();
            var settingsEntry = flyout.Items.OfType<MenuItem>().Single(item => Equals(item.Header, Label("common.settings")));
            settingsEntry.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Check(!flyout.IsOpen && title.Text == Label("common.settings"), "Compact menu failed to select settings.");
            Check(input.IsFocused && input.Text == "draft" && settingsCreated == 1, "Returning to settings lost focus or input.");
            Cycle(input);
            Check(menu.IsFocused, "F6 did not reach compact navigation.");
            Cycle(menu);
            Check(input.IsFocused, "F6 did not restore content focus.");
            shellHost.Width = 900;
            Dispatcher.UIThread.RunJobs();
            Navigate("TunnelsButton");
            Check(!menu.IsVisible && !title.IsVisible && content.Content == definitionsPage, "Resize replaced the tunnel grid.");
            shellModel.Dispose();
            Dispatcher.UIThread.RunJobs();
            Check(!body.IsVisible, "Expired workspace remained available.");
        }
        finally { shellHost.Close(); }
        Console.WriteLine("PASS: Tunnel navigation retains pages, drafts and keyboard focus across resizing.");
        var targets = new List<string>();
        using var runtimes = new TunnelManagerViewModel(client, false, Label)
        {
            OpenComponent = id => { targets.Add(id); return id == "frps"; }
        };
        var runtimeView = new TunnelRuntimeView { DataContext = runtimes };
        var runtimeHost = new Window { Content = runtimeView, Width = 320, Height = 480 };
        runtimeHost.Show();
        try
        {
            void RefreshRuntime()
            {
                runtimes.RefreshRuntimeCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                Dispatcher.UIThread.RunJobs();
            }
            var clientStatus = runtimeView.FindControl<SelectableTextBlock>("ClientStatus")!;
            var serverStatus = runtimeView.FindControl<SelectableTextBlock>("ServerStatus")!;
            var version = "0.64.0-" + new string('x', 100);
            var runtimeDto = new TunnelRuntimeDto("frpc", TunnelRuntimeMode.Managed, TunnelRuntimeState.Available, version, null);
            calls.RuntimeResult = Task.FromResult(runtimeDto);
            calls.Overview = Task.FromResult(calls.Config with { State = ManagedFrpsState.Running });
            RefreshRuntime();
            Check(clientStatus.Text!.Contains(version) && clientStatus.Bounds.Width is > 0 and <= 320 &&
                serverStatus.Text == Label("tunnels.frps.state.Running"), "Mixed client and service status.");
            calls.RuntimeResult = Task.FromException<TunnelRuntimeDto>(new IOException());
            RefreshRuntime();
            Check(clientStatus.Text == Label("tunnels.status.failed") && serverStatus.Text == Label("tunnels.frps.state.Running"),
                "Runtime failure kept stale version or hid server state.");
            calls.RuntimeResult = Task.FromResult(runtimeDto with { Version = null, State = TunnelRuntimeState.Unknown });
            calls.Overview = Task.FromException<ManagedFrpsConfigurationDto>(new IOException());
            RefreshRuntime();
            Check(clientStatus.Text == Label("tunnels.runtime.state.Unknown") && serverStatus.Text == Label("tunnels.status.failed"),
                "Unknown runtime treated as missing or server failure hidden.");
            void Manage(string name)
            {
                var button = runtimeView.FindControl<Button>(name)!;
                button.Command!.Execute(button.CommandParameter);
            }
            Manage("ManageClient");
            Check(runtimes.ComponentOpenFailed, "Failed navigation went unnoticed.");
            Manage("ManageServer");
            Check(!runtimes.ComponentOpenFailed && targets.SequenceEqual(new[] { "frpc", "frps" }), "Wrong management destination.");
            runtimes.Dispose();
            Manage("ManageClient");
            Check(targets.Count == 2, "Expired runtime view activated a component.");
        }
        finally
        {
            calls.RuntimeResult = null;
            calls.Overview = null;
            runtimeHost.Close();
        }
        Console.WriteLine("PASS: Runtime view distinguishes FRP client and service status and routes management requests.");
        using var overviewModel = new TunnelManagerViewModel(client, true, Label);
        var service = new TunnelManagedFrpsView { DataContext = overviewModel };
        var serviceHost = new Window { Content = service, Width = 320, Height = 550 };
        serviceHost.Show();
        try
        {
            void State(ManagedFrpsState state)
            {
                calls.Overview = Task.FromResult(calls.Config with { State = state, BindAddress = "::1" });
                overviewModel.RefreshManagedFrpsCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                Dispatcher.UIThread.RunJobs();
            }
            var toggle = overviewModel.ToggleManagedFrpsCommand;
            var button = service.FindControl<Button>("ServiceAction")!;
            foreach (var state in new[] { ManagedFrpsState.Unknown, ManagedFrpsState.Starting,
                ManagedFrpsState.NotConfigured, ManagedFrpsState.RuntimeUnavailable })
            {
                State(state);
                Check(!button.IsVisible && !toggle.CanExecute(null), "Unavailable frps action offered.");
            }
            State(ManagedFrpsState.Stopped);
            Check(overviewModel.FrpsEndpoint == "[::1]:7000" && button.IsVisible && button.IsEnabled &&
                service.FindControl<Border>("Details")!.Bounds.Width is > 0 and <= 320, "Missing start or invalid endpoint.");
            var checking = new TaskCompletionSource<ManagedFrpsConfigurationDto>();
            calls.Overview = checking.Task;
            var starting = toggle.ExecuteAsync(null);
            Check(calls.Starts == 1 && !starting.IsCompleted && !overviewModel.RefreshManagedFrpsCommand.CanExecute(null),
                "Start did not wait for server state.");
            checking.SetResult(calls.Config with { State = ManagedFrpsState.Running });
            Dispatcher.UIThread.RunJobs();
            Check(starting.IsCompletedSuccessfully && overviewModel.FrpsIsRunning, "Start result was not reconciled.");
            var status = overviewModel.StatusText.Resolve();
            overviewModel.RequestConfirmationAsync = (_, _) => Task.FromResult(false);
            toggle.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(calls.Stops == 0 && overviewModel.StatusText.Resolve() == status, "Cancelled stop changed status.");
            overviewModel.RequestConfirmationAsync = (_, _) => Task.FromResult(true);
            calls.Overview = Task.FromException<ManagedFrpsConfigurationDto>(new IOException());
            toggle.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(calls.Stops == 1 && overviewModel.FrpsLoadFailed && !overviewModel.ShowFrpsDetails &&
                !toggle.CanExecute(null), "Unverified state still actionable.");
            State(ManagedFrpsState.Stopped);
            Check(toggle.CanExecute(null), "Status retry did not restore action.");
            using var reader = new TunnelManagerViewModel(client, false, Label);
            reader.RefreshManagedFrpsCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(!reader.ToggleManagedFrpsCommand.CanExecute(null) && !reader.OpenManagedFrpsConfigurationCommand.CanExecute(null),
                "Read-only user can manage frps.");
        }
        finally { serviceHost.Close(); }
        Console.WriteLine("PASS: FRPS overview checks status, stop confirmation, retry and read-only access.");
        using var session = new CancellationTokenSource();
        using var diagnostics = new ManagedFrpsDiagnostics(client, Label, session.Token);
        var diagnosticView = new TunnelManagedFrpsDiagnosticsView { DataContext = diagnostics };
        var diagnosticHost = new Window { Content = diagnosticView, Width = 320, Height = 360 };
        diagnosticHost.Show();
        try
        {
            var delayed = new TaskCompletionSource<IReadOnlyList<TunnelAuditEntryDto>>();
            calls.Audit = delayed.Task;
            var message = new string('Z', 1200);
            calls.FrpsLogs = Task.FromResult<IReadOnlyList<TunnelLogEntryDto>>([new(now, "info", message)]);
            var load = diagnostics.RefreshCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            var output = diagnosticView.FindControl<TextBox>("LogsOutput")!;
            Check(output.IsReadOnly && output.Text!.Contains(message) && output.Bounds.Width is > 0 and <= 320 &&
                !diagnostics.RefreshCommand.CanExecute(null) && !load.IsCompleted, "Logs waited for audit or overflowed.");
            delayed.SetResult([new(now, "frps.configure", "failed", "tunnel.frps_invalid_bind")]);
            var tabs = diagnosticView.FindControl<TabControl>("Sections")!;
            tabs.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            var audit = diagnosticView.FindControl<TextBox>("AuditOutput")!;
            Check(load.IsCompletedSuccessfully && audit.Text!.Contains(Label("tunnels.audit.action.frps.configure")) &&
                !audit.Text.Contains("tunnels.audit.") && audit.Text.Contains(Label("tunnels.audit.result.failed")),
                "Missing localized audit entry.");
            calls.Audit = Task.FromException<IReadOnlyList<TunnelAuditEntryDto>>(new IOException());
            calls.FrpsLogs = Task.FromResult<IReadOnlyList<TunnelLogEntryDto>>([]);
            diagnostics.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(diagnostics.LogsStatus.Resolve() == Label("tunnels.logs_empty") && diagnostics.LogsText == "" &&
                diagnostics.AuditStatus.Resolve() == string.Format(Label("tunnels.frps.previous"), Label("tunnels.status.failed")) &&
                diagnostics.AuditText.Length > 0, "Partial failure did not preserve stale audit entries.");
            calls.Audit = Task.FromResult<IReadOnlyList<TunnelAuditEntryDto>>([]);
            var lateLogs = new TaskCompletionSource<IReadOnlyList<TunnelLogEntryDto>>();
            calls.FrpsLogs = lateLogs.Task;
            var last = diagnostics.RefreshCommand.ExecuteAsync(null);
            Check(diagnostics.AuditStatus.Resolve() == Label("tunnels.frps.audit_empty") && diagnostics.AuditText == "",
                "Empty audit result failed to clear old entries.");
            session.Cancel();
            lateLogs.SetResult([new(now, "info", "obsolete")]);
            Dispatcher.UIThread.RunJobs();
            Check(last.IsCompletedSuccessfully && !diagnostics.RefreshCommand.CanExecute(null) &&
                diagnostics.LogsText == "" && diagnostics.AuditText == "", "Disconnected diagnostics restored old records.");
        }
        finally { diagnosticHost.Close(); }
        Console.WriteLine("PASS: FRPS diagnostics show independent results, stale feedback and reject delayed data.");
        using var connection = new CancellationTokenSource();
        ManagedFrpsConfigurationDto? overview = null;
        bool accept = false;
        int confirmations = 0;
        using var config = new ManagedFrpsEditor(client, Label, connection.Token, value => overview = value,
            (_, _) => { confirmations++; return Task.FromResult(accept); });
        var form = new TunnelManagedFrpsConfigurationView { DataContext = config };
        var configHost = new Window { Content = form, Width = 320, Height = 380 };
        configHost.Show();
        try
        {
            void Reload() => config.ReloadCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            void Save() => config.SaveCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Reload();
            Dispatcher.UIThread.RunJobs();
            Check(config.CanEdit && !config.SaveCommand.CanExecute(null) && config.FrpsToken == "fixture"
                && overview is { Token: null, DashboardPassword: null } && form.FindControl<Grid>("NetworkFields")!.ColumnDefinitions.Count == 1,
                "Configuration not loaded or secrets leaked into overview.");
            config.FrpsBindPort = "70000";
            Save();
            config.FrpsBindPort = "7001";
            config.FrpsAllowPorts = "5000-4000";
            Save();
            config.FrpsAllowPorts = "6000, 6100-6105";
            config.FrpsHttpPort = "7001";
            Save();
            Check(confirmations == 0 && calls.FrpsUpdate is null && overview!.BindPort == 7000, "Invalid draft reached confirmation or overview.");
            config.FrpsHttpPort = "";
            Reload();
            Check(config.FrpsBindPort == "7001" && !config.CanCancelAsync().Result, "Draft discarded without consent.");
            accept = true;
            calls.FrpsResult = Task.FromException<ManagedFrpsConfigurationDto>(new IOException());
            Save();
            Check(config.SaveCommand.CanExecute(null) && config.FrpsBindPort == "7001" &&
                calls.FrpsUpdate is { ExpectedRevision: 4, AllowPorts.Count: 2 }, "Save failure lost the draft or revision.");
            calls.FrpsResult = Task.FromResult(calls.Config with { Revision = 5, BindPort = 7001 });
            Save();
            Check(!config.SaveCommand.CanExecute(null) && config.CanCancelAsync().Result && overview!.Revision == 5, "Saved draft still dirty.");
            configHost.Width = 720;
            Dispatcher.UIThread.RunJobs();
            Check(form.FindControl<Grid>("NetworkFields")!.ColumnDefinitions.Count == 2, "FRPS fields failed to expand.");
            config.RevealSecrets = true;
            config.FrpsBindPort = "7100";
            Reload();
            Check(!config.RevealSecrets && config.FrpsBindPort == "7000" && config.FrpsToken == "fixture", "Reload did not restore editable configuration.");
            config.FrpsBindPort = "7200";
            var pending = new TaskCompletionSource<ManagedFrpsConfigurationDto>();
            calls.FrpsResult = pending.Task;
            var saving = config.SaveCommand.ExecuteAsync(null);
            Check(!config.CanEdit && !config.CanCancelAsync().Result, "Pending save can be edited or dismissed.");
            connection.Cancel();
            pending.SetResult(calls.Config with { Revision = 6 });
            Dispatcher.UIThread.RunJobs();
            Check(saving.IsCompletedSuccessfully && !config.CanEdit && config.FrpsToken == "" && config.FrpsDashboardPassword == ""
                && overview!.Revision == 4 && config.CanCancelAsync().Result, "Late save restored credentials.");
        }
        finally { configHost.Close(); }
        Console.WriteLine("PASS: FRPS configuration validates drafts, protects revisions and clears credentials after disconnect.");
        using var logs = new TunnelLogViewModel(client, server with { Name = new string('A', 180) }, Label);
        var logView = new TunnelLogWindowView { DataContext = logs };
        var logHost = new Window { Content = logView, Width = 320, Height = 280 };
        logHost.Show();
        try
        {
            var output = logView.FindControl<TextBox>("LogOutput")!;
            Dispatcher.UIThread.RunJobs();
            Check(logView.KeyBindings.Single().Command == logs.RefreshCommand && Label("common.refresh") != "common.refresh",
                "Log keyboard shortcut or refresh label missing.");
            logs.AutoRefresh = false;
            logs.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(logs.StatusText.Resolve() == Label("tunnels.logs_empty"), "Missing empty log status.");
            string line = new string('X', 1200);
            calls.Logs = Task.FromResult<IReadOnlyList<TunnelLogEntryDto>>([new(now, "info", line)]);
            logs.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Dispatcher.UIThread.RunJobs();
            Check(output.IsReadOnly && output.Text!.Contains(line) && output.Bounds.Width is > 0 and <= 320,
                "Paused log view cannot display manual refresh.");
            calls.Logs = Task.FromException<IReadOnlyList<TunnelLogEntryDto>>(new IOException());
            logs.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(logs.LogsText.Contains(line) && logs.StatusText.Resolve().Contains(Label("tunnels.status.failed")),
                "Failed log refresh lost data or feedback.");
            var late = new TaskCompletionSource<IReadOnlyList<TunnelLogEntryDto>>();
            calls.Logs = late.Task;
            var request = logs.RefreshCommand.ExecuteAsync(null);
            Check(!logs.RefreshCommand.CanExecute(null), "Overlapping log requests allowed.");
            logs.Dispose();
            late.SetResult([new(now, "info", "obsolete")]);
            Dispatcher.UIThread.RunJobs();
            Check(request.IsCompletedSuccessfully && string.IsNullOrEmpty(output.Text) && !logs.RefreshCommand.CanExecute(null)
                && logs.StatusText.Resolve() == Label("tunnels.logs_disconnected"), "Expired logs returned after disconnect.");
        }
        finally { logHost.Close(); }
        Console.WriteLine("PASS: Tunnel logs handle narrow layouts, manual refresh, failure and late completion.");
        calls.UseOverview = true;
        using var list = new TunnelManagerViewModel(client, true, Label);
        var definitions = new TunnelDefinitionsView { DataContext = list };
        var host = new Window { Width = 480, Height = 400, Content = definitions };
        host.Show();
        try
        {
            void Refresh()
            {
                list.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                Dispatcher.UIThread.RunJobs();
            }
            Refresh();
            Check(list.ShowEmptyDefinitions && list.NeedsServer && !list.NewTunnelCommand.CanExecute(null), "Missing server action.");
            calls.Profiles = [server];
            calls.Items = [original];
            Refresh();
            var grid = definitions.FindControl<DataGrid>("DefinitionsGrid")!;
            grid.SelectedItem = original;
            var updated = original with { Revision = 43, Name = "updated" };
            calls.Items = [updated];
            Refresh();
            Check(ReferenceEquals(grid.SelectedItem, updated) && list.EditTunnelCommand.CanExecute(null), "Lost current tunnel on refresh.");
            calls.FailList = true;
            Refresh();
            Check(list.DefinitionsStale && !list.EditTunnelCommand.CanExecute(null) && ReferenceEquals(grid.SelectedItem, updated), "Unsafe stale list.");
            calls.FailList = false;
            Refresh();
            TunnelDefinitionDto? opened = null;
            list.OpenTunnelEditorAsync = item => { opened = item; return Task.CompletedTask; };
            grid.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter });
            Check(opened == updated, "Enter did not open the latest tunnel.");
            calls.Items = [];
            Refresh();
            Check(list.SelectedTunnel is null && list.ShowEmptyDefinitions && !list.NeedsServer, "Deleted selection survived.");
        }
        finally { host.Close(); }
        Console.WriteLine("PASS: Tunnel list handles selection, stale rows, recovery and Enter.");
        Console.WriteLine("PASS: Tunnel editor validates current fields, preserves the server and retains failed edits in three languages.");

        static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }
    }

    private static void CheckUninstall(TunnelServerProfileDto profile, TunnelDefinitionDto draft, Func<string, string> label)
    {
        var client = DispatchProxy.Create<IServerTunnels, TunnelCapabilityClient>();
        var api = (TunnelCapabilityClient)(object)client;
        var empty = profile with { Id = Guid.NewGuid(), TokenConfigured = true, Token = "private-fixture" };
        var busy = profile with { Id = Guid.NewGuid() };
        api.Profiles = [profile, empty, busy];
        api.Items = [draft, draft with { Id = Guid.NewGuid(), ServerProfileId = busy.Id, State = TunnelConnectionState.Connected }];
        api.UseOverview = true;
        using var model = new TunnelManagerViewModel(client, true, label);
        void Check(bool ok)
        {
            if (!ok) throw new InvalidOperationException("Tunnel uninstall selection or authorization boundary failed.");
        }
        void Run() => model.PrepareUninstallCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(!model.PrepareUninstallCommand.CanExecute(null));
        model.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(model.PrepareUninstallCommand.CanExecute(null));
        int confirmed = 0, authorized = 0, displayed = 0;
        string scenario = "cancel";
        api.Review = t => new(Guid.NewGuid(), t.DataId, t.RecordId, t.ProfileId,
            scenario == "foreign" ? t.Revision + 1 : t.Revision, DateTimeOffset.UtcNow.AddMinutes(1), "proof");
        api.Authorize = request =>
        {
            authorized++;
            var r = request.Review;
            if (request.ConfirmedDataId != r.DataId || scenario == "lost" && r.RecordId == draft.Id)
                throw new IOException("private-fixture");
            var id = (r.RecordId == empty.Id ? "tpf-" : "tdf-") + r.RecordId.ToString("N") + "-" + new string('a', 64);
            return new(scenario == "mismatch" ? Guid.NewGuid() : r.OperationId, r.DataId, r.RecordId, id, r.ExpiresAt);
        };
        model.SelectUninstallAsync = items =>
        {
            Check(items.Length == 2 && items[0].Target.RecordId == draft.Id && items[1].Target.RecordId == empty.Id &&
                !items[1].ToString().Contains("private-fixture"));
            return Task.FromResult<TunnelUninstallItem[]?>([items[1], items[0]]);
        };
        model.ConfirmUninstallAsync = items =>
        {
            confirmed++;
            if (scenario == "stale") model.Profiles[0] = profile with { Revision = profile.Revision + 1 };
            return Task.FromResult(scenario != "cancel");
        };
        model.ShowAuthorizationsAsync = grants =>
        {
            var allowed = true;
            var view = TunnelUninstallDialogs.Codes(grants, label, () => allowed, () => { });
            var window = new Window { Width = 610, Height = 472, Content = view };
            try
            {
                window.Show();
                window.UpdateLayout();
                var reveal = view.GetVisualDescendants().OfType<CheckBox>().Single();
                var text = view.GetVisualDescendants().OfType<SelectableTextBlock>().Single();
                Check(grants.Length == 2 && grants[0].RecordId == empty.Id && grants[1].RecordId == draft.Id &&
                    !text.IsVisible && string.IsNullOrEmpty(text.Text));
                allowed = false;
                reveal.IsChecked = true;
                Check(string.IsNullOrEmpty(text.Text));
                reveal.IsChecked = false;
                allowed = true;
                reveal.IsChecked = true;
                Check(text.IsVisible && text.Text == string.Join(",", grants.Select(g => g.AuthorizationId)));
                window.Content = null;
                Check(string.IsNullOrEmpty(text.Text));
                displayed++;
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        };
        Run();
        Check(confirmed == 1 && authorized == 0);
        scenario = "foreign";
        Run();
        Check(confirmed == 1 && authorized == 0);
        scenario = "stale";
        Run();
        Check(confirmed == 2 && authorized == 0);
        model.Profiles[0] = profile;
        scenario = "mismatch";
        Run();
        Check(authorized == 1 && api.Revoked.Count == 1 && displayed == 0);
        scenario = "lost";
        Run();
        Check(authorized == 3 && api.Revoked.Count == 2 && displayed == 0 &&
            model.StatusText.Resolve() == label("tunnels.uninstall_uncertain"));
        scenario = "ok";
        Run();
        Check(authorized == 5 && api.Revoked.Count == 4 && displayed == 1 && api.Deleted == null &&
            !model.OperationLog.Contains("private-fixture") && !api.Revoked.Any(model.OperationLog.Contains));
        api.FailList = true;
        model.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(!model.PrepareUninstallCommand.CanExecute(null));
        Console.WriteLine("PASS Tunnel uninstall UI: stopped candidates, ordered grants, refusal, stale review, loss, redaction and revocation");
    }

    private sealed class UninstallTransport : HttpMessageHandler
    {
        public readonly Guid Id = Guid.NewGuid();
        public string Code => $"tpf-{Id:N}-{new string('a', 64)}";
        public bool Store, Refer;
        public Action? AfterReview;
        public object? ReadResponse;
        public int Calls;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            var uri = request.RequestUri!;
            if (!request.Options.TryGetValue(RelaxKonOS.Client.Services.Diagnostics.NetworkDiagnosticsHandler.SkipRequestBodyCapture,
                    out var skip) || !skip || request.Headers.Authorization?.Parameter != "fixture-token")
                throw new Exception("Tunnel request lost authentication or diagnostic privacy.");
            if (ReadResponse != null)
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(ReadResponse, options: RelaxKonOsJsonOptions.Default) };
            if (request.Method == HttpMethod.Put && uri.AbsolutePath.EndsWith("/secret", StringComparison.Ordinal))
                return new(HttpStatusCode.Unauthorized);
            if (request.Method == HttpMethod.Get && uri.AbsolutePath == TunnelApiRoutes.ReceiptForRemoval(Id))
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new TunnelRemovalReceipt(
                    Guid.NewGuid(), TunnelRemovalReview.Profile, Id, 1), options: RelaxKonOsJsonOptions.Default) };
            if (request.Method != HttpMethod.Post || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
                uri.OriginalString.Contains(Code) || request.Headers.ToString().Contains(Code))
                throw new InvalidOperationException();
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            if (!Store) response.Headers.CacheControl = new() { NoStore = true };
            if (!Refer) response.Headers.Add("Referrer-Policy", "no-referrer");
            var json = RelaxKonOsJsonOptions.Default;
            switch (uri.AbsolutePath)
            {
                case TunnelApiRoutes.ReviewRemoval:
                case TunnelApiRoutes.ReviewUninstall:
                    AfterReview?.Invoke();
                    response.Content = JsonContent.Create(new TunnelRemovalReview(Id, TunnelRemovalReview.Profile,
                        Id, Id, 1, DateTimeOffset.UtcNow.AddMinutes(1), "proof"), options: json);
                    break;
                case TunnelApiRoutes.AuthorizeUninstall:
                    response.Content = JsonContent.Create(new TunnelUninstallAuthorization(Id,
                        TunnelRemovalReview.Profile, Id, Code, DateTimeOffset.UtcNow.AddMinutes(1)), options: json);
                    break;
                case TunnelApiRoutes.RevokeUninstall:
                    var body = await request.Content!.ReadFromJsonAsync<RevokeTunnelUninstallRequest>(json, cancellationToken);
                    if (body?.AuthorizationId != Code || body.ToString().Contains(Code)) throw new InvalidOperationException();
                    response.StatusCode = HttpStatusCode.NoContent;
                    break;
                default: throw new InvalidOperationException();
            }
            return response;
        }
    }

    private static async Task CheckTransportAsync(IAuthSession session)
    {
        var handler = new UninstallTransport();
        using var http = new HttpClient(new AuthenticatedHttpHandler(session) { InnerHandler = handler });
        var client = new RemoteTunnelClient(http, session, null!);
        var target = new ReviewTunnelRemovalRequest(handler.Id, handler.Id, 1, TunnelRemovalReview.Profile);
        var review = await client.ReviewUninstallAsync(target);
        var apply = new ApplyTunnelRemovalRequest(review, target.DataId);
        var grant = await client.AuthorizeUninstallAsync(apply);
        await client.RevokeUninstallAsync(grant.AuthorizationId);
        await RejectAsync<InvalidDataException>(() => client.RevokeUninstallAsync(handler.Code + "?"));
        if (handler.Calls != 3) throw new InvalidOperationException();
        handler.Store = true;
        await RejectAsync<InvalidDataException>(() => client.ReviewUninstallAsync(target));
        handler.Store = false;
        handler.Refer = true;
        await RejectAsync<InvalidDataException>(() => client.AuthorizeUninstallAsync(apply));
        await RejectAsync<InvalidDataException>(() => client.RevokeUninstallAsync(handler.Code));
        handler.Refer = false;
        var state = (WorkspaceLoginFixture)(object)session;
        var overview = new TunnelServerProfileDto(handler.Id, "fixture", "example.test", 7000,
            TunnelAuthKind.Token, true, default, default, null, 1, default, default);
        state.Role = DeviceRole.Observer;
        handler.ReadResponse = new[] { overview };
        if ((await client.ListProfilesAsync()).Single() != overview) throw new InvalidDataException();
        handler.ReadResponse = new[] { overview with { Token = "private" } };
        await RejectAsync<InvalidDataException>(() => client.ListProfilesAsync());
        handler.ReadResponse = new[] { overview, overview };
        await RejectAsync<InvalidDataException>(() => client.ListProfilesAsync());
        handler.ReadResponse = new ManagedFrpsConfigurationDto("127.0.0.1", 7000, [], null, null, false,
            true, true, "127.0.0.1", 7500, "fixture", true, default, 1, null, DashboardPassword: "private");
        await RejectAsync<InvalidDataException>(() => client.GetManagedFrpsAsync());
        state.Role = DeviceRole.Controller;
        handler.ReadResponse = overview;
        await RejectAsync<InvalidDataException>(() => client.GetProfileAsync(Guid.NewGuid()));
        var update = new UpsertTunnelServerProfileRequest("fixture", "example.test", 7000, default, default, default, null, 1);
        await RejectAsync<InvalidDataException>(() => client.UpdateProfileAsync(handler.Id, update));
        handler.ReadResponse = overview with { Revision = 2 };
        await RejectAsync<InvalidDataException>(() => client.UpdateProfileAsync(Guid.NewGuid(), update));
        await client.UpdateProfileAsync(handler.Id, update);
        await RejectAsync<InvalidDataException>(() => client.CreateProfileAsync(update with { ExpectedRevision = null }));
        var definition = new TunnelDefinitionDto(Guid.NewGuid(), handler.Id, "web", "frp", TunnelProtocol.Tcp,
            "127.0.0.1", 80, 8080, null, true, true, false, 1, default, default);
        handler.ReadResponse = new[] { definition, definition };
        await RejectAsync<InvalidDataException>(() => client.ListAsync());
        handler.ReadResponse = definition;
        var draft = new UpsertTunnelDefinitionRequest(handler.Id, "web", TunnelProtocol.Tcp,
            "127.0.0.1", 80, 8080, null, true, true, false);
        await client.CreateTunnelAsync(draft);
        await RejectAsync<InvalidDataException>(() => client.CreateTunnelAsync(draft with { ServerProfileId = Guid.NewGuid() }));
        handler.ReadResponse = null;
        Console.WriteLine("PASS Tunnel profile save ID and revision, definition duplicates and parent binding.");
        Console.WriteLine("PASS Tunnel observer summary, unexpected secrets, duplicate profiles and foreign editor reply.");
        var before = handler.Calls;
        state.Role = DeviceRole.Observer;
        await RejectAsync<InvalidOperationException>(() => client.GetProfileAsync(handler.Id));
        await RejectAsync<InvalidOperationException>(() => client.GetManagedFrpsForEditingAsync());
        await RejectAsync<InvalidOperationException>(() => client.GetRemovalReceiptAsync(handler.Id));
        await RejectAsync<InvalidOperationException>(() => client.ReviewUninstallAsync(target));
        state.Role = DeviceRole.Controller;
        state.OnToken = () => state.Role = DeviceRole.Observer;
        await RejectAsync<InvalidOperationException>(() => client.RevokeUninstallAsync(handler.Code));
        state.Role = DeviceRole.Controller;
        if (handler.Calls != before) throw new Exception("Stale tunnel management call reached HTTP.");
        await RejectAsync<TunnelRequestException>(() => client.SetProfileTokenAsync(handler.Id, new("fixture", 1)));
        if (handler.Calls != before + 1) throw new Exception("Tunnel token update replayed on 401.");
        await RejectAsync<TunnelRequestException>(() => client.GetRemovalReceiptAsync(handler.Id));
        var app = new AppId("relaxkonos.tunnels");
        var permissions = new CertificateCapabilityChecks.Permission(app.Value);
        permissions.Granted.UnionWith([AppPermissions.ServerTunnelsRead, AppPermissions.ServerTunnelsManage]);
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "tunnel-transport.json"));
        var sdk = new ServerTunnelsCapability(app, permissions, new ExternalServerConnection(memory.Capture(session)), client, default);
        state.OnToken = () => permissions.Revision++;
        await RejectAsync<UnauthorizedAccessException>(() => sdk.ReviewUninstallAsync(target));
        handler.AfterReview = () => permissions.Revision++;
        await RejectAsync<UnauthorizedAccessException>(() => sdk.RemoveRecordAsync(target, target.DataId));
        if (handler.Calls != before + 3) throw new Exception("A revoked removal reached apply.");
        Console.WriteLine("PASS Tunnel editor and receipt observer denial, bearer-time control loss, secret 401 once, wrong receipt, grant revoked before apply.");
        Console.WriteLine("PASS Tunnel uninstall transport protects all three POSTs and keeps revoke code in body only");
    }

    public static async Task RunAsync()
    {
        var id = new AppId("relaxkonos.tunnels");
        var permissions = new CertificateCapabilityChecks.Permission(id.Value);
        var session = WorkspaceRecoveryChecks.Login();
        await CheckTransportAsync(session);
        var auth = (EventAlertsAuthFixture)(object)session;
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "tunnel-sdk-memory.json"));
        var client = DispatchProxy.Create<IServerTunnels, TunnelCapabilityClient>();
        var calls = (TunnelCapabilityClient)(object)client;
        using var lifetime = new CancellationTokenSource();
        IServerTunnels tunnels = new ServerTunnelsCapability(id, permissions, new ExternalServerConnection(memory.Capture(session)),
            client, lifetime.Token);
        var profile = Guid.NewGuid();

        await RejectAsync<UnauthorizedAccessException>(() => tunnels.ListProfilesAsync());
        permissions.Granted.Add(AppPermissions.ServerTunnelsRead);
        calls.Profiles = [new(profile, "fixture", "localhost", 7000, TunnelAuthKind.Token, true, default,
            default, null, 1, default, default, "private")];
        if ((await tunnels.ListProfilesAsync()).Single() is not { Token: null, TokenConfigured: true } ||
            await tunnels.GetManagedFrpsAsync() is not { Token: null, DashboardPassword: null,
                TokenConfigured: true, DashboardPasswordConfigured: true })
            throw new InvalidOperationException("A delegated read returned the controller's saved credentials.");
        await RejectAsync<UnauthorizedAccessException>(() => tunnels.GetProfileAsync(profile));
        await RejectAsync<UnauthorizedAccessException>(() => tunnels.GetManagedFrpsForEditingAsync());
        await RejectAsync<UnauthorizedAccessException>(() => tunnels.RemoveRecordAsync(
            new(profile, profile, 1, TunnelRemovalReview.Profile), TunnelRemovalReview.Profile));
        await RejectAsync<UnauthorizedAccessException>(() => tunnels.ReviewUninstallAsync(
            new(profile, profile, 1, TunnelRemovalReview.Profile)));
        await RejectAsync<UnauthorizedAccessException>(() => tunnels.AuthorizeUninstallAsync(null!));
        await RejectAsync<UnauthorizedAccessException>(() => tunnels.RevokeUninstallAsync("denied"));
        await RejectAsync<UnauthorizedAccessException>(() => tunnels.GetRemovalReceiptAsync(profile));
        if (calls.EditorReads != 0) throw new InvalidOperationException("Tunnel edit data reached a read-only application.");

        permissions.Granted.Add(AppPermissions.ServerTunnelsManage);
        var workspace = (WorkspaceLoginFixture)(object)session;
        workspace.Role = DeviceRole.Observer;
        await RejectAsync<UnauthorizedAccessException>(() => tunnels.GetProfileAsync(profile));
        workspace.Role = DeviceRole.Controller;
        await tunnels.GetProfileAsync(profile);
        if (calls.EditorReads != 1) throw new InvalidOperationException("Tunnel edit data was not delegated.");

        var pending = tunnels.GetRuntimeAsync();
        auth.ServiceId = "http://replacement.invalid";
        auth.NotifyStateChanged();
        await RejectAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(5)));
        await RejectAsync<InvalidOperationException>(() => tunnels.ListProfilesAsync());
        lifetime.Cancel();
        await RejectAsync<OperationCanceledException>(() => tunnels.ListProfilesAsync());
        Console.WriteLine("Tunnel SDK read, edit and lifecycle checks passed.");
    }

    private static async Task RejectAsync<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }
}

public class TunnelCapabilityClient : DispatchProxy
{
    public TaskCompletionSource<TunnelDefinitionDto>? PendingUpdate;
    public UpsertTunnelDefinitionRequest? Update;
    public IReadOnlyList<TunnelServerProfileDto> Profiles = [];
    public IReadOnlyList<TunnelDefinitionDto> Items = [];
    public Task<IReadOnlyList<TunnelLogEntryDto>> Logs = Task.FromResult<IReadOnlyList<TunnelLogEntryDto>>([]);
    public ManagedFrpsConfigurationDto Config = new("127.0.0.1", 7000, [new(6000,6000)], null, null, false,
        true, false, "127.0.0.1", null, null, true, default, 4, null, Token: "fixture", DashboardPassword: "fixture");
    public UpdateManagedFrpsConfigurationRequest? FrpsUpdate;
    public Task<ManagedFrpsConfigurationDto>? FrpsResult;
    public Task<IReadOnlyList<TunnelAuditEntryDto>>? Audit;
    public Task<IReadOnlyList<TunnelLogEntryDto>>? FrpsLogs;
    public Task<ManagedFrpsConfigurationDto>? Overview;
    public int Starts, Stops;
    public Func<ReviewTunnelRemovalRequest, TunnelRemovalReview>? Review;
    public Func<ApplyTunnelRemovalRequest, TunnelUninstallAuthorization>? Authorize;
    public List<string> Revoked = [];
    public bool FailProfiles;
    public Guid? StoppedProfile;
    public bool FailList;
    public Task<TunnelRuntimeDto>? RuntimeResult;
    public bool UseOverview;
    public ReviewTunnelRemovalRequest? Deleted;
    public string? ConfirmedDataId;
    public TunnelServerProfileDto? Profile;
    public int ProfileCreates, ProfileUpdates;
    public UpsertTunnelServerProfileRequest? ProfileRequest;
    public Task? TokenWrite;
    public List<(Guid, long)> TokenTargets = [];
    public int EditorReads { get; private set; }

    protected override object Invoke(MethodInfo? method, object?[]? args)
    {
        switch (method?.Name)
        {
            case nameof(IServerTunnels.ReviewUninstallAsync):
                return Task.FromResult(Review!((ReviewTunnelRemovalRequest)args![0]!));
            case nameof(IServerTunnels.AuthorizeUninstallAsync):
                return Task.FromResult(Authorize!((ApplyTunnelRemovalRequest)args![0]!));
            case nameof(IServerTunnels.RevokeUninstallAsync):
                Revoked.Add((string)args![0]!);
                return Task.CompletedTask;
            case nameof(IServerTunnels.RemoveRecordAsync):
                Deleted = (ReviewTunnelRemovalRequest)args![0]!;
                ConfirmedDataId = (string)args[1]!;
                return Task.CompletedTask;
            case nameof(IServerTunnels.CreateTunnelAsync):
                Update = (UpsertTunnelDefinitionRequest)args![0]!;
                return PendingUpdate!.Task;
            case nameof(IServerTunnels.UpdateTunnelAsync):
                Update = (UpsertTunnelDefinitionRequest)args![1]!;
                return PendingUpdate!.Task;
            case nameof(IServerTunnels.ListProfilesAsync):
                return FailProfiles ? Task.FromException<IReadOnlyList<TunnelServerProfileDto>>(new IOException()) : Task.FromResult(Profiles);
            case nameof(IServerTunnels.StopAsync):
                StoppedProfile = (Guid)args![0]!;
                return Task.FromResult(new TunnelOperationResultDto(true, TunnelConnectionState.Disconnected));
            case nameof(IServerTunnels.GetLogsAsync):
                return Logs;
            case nameof(IServerTunnels.ListAsync):
                return FailList ? Task.FromException<IReadOnlyList<TunnelDefinitionDto>>(new IOException()) : Task.FromResult(Items);
            case nameof(IServerTunnels.GetManagedFrpsLogsAsync):
                return FrpsLogs!;
            case nameof(IServerTunnels.GetManagedFrpsAuditAsync):
                return Audit!;
            case nameof(IServerTunnels.GetManagedFrpsForEditingAsync):
                return Task.FromResult(Config);
            case nameof(IServerTunnels.UpdateManagedFrpsAsync):
                FrpsUpdate = (UpdateManagedFrpsConfigurationRequest)args![0]!;
                return FrpsResult!;
            case nameof(IServerTunnels.StartManagedFrpsAsync):
                Starts++;
                return Task.FromResult(new TunnelOperationResultDto(true, default));
            case nameof(IServerTunnels.StopManagedFrpsAsync):
                Stops++;
                return Task.FromResult(new TunnelOperationResultDto(true, default));
            case nameof(IServerTunnels.GetManagedFrpsAsync):
                return Overview ?? Task.FromResult(Config);
            case nameof(IServerTunnels.CreateProfileAsync):
                ProfileCreates++;
                return Task.FromResult(Profile!);
            case nameof(IServerTunnels.UpdateProfileAsync):
                ProfileUpdates++;
                ProfileRequest = (UpsertTunnelServerProfileRequest)args![1]!;
                return Task.FromResult(Profile!);
            case nameof(IServerTunnels.SetProfileTokenAsync):
                TokenTargets.Add(((Guid)args![0]!, ((SetTunnelProfileTokenRequest)args[1]!).ExpectedRevision));
                return TokenWrite!;
            case nameof(IServerTunnels.GetProfileAsync):
                EditorReads++;
                return Task.FromResult<TunnelServerProfileDto?>(null);
            case nameof(IServerTunnels.GetRuntimeAsync):
                if (RuntimeResult is not null) return RuntimeResult;
                if (UseOverview) return Task.FromResult(new TunnelRuntimeDto("frpc", default, default, null, null));
                return WaitAsync((CancellationToken)args![0]!);
            default:
                throw new InvalidOperationException($"Unexpected tunnel call: {method?.Name}.");
        }
    }

    private static async Task<TunnelRuntimeDto> WaitAsync(CancellationToken token)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, token);
        throw new InvalidOperationException("The tunnel request must be cancelled.");
    }
}
