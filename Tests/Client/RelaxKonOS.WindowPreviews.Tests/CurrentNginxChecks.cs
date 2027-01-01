using RelaxKonOS.App.ComponentCenter;
using RelaxKonOS.App.WebServers;
using RelaxKonOS.App.WebServers.Views;
using RelaxKonOS.AppSDK;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Headless;
using Avalonia.Input.Platform;
using Avalonia.Input;
using RelaxKonOS.Client.Apps.WebServers;
using RelaxKonOS.Client.Apps.ComponentCenter;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.WebServers;

internal static class CurrentNginxChecks
{
    internal static ISystemLanguage Language =>
        (LocalizationService)RelaxKonOS.Client.App.Services.GetService(typeof(LocalizationService))!;

    public static void Run()
    {
        RunPlatform(HostPlatformKind.Linux);
        RunPlatform(HostPlatformKind.Windows);
        VerifyPackagedCapability();
        VerifyPackageEntry();
        VerifyWorkspace();
        VerifyManagedUninstall();
        NginxRetentionClientChecks.Run();
    }

    private static void VerifyPackageEntry()
    {
        var entry = new WebServerPackageApp();
        var auth = DispatchProxy.Create<IAuthSession, DesktopDistributionAuth>();
        var session = (DesktopDistributionAuth)(object)auth;
        session.Server = new ServerDescriptorDto(HostPlatformKind.Linux, [ServerCapabilities.WebServer]);
        var permissions = new CertificateCapabilityChecks.Permission(entry.Manifest.Id.Value);
        permissions.Granted.Add(AppPermissions.ServerWebServersRead);
        var windows = new RelaxKonOS.WindowManager.WindowManager();
        windows.Attach(new Canvas { Width = 1280, Height = 800 });
        var settings = new ShellSettings(null!);
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "web-entry-memory.json"));
        using var http = new HttpClient();
        var client = DispatchProxy.Create<IHostWebServers, CurrentNginxClient>();
        var calls = (CurrentNginxClient)(object)client;
        var navigation = new PackageNavigationProbe(permissions) { Accept = true };
        var factory = new ExternalAppContextFactory(permissions, navigation, Language, settings, null!, auth,
            null!, windows, null!, new ExplorerClient(http, auth, memory), new SshDesktopSession(null!, settings),
            null!, null!, null!, null!, navigation, memory, null!, null!, null!, null!,
            webServers: client);
        WebServerLoginRequiredView Notice(string reason, bool canConfigure = false)
        {
            entry.ActivateAsync(factory.Create(entry.Manifest)).GetAwaiter().GetResult();
            var notice = (WebServerLoginRequiredView)windows.Windows.Single().View.Content!;
            notice.Measure(new Size(280, 180));
            Dispatcher.UIThread.RunJobs();
            var text = notice.FindControl<TextBlock>("Notice")!;
            Check(text.Text == WebServerLocalization.Resolve(Language, reason) && text.Text != reason &&
                notice.FindControl<Button>("SettingsButton")!.IsVisible == canConfigure && calls.StatusReads == 0,
                $"Web Server access notice {reason} blocks workspace reads.");
            return notice;
        }
        session.State = AuthSessionState.Unauthenticated;
        var login = Notice("webservers.login_required");
        login.FindControl<Button>("RetryButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Check(windows.Windows.Count == 0 && navigation.Request?.Uri == RelaxKonOsActivationUris.LaunchApplication(entry.Manifest.Id),
            "Login retry requests a fresh application connection.");
        session.State = AuthSessionState.Authenticated;
        session.Server = new ServerDescriptorDto(HostPlatformKind.Linux, []);
        Notice("webservers.access.unsupported");
        windows.ForceClose(windows.Windows.Single());
        session.Server = new ServerDescriptorDto(HostPlatformKind.Linux, [ServerCapabilities.WebServer]);
        permissions.Granted.Clear();
        var denied = Notice("webservers.permission.read_required", true);
        var window = windows.Windows.Single();
        void Click(string name)
        {
            denied.FindControl<Button>(name)!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }
        Click("SettingsButton");
        Check(navigation.SettingsApp == entry.Manifest.Id, "Permission settings target the Web Server application.");
        navigation.FailSettings = true;
        Click("SettingsButton");
        Check(denied.FindControl<TextBlock>("Notice")!.Text == WebServerLocalization.Resolve(Language, "webservers.access.settings_failed"),
            "Settings launch failure offers recovery.");
        Click("RetryButton");
        Check(window.View.Content == denied && calls.StatusReads == 0, "Retry respects a continuing denial.");
        permissions.Granted.Add(AppPermissions.ServerWebServersRead);
        Click("RetryButton");
        Check(windows.Windows.Single() == window, "Granting read access resumes in the same window.");
        Check(window.View.Content is WebServerManagerWorkspace
            { DataContext: WebServerManagerViewModel { SelectedServer.Id: "first" } },
            "The Web Server package entry opens its SDK workspace and reads the current Nginx.");
        windows.ForceClose(window);
    }

    private static void VerifyWorkspace()
    {
        var client = DispatchProxy.Create<IHostWebServers, CurrentNginxClient>();
        var host = (CurrentNginxClient)(object)client;
        var session = DispatchProxy.Create<IAuthSession, SiteEditorSession>();
        var auth = (SiteEditorSession)(object)session;
        var authorization = new WebServerAuthorization(DispatchProxy.Create<IHostElevationBroker, SiteEditorElevation>());
        using var model = new WebServerManagerViewModel(client, null!, new WebServerWindowConnection(session),
            auth.Platform, new FirewallTestPermissions(), authorization, Language);
        var input = new TextBox();
        var created = 0;
        var workspace = WebServerManagerWorkspace.Create(model, () => { created++; return input; });
        var window = new Window { Width = 920, Height = 540, Content = workspace };
        window.Show();
        try
        {
            void Flush() { Dispatcher.UIThread.RunJobs(); window.UpdateLayout(); }
            void Navigate(string name)
            {
                workspace.FindControl<Button>(name)!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Flush();
            }
            void Cycle(Control source)
            {
                source.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent,
                    Key = Avalonia.Input.Key.F6 });
                Flush();
            }
            model.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Navigate("SettingsPageButton");
            input.Text = "draft";
            input.Focus();
            Cycle(input);
            Check(workspace.FindControl<Button>("SettingsPageButton")!.IsFocused, "F6 returns to the selected Web Server page.");
            Navigate("SitesPageButton");
            var content = workspace.FindControl<ContentControl>("ContentHost")!;
            var sites = content.Content;
            Navigate("SitesPageButton");
            Check(sites is WebServerSitesPageView && content.Content == sites, "Reselecting sites preserves its grid.");
            window.Width = 320;
            window.Height = 400;
            Flush();
            var body = workspace.FindControl<Grid>("WorkspaceBody")!;
            var menu = body.Children.OfType<Button>().Single(b => b.Name == "CompactWorkspaceMenu");
            var flyout = (MenuFlyout)menu.Flyout!;
            flyout.ShowAt(menu);
            Flush();
            flyout.Items.OfType<MenuItem>().Single(item => Equals(item.Header, WebServerLocalization.Resolve(Language, "webservers.settings")))
                .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Flush();
            Check(created == 1 && input.Text == "draft" && input.IsFocused &&
                workspace.FindControl<TextBlock>("CompactTitle")!.Text == WebServerLocalization.Resolve(Language, "webservers.settings"),
                "Compact navigation restores settings input and focus.");
            Cycle(input);
            Check(menu.IsFocused, "F6 reaches the compact Web Server menu.");
            Cycle(menu);
            Check(input.IsFocused, "F6 restores content focus.");
            var pending = new TaskCompletionSource<WebServerOperationDto?>();
            host.PendingOperation = pending.Task;
            var reload = model.ReloadCommand.ExecuteAsync(null);
            Check(model.IsOperationRunning && !model.CancelOperationCommand.CanExecute(null), "No local cancellation before server acceptance.");
            host.Running = new(Guid.NewGuid(), "first", "reload", WebServerOperationState.Running, "running", "", null, null, null);
            pending.SetResult(host.Running);
            model.IsOperationLogExpanded = true;
            Flush();
            Check(model.CancelOperationCommand.CanExecute(null) && content.Bounds.Height > 60 &&
                Grid.GetRow(workspace.FindControl<WrapPanel>("OperationActions")!) == 1, "Compact progress leaves room for content.");
            host.RefuseCancel = true;
            model.CancelOperationCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(model.OperationText.Resolve() == WebServerLocalization.Resolve(Language, "webservers.operation.cancel_failed") &&
                model.CancelOperationCommand.CanExecute(null), "Failed cancellation is visible and retryable.");
            host.RefuseCancel = false;
            model.CancelOperationCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Check(model.OperationText.Resolve() == WebServerLocalization.Resolve(Language, "webservers.operation.cancelling") &&
                !model.CancelOperationCommand.CanExecute(null), "Cancellation request waits for a terminal result.");
            Check(SpinWait.SpinUntil(() => { Flush(); return reload.IsCompleted; }, 4000) && reload.IsCompletedSuccessfully &&
                model.OperationText.Resolve() == WebServerLocalization.Resolve(Language, "webservers.operation.cancelled"),
                "Server-confirmed cancellation is reported.");
            host.PendingOperation = Task.FromResult(host.Running);
            host.Running = null;
            var lost = model.ReloadCommand.ExecuteAsync(null);
            Check(SpinWait.SpinUntil(() => { Flush(); return lost.IsCompleted; }, 4000) && lost.IsCompletedSuccessfully &&
                model.OperationText.Resolve() == WebServerLocalization.Resolve(Language, "webservers.operation.unverified"),
                "Loss of a server operation is not reported as cancellation.");
            window.Width = 920;
            Flush();
            Navigate("SitesPageButton");
            Check(content.Content == sites && !menu.IsVisible, "Widening restores the cached sites grid.");
            var reopened = false;
            model.Reopen = () => reopened = true;
            auth.ReplaceIdentity();
            Flush();
            model.RetryConnectionCommand.Execute(null);
            Check(!body.IsVisible && !model.HasOperationActivity && model.OperationLog.Length == 0 && reopened,
                "A replacement login hides the previous workspace and clears operation history.");
        }
        finally { window.Close(); }
    }

    private static void VerifyManagedUninstall()
    {
        var client = DispatchProxy.Create<IHostWebServers, CurrentNginxClient>();
        var host = (CurrentNginxClient)(object)client;
        var session = DispatchProxy.Create<IAuthSession, SiteEditorSession>();
        var model = new ComponentNginxSelection(client, new WebServerWindowConnection(session),
            HostPlatformKind.Windows, new FirewallTestPermissions(), null!);
        model.SelectedServer = host.Servers[0] with { Capabilities = new(true, true, true, CanUninstall: true) };
        Check(!model.UninstallManagedCommand.CanExecute(null), "Runtime uninstall requires a Component Center action.");
        var calls = 0;
        model.AttachManagedRuntimeActions(() => { }, () => { calls++; return Task.CompletedTask; });
        model.RequestManagedUninstallConfirmationAsync = () =>
        {
            model.SelectedServer = host.Servers[1] with { Capabilities = new(true, true, true, CanUninstall: true) };
            return Task.FromResult(true);
        };
        model.UninstallManagedCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(calls == 0, "Changing the selected Nginx while confirming blocks runtime uninstall.");
        model.RequestManagedUninstallConfirmationAsync = () => Task.FromResult(true);
        model.UninstallManagedCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(calls == 1, "Confirmed runtime uninstall dispatches through Component Center.");
    }

    private static void VerifyPackagedCapability()
    {
        var app = new AppId("relaxkonos.webservers");
        var permissions = new CertificateCapabilityChecks.Permission(app.Value);
        var client = DispatchProxy.Create<IHostWebServers, CurrentNginxClient>();
        var host = (CurrentNginxClient)(object)client;
        var auth = DispatchProxy.Create<IAuthSession, ProxyServerScopeAuthFixture>();
        var session = (ProxyServerScopeAuthFixture)(object)auth;
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "web-server-memory.json"));
        var broker = DispatchProxy.Create<IHostElevationBroker, SiteEditorElevation>();
        var elevation = (SiteEditorElevation)(object)broker;
        var capability = new ServerWebServersCapability(app, permissions, new ExternalServerConnection(memory.Capture(auth)), client, broker);
        Reject<UnauthorizedAccessException>(() => capability.ListAsync(default).GetAwaiter().GetResult());
        permissions.Granted.Add(AppPermissions.ServerWebServersRead);
        Check(capability.ListAsync(default).GetAwaiter().GetResult().Count == 2, "The SDK permits the granted web-server read.");
        Reject<UnauthorizedAccessException>(() => capability.IntegrateCandidateAsync("external", null!, default).GetAwaiter().GetResult());
        Reject<UnauthorizedAccessException>(() => capability.ListRetainedNginxAsync(default).GetAwaiter().GetResult());
        Check(host.IntegrationCalls == 0, "SDK read permission alone cannot integrate a web server.");
        permissions.Granted.Add(AppPermissions.ServerWebServersManage);
        elevation.BeforeDispatch = (grant, target) =>
            Check(grant is HostElevationCapability.NginxConfigurationWrite && target is "external",
                "SDK integration requests the existing candidate-scoped host authorization.");
        capability.IntegrateCandidateAsync("external", null!, default).GetAwaiter().GetResult();
        Check(typeof(IServerWebServers).GetMethod("SelectCurrentNginxAsync") == null, "The app SDK excludes host selection.");
        elevation.BeforeDispatch = (_, _) => session.Role = RelaxKonOS.Protocol.Workspace.DeviceRole.Observer;
        Reject<UnauthorizedAccessException>(() => capability.IntegrateCandidateAsync("external", null!, default).GetAwaiter().GetResult());
        Reject<UnauthorizedAccessException>(() => capability.ListRetainedNginxAsync(default).GetAwaiter().GetResult());
        Reject<UnauthorizedAccessException>(() => capability.TestConfigurationAsync("first", default).GetAwaiter().GetResult());
        Check(capability.ListAsync(default).GetAwaiter().GetResult().Count == 2, "Observers retain read access after control transfer.");
        session.Role = RelaxKonOS.Protocol.Workspace.DeviceRole.Controller;
        Check(host.IntegrationCalls == 1 && host.Current == "first", "SDK management leaves current Nginx selection with Component Center.");
        elevation.BeforeDispatch = (_, _) => permissions.Revision++;
        Reject<UnauthorizedAccessException>(() => capability.IntegrateCandidateAsync("external", null!, default).GetAwaiter().GetResult());
        Check(host.IntegrationCalls == 1, "Regrant during elevation invalidates the previous Nginx authorization.");
        elevation.BeforeDispatch = (_, _) => session.ServiceId = "http://replacement.invalid";
        Reject<InvalidOperationException>(() => capability.IntegrateCandidateAsync("external", null!, default).GetAwaiter().GetResult());
        Check(host.IntegrationCalls == 1, "Switching servers during SDK authorization prevents the write.");
        Reject<InvalidOperationException>(() => capability.ListAsync(default).GetAwaiter().GetResult());

        static void Reject<T>(Action call) where T : Exception
        {
            try { call(); }
            catch (T) { return; }
            throw new InvalidOperationException($"Expected {typeof(T).Name}.");
        }
    }
    private static void RunPlatform(HostPlatformKind platform)
    {
        var client = DispatchProxy.Create<IHostWebServers, CurrentNginxClient>();
        var host = (CurrentNginxClient)(object)client;
        var session = DispatchProxy.Create<IAuthSession, SiteEditorSession>();
        ((SiteEditorSession)(object)session).Platform = platform;
        var authorization = new WebServerAuthorization(DispatchProxy.Create<IHostElevationBroker, SiteEditorElevation>());
        using var manager = new WebServerManagerViewModel(client, null!, new WebServerWindowConnection(session),
            platform, new FirewallTestPermissions(), authorization, Language);
        var center = new ComponentNginxSelection(client, new WebServerWindowConnection(session),
            platform, new FirewallTestPermissions(), authorization);
        manager.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        var statusReads = host.StatusReads;
        manager.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(host.CandidateReads == 0 && host.StatusReads > statusReads && manager.SelectedRuntimeState == WebServerRuntimeState.Running,
            "Refreshing the same Nginx updates status without querying integration candidates.");
        center.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(manager.SelectedServer?.Id == "first", platform + " manager resolves the host selection without a picker.");
        center.SelectedServer = host.Servers[1];
        center.SelectCurrentNginxCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(host.Current == "second", "Component Center persists the explicit host selection.");
        manager.BeginSiteEditing();
        manager.SynchronizeCurrentNginxAsync().GetAwaiter().GetResult();
        Check(manager.SelectedServer?.Id == "second" && manager.SiteEditorTargetChanged && !manager.SaveSiteCommand.CanExecute(null),
            "Changing the current Nginx invalidates the previous site editor target.");
        manager.EndSiteEditing();
        Check(typeof(WebServerManagerViewModel).GetProperty("InstallManagedCommand") is null,
            platform + " manager has no application installation command.");
        Check(typeof(WebServerManagerViewModel).GetProperty("SelectCurrentNginxCommand") is null,
            "The manager cannot set the host selection.");
        host.ReadSites = id => Task.FromResult<IReadOnlyList<WebServerSiteDto>?>(
            [new("docs", id, "Docs", [new("docs.example.test", 80), new("documentation.example.test", 8080)],
                "/var/www/docs", true, [], null, false, true, false, DateTimeOffset.UtcNow)]);
        manager.RefreshSitesCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        foreach (var width in new[] { 320, 520, 1060 })
            Capture(new WebServerSitesPageView { DataContext = manager }, platform + "-sites-" + width, width);
        foreach (var width in new[] { 1060, 520 })
        {
            Capture(new WebServerInstancesPageView { DataContext = manager }, platform + "-manager-" + width, width);
            Capture(new CurrentNginxSelectionView { DataContext = center }, platform + "-selection-" + width, width);
        }
        var previousSite = manager.Sites.Single();
        var opened = new List<string>();
        manager.TryOpenFileBrowser = _ => false;
        manager.OpenSiteDirectoryCommand.Execute(previousSite);
        Check(ReferenceEquals(manager.FailedDirectorySite, previousSite), "A failed open retains only its own site.");
        manager.TryOpenFileBrowser = path => { opened.Add(path); return true; };
        var pendingSites = new TaskCompletionSource<IReadOnlyList<WebServerSiteDto>?>();
        host.ReadSites = _ => pendingSites.Task;
        var reloadSites = manager.RefreshSitesCommand.ExecuteAsync(null);
        Check(manager.FailedDirectorySite == null && !manager.OpenSiteDirectoryCommand.CanExecute(previousSite),
            "A pending site refresh removes retry and disables old directory actions.");
        pendingSites.SetResult(null);
        Dispatcher.UIThread.RunJobs();
        reloadSites.GetAwaiter().GetResult();
        manager.OpenSiteDirectoryCommand.Execute(previousSite);
        Check(opened.Count == 0 && manager.Sites.Contains(previousSite), "Failed reads retain the row without opening stale paths.");
        host.ReadSites = _ => Task.FromResult<IReadOnlyList<WebServerSiteDto>?>([previousSite with { RootPath = "/srv/new" }]);
        manager.RefreshSitesCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        var replacement = manager.Sites.Single();
        Check(!manager.OpenSiteDirectoryCommand.CanExecute(previousSite) && manager.OpenSiteDirectoryCommand.CanExecute(replacement),
            "Only the refreshed row can open the new directory.");
        manager.OpenSiteDirectoryCommand.Execute(previousSite);
        manager.OpenSiteDirectoryCommand.Execute(replacement);
        Check(opened.SequenceEqual(["/srv/new"]), "Directory activation uses the current path exactly once.");
        var candidate = new WebServerIntegrationCandidateDto("external", "nginx", WebServerType.Nginx,
            "/external/nginx", "/external/nginx.conf", "1.28", DateTimeOffset.UtcNow);
        center.IntegrationCandidates.Add(candidate);
        center.SelectedIntegrationCandidate = candidate;
        var longRoot = "/opt/" + new string('x', 92);
        var longCandidate = candidate with { ExecutablePath = longRoot + "/bin/nginx", ConfigurationPath = longRoot + "/conf/nginx.conf" };
        center.IntegrationCandidates.Add(longCandidate);
        center.SelectedIntegrationCandidate = longCandidate;
        Capture(new CurrentNginxSelectionView { DataContext = center }, platform + "-selection-320", 320);
        center.SelectedIntegrationCandidate = candidate;
        center.IntegrationCandidates.Remove(longCandidate);
        center.RequestIntegrationConfirmationAsync = target =>
        {
            var message = ComponentNginxSelection.IntegrationMessage(target);
            Check(message.Contains(candidate.ExecutablePath) && message.Contains(candidate.ConfigurationPath!) &&
                !center.RefreshCommand.CanExecute(null), "Integration displays the target and locks refresh.");
            center.SelectedIntegrationCandidate = candidate with { ConfigurationPath = "/changed/nginx.conf" };
            return Task.FromResult(true);
        };
        center.IntegrateCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(host.IntegrationCalls == 0, "Changing the integration candidate during confirmation blocks dispatch.");
        center.SelectedIntegrationCandidate = candidate;
        center.RequestIntegrationConfirmationAsync = _ => Task.FromResult(false);
        center.IntegrateCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(host.IntegrationCalls == 0 && !center.IsBusy, "Cancelled integration leaves the target untouched.");
        center.RequestIntegrationConfirmationAsync = _ => Task.FromResult(true);
        center.IntegrateCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(host.IntegrationCalls == 1, "Component Center integration uses the domain flow without an installation panel.");
        var managed = host.Servers[1] with
        {
            ManagementMode = WebServerManagementMode.Managed,
            Capabilities = new(true, true, true, true, true, true),
            ExecutablePath = "/opt/" + new string('x', 95) + "/nginx"
        };
        host.Servers[1] = managed;
        host.State = WebServerRuntimeState.Unknown;
        manager.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(!manager.ShowPowerAction && !manager.ToggleManagedCommand.CanExecute(null)
            && !manager.RestartCommand.CanExecute(null) && !manager.ReloadCommand.CanExecute(null),
            "Unknown Nginx state does not offer start, stop, restart or reload.");
        manager.ToggleManagedCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(host.Actions.Count == 0, "Unknown state cannot dispatch a start.");
        host.State = WebServerRuntimeState.Stopped;
        manager.RefreshStatusCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(manager.ToggleManagedCommand.CanExecute(null) && !manager.RestartCommand.CanExecute(null),
            "Stopped Nginx can start but cannot restart.");
        manager.ToggleManagedCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(host.Actions.SequenceEqual(new[] { WebServerLifecycleAction.Start }) && manager.IsManagedServerRunning,
            "Start reconciles the observed runtime state.");
        Capture(new WebServerInstancesPageView { DataContext = manager }, platform + "-manager-320", 320);
        manager.ConfirmServiceActionAsync = (_, message) =>
        {
            Check(message.Contains(managed.ExecutablePath) && !manager.RefreshCommand.CanExecute(null),
                "Stop confirmation identifies the target and prevents a concurrent refresh.");
            return Task.FromResult(false);
        };
        manager.ToggleManagedCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(host.Actions.Count == 1 && !manager.IsLoading, "Cancelled stop does not reach the server.");
        manager.ConfirmServiceActionAsync = (_, _) =>
        {
            host.State = WebServerRuntimeState.Stopped;
            return Task.FromResult(true);
        };
        manager.RestartCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(host.Actions.Count == 1 && manager.SelectedRuntimeState == WebServerRuntimeState.Stopped &&
            manager.OperationText.Resolve() == WebServerLocalization.Resolve(Language, "webservers.operation.state_changed"),
            "A stop during restart confirmation must not start the instance again.");
        host.State = WebServerRuntimeState.Running;
        manager.ToggleManagedCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(host.Actions.Count == 1 && manager.IsManagedServerRunning, "Do not start an instance that is already running.");
        host.State = WebServerRuntimeState.Unknown;
        manager.ReloadCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(host.Actions.Count == 1 && !manager.ShowPowerAction, "Unknown live status blocks a stale reload.");
        host.State = WebServerRuntimeState.Running;
        manager.RefreshStatusCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        manager.ConfirmServiceActionAsync = (_, _) => Task.FromResult(true);
        host.FailAfterStop = true;
        manager.ToggleManagedCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(host.Actions.Count == 2 && !manager.IsManagedServerRunning && manager.ToggleManagedCommand.CanExecute(null),
            "Lost stop response triggers a fresh status read.");
        host.State = WebServerRuntimeState.Running;
        manager.RefreshStatusCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        manager.RestartCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(host.Actions.SequenceEqual(new[] { WebServerLifecycleAction.Start, WebServerLifecycleAction.Stop,
                WebServerLifecycleAction.Restart }) && manager.IsManagedServerRunning,
            "Confirmed restart dispatches once and refreshes its observed status.");
        host.Current = "first";
        host.State = WebServerRuntimeState.Stopped;
        manager.RestartCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(host.Actions.Count == 3 && manager.SelectedServer is null,
            "An instance change clears the old target even if its runtime state also changed.");
        host.Current = null;
        manager.SynchronizeCurrentNginxAsync().GetAwaiter().GetResult();
        Check(manager.SelectedServer is null && !manager.NewSiteCommand.CanExecute(null), "An unavailable selection disables site creation.");
        host.Fail = true;
        manager.RefreshCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        Check(manager.SelectedServer is null && manager.Servers.Count == 0, "A failed selection read clears old management targets.");
        Console.WriteLine("Current Nginx desktop checks passed.");
    }
    private static void Capture(Control view, string name, int width)
    {
        var window = new Window { Width = width, Height = 760, Content = view };
        try
        {
            window.Show(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            if (view is CurrentNginxSelectionView { DataContext: ComponentNginxSelection center })
            {
                Check(view.FindControl<StackPanel>("IntegrationOptions")!.IsVisible == (center.IntegrationCandidates.Count > 0),
                    "Integration controls appear only when there are external candidates.");
                var paths = view.GetVisualDescendants().OfType<SelectableTextBlock>().Where(x => x.IsEffectivelyVisible).ToArray();
                Check(view.FindControl<TextBlock>("ManagementModeLabel")!.Text == center.Labels("webservers.enum.management.integrated"),
                    "The selected instance shows its localized management mode.");
                Check(paths.Length == (width == 320 ? 4 : 2) && paths.All(path =>
                    path.TextLayout.Width <= path.Bounds.Width + 1 && path.TextLayout.Height <= path.Bounds.Height + 1 &&
                    path.Bounds.Width <= width && path.TextLayout.TextLines.All(line => !line.HasCollapsed)),
                    "Selected program and configuration paths wrap within the picker.");
                if (width == 320)
                {
                    var config = paths.Single(x => x.Text == center.SelectedIntegrationCandidate?.ConfigurationPath);
                    Check(config.Focus(), "The external configuration path receives keyboard focus.");
                    foreach (var key in new[] { Avalonia.Input.Key.A, Avalonia.Input.Key.C })
                    {
                        var physical = key == Avalonia.Input.Key.A ? Avalonia.Input.PhysicalKey.A : Avalonia.Input.PhysicalKey.C;
                        window.KeyPress(key, RawInputModifiers.Control, physical, null);
                        window.KeyRelease(key, RawInputModifiers.Control, physical, null);
                    }
                    Dispatcher.UIThread.RunJobs();
                    Check(window.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult() == config.Text,
                        "The entire external configuration path copies without visual line breaks.");
                    var picker = view.GetVisualDescendants().OfType<ComboBox>().Last();
                    picker.IsDropDownOpen = true;
                    Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                    var choice = (ComboBoxItem)picker.ContainerFromIndex(1)!;
                    Check(choice.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == config.Text &&
                        label.TextLayout.TextLines.Count > 1 && label.Bounds.Width <= width && label.TextLayout.Height <= label.Bounds.Height + 1),
                        "The open picker distinguishes long configuration paths before selection.");
                    picker.IsDropDownOpen = false;
                    picker.Focus();
                    Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                }
            }
            if (view is WebServerSitesPageView { DataContext: WebServerManagerViewModel model })
            {
                var paths = new List<string>();
                model.TryOpenFileBrowser = path => { paths.Add(path); return paths.Count > 1; };
                var list = view.GetVisualDescendants().OfType<DataGrid>().Single();
                list.SelectedItem = model.Sites.Single();
                Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                var details = view.FindControl<ScrollViewer>("CompactSiteDetails")!;
                Check(list.Columns[1].IsVisible == (width >= 920) && details.IsVisible == (width < 920),
                    "The narrow site list moves secondary columns below the selected row.");
                var open = details.IsVisible ? view.FindControl<Button>("OpenSelectedDirectory")! :
                    list.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "/var/www/docs"));
                Check(open.IsEffectivelyEnabled && open.Command == model.OpenSiteDirectoryCommand &&
                    ReferenceEquals(open.CommandParameter, model.SelectedSite), "Directory buttons bind the current site in both layouts.");
                if (width == 320)
                {
                    window.Height = 320;
                    Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                }
                var previousStatus = model.SiteStatusText;
                Check(open.Focus(), "The directory button accepts keyboard focus.");
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                var retry = view.FindControl<Button>("RetryDirectory")!;
                var pathText = view.FindControl<SelectableTextBlock>("FailedPath")!;
                var commands = view.FindControl<ScrollViewer>("SiteCommands")!;
                var retryTop = retry.TranslatePoint(default, commands)!.Value.Y;
                Check(retryTop >= -1 && retryTop + retry.Bounds.Height <= commands.Bounds.Height + 1,
                    $"Directory retry must be in view at {width} (top {retryTop}, viewport {commands.Bounds.Height}).");
                if (width == 320)
                {
                    var folder = Directory.CreateDirectory(Path.Combine(System.AppContext.BaseDirectory, "current-nginx-previews"));
                    using var shot = new RenderTargetBitmap(new PixelSize(320, 320));
                    shot.Render(window);
                    shot.Save(Path.Combine(folder.FullName, name + "-retry.png"), new PngBitmapEncoderOptions());
                }
                if (!retry.IsEffectivelyVisible || !retry.IsEffectivelyEnabled || pathText.Text != "/var/www/docs" ||
                    pathText.IsEffectivelyVisible == details.IsVisible ||
                    !Equals(previousStatus, model.SiteStatusText) || !retry.Focus())
                    throw new InvalidOperationException($"Directory failure at {width}: requests={paths.Count}, visible={retry.IsEffectivelyVisible}, enabled={retry.IsEffectivelyEnabled}, path={pathText.Text}.");
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                Check(paths.SequenceEqual(["/var/www/docs", "/var/www/docs"]) && !retry.IsEffectivelyVisible &&
                    model.FailedDirectorySite == null, "Retry opens the same directory once and clears only its failure.");
                if (details.IsVisible)
                {
                    var domains = view.FindControl<SelectableTextBlock>("SiteDomains")!;
                    var address = view.FindControl<SelectableTextBlock>("SiteAddress")!;
                    Check(domains.Text == "docs.example.test, documentation.example.test:8080" &&
                        domains.TextLayout.Width <= domains.Bounds.Width + 1 && address.Text == "/var/www/docs" &&
                        list.Columns[0].ActualWidth + list.Columns[4].ActualWidth <= list.Bounds.Width,
                        "The compact list fits both columns and exposes full selectable site values.");
                    window.Height = 320;
                    Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                    Check(list.Bounds.Height >= 84 && details.Bounds.Height >= 60 &&
                        view.FindControl<ScrollViewer>("SiteCommands")!.Bounds.Height >= 40,
                        $"Short windows reserve room for commands, a row and details ({list.Bounds}, {details.Bounds}).");
                    Check(domains.Focus(), "The selected domains are keyboard accessible.");
                    window.KeyPress(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
                    window.KeyRelease(Key.A, RawInputModifiers.Control, PhysicalKey.A, null);
                    window.KeyPress(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
                    window.KeyRelease(Key.C, RawInputModifiers.Control, PhysicalKey.C, null);
                    Dispatcher.UIThread.RunJobs();
                    Check(window.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult() == domains.Text,
                        "The domain list copies with all non-default ports.");
                    window.Width = 1060;
                    Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                    Check(!details.IsVisible && list.Columns.All(column => column.IsVisible) &&
                        list.IsKeyboardFocusWithin && list.SelectedItem == model.Sites.Single(), "Widening restores columns without changing the selected site.");
                    window.Width = width;
                    window.Height = 760;
                    Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
                }
                var edited = false;
                model.ShowSiteEditorAsync = edit => { edited = edit; return Task.CompletedTask; };
                list.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent,
                    Key = Avalonia.Input.Key.Enter });
                Dispatcher.UIThread.RunJobs();
                Check(edited && model.SelectedSite?.Id == "docs", "Enter edits the selected website.");
                model.ShowSiteEditorAsync = null;
                Check(view.GetVisualDescendants().OfType<DataGrid>().Single().Columns[0].Header as string
                    == WebServerLocalization.Resolve(Language, "webservers.site.column.name"),
                    "The application site table resolves its localized column header.");
            }
            var output = Path.Combine(System.AppContext.BaseDirectory, "current-nginx-previews");
            Directory.CreateDirectory(output);
            using var image = new RenderTargetBitmap(new PixelSize(width, 760));
            image.Render(window); image.Save(Path.Combine(output, name + ".png"), new PngBitmapEncoderOptions());
        }
        finally { window.Close(); }
    }
    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
        Console.WriteLine("PASS: " + message);
    }
}
public class CurrentNginxClient : SiteEditorClient
{
    public string? Current = "first";
    public bool Fail;
    public int IntegrationCalls;
    public int CandidateReads, StatusReads;
    public WebServerRuntimeState State = WebServerRuntimeState.Running;
    public List<WebServerLifecycleAction> Actions = [];
    public bool FailAfterStop;
    public Task<WebServerOperationDto?>? PendingOperation;
    public WebServerOperationDto? Running;
    public bool RefuseCancel;
    public WebServerDto[] Servers = [
        new("first", "nginx", WebServerType.Nginx, WebServerManagementMode.Integrated, "/usr/sbin/nginx", "/etc/nginx/nginx.conf", "1.26", DateTimeOffset.UtcNow, new(true, true, true)),
        new("second", "nginx", WebServerType.Nginx, WebServerManagementMode.Integrated, "/opt/nginx", "/opt/nginx.conf", "1.28", DateTimeOffset.UtcNow, new(true, true, true))];
    protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
    {
        "IntegrateCandidateAsync" => Integrate(),
        "ListAsync" => Task.FromResult<IReadOnlyList<WebServerDto>>(Servers),
        "ListIntegrationCandidatesAsync" => Candidates(),
        "GetStatusAsync" => ReadStatus((string)args![0]!),
        "CancelOperationAsync" when Running?.OperationId == (Guid)args![0]! =>
            Task.FromResult(RefuseCancel ? null : Running),
        "GetOperationAsync" when Running?.OperationId == (Guid)args![0]! =>
            Task.FromResult<WebServerOperationDto?>(Running with { State = WebServerOperationState.Cancelled }),
        "GetOperationAsync" => Task.FromResult<WebServerOperationDto?>(null),
        "ApplyLifecycleAsync" => PendingOperation ?? Apply((string)args![0]!, (WebServerLifecycleAction)args[1]!),
        "GetCurrentNginxAsync" => Fail ? Task.FromException<CurrentNginxDto>(new IOException("Unavailable")) : Task.FromResult(new CurrentNginxDto(Current)),
        "SelectCurrentNginxAsync" => Select((CurrentNginxDto)args![0]!),
        _ => base.Invoke(method, args)
    };
    private Task<IReadOnlyList<WebServerIntegrationCandidateDto>> Candidates()
    {
        CandidateReads++;
        return Task.FromResult<IReadOnlyList<WebServerIntegrationCandidateDto>>([]);
    }
    private Task<WebServerStatusDto?> ReadStatus(string id)
    {
        StatusReads++;
        return Task.FromResult<WebServerStatusDto?>(new(id, State));
    }
    private Task<WebServerOperationDto?> Apply(string id, WebServerLifecycleAction action)
    {
        Actions.Add(action);
        State = action == WebServerLifecycleAction.Stop ? WebServerRuntimeState.Stopped : WebServerRuntimeState.Running;
        if (FailAfterStop && action == WebServerLifecycleAction.Stop)
            return Task.FromException<WebServerOperationDto?>(new IOException());
        return Task.FromResult<WebServerOperationDto?>(new(Guid.NewGuid(), id, action.ToString(), WebServerOperationState.Succeeded,
            "complete", "", null, null, null));
    }
    private Task<WebServerOperationDto?> Integrate() { IntegrationCalls++; return Task.FromResult<WebServerOperationDto?>(null); }
    private Task<CurrentNginxDto> Select(CurrentNginxDto request) { Current = request.ServerId; return Task.FromResult(request); }
}
