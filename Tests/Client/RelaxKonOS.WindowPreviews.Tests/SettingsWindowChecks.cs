using RelaxKonOS.Settings.Contracts;
using RelaxKonOS.Client.Apps.AppInstaller;
using RelaxKonOS.Client.Apps.AppInstaller.ViewModels;
using RelaxKonOS.Client.Services.Installation;
using RelaxKonOS.ManagedRuntimes.Catalog;
using RelaxKonOS.UI.ServerInstallation;
using RelaxKonOS.Protocol.TaskOrchestration;
using RelaxKonOS.App.ComponentCenter;
using RelaxKonOS.Client.Apps.ComponentCenter;
using RelaxKonOS.Client.Apps.ProxyServer;
using RelaxKonOS.App.Settings.Views;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Client.Apps.Browser;
using RelaxKonOS.Client.Apps.Docker;
using RelaxKonOS.Client.Apps.Settings.ViewModels;
using RelaxKonOS.Client.Apps.Settings.Views;
using RelaxKonOS.Client.Apps.TaskManager;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Developer;
using RelaxKonOS.Client.Services.Diagnostics;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Apps.Explorer.ViewModels;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.Apps.ServerCenter;
using RelaxKonOS.Client.ViewModels.ServerCenter;
using RelaxKonOS.Client.Services.HostSettings;
using RelaxKonOS.Client.Services.Theming;
using RelaxKonOS.Client.Services.WorkspaceSettings;
using RelaxKonOS.Protocol.Identity;
using RelaxKonOS.Protocol.Settings;
using RelaxKonOS.Protocol.ServerCenter;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Protocol.Workspace.SystemStyles;
using RelaxKonOS.Runtime;
using RelaxKonOS.AppSDK;
using AppContext = System.AppContext;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Client.Views.Shell;
using RelaxKonOS.Shell;

internal static class SettingsWindowChecks
{
    public static void Run(ShellSettings settings, LocalizationService localization, string? packageSource = null, bool componentCenter = false, bool explorerPackage = false, bool serverCenterPackage = false)
    {
        const string pathValue = "/usr/bin::/bin";
        EnvironmentMutation? mutation = null;
        var pathVariable = new EnvironmentVariable("PATH", pathValue, null, EnvironmentValueKind.ExpandString,
            SettingsScope.HostMachine, false, false, []);
        var variableEditor = EnvironmentVariableEditor.Create(pathVariable, false, key => key,
            () => Task.FromResult<string?>(null), () => { }, value => mutation = value);
        var saveVariable = variableEditor.GetVisualDescendants().OfType<Button>()
            .Single(button => Equals(button.Content, "settings.environment.set"));
        saveVariable.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Check(mutation == new EnvironmentMutation("PATH", EnvironmentMutationKind.Set, pathValue, EnvironmentValueKind.ExpandString),
            "The PATH editor lost an empty segment or the existing value kind.");

        var previousPathLanguage = settings.Language;
        foreach (var language in new[] { "en-US", "zh-CN", "ja-JP" })
        {
            settings.Language = language;
            Pump();
            var responsiveEditor = EnvironmentVariableEditor.Create(pathVariable with { RawValue = "/bin:/bin:/tools" }, false,
                key => localization.Get(key, key), () => Task.FromResult<string?>(null), () => { }, _ => { });
            var dialog = new Window { Content = responsiveEditor, Width = 560, Height = 480 };
            dialog.Show();
            Pump();
            var rows = responsiveEditor.GetVisualDescendants().OfType<ListBox>().Single();
            rows.SelectedIndex = 1;
            Pump();
            var input = responsiveEditor.GetVisualDescendants().OfType<TextBox>().Single(box => !box.IsReadOnly);
            var heading = localization.Get("settings.environment.path_entries", "missing") + "  2 / 3";
            Check(!heading.StartsWith("missing") && Avalonia.Automation.AutomationProperties.GetName(input) == heading,
                "A duplicate PATH row needs a distinct accessible position.");
            foreach (var width in new[] { 320, 360, 560 })
            {
                dialog.Width = width;
                Pump();
                var actions = responsiveEditor.GetVisualDescendants().OfType<WrapPanel>().Single(panel => panel.Children.Count == 5);
                Check(actions.Children.All(action => action.TranslatePoint(default, dialog) is { } point &&
                    point.X >= 0 && point.X + action.Bounds.Width <= dialog.Bounds.Width + 1 &&
                    point.Y + action.Bounds.Height <= input.TranslatePoint(default, dialog)!.Value.Y + 1) &&
                    rows.Bounds.Height >= 80, $"PATH actions must fit above the entry field at {width} in {language}.");
            }
            dialog.Close();
        }
        settings.Language = previousPathLanguage;
        Pump();
        foreach (var windowsPath in new[] { true, false })
        {
            EnvironmentMutation? savedPath = null;
            var originalPath = windowsPath ? @"C:\bin;D:\tools" : "/bin:/tools";
            var pathControl = EnvironmentVariableEditor.Create(pathVariable with { RawValue = originalPath }, windowsPath,
                key => key, () => Task.FromResult<string?>(null), () => { }, change => savedPath = change);
            var pathWindow = new Window { Content = pathControl, Width = 360, Height = 480 };
            pathWindow.Show();
            Pump();
            Button Command(string key) => pathControl.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, key));
            var list = pathControl.GetVisualDescendants().OfType<ListBox>().Single();
            var pathInput = pathControl.GetVisualDescendants().OfType<TextBox>().Single(box => !box.IsReadOnly);
            var up = Command("settings.environment.path_up");
            var down = Command("settings.environment.path_down");
            var submit = Command(windowsPath ? "common.save" : "settings.environment.set");
            Check(!up.IsEnabled && !down.IsEnabled && !Command("common.delete").IsEnabled, "PATH actions need a selection.");
            list.SelectedIndex = 0;
            Pump();
            Check(!up.IsEnabled && down.IsEnabled, "The first PATH entry only moves down.");
            pathInput.SetCurrentValue(TextBox.TextProperty, "");
            Pump();
            Check(submit.IsEnabled && pathControl.GetVisualDescendants().OfType<TextBlock>().Any(block =>
                block.IsEffectivelyVisible && block.Text == "settings.environment.path_current_directory"),
                "Empty PATH entries remain valid with a current-directory warning.");
            Check(list.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == "settings.environment.path_empty") &&
                pathInput.Text == "", "The empty row label must never become part of the edited value.");
            pathInput.SetCurrentValue(TextBox.TextProperty, new string('x', EnvironmentValidation.MaximumValueLength));
            Pump();
            Check(!submit.IsEnabled && pathControl.GetVisualDescendants().OfType<TextBlock>().Any(block =>
                block.IsEffectivelyVisible && block.Text == "settings.environment.path_length"),
                "The limit includes all PATH entries and separators.");
            pathInput.SetCurrentValue(TextBox.TextProperty, originalPath);
            Pump();
            submit.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Check(savedPath == null && !submit.IsEnabled && pathInput.Text == originalPath &&
                pathControl.GetVisualDescendants().OfType<TextBlock>().Any(block => block.IsEffectivelyVisible &&
                    block.Text == "settings.environment.path_separator"), "A pasted separator must not split a PATH item.");
            list.SelectedIndex = 1;
            Pump();
            var locate = Command("settings.environment.path_find_invalid");
            Check(locate.IsEffectivelyVisible && !submit.IsEnabled && locate.Focus(),
                "The invalid PATH entry must remain reachable after selecting another row.");
            locate.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump();
            Check(!locate.IsVisible && list.SelectedIndex == 0 && pathInput.IsFocused && pathInput.SelectedText == originalPath,
                "Finding a PATH error must return to the offending value without changing it.");
            pathInput.SetCurrentValue(TextBox.TextProperty, windowsPath ? @"C:\bin" : "/bin");
            Pump();
            down.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump();
            Check(up.IsEnabled && !down.IsEnabled && list.SelectedIndex == 1 && submit.IsEnabled,
                "Moving a corrected PATH entry keeps the selection and updates available actions.");
            Check(Avalonia.Automation.AutomationProperties.GetName(pathInput)?.EndsWith("2 / 2") == true,
                "Moving an entry must update the accessible position.");
            submit.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Check(savedPath?.Value == (windowsPath ? @"D:\tools;C:\bin" : "/tools:/bin"), "PATH order was not preserved.");
            pathWindow.Close();
        }

        foreach (var isWindows in new[] { true, false })
        {
            EnvironmentMutation? result = null;
            var edit = EnvironmentVariableEditor.Create(null, isWindows, key => key,
                () => Task.FromResult<string?>(null), () => { }, change => result = change);
            var dialog = new Window { Content = edit, Width = 360, Height = 330 };
            dialog.Show();
            Pump();
            var fields = edit.GetVisualDescendants().OfType<TextBox>().ToArray();
            var action = edit.GetVisualDescendants().OfType<Button>().Single(button =>
                Equals(button.Content, isWindows ? "common.save" : "settings.environment.set"));
            Check(!action.IsEnabled, "Empty variable names cannot be saved.");
            fields[0].Text = isWindows ? "A=B" : "2APP";
            Pump();
            Check(!action.IsEnabled && edit.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                text.IsEffectivelyVisible && text.Text == (isWindows ? "settings.environment.windows_name" : "settings.environment.linux_name")),
                "Invalid variable names must explain the host rule.");
            fields[0].Text = "APP_NAME";
            Pump();
            Check(action.IsEnabled && fields[1].Bounds.Height >= 32 && edit.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                text.IsEffectivelyVisible && text.Text == "settings.environment.edit_hint"), "Empty values need an inline explanation.");
            action.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Check(result == new EnvironmentMutation("APP_NAME", EnvironmentMutationKind.Set, "", EnvironmentValueKind.String),
                "Saving an empty value must never turn into a deletion.");
            dialog.Close();
        }

        var previousServices = RelaxKonOS.Client.App.Services;
        var original = settings.ToPreferences();
        var session = DispatchProxy.Create<IAuthSession, SettingsWindowSession>();
        var auth = (SettingsWindowSession)session;
        using var http = new HttpClient(new NoSettingsNetwork());
        var windows = new RelaxKonOS.WindowManager.WindowManager();
        var layoutCatalog = new SettingsWindowShellCatalog();
        TaskCompletionSource<bool>? layoutAttempt = null;
        using var services = new ServiceCollection()
            .AddSingleton<RelaxKonOS.WindowManager.IWindowManager>(windows)
            .AddSingleton(session)
            .AddSingleton(DispatchProxy.Create<IExplorerClient, ExplorerPackageFiles>())
            .AddSingleton(new DesktopDevicePreferences(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "desktop-device.json")))
            .AddSingleton(localization)
            .AddSingleton<IHostTimeService>(DispatchProxy.Create<IHostTimeService, SettingsWindowHostService>())
            .AddSingleton<IHostIdentityService>(DispatchProxy.Create<IHostIdentityService, UnusedPreviewServices>())
            .AddSingleton<IHostNetworkService>(DispatchProxy.Create<IHostNetworkService, UnusedPreviewServices>())
            .AddSingleton(new AccountSecurityClient(http, session))
            .AddSingleton<IRememberedSessionStore>(DispatchProxy.Create<IRememberedSessionStore, UnusedPreviewServices>())
            .AddSingleton<IOwnerDevicePairingEndpointStore>(DispatchProxy.Create<IOwnerDevicePairingEndpointStore, UnusedPreviewServices>())
            .AddSingleton<IShellCatalog>(layoutCatalog)
            .AddSingleton<ActivateDesktopLayout>(id => layoutAttempt?.Task ??
                Task.FromResult(layoutCatalog.TryGet(id, out var shell) && settings.SelectShell(shell)))
            .AddSingleton<ISystemStyleRegistry>(new SystemStyleRegistry())
            .AddSingleton<RelaxKonOS.Client.Services.Modules.IServerModuleCatalog>(new EmptyModuleCatalog())
            .AddSingleton<IRemoteDockerClient>(DispatchProxy.Create<IRemoteDockerClient, UnusedPreviewServices>()).BuildServiceProvider();
        typeof(RelaxKonOS.Client.App).GetProperty(nameof(RelaxKonOS.Client.App.Services))!.SetValue(null, services);
        var memory = new UsageMemoryStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "usage.json"));
        ExternalAppContextFactory CreateFactory(RelaxKonOS.Settings.Contracts.ISettingsWindow workspace, IComponentCenterWorkspace? centerWorkspace,
            IServerCenterPackageWorkspace? serverCenterHost = null) =>
            new(null!, null!, localization, settings, null!, session,
            null!, windows, null!, new RelaxKonOS.Client.Apps.Explorer.ExplorerClient(http, session, memory),
            new RelaxKonOS.Client.Services.ServerCenter.SshDesktopSession(null!, settings), null!, null!, null!,
            null!, null!, memory, null!, null!, null!, null!,
            settingsWindow: workspace,
            componentCenterWorkspace: centerWorkspace ?? new RelaxKonOS.Client.Apps.ComponentCenter.ComponentCenterHostWorkspace(services),
            explorerWorkspace: new RelaxKonOS.Client.Apps.Explorer.ExplorerPackageHostWorkspace(services),
            serverCenterWorkspace: serverCenterHost ?? new ServerCenterHostWorkspace(services, windows));
        var factory = CreateFactory(new RelaxKonOS.Client.Apps.Settings.SettingsWindow(services), null);
        var settingsManifest = new RelaxKonOS.App.Settings.SettingsPackageApp().Manifest;
        using var packageLifetime = new CancellationTokenSource();
        var official = RelaxKonOS.Client.Services.Developer.PackageOrigin.OfficialDistribution;
        var local = RelaxKonOS.Client.Services.Developer.PackageOrigin.LocalPackage;
        var serverCenterManifest = new ApplicationManifest(new AppId("relaxkonos.server-center"),
            "Server Center", "1.0.0", "open", "Server Center fixture", []);
        using var serverCenterLifetime = new CancellationTokenSource();
        var serverCenter = ((IServerCenterPackageContext)factory.CreateForInstalledPackage(
            serverCenterManifest, official, serverCenterLifetime.Token, null, null)).ServerCenterWorkspace;
        Check(serverCenter is not null
            && ((IServerCenterPackageContext)factory.CreateForInstalledPackage(serverCenterManifest, local, default, null, null)).ServerCenterWorkspace is null
            && ((IServerCenterPackageContext)factory.CreateForInstalledPackage(settingsManifest, official, default, null, null)).ServerCenterWorkspace is null
            && ((IServerCenterPackageContext)factory.Create(serverCenterManifest)).ServerCenterWorkspace is null,
            "Only the official Server Center package receives its workspace.");
        serverCenterLifetime.Cancel();
        try
        {
            serverCenter!.Open(_ => throw new Exception("A retired Server Center package opened a window."),
                (_, _, _) => throw new Exception("A retired Server Center package opened a rollback dialog."),
                (_, _, _, _) => throw new Exception("A retired Server Center package opened a management dialog."),
                (_, _, _) => throw new Exception("A retired Server Center package opened a host address dialog."));
            throw new Exception("A retired Server Center package retained its workspace.");
        }
        catch (OperationCanceledException) { }
        var explorerManifest = new ApplicationManifest(new AppId("relaxkonos.explorer"),
            "Explorer", "1.0.0", "open", "Explorer fixture", []);
        using var explorerLifetime = new CancellationTokenSource();
        var explorer = ((IExplorerPackageContext)factory.CreateForInstalledPackage(
            explorerManifest, official, explorerLifetime.Token, null, null)).ExplorerWorkspace;
        Check(explorer is not null
            && ((IExplorerPackageContext)factory.CreateForInstalledPackage(explorerManifest, local, default, null, null)).ExplorerWorkspace is null
            && ((IExplorerPackageContext)factory.CreateForInstalledPackage(settingsManifest, official, default, null, null)).ExplorerWorkspace is null
            && ((IExplorerPackageContext)factory.Create(explorerManifest)).ExplorerWorkspace is null,
            "Only the official Explorer package receives its workspace.");
        explorerLifetime.Cancel();
        try
        {
            explorer!.Localize("explorer.login_required");
            throw new Exception("A retired Explorer package retained its workspace.");
        }
        catch (OperationCanceledException) { }
        var settingsUri = new Uri("relaxkonos://settings/home");
        Check(OfficialDesktopPackages.OwnsShellRoute(settingsManifest.Id.Value, official, settingsUri)
            && !OfficialDesktopPackages.OwnsShellRoute(settingsManifest.Id.Value, local, settingsUri)
            && !OfficialDesktopPackages.OwnsShellRoute("relaxkonos.other", official, settingsUri)
            && !OfficialDesktopPackages.OwnsShellRoute(settingsManifest.Id.Value, official, new Uri("relaxkonos://applications/home")),
            "The official Settings package's Shell route ownership was not scoped to its ID, origin and host.");
        var capability = ((RelaxKonOS.Settings.Contracts.ISettingsPackageContext)
            factory.CreateForInstalledPackage(settingsManifest, official, packageLifetime.Token, null, null)).SettingsWindow;
        Check(capability is not null, "Official Settings did not receive the workspace capability.");
        Check(((RelaxKonOS.Settings.Contracts.ISettingsPackageContext)factory.Create(settingsManifest)).SettingsWindow is null
            && ((RelaxKonOS.Settings.Contracts.ISettingsPackageContext)factory.CreateForInstalledPackage(settingsManifest, local, default, null, null)).SettingsWindow is null
            && ((RelaxKonOS.Settings.Contracts.ISettingsPackageContext)factory.CreateForInstalledPackage(
                settingsManifest with { Id = new AppId("relaxkonos.other") }, official, default, null, null)).SettingsWindow is null,
            "A workspace capability was exposed outside official Settings package activation.");
        packageLifetime.Cancel();
        try
        {
            capability!.Navigate("home");
            throw new Exception("A retired Settings package retained workspace access.");
        }
        catch (OperationCanceledException) { }

        var centerManifest = new ApplicationManifest(new AppId("relaxkonos.component-center"),
            "Component Center", "1.0.0", "open", "Component Center fixture", [],
            InstancePolicy: ApplicationInstancePolicy.SingleWindow);
        var centerUri = new Uri("relaxkonos://components/server-modules?hostId=fixture");
        using var centerLifetime = new CancellationTokenSource();
        var center = ((IComponentCenterPackageContext)factory.CreateForInstalledPackage(
            centerManifest, official, centerLifetime.Token, null, null)).ComponentCenterWorkspace;
        Check(center?.CanNavigate(centerUri) == true
            && ((IComponentCenterPackageContext)factory.CreateForInstalledPackage(centerManifest, local, default, null, null)).ComponentCenterWorkspace is null
            && ((IComponentCenterPackageContext)factory.CreateForInstalledPackage(settingsManifest, official, default, null, null)).ComponentCenterWorkspace is null,
            "Only the official Component Center package receives its workspace capability.");
        Check(OfficialDesktopPackages.OwnsShellRoute(centerManifest.Id.Value, official, centerUri)
            && !OfficialDesktopPackages.OwnsShellRoute(centerManifest.Id.Value, local, centerUri)
            && !OfficialDesktopPackages.OwnsShellRoute(centerManifest.Id.Value, official, new Uri(centerUri + "&action=install")),
            "The Component Center package route must pass the existing host parser.");
        centerLifetime.Cancel();
        Check(center?.CanNavigate(centerUri) == false, "A retired Component Center package remained eligible for navigation.");

        var apps = new ApplicationManager(windows, services);
        var developer = new DeveloperModeService();
        using var diagnostics = new NetworkDiagnosticsService(developer, () => session);
        using var inspector = new NetworkInspectorWindowService(windows, diagnostics, localization);
        var registry = new DefaultAppRegistry();
        var preferenceService = new SettingsWindowPreferences();
        using var editor = new WorkspacePreferencesEditor(preferenceService, session, registry);
        using var model = new SettingsViewModel(settings, preferenceService, session, new RelaxKonOS.App.Settings.SettingsNavigationState(),
            new SettingsPackagePresentation(), editor, apps,
            DispatchProxy.Create<IRelaxKonOsClient, UnusedPreviewServices>(),
            DispatchProxy.Create<ITaskManagerClient, UnusedPreviewServices>(), registry, developer, null,
            DispatchProxy.Create<IBrowserData, UnusedPreviewServices>(), inspector, localization);
        var view = new SettingsWorkspaceView { DataContext = model };
        var window = new Window { Width = 640, Height = 480, Content = view };
        try
        {
            settings.Language = "zh-CN";
            model.InitializeAsync().GetAwaiter().GetResult(); // Offline: no real host calls.
            window.Show(); Pump();
            var menu = view.FindControl<Button>("NavigationMenuButton")!;
            var drawer = view.FindControl<Grid>("NavigationDrawer")!;
            var scroll = view.FindControl<ScrollViewer>("SettingsPageScroll")!;
            var originalBackEnabled = view.Header.BackButton.IsEffectivelyEnabled;
            var originalPage = model.SelectedPage;
            Click(window, menu);
            Check(view.Header.BackButton.IsEffectivelyEnabled, "Title-bar Back cannot dismiss the first-page drawer.");
            Click(window, view.Header.BackButton); Pump();
            Check(!drawer.IsVisible && model.SelectedPage == originalPage && menu.IsFocused &&
                view.Header.BackButton.IsEffectivelyEnabled == originalBackEnabled,
                "Closing the first-page drawer must restore menu focus and Back availability.");
            Click(window, menu); Check(drawer.IsVisible, "Compact menu did not open.");
            Check(ReferenceEquals(window.FocusManager?.GetFocusedElement(), view.FindControl<Button>("CloseNavigationButton")), "Drawer did not take focus.");
            var drawerList = view.FindControl<ListBox>("DrawerNavigationList")!;
            var beforeBrowse = model.SelectedPage;
            drawerList.SelectedItem = model.NavigationPages.First(page => page != model.SelectedCategory);
            Pump();
            Check(model.SelectedPage == beforeBrowse, "Browsing drawer categories navigated before activation.");
            drawerList.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter,
                KeyModifiers = KeyModifiers.Control }); Pump();
            Check(drawer.IsVisible && model.SelectedPage == beforeBrowse, "Ctrl+Enter activated a drawer category.");
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Pump();
            Check(!drawer.IsVisible && ReferenceEquals(window.FocusManager?.GetFocusedElement(), menu), "Escape did not close drawer and restore focus.");
            Click(window, menu);
            Check(drawerList.SelectedItem == model.SelectedCategory, "Reopened drawer retained a cancelled selection.");
            view.FindControl<ListBox>("DrawerNavigationList")!.ScrollIntoView(model.NavigationPages.Single(page => page.Route == "time-language")); Pump();
            var timeButton = drawer.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Tag, "time-language"));
            Click(window, timeButton);
            Check(!drawer.IsVisible && model.SelectedPage?.Route == "time-language", "Drawer selection did not navigate and close.");
            scroll.Offset = new Vector(0, 120); Pump(); var rememberedOffset = scroll.Offset.Y;
            model.OpenPageCommand.Execute("about"); Pump();
            var aboutView = view.GetVisualDescendants().OfType<AboutPageView>().Single();
            Check(aboutView.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                    label.Text == localization.Get("settings.about_page.links", "")),
                "The detached About page must render the current language.");
            settings.Language = "ja-JP"; Pump();
            Check(aboutView.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                    label.Text == localization.Get("settings.about_page.links", "")),
                "An open About page must refresh its markup-based labels after a language change.");
            settings.Language = "zh-CN"; Pump();
            model.BackCommand.Execute(null); Pump();
            Check(Math.Abs(scroll.Offset.Y - rememberedOffset) < 1, "Returning to a page lost its scroll offset.");
            var historyForward = view.Header.FindControl<Button>("HeaderForwardButton")!;
            Check(historyForward.IsEffectivelyEnabled, "Returning to a page did not enable Forward.");
            Click(window, menu);
            Check(!historyForward.IsEffectivelyEnabled, "Title-bar Forward should pause while the drawer is open.");
            Click(window, view.Header.BackButton); Pump();
            Check(!drawer.IsVisible && model.SelectedPage?.Route == "time-language" && menu.IsFocused &&
                historyForward.IsEffectivelyEnabled && Math.Abs(scroll.Offset.Y - rememberedOffset) < 1,
                "Title-bar Back consumed a visit while closing the navigation drawer.");
            Click(window, menu);
            window.KeyPress(Key.BrowserBack, RawInputModifiers.None, PhysicalKey.BrowserBack, null);
            window.KeyRelease(Key.BrowserBack, RawInputModifiers.None, PhysicalKey.BrowserBack, null);
            Pump();
            Check(!drawer.IsVisible && model.SelectedPage?.Route == "time-language" && historyForward.IsEffectivelyEnabled,
                "Back from the navigation drawer must close it without moving in history.");
            Click(window, historyForward); Pump();
            Check(model.SelectedPage?.Route == "about" && !historyForward.IsEffectivelyEnabled,
                "Forward did not reopen the last page or stop at the end.");
            void HistoryButton(MouseButton button)
            {
                var point = scroll.TranslatePoint(new Point(18, 18), window)!.Value;
                window.MouseDown(point, button);
                window.MouseUp(point, button);
                Pump();
            }
            HistoryButton(MouseButton.XButton1);
            Check(model.SelectedPage?.Route == "time-language" && Math.Abs(scroll.Offset.Y - rememberedOffset) < 1,
                "Mouse Back lost the Settings route or reading position.");
            HistoryButton(MouseButton.XButton2);
            Check(model.SelectedPage?.Route == "about", "Mouse Forward lost the last Settings page.");
            view.Header.BackButton.Focus();
            window.KeyPress(Key.Left, RawInputModifiers.Alt, PhysicalKey.ArrowLeft, null);
            window.KeyRelease(Key.Left, RawInputModifiers.Alt, PhysicalKey.ArrowLeft, null);
            Pump();
            Check(model.SelectedPage?.Route == "time-language", "Alt+Left did not go back from the title bar.");
            window.KeyPress(Key.Right, RawInputModifiers.Alt, PhysicalKey.ArrowRight, null);
            window.KeyRelease(Key.Right, RawInputModifiers.Alt, PhysicalKey.ArrowRight, null);
            Pump();
            Check(model.SelectedPage?.Route == "about", "Alt+Right did not reopen the next page.");
            model.BackCommand.Execute(null); Pump();
            model.SearchQuery = "region"; Pump();
            var region = model.SearchResults.Single(entry => entry.SettingId == "workspace.region");
            var ranking = new RelaxKonOS.App.Settings.SettingsNavigationState();
            ranking.ReplaceSearchEntries([
                region with { SettingId = "alias", Title = "Other", Category = "A", SearchText = "time zone" },
                region with { SettingId = "prefix", Title = "Time zone format", Category = "B" },
                region with { SettingId = "exact", Title = "Time zone", Category = "System › Clock" },
            ]);
            Check(ranking.Search("TIME　 zone").Select(item => item.SettingId).SequenceEqual(["exact", "prefix", "alias"]),
                "An exact setting must precede a prefix and a keyword in earlier categories.");
            Check(ranking.Search("ＴＩＭＥ　ＺＯＮＥ").Select(item => item.SettingId).SequenceEqual(["exact", "prefix", "alias"]),
                "Full-width search must preserve title and keyword ranking.");
            Check(ranking.Search("System zone").Single().SettingId == "exact",
                "A visible parent category can narrow the setting title.");
            var targetQuery = $"{region.Category}　{region.SettingId}";
            model.SearchQuery = targetQuery;
            view.SearchBar.FocusSearch(); Pump();
            Check(model.SearchResults.First().SettingId == region.SettingId, "Category and setting ID missed the target.");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); Pump();
            Check(!model.HasSearch && model.SearchLocationStatus.Length > 0 && scroll.Offset.Y > rememberedOffset,
                "Enter did not reveal the setting matched across category and ID.");
            model.BackCommand.Execute(null); Pump();
            Check(model.SearchQuery == targetQuery, "Back lost the original multi-term query.");
            window.KeyPress(Key.BrowserForward, RawInputModifiers.None, PhysicalKey.BrowserForward, null);
            window.KeyRelease(Key.BrowserForward, RawInputModifiers.None, PhysicalKey.BrowserForward, null);
            Pump();
            Check(!model.HasSearch && !model.ForwardCommand.CanExecute(null), "Forward from a search failed.");
            Check(model.SearchLocationStatus.Contains(region.Title) && scroll.Offset.Y > rememberedOffset,
                "Forward reopened the page without revealing the original setting.");
            model.BackCommand.Execute(null); Pump();
            Check(model.SearchQuery == targetQuery, "Repeated navigation lost the original search query.");
            settings.Language = "ja-JP"; Pump();
            model.ForwardCommand.Execute(null); Pump();
            var translatedRegion = localization.Get("settings.region_format", "");
            Check(translatedRegion.Length > 0 && translatedRegion != region.Title &&
                model.SearchLocationStatus.Contains(translatedRegion) && scroll.Offset.Y > rememberedOffset,
                "Forward must resolve the setting in the current language, not reuse an old title.");
            model.BackCommand.Execute(null); Pump();
            settings.Language = "zh-CN"; Pump();
            Check(model.SearchQuery == targetQuery, "Changing language overwrote the history query.");
            model.SearchQuery = "region"; Pump();
            var searchResults = view.GetVisualDescendants().OfType<SettingsSearchResultsView>().Single();
            var resultList = searchResults.GetVisualDescendants().OfType<ListBox>().Single();
            var queryField = view.SearchBar.SearchBox;
            view.SearchBar.FocusSearch(); Pump();
            var previousPage = model.SelectedPage;
            const string unmatched = "no-such-setting-7842";
            window.KeyTextInput(unmatched); Pump();
            Check(searchResults.HasNoResults && resultList.ItemCount == 0, "An unmatched settings query hides old results.");
            window.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null); Pump();
            Check(queryField.IsFocused && string.IsNullOrEmpty(queryField.SelectedText),
                "Ctrl+Enter leaves the unmatched query selection alone.");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump();
            Check(queryField.IsFocused && queryField.SelectedText == unmatched && model.SelectedPage == previousPage,
                "Enter selects the unmatched settings query without navigating.");
            window.KeyTextInput("region"); Pump();
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); Pump();
            Check(queryField.IsFocused && model.SelectedPage == previousPage && model.SearchQuery == "region" && resultList.ItemCount > 0,
                "Typing replaces the unmatched query and restores current results.");
            view.SearchBar.FocusSearch(); Pump();
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null); Pump();
            Check(resultList.SelectedIndex == 0 && resultList.IsKeyboardFocusWithin, "Down did not enter search results.");
            window.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null); Pump();
            Check(model.SearchQuery == "region" && resultList.IsKeyboardFocusWithin, "Ctrl+Enter opened a search result.");
            window.KeyPress(Key.F, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.F, null); Pump();
            Check(resultList.IsKeyboardFocusWithin, "Ctrl+Shift+F stole focus from the result.");
            window.KeyPress(Key.F, RawInputModifiers.Meta, PhysicalKey.F, null); Pump();
            Check(view.SearchBar.SearchBox.IsFocused && view.SearchBar.SearchBox.SelectedText == "region",
                "Command+F did not select the current search.");
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null); Pump();
            window.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null); Pump();
            Check(view.SearchBar.SearchBox.IsFocused && model.SearchQuery == "region", "Up from the first row lost the search.");
            window.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null); Pump();
            Check(resultList.SelectedIndex == resultList.Items.Count - 1 && resultList.IsKeyboardFocusWithin,
                "Up from the search box did not reach the last match.");
            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null); Pump();
            Check(view.SearchBar.SearchBox.IsFocused && view.SearchBar.SearchBox.SelectedText == "region",
                "Down from the last match should select the query for editing.");
            window.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null); Pump();
            Check(resultList.IsKeyboardFocusWithin, "Returning to the last match failed.");
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Pump();
            Check(!model.HasSearch && view.SearchBar.SearchBox.IsFocused, "Escape did not restore search focus.");
            foreach (var character in "region")
            {
                view.SearchBar.SearchBox.RaiseEvent(new TextInputEventArgs
                    { RoutedEvent = InputElement.TextInputEvent, Text = character.ToString() });
                Pump();
            }
            Check(model.SearchQuery == "region", $"Typing replaced part of the query: {model.SearchQuery}");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null); Pump();
            Check(!model.HasSearch, "Enter in the search box did not open the first result.");
            model.BackCommand.Execute(null); Pump();
            Check(model.SearchQuery == "region", "Back did not restore a keyboard search.");
            var regionRow = resultList.GetVisualDescendants().OfType<ListBoxItem>()
                .First(row => row.DataContext is RelaxKonOS.Settings.Contracts.SettingsSearchEntry item && item.SettingId == region.SettingId);
            Click(window, regionRow);
            Check(!model.HasSearch && model.SearchLocationStatus.Length > 0, "Single click did not reveal the selected result.");
            model.BackCommand.Execute(null); Pump();
            Check(resultList.SelectedItem is RelaxKonOS.Settings.Contracts.SettingsSearchEntry restoredMatch &&
                restoredMatch.SettingId == region.SettingId && resultList.IsKeyboardFocusWithin,
                "Back must focus the clicked setting in the restored results.");
            resultList.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Pump();
            Check(model.SearchLocationStatus.Length > 0 && scroll.Offset.Y > rememberedOffset,
                "Root settings search did not reveal the lower setting.");
            model.BackCommand.Execute(null); Pump();
            Check(model.SearchQuery == "region" && resultList.IsKeyboardFocusWithin &&
                resultList.ContainerFromIndex(resultList.SelectedIndex)?.IsKeyboardFocusWithin == true,
                "Same-page search Back lost the query or keyboard result focus.");
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Pump();
            Check(model.SearchQuery.Length == 0 && Math.Abs(scroll.Offset.Y - rememberedOffset) < 1,
                $"Escape did not restore pre-search page position: query={model.SearchQuery}, offset={scroll.Offset.Y}, expected={rememberedOffset}.");
            window.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null); Pump();
            Check(ReferenceEquals(window.FocusManager?.GetFocusedElement(), view.SearchBar.SearchBox), "Ctrl+F did not focus top search.");

            model.SearchQuery = "a"; Pump();
            var lastPage = model.SearchResults.Last(item => item.SettingId.StartsWith("page.", StringComparison.Ordinal));
            var lastPageIndex = resultList.Items.IndexOf(lastPage);
            Check(lastPageIndex > 0 && resultList.ContainerFromIndex(lastPageIndex) is null,
                "The history test requires a virtualized page result.");
            resultList.SelectedItem = lastPage;
            resultList.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Pump();
            Check(!model.HasSearch && model.SelectedPage?.Route == lastPage.Route, "Could not open the distant result.");
            for (var visit = 0; visit < 2; visit++)
            {
                if (visit > 0) { model.ForwardCommand.Execute(null); Pump(); }
                model.BackCommand.Execute(null); Pump();
                Check(resultList.SelectedIndex == lastPageIndex &&
                    resultList.ContainerFromIndex(lastPageIndex) is { IsKeyboardFocusWithin: true } row &&
                    row.TranslatePoint(default, resultList) is { } position &&
                    position.Y >= 0 && position.Y < resultList.Bounds.Height,
                    "History must scroll the distant result into view and focus it on each return.");
            }
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Pump();

            auth.State = AuthSessionState.Authenticated;
            model.OpenPageCommand.Execute("personalization/colors"); Pump();
            var colors = model.Pages.OfType<PersonalizationPageViewModel>().Single().Editor;
            var source = new PreferencesEditSource("relaxkonos.settings", "personalization/colors");
            colors.Theme = colors.Theme == RelaxKonOS.Protocol.Desktop.ThemeKind.Dark
                ? RelaxKonOS.Protocol.Desktop.ThemeKind.Light : RelaxKonOS.Protocol.Desktop.ThemeKind.Dark;
            Check(editor.Source == source && !model.HasLocalSaveFeedback && model.SaveStatus.Length == 0, "Saving should be silent.");
            preferenceService.Pending.TrySetException(new IOException("Controlled test failure"));
            PumpUntil(() => editor.State == PreferencesSaveState.Failed);
            Check(model.HasFailureToast && model.FailureToast.Length > 0, "Failed saves should show a transient toast.");
            model.OpenPageCommand.Execute("about"); Pump();
            Check(model.HasOtherSaveFeedback && model.CanOpenSaveSource && model.CanRetry && model.SaveSourceRoute == source.PageRoute,
                "Navigating away concealed a failed save or its source.");
            model.OpenPageCommand.Execute(model.SaveSourceRoute); Pump();
            Check(model.HasLocalSaveFeedback && !model.HasOtherSaveFeedback, "Returning to the source did not restore local failure feedback.");
            preferenceService.Pending = new();
            model.RetrySaveCommand.Execute(null);
            preferenceService.Pending.TrySetResult(settings.ToPreferences() with { Revision = 25, PersistedRevision = null });
            PumpUntil(() => editor.State == PreferencesSaveState.Accepted);
            Check(!model.HasFailureToast, "Retry should clear the previous failure toast.");
            Check(!model.HasLocalSaveFeedback && editor.Source == source, "Accepted writes should remain silent and retain their source.");
            preferenceService.Value = preferenceService.Value with { PersistedRevision = 25 };
            PumpUntil(() => editor.State == PreferencesSaveState.Saved);
            Check(!model.HasLocalSaveFeedback, "Successful saves should remain silent.");
            model.OpenPageCommand.Execute("home"); Pump();
            Check(!model.HasOtherSaveFeedback, "A completed unrelated save clutters the home page.");
            auth.SwitchWorkspace(); Pump();
            Check(editor.Source is null && editor.State == PreferencesSaveState.Idle,
                "Switching authenticated workspaces retained completed save feedback.");
            preferenceService.Pending = new();
            editor.Schedule(settings.ToPreferences(), null);
            Check(editor.Source is null && !model.HasOtherSaveFeedback && !model.CanOpenSaveSource,
                "An unlabelled edit inherited a stale Settings page source.");
            auth.Logout(); Pump();
            Check(editor.Source is null && editor.State == PreferencesSaveState.Idle && !model.BackCommand.CanExecute(null) && !model.ForwardCommand.CanExecute(null),
                "Logout retained source feedback or old navigation history.");

            var output = Path.Combine(AppContext.BaseDirectory, "preview-qa", "settings");
            Directory.CreateDirectory(output);
            foreach (var language in new[] { "zh-CN", "en-US", "ja-JP" })
            {
                settings.Language = language; Pump();
                foreach (var size in new[] { new PixelSize(640, 480), new PixelSize(1024, 768), new PixelSize(1440, 900) })
                {
                    window.Width = size.Width; window.Height = size.Height; model.OpenPageCommand.Execute("home"); Pump();
                    Check(view.FindControl<Grid>("CompactNavigation")!.IsVisible == (size.Width < 760), "Responsive navigation chose the wrong mode.");
                    Capture(window, size, Path.Combine(output, $"window-home-{language}-{size.Width}x{size.Height}.png"));
                    if (size.Width != 640) continue;
                    model.OpenPageCommand.Execute("system"); Pump();
                    var homePin = view.FindControl<Avalonia.Controls.Primitives.ToggleButton>("PinCurrentPageButton")!;
                    Check(Equals(homePin.Content, model.Labels("settings.home.pin")), $"{language} missing pin action.");
                    Click(window, homePin);
                    Check(model.IsCurrentPagePinned && Equals(homePin.Content, model.Labels("settings.home.unpin")),
                        $"{language} pinned page did not offer unpin ({homePin.Content}).");
                    model.OpenPageCommand.Execute("home"); Pump();
                    var home = view.GetVisualDescendants().OfType<SettingsHomePageView>().Single();
                    var links = home.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("settings-link")).ToArray();
                    var systemLink = links.Single(b => Equals(b.Tag, "system"));
                    double Top(Control control) => control.TranslatePoint(default, home)!.Value.Y;
                    double Heading(string key) => Top(home.GetVisualDescendants().OfType<TextBlock>().Single(b => b.Text == model.Labels(key)));
                    Check(Heading("settings.home.pinned") < Top(systemLink) && Top(systemLink) < Heading("settings.home.quick_links")
                        && Heading("settings.home.quick_links") < Top(links.First(b => b != systemLink)),
                        $"{language} home headings must precede their own links.");
                    Capture(window, size, Path.Combine(output, $"home-pinned-{language}.png"));
                    Click(window, systemLink);
                    Check(homePin.IsChecked == true, "The pinned shortcut did not reopen its page.");
                    Click(window, homePin);
                    Check(!model.IsCurrentPagePinned && Equals(homePin.Content, model.Labels("settings.home.pin")),
                        $"{language} unpin did not restore the pin action.");
                    model.OpenPageCommand.Execute("home"); Pump();
                    Button SystemPin() => view.GetVisualDescendants().OfType<Button>()
                        .Single(b => b.Classes.Contains("home-pin") && Equals(b.Tag, "system"));
                    foreach (var action in new[] { "pin", "unpin" })
                    {
                        var button = SystemPin();
                        var label = model.Labels("settings.home." + action);
                        var name = Avalonia.Automation.AutomationProperties.GetName(button);
                        Check(name?.StartsWith(label + " · ") == true && name.Length > label.Length + 3,
                            $"{language} expected {label} with a page name, got {name}.");
                        button.BringIntoView(); Pump();
                        Click(window, button);
                        Check(SystemPin().IsFocused && view.GetVisualDescendants().OfType<SettingsHomePageView>().Any(),
                            $"{language} {action} lost the shortcut focus or left Home.");
                    }
                    Check(Equals(ToolTip.GetTip(SystemPin()), model.Labels("settings.home.pin")),
                        "Home did not restore the shortcut to common settings.");

                    var preferences = services.GetRequiredService<DesktopDevicePreferences>();
                    foreach (var shortcut in new[] { "apps", "developer", "accessibility" })
                        preferences.SetPagePinned(shortcut, true);
                    Pump();
                    Button[] HomeButtons(string style) => view.GetVisualDescendants().OfType<Button>()
                        .Where(b => b.IsEffectivelyVisible && b.Classes.Contains(style)).ToArray();
                    var middle = HomeButtons("home-pin").Single(b => Equals(b.Tag, "developer"));
                    middle.Focus(NavigationMethod.Directional); middle.BringIntoView(); Pump();
                    foreach (var nextRoute in new[] { "accessibility", "apps", null })
                    {
                        window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
                        window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
                        Pump();
                        var nextButton = nextRoute is null ? HomeButtons("settings-link").First()
                            : HomeButtons("home-pin").Single(b => Equals(b.Tag, nextRoute));
                        var focusTop = nextButton.TranslatePoint(default, scroll)!.Value.Y;
                        Check(nextButton.IsFocused && focusTop >= -1 && focusTop + nextButton.Bounds.Height <= scroll.Bounds.Height + 1,
                            $"{language} expected a visible focus on {nextButton.Tag} after unpinning, at {focusTop}.");
                    }
                    Check(preferences.Value.PinnedSettings.Length == 0, "Keyboard unpin left stale shortcuts.");
                }
            }
            foreach (var width in new[] { 320, 640, 1024, 1440, 1920 })
            {
                window.Width = width; window.Height = 900;
                foreach (var route in new[] { "system", "time-language", "personalization", "apps", "about" })
                {
                    model.OpenPageCommand.Execute(route); Pump();
                    var heading = view.FindControl<TextBlock>("PageHeading")!;
                    var content = view.FindControl<ContentControl>("PageContent")!;
                    var page = content.GetVisualDescendants().OfType<UserControl>().First();
                    var body = page.GetVisualDescendants().OfType<StackPanel>().First();
                    var headingLeft = heading.TranslatePoint(default, view)!.Value.X;
                    var bodyLeft = body.TranslatePoint(default, view)!.Value.X;
                    Check(Math.Abs(headingLeft - bodyLeft) < 1, $"{route} heading and content diverge at width {width}.");
                    Check(scroll.Extent.Width <= scroll.Viewport.Width + 1, $"{route} requires horizontal scrolling at width {width}.");
                    var pin = view.FindControl<Avalonia.Controls.Primitives.ToggleButton>("PinCurrentPageButton")!;
                    if (pin.IsVisible)
                    {
                        if (width == 320)
                            Check(pin.TranslatePoint(default, view)!.Value.Y >= heading.TranslatePoint(new Point(0, heading.Bounds.Height), view)!.Value.Y - 1,
                                $"Pin crowds the heading at {width} on {route}.");
                        var pinRight = pin.TranslatePoint(new Point(pin.Bounds.Width, 0), scroll)!.Value.X;
                        Check(scroll.Bounds.Width - pinRight >= 24, "Pin action crowds the scrollbar.");
                    }
                }
            }
            settings.Language = "zh-CN"; window.Width = 1024; window.Height = 768;
            foreach (var mode in new[] { RelaxKonOS.Protocol.Desktop.ThemeKind.Light, RelaxKonOS.Protocol.Desktop.ThemeKind.Dark })
            {
                settings.Appearance = settings.Appearance with { Mode = mode };
                model.OpenPageCommand.Execute("personalization/colors"); Pump();
                Capture(window, new PixelSize(1024, 768), Path.Combine(output, $"window-colors-{mode}.png"));
                model.OpenPageCommand.Execute("personalization"); Pump();
                Capture(window, new PixelSize(1024, 768), Path.Combine(output, $"window-personalization-{mode}.png"));
            }
            foreach (var language in new[] { "zh-CN", "en-US", "ja-JP" })
            {
                settings.Language = language; window.Width = 640; window.Height = 480;
                model.OpenPageCommand.Execute("personalization"); Pump();
                Check(scroll.Extent.Width <= scroll.Viewport.Width + 1, "Personalization requires horizontal scrolling.");
                Check(!localization.Get("settings.network.remote_title", "missing").Equals("missing"), "Missing remote network translation.");
                Capture(window, new PixelSize(640, 480), Path.Combine(output, $"window-personalization-{language}-640x480.png"));
            }
            settings.Language = "zh-CN";
            window.Width = 320; window.Height = 240;
            model.OpenPageCommand.Execute("time-language"); Pump();
            var timeTarget = SettingsSearchTarget.Find(view, "workspace.timeFormat")!;
            using (SettingsSearchTarget.HighlightAndFocus(timeTarget)) { Pump(); }
            var point = timeTarget.TranslatePoint(default, view)!.Value;
            Check(point.Y < view.Bounds.Height && point.Y + timeTarget.Bounds.Height > 0 && scroll.Viewport.Height > 0,
                "Magnified root frame prevents access to page controls.");
            Capture(window, new PixelSize(320, 240), Path.Combine(output, "window-time-language-small-viewport.png"));
            Click(window, menu);
            Capture(window, new PixelSize(320, 240), Path.Combine(output, "window-navigation-drawer.png"));
            Check(drawer.IsVisible && drawerList.Bounds.Height >= 56, "Short drawer cannot display a category.");
            Click(window, view.FindControl<Button>("CloseNavigationButton")!);
            Check(!drawer.IsVisible && menu.IsFocused, "Short drawer cannot return to its menu.");
            Click(window, menu);
            drawerList.ScrollIntoView(model.NavigationPages.Single(page => page.Route == "personalization")); Pump();
            Click(window, drawerList.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Tag, "personalization")));
            Check(!drawer.IsVisible && model.SelectedPage?.Route == "personalization", "Short drawer cannot activate a category.");
            model.OpenPageCommand.Execute("time-language"); Pump();
            window.Width = 640; window.Height = 480; Pump();
            Click(window, menu); Check(drawer.IsVisible, "Drawer cannot reopen after repeated navigation.");
            window.Width = 1024; Pump(); Check(!drawer.IsVisible, "Wide layout retained the compact drawer.");
            var sidebarList = view.FindControl<ListBox>("SidebarNavigationList")!;
            Check(sidebarList.IsKeyboardFocusWithin, "Resizing left keyboard focus inside a hidden drawer.");
            var category = model.NavigationPages.Single(page => page.Route == "personalization");
            model.SearchQuery = "region"; Pump();
            Check(sidebarList.SelectedItem != null && model.HasSearch, "The sidebar needs an active category during search.");
            sidebarList.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter,
                KeyModifiers = KeyModifiers.Shift }); Pump();
            Check(model.HasSearch && model.SearchQuery == "region", "Shift+Enter left search through the sidebar.");
            sidebarList.ScrollIntoView(category); Pump();
            var categoryRow = sidebarList.GetVisualDescendants().OfType<ListBoxItem>().Single(row => row.DataContext == category);
            Click(window, categoryRow);
            Check(!model.HasSearch && model.SelectedPage?.Route == "personalization", "Sidebar left search covering the new page.");
            model.OpenPageCommand.Execute("personalization/colors"); Pump();
            Click(window, categoryRow);
            Check(model.SelectedPage?.Route == "personalization", "Active sidebar category could not return from detail.");
            model.SearchQuery = category.LocalizedDisplayName; Pump();
            var pageEntry = model.SearchResults.Single(item => item.SettingId == "page.personalization");
            model.OpenSearchResultCommand.Execute(pageEntry); Pump();
            Check(view.FindControl<TextBlock>("PageHeading")!.IsFocused && scroll.Offset.Y == 0,
                "Page search did not focus the destination heading.");
            model.OpenPageCommand.Execute("personalization/colors"); Pump();
            var parentBreadcrumb = view.FindControl<Button>("ParentBreadcrumb")!;
            Check(parentBreadcrumb.IsVisible && Equals(parentBreadcrumb.Content, model.ParentTitle), "Large breadcrumb does not identify parent.");
            Click(window, parentBreadcrumb);
            Check(model.SelectedPage?.Route == "personalization", "Parent breadcrumb did not navigate.");
            model.OpenPageCommand.Execute("personalization/colors"); Pump();
            Click(window, view.Header.BackButton!);
            Check(model.SelectedPage?.Route == "personalization", "Top title-bar back arrow did not navigate.");
            foreach (var section in new[] { "colors", "style", "layout", "background" })
            {
                var route = "personalization/" + section;
                var row = view.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Tag, route));
                Check(!string.IsNullOrWhiteSpace(Avalonia.Automation.AutomationProperties.GetHelpText(row)),
                    $"No current value for {route}.");
                row.BringIntoView(); Pump();
                Click(window, row); Pump();
                Check(model.SelectedPage?.Route == route, $"Overview failed to open {route}.");
                Click(window, view.Header.BackButton!); Pump();
                Check(model.SelectedPage?.Route == "personalization", $"Back from {route} lost the overview.");
            }
            window.Content = null;
            var canvas = new Canvas();
            window.Content = canvas; window.Width = 1100; window.Height = 800;
            windows.Attach(canvas);
            windows.SetHostBounds(new RelaxKonOS.Core.Primitives.Rect(0, 0, 1100, 800));
            var managed = windows.Create(new RelaxKonOS.WindowManager.WindowCreateOptions(
                new RelaxKonOS.Core.Applications.AppId("relaxkonos.settings"), "Settings", view,
                new RelaxKonOS.Core.Primitives.Rect(0, 0, 1080, 780)));
            view.AttachWindowHeader(managed);
            model.OpenPageCommand.Execute("personalization/colors"); Pump();
            Check(ReferenceEquals(managed.View.HeaderLeading, view.Header)
                  && ReferenceEquals(managed.View.HeaderCenter, view.SearchBar) && managed.View.HeaderTrailing is null,
                "Settings blocks were not handed to the host's title-bar role slots.");
            Check(managed.View.HasTitleBarContent, "Role slots left the host title bar unfused.");
            var titleBar = managed.View.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_TitleBar");
            // The fused bar takes its height from the style rather than from a literal in the window
            // manager, so the assertion reads the same resource the host wrote.
            var fusedHeight = (double)managed.View.FindResource("WindowFusedTitleBarHeight")!;
            Check(Math.Abs(titleBar.Bounds.Height - fusedHeight) < 1 && view.Header.IsEffectivelyVisible && view.SearchBar.IsEffectivelyVisible,
                $"Embedded title bar has no usable single-layer layout ({titleBar.Bounds.Height}, expected {fusedHeight}).");
            Click(window, view.SearchBar.SearchBox);
            var oldBounds = managed.Info.Bounds;
            view.SearchBar.SearchBox.Text = "wallpaper"; Pump();
            Check(model.HasSearch && managed.Info.Bounds == oldBounds, "Title-bar search input moved the window or lost binding.");
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Pump();
            Check(!model.HasSearch, "Escape in embedded search did not restore content.");
            Capture(window, new PixelSize(1100, 800), Path.Combine(output, "window-embedded-header-breadcrumb.png"));
            model.OpenPageCommand.Execute("personalization/background"); Pump();
            var backgroundPage = view.GetVisualDescendants()
                .OfType<RelaxKonOS.App.Settings.Views.PersonalizationBackgroundView>().Single();
            var wallpaperList = backgroundPage.GetVisualDescendants().OfType<ListBox>().Single();
            Check(wallpaperList.Items.Count == settings.Wallpapers.Count
                && wallpaperList.SelectedIndex == settings.WallpaperIndex,
                "The background page lost the wallpaper choices or the current selection.");
            model.OpenPageCommand.Execute("personalization/layout"); Pump();
            var layoutPage = view.GetVisualDescendants()
                .OfType<RelaxKonOS.App.Settings.Views.PersonalizationLayoutView>().Single();
            var layoutPicker = layoutPage.GetVisualDescendants().OfType<ComboBox>().Single();
            Check(Equals(layoutPicker.SelectedValue, settings.SelectedShellId),
                "The layout page lost the selected shell ID.");
            var resetLayout = layoutPage.FindControl<Button>("ResetLayout")!;
            var retryLayout = layoutPage.FindControl<Button>("RetryLayout")!;
            var layoutPending = layoutPage.FindControl<TextBlock>("LayoutPending")!;
            var layoutFailure = layoutPage.FindControl<TextBlock>("LayoutFailure")!;
            var originalShell = settings.SelectedShellId;
            var originalStyle = settings.SystemStyleId;
            var alternate = layoutPicker.Items.OfType<RelaxKonOS.Settings.Contracts.PersonalizationOption>()
                .First(item => !item.HasUnavailableReason && item.Id != originalShell);
            Check(!resetLayout.IsEffectivelyEnabled, "Default layout offered a redundant reset.");
            layoutAttempt = new TaskCompletionSource<bool>();
            Check(layoutPicker.Focus(), "Layout selection must accept keyboard focus.");
            layoutPicker.SelectedItem = alternate;
            Pump();
            Check(layoutPending.IsEffectivelyVisible && !retryLayout.IsVisible && !layoutFailure.IsVisible &&
                !layoutPicker.IsEffectivelyEnabled && !resetLayout.IsEffectivelyEnabled &&
                settings.SelectedShellId == originalShell, "A pending activation changed the layout preference.");
            Check(view.SearchBar.SearchBox.Focus(), "Search must remain reachable during a layout switch.");
            layoutAttempt.SetResult(false);
            layoutAttempt = null;
            Pump();
            Check(view.SearchBar.SearchBox.IsFocused, "A rejected switch stole focus from search.");
            Check(layoutPicker.IsEffectivelyEnabled && Equals(layoutPicker.SelectedValue, originalShell) &&
                settings.SelectedShellId == originalShell, $"Rejected activation did not restore the layout picker: enabled={layoutPicker.IsEffectivelyEnabled}, choice={layoutPicker.SelectedValue}, expected={originalShell}, settings={settings.SelectedShellId}.");
            Check(!layoutPending.IsVisible && layoutFailure.IsEffectivelyVisible &&
                layoutFailure.Text!.Contains(alternate.SelectionDisplayName) && retryLayout.IsEffectivelyEnabled && retryLayout.IsEffectivelyVisible,
                "Rejected layout must identify the target and allow retry.");
            layoutAttempt = new TaskCompletionSource<bool>();
            Check(retryLayout.Focus(), "The layout retry must be reachable by keyboard.");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump();
            Check(layoutPending.IsVisible && !retryLayout.IsVisible && !retryLayout.Command!.CanExecute(null),
                "Pending retry must not allow another activation.");
            layoutAttempt.SetException(new InvalidOperationException("private fixture error"));
            layoutAttempt = null;
            Pump();
            Check(retryLayout.IsFocused, "A failed keyboard retry must restore focus to retry.");
            Check(layoutFailure.IsVisible && !layoutFailure.Text!.Contains("private fixture") && retryLayout.IsEffectivelyEnabled,
                "A failed activation must restore safe retry.");
            retryLayout.Command.Execute(null);
            Pump();
            Check(!layoutFailure.IsVisible && !retryLayout.IsVisible && settings.SelectedShellId == alternate.Id && resetLayout.IsEffectivelyEnabled && settings.SystemStyleId == originalStyle,
                "Layout switch failed or unexpectedly changed the style.");
            var resetEditor = model.Pages.OfType<PersonalizationPageViewModel>().Single().Editor;
            resetEditor.ConfirmResetAsync = _ => Task.FromResult(false);
            resetLayout.Command!.Execute(null);
            Pump();
            Check(settings.SelectedShellId == alternate.Id, "Cancelled layout reset changed the active shell.");
            resetEditor.ConfirmResetAsync = intent => Task.FromResult(intent.Group switch
            {
                PreferenceResetGroup.Layout => intent.Changes.Single().LabelKey == "settings.shell",
                PreferenceResetGroup.Style => intent.Changes.Single().LabelKey == "settings.system_style",
                _ => false
            });
            Check(resetLayout.Focus(), "Reset layout must accept keyboard focus.");
            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Pump();
            Check(layoutPicker.IsFocused && settings.SelectedShellId == originalShell && Equals(layoutPicker.SelectedValue, originalShell)
                && !resetLayout.IsEffectivelyEnabled, "Layout reset did not restore the original selection.");
            model.OpenPageCommand.Execute("personalization/style"); Pump();
            var stylePage = view.GetVisualDescendants()
                .OfType<RelaxKonOS.App.Settings.Views.PersonalizationStyleView>().Single();
            var stylePicker = stylePage.GetVisualDescendants().OfType<ComboBox>().Single();
            Check(Equals(stylePicker.SelectedValue, settings.SystemStyleId),
                "The system style page lost the selected style ID.");
            var recommended = stylePage.FindControl<Button>("UseRecommended")!;
            var resetStyle = stylePage.FindControl<Button>("ResetStyle")!;
            var otherStyle = stylePicker.Items.OfType<RelaxKonOS.Settings.Contracts.PersonalizationOption>()
                .First(item => !item.HasUnavailableReason && item.Id != originalStyle);
            Check(!recommended.IsVisible && !resetStyle.IsEffectivelyEnabled, "Default style offered redundant actions.");
            stylePicker.SelectedItem = otherStyle; Pump();
            Check(settings.SystemStyleId == otherStyle.Id && settings.SelectedShellId == originalShell
                && recommended.IsVisible && recommended.IsEffectivelyEnabled && resetStyle.IsEffectivelyEnabled,
                "Style switch changed the layout or failed to offer the recommendation.");
            recommended.BringIntoView(); Pump();
            Click(window, recommended); Pump();
            Check(Equals(stylePicker.SelectedValue, originalStyle) && !recommended.IsVisible,
                "Recommended style did not update the picker.");
            stylePicker.SelectedItem = otherStyle; Pump();
            resetStyle.BringIntoView(); Pump();
            Click(window, resetStyle); Pump();
            Check(settings.SystemStyleId == originalStyle && !resetStyle.IsEffectivelyEnabled,
                "Reset did not restore the default style.");
            model.OpenPageCommand.Execute("system"); Pump();
            var systemPage = view.GetVisualDescendants().OfType<RelaxKonOS.App.Settings.Views.SystemPageView>().Single();
            var destinations = systemPage.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("destination")).ToArray();
            Check(destinations.Length == 4 && destinations.Select(b => Avalonia.Automation.AutomationProperties.GetName(b))
                .Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().Count() == 4, "System destinations need distinct names.");
            var daily = systemPage.FindControl<Button>("DailySettings")!;
            daily.BringIntoView(); Pump();
            Click(window, daily); Pump();
            Check(model.SelectedPage?.Route == "system/preferences", "Daily preferences row did not navigate.");
            Click(window, view.Header.BackButton!); Pump();
            Check(model.SelectedPage?.Route == "system", "Daily preferences back lost the system page.");
            model.OpenPageCommand.Execute("developer"); Pump();
            var developerPage = view.GetVisualDescendants()
                .OfType<RelaxKonOS.App.Settings.Views.DeveloperPageView>().Single();
            Check(developerPage.GetVisualDescendants().OfType<TextBox>()
                    .Any(box => box.IsReadOnly && box.Text == developer.Endpoint),
                "The developer page failed to show the local endpoint as read-only.");
            model.OpenPageCommand.Execute("account-security"); Pump();
            var accountPage = view.GetVisualDescendants()
                .OfType<RelaxKonOS.App.Settings.Views.AccountSecurityPageView>().Single();
            Check(RelaxKonOS.App.Settings.Views.SettingsSearchTarget.Find(accountPage, "account.alias") is not null,
                "The account security page lost its alias search target.");

            // The same window under every window-chrome recipe. The Settings view names no column and
            // no inset, so this is the assertion that the host's role slots really do the placing -
            // and it is the only place the fused header is ever seen on the left-button recipes.
            foreach (var styleId in new[] { SystemStyleIds.MacOsLike, SystemStyleIds.UbuntuLike, SystemStyleIds.WindowsLike })
            {
                settings.SystemStyleId = styleId; Pump();
                BuiltInSystemStyles.TryGet(styleId, out var profile);
                var recipe = profile.SupportedRecipes.WindowChrome;
                Check((string)managed.View.FindResource("SystemStyle.WindowChrome")! == recipe,
                    $"{styleId} selected {recipe} but the window did not adopt it.");
                var bar = managed.View.GetVisualDescendants().OfType<Border>().Single(border => border.Name == "PART_TitleBar");
                var cluster = managed.View.GetVisualDescendants().OfType<Grid>().Single(grid => grid.Name == "PART_WindowControls");
                var expectedFused = Math.Max(48, profile.ResolveTokens(dark: false)["WindowCaptionHeight"] + 14);
                Check(Math.Abs(bar.Bounds.Height - expectedFused) < 1,
                    $"{styleId}: fused bar kept a single shared height ({bar.Bounds.Height}, expected {expectedFused}).");
                Check(!Overlaps(view.Header, cluster, managed.View) && !Overlaps(view.SearchBar, cluster, managed.View),
                    $"{styleId}: the application's title-bar blocks overlap the window controls.");
                Check(recipe != "traffic-lights-left" || LeftEdge(view.Header, managed.View) >= RightEdge(cluster, managed.View) - 1,
                    $"{styleId}: the leading block starts before the leading caption cluster ends.");
                Check(view.SearchBar.SearchBox.Bounds.Width >= 80 && view.SearchBar.IsEffectivelyVisible,
                    $"{styleId}: the title-bar search field collapsed.");
                view.SearchBar.SearchBox.Text = "no-match-zz99"; Pump();
                var clearQuery = view.SearchBar.FindControl<Button>("ClearQuery")!;
                Check(clearQuery.IsEffectivelyVisible && model.HasNoResults && !Overlaps(clearQuery, cluster, managed.View),
                    $"{styleId}: clear search action unavailable.");
                Click(window, clearQuery);
                Check(!model.HasSearch && !clearQuery.IsEffectivelyVisible && view.SearchBar.SearchBox.IsFocused,
                    $"{styleId}: clearing search lost focus or left results open.");
                view.SearchBar.SearchBox.Text = " 　"; Pump();
                window.KeyPress(Key.Escape, RawInputModifiers.Shift, PhysicalKey.Escape, null); Pump();
                Check(!model.HasSearch && clearQuery.IsEffectivelyVisible && model.SearchQuery == " 　",
                    $"{styleId}: modified Escape discarded the draft.");
                clearQuery.Focus(); Pump();
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); Pump();
                Check(model.SearchQuery.Length == 0 && !clearQuery.IsEffectivelyVisible && view.SearchBar.SearchBox.IsFocused,
                    $"{styleId}: Escape failed to clear whitespace and restore search focus.");
                Capture(window, new PixelSize(1100, 800), Path.Combine(output, $"window-embedded-header-{recipe}.png"));
            }
            settings.SystemStyleId = SystemStyleIds.WindowsLike; Pump();
            var networkEditor = model.Pages.OfType<NetworkPageViewModel>().Single().HostNetwork;
            var adapter = new NetworkAdapterItem(new HostNetworkAdapter(Guid.NewGuid().ToString(), 2,
                "Ethernet 2", "Remote network adapter", "ethernet", true, 1_000_000_000, "00:11:22:33:44:55",
                true, true, [new("192.168.1.5", 24)], ["192.168.1.1"], ["192.168.1.1"], "r1", true));
            networkEditor.Adapters.Add(adapter);
            model.OpenPageCommand.Execute("network");
            networkEditor.OpenAdapter(adapter); Pump();
            Check(model.SelectedPage?.Route == "network/adapter" && model.ParentRoute == "network"
                && model.SelectedCategory?.Route == "network", "Adapter card did not open a nested network route.");
            Check(view.FindControl<TextBlock>("PageHeading")!.Text == adapter.Name, "Adapter breadcrumb lost its name.");
            Capture(window, new PixelSize(1100, 800), Path.Combine(output, "window-embedded-network-adapter.png"));
            view.FindControl<TextBlock>("PageHeading")!.Focus();
            foreach (var mode in new[] { RelaxKonOS.Protocol.Desktop.ThemeKind.Light, RelaxKonOS.Protocol.Desktop.ThemeKind.Dark })
            {
                settings.Appearance = settings.Appearance with { Mode = mode }; Pump();
                Capture(window, new PixelSize(1100, 800), Path.Combine(output, $"window-embedded-network-adapter-{mode}.png"));
            }
            Click(window, view.FindControl<Button>("ParentBreadcrumb")!);
            Check(model.SelectedPage?.Route == "network", "Network breadcrumb did not return to adapter list.");
            model.BackCommand.Execute(null); Pump();
            Check(model.SelectedPage?.Route == "network/adapter", "Back history lost the adapter detail route.");
            Click(window, view.FindControl<Button>("ParentBreadcrumb")!);
            var secondAdapter = new NetworkAdapterItem(adapter.Value with { Id = Guid.NewGuid().ToString(), Name = "Ethernet 3" });
            networkEditor.Adapters.Add(secondAdapter);
            networkEditor.OpenAdapter(secondAdapter); Pump();
            model.BackCommand.Execute(null); Pump();
            model.BackCommand.Execute(null); Pump();
            Check(model.SelectedPage?.Route == "network/adapter" && networkEditor.SelectedAdapter == adapter,
                "Back history restored a different adapter than the recorded detail page.");
            for (var i = 0; i < 12; i++)
                apps.RegisterBuiltIn(new BreadcrumbApplication($"fixture.list-{i}", $"List fixture {i:D2}"));
            apps.RegisterBuiltIn(new BreadcrumbApplication("relaxkonos.taskmanager", "Task Manager"));
            apps.RegisterBuiltIn(new BreadcrumbApplication("relaxkonos.breadcrumb-test", "Second application")); Pump();
            var defaultAppsPage = model.Pages.OfType<DefaultAppsPageViewModel>().Single();
            var originalMappings = defaultAppsPage.ToMappings();
            defaultAppsPage.SetMappings([new(".custom-fixture", "relaxkonos.breadcrumb-test")]);
            model.OpenPageCommand.Execute("default-apps"); Pump();
            var mappingRow = view.GetVisualDescendants().OfType<Button>().Single(button =>
                button.CommandParameter is DefaultAppMappingDto { Scheme: ".custom-fixture" } &&
                button.Content is StackPanel);
            Click(window, mappingRow); Pump();
            Check(view.GetVisualDescendants().OfType<AutoCompleteBox>().Any(input =>
                    input.Text == ".custom-fixture" && input.ItemsSource!.Cast<string>().Contains(".custom-fixture")),
                "The default apps page lost the persisted custom extension or its autocomplete entry.");
            defaultAppsPage.SetMappings(originalMappings);
            var appsEditor = model.Pages.OfType<AppsPageViewModel>().Single().Editor;
            var permissionPage = model.Pages.OfType<ApplicationPermissionsPageViewModel>().Single();
            var permissionStore = DispatchProxy.Create<IAppPermissionManager, BreadcrumbPermissions>();
            var presentation = new SettingsPackagePresentation();
            permissionPage.CreateEditor = (app, complete) =>
                SettingsAppPermissionEditor.Create(app, permissionStore, localization, presentation, complete);
            AppPermissionEditor PermissionEditor() => (AppPermissionEditor)permissionPage.Editor!;
            var firstApp = appsEditor.RegisteredApps.Single(entry => entry.App.Id.Value == "relaxkonos.taskmanager").App;
            var secondApp = appsEditor.RegisteredApps.Single(entry => entry.App.Id.Value == "relaxkonos.breadcrumb-test").App;
            model.OpenPageCommand.Execute("apps"); Pump();
            var searchApps = view.GetVisualDescendants().OfType<AppsPageView>().Single().FindControl<TextBox>("AppSearch")!;
            searchApps.Focus();
            void AppKey(Key key, PhysicalKey physical)
            {
                window.KeyPress(key, RawInputModifiers.None, physical, null);
                window.KeyRelease(key, RawInputModifiers.None, physical, null);
                Pump();
            }
            searchApps.Text = "missing-application-query"; Pump();
            AppKey(Key.Enter, PhysicalKey.Enter);
            Check(searchApps.IsFocused && appsEditor.IsInstalledApps, "An unmatched query opened app details.");
            Check(!appsEditor.HasVisibleApps && appsEditor.RegisteredApps.Count >= 2, "Filtering modified the registered app list.");
            searchApps.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape }); Pump();
            Check(searchApps.IsFocused && !appsEditor.HasFilter && appsEditor.HasVisibleApps, "Escape lost application search focus.");
            searchApps.Text = "relaxkonos."; Pump();
            AppKey(Key.Enter, PhysicalKey.Enter);
            bool FocusedRow(int index) => window.FocusManager?.GetFocusedElement() is Button row &&
                ReferenceEquals(row.CommandParameter, appsEditor.VisibleApps[index].App);
            Check(appsEditor.IsInstalledApps && FocusedRow(0), "Ambiguous search should focus the first match.");
            AppKey(Key.Down, PhysicalKey.ArrowDown);
            Check(FocusedRow(1), "Down did not reach the second match.");
            AppKey(Key.Up, PhysicalKey.ArrowUp);
            AppKey(Key.Up, PhysicalKey.ArrowUp);
            Check(searchApps.IsFocused, "Up from the first application did not return to search.");
            AppKey(Key.Up, PhysicalKey.ArrowUp);
            Check(FocusedRow(appsEditor.VisibleApps.Count - 1), "Up did not reach the last matching application.");
            AppKey(Key.Escape, PhysicalKey.Escape);
            Check(searchApps.IsFocused && !appsEditor.HasFilter, "Escape from an application failed to clear search.");
            searchApps.Text = " TASKMANAGER "; Pump();
            Check(appsEditor.VisibleApps.Count == 1 && appsEditor.VisibleApps[0].App.Id == firstApp.Id,
                "Application ID search did not find the requested app.");
            AppKey(Key.Enter, PhysicalKey.Enter);
            Check(model.SelectedPage?.Route == "apps/detail" && model.ParentRoute == "apps"
                && model.SelectedCategory?.Route == "apps", "Application information is not a nested apps route.");
            Check(view.FindControl<TextBlock>("PageHeading")!.Text == appsEditor.SelectedApp!.DisplayName, "Application breadcrumb lost its name.");
            appsEditor.EditSelectedPermissionsAsync().GetAwaiter().GetResult(); Pump();
            Check(model.SelectedPage?.Route == "apps/permissions" && model.HasGrandparentPage
                && model.ParentTitle == appsEditor.SelectedApp!.DisplayName, "Permissions have no three-level breadcrumb.");
            var permission = PermissionEditor().PermissionGroups.SelectMany(group => group.Permissions).First();
            Check(permission.Status == RelaxKonOS.AppSDK.AppPermissionStatus.Undecided, "Policy denial was mistaken for an explicit decision.");
            permission.Status = RelaxKonOS.AppSDK.AppPermissionStatus.Granted;
            Check(permissionStore.GetUserDecision(firstApp.Id, permission.PermissionId) == RelaxKonOS.AppSDK.AppPermissionStatus.Undecided, "Navigating permission drafts granted access.");
            Click(window, view.FindControl<Button>("ParentBreadcrumb")!);
            Check(model.SelectedPage?.Route == "apps/detail", "Permission parent did not return to application information.");
            appsEditor.EditSelectedPermissionsAsync().GetAwaiter().GetResult();
            Check(PermissionEditor().PermissionGroups.SelectMany(group => group.Permissions).First().Status == RelaxKonOS.AppSDK.AppPermissionStatus.Granted, "Same-app navigation discarded permission draft.");
            PermissionEditor().SaveCommand.Execute(null); Pump();
            Check(model.SelectedPage?.Route == "apps/detail" && permissionStore.GetStatus(firstApp.Id, permission.PermissionId) == RelaxKonOS.AppSDK.AppPermissionStatus.Granted,
                "Permission save lost application context.");
            appsEditor.EditSelectedPermissionsAsync().GetAwaiter().GetResult();
            var abandonedPermissionEditor = PermissionEditor();
            abandonedPermissionEditor.PermissionGroups.SelectMany(group => group.Permissions).First().Status = RelaxKonOS.AppSDK.AppPermissionStatus.Denied;
            abandonedPermissionEditor.CancelCommand.Execute(null); Pump();
            abandonedPermissionEditor.SaveCommand.Execute(null);
            Check(permissionStore.GetStatus(firstApp.Id, permission.PermissionId) == RelaxKonOS.AppSDK.AppPermissionStatus.Granted, "Permission cancel persisted a draft.");
            Click(window, view.FindControl<Button>("ParentBreadcrumb")!);
            Check(appsEditor.IsInstalledApps && appsEditor.AppFilter == " TASKMANAGER " && appsEditor.VisibleApps.Count == 1,
                "Returning from app details lost the filter.");
            Check(window.FocusManager?.GetFocusedElement() is Button { CommandParameter: RelaxKonOS.Core.Applications.ApplicationInfo restored } &&
                restored.Id == firstApp.Id, "Returning from details lost the application row.");
            appsEditor.AppFilter = secondApp.DisplayName; Pump();
            Check(appsEditor.VisibleApps.Any(item => item.App.Id == secondApp.Id), "Localized name search omitted a matching app.");
            var appButton = view.GetVisualDescendants().OfType<Button>()
                .Single(button => button.CommandParameter is RelaxKonOS.Core.Applications.ApplicationInfo app && app.Id == secondApp.Id);
            appButton.BringIntoView(); Pump();
            Click(window, appButton);
            Check(model.SelectedPage?.Route == "apps/detail" && appsEditor.SelectedApp?.Id == secondApp.Id,
                "Clicking the localized match did not open the second application.");
            appsEditor.AppFilter = "missing-application-query"; Pump();
            model.BackCommand.Execute(null); Pump();
            Check(view.GetVisualDescendants().OfType<AppsPageView>().Single().FindControl<TextBox>("AppSearch")!.IsFocused,
                "Returning to a hidden app did not focus the filter.");
            appsEditor.AppFilter = ""; Pump();
            model.BackCommand.Execute(null); Pump();
            Check(model.SelectedPage?.Route == "apps/detail" && appsEditor.SelectedApp?.Id == firstApp.Id, "Back history restored a different application.");
            settings.Appearance = settings.Appearance with { Mode = RelaxKonOS.Protocol.Desktop.ThemeKind.Light };
            foreach (var culture in new[] { "zh-CN", "en-US", "ja-JP" })
            {
                settings.Language = culture; Pump();
                Capture(window, new PixelSize(1100, 800), Path.Combine(output, $"window-app-details-{culture}.png"));
                appsEditor.EditSelectedPermissionsAsync().GetAwaiter().GetResult(); Pump();
                Capture(window, new PixelSize(1100, 800), Path.Combine(output, $"window-app-permissions-{culture}.png"));
                managed.View.Width = 320; managed.View.Height = 480; Pump();
                Check(scroll.Extent.Width <= scroll.Viewport.Width + 1, "Application permissions require horizontal scrolling in narrow layout.");
                Capture(window, new PixelSize(1100, 800), Path.Combine(output, $"window-app-permissions-narrow-{culture}.png"));
                managed.View.Width = 1080; managed.View.Height = 780; Pump();
                Click(window, view.FindControl<Button>("GrandparentBreadcrumb")!);
                Check(model.SelectedPage?.Route == "apps", "Applications ancestor did not return to the list.");
                appsEditor.ShowAppDetailsCommand.Execute(appsEditor.RegisteredApps.Single(entry => entry.App.Id == firstApp.Id).App); Pump();
            }
            settings.Language = "zh-CN"; Pump();
            model.SelectApplicationPermissionsAsync(firstApp.Id.Value).GetAwaiter().GetResult(); Pump();
            Check(model.SelectedPage?.Route == "apps/permissions" && appsEditor.SelectedApp?.Id == firstApp.Id,
                "Host permission activation did not select the application permission route.");
            model.SelectApplicationPermissionsAsync("missing.application").GetAwaiter().GetResult(); Pump();
            Check(model.SelectedPage?.Route == "apps" && appsEditor.IsInstalledApps,
                "Missing application activation left old application details inside the list page.");
            managed.View.Width = 320; managed.View.Height = 480; Pump();
            scroll.Offset = default; Pump();
            var lastApp = appsEditor.VisibleApps[^1].App;
            appsEditor.ShowAppDetailsCommand.Execute(lastApp); Pump();
            model.BackCommand.Execute(null); Pump();
            Check(window.FocusManager?.GetFocusedElement() is Button { CommandParameter: RelaxKonOS.Core.Applications.ApplicationInfo last } &&
                last.Id == lastApp.Id && scroll.Offset.Y > 0, "Narrow list failed to reveal the last app on return.");
            var lastRow = (Button)window.FocusManager!.GetFocusedElement()!;
            var viewport = lastRow.GetVisualAncestors().OfType<Avalonia.Controls.Presenters.ScrollContentPresenter>().First();
            var top = lastRow.TranslatePoint(default, viewport)!.Value.Y;
            Check(top >= -1 && top + lastRow.Bounds.Height <= viewport.Bounds.Height + 1,
                $"Narrow app row clipped at {top}, height {lastRow.Bounds.Height}, viewport {viewport.Bounds.Height}.");
            managed.View.Width = 1080; managed.View.Height = 780; Pump();
            appsEditor.ShowAppDetailsCommand.Execute(secondApp); Pump();
            Check(model.SelectedPage?.Route == "apps/detail" && appsEditor.SelectedApp?.Id == secondApp.Id,
                "The history fixture must open the second app.");
            model.OpenPageCommand.Execute("about"); Pump();
            var removedApp = appsEditor.RegisteredApps.Single(item => item.App.Id == secondApp.Id);
            var fixtureEntries = (System.Collections.IList)appsEditor.RegisteredApps;
            var removedIndex = fixtureEntries.IndexOf(removedApp);
            fixtureEntries.Remove(removedApp);
            model.BackCommand.Execute(null); Pump();
            Check(model.SelectedPage?.Route == "apps" && appsEditor.IsInstalledApps,
                "Back stopped at a removed application instead of reaching the previous available page.");
            model.ForwardCommand.Execute(null); Pump();
            Check(model.SelectedPage?.Route == "about" && !model.ForwardCommand.CanExecute(null),
                "Skipping a removed app duplicated the origin in forward history.");
            fixtureEntries.Insert(removedIndex, removedApp);
            model.BackCommand.Execute(null); Pump();
            Check(model.SelectedPage?.Route == "apps", "Reinstalling an app revived discarded history.");
            var dragPoint = managed.View.TranslatePoint(new Point(850, 28), window)!.Value;
            oldBounds = managed.Info.Bounds;
            window.MouseDown(dragPoint, MouseButton.Left);
            window.MouseMove(dragPoint + new Vector(12, 10));
            window.MouseUp(dragPoint + new Vector(12, 10), MouseButton.Left); Pump();
            Check(managed.Info.Bounds != oldBounds, "Empty custom title-bar space cannot drag the window.");
            var closeCaption = managed.View.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "PART_Close");
            Click(window, closeCaption);
            Check(!windows.Windows.Contains(managed), "Host-owned close caption stopped working.");
            if (packageSource is not null && componentCenter)
            {
                auth.State = AuthSessionState.Authenticated;
                auth.User = new(Guid.NewGuid(), "fixture", RelaxKonOS.Protocol.Common.HostPlatformKind.Linux,
                    "fixture", DateTimeOffset.UtcNow, null);
                using var moduleHttp = new HttpClient(new OfflineModuleHandler());
                using var componentSources = new ComponentCatalogSourceStore(
                    Path.Combine(Path.GetTempPath(), "rk-center-sources-" + Guid.NewGuid().ToString("N")), "center-package-test");
                using var centerServices = new ServiceCollection()
                    .AddSingleton<IAppPermissionManager>(new RoappCatalogChecks.Permissions())
                    .AddSingleton<IHttpClientFactory>(new FixtureModuleHttpFactory(moduleHttp))
                    .AddSingleton<RelaxKonOS.WindowManager.IWindowManager>(windows)
                    .AddSingleton(session)
                    .AddSingleton(DispatchProxy.Create<IRuntimeCatalogClient, DisplayOnlyRuntime>())
                    .AddSingleton(DispatchProxy.Create<RelaxKonOS.Client.Apps.WebServers.IHostWebServers, UnusedPreviewServices>())
                    .AddSingleton(DispatchProxy.Create<RelaxKonOS.Client.Services.Privileged.IHostElevationBroker, UnusedPreviewServices>())
                    .AddSingleton(new ComponentDraftStore())
                    .AddSingleton(componentSources)
                    .AddSingleton(apps)
                    .BuildServiceProvider();
                var centerWorkspace = new ComponentCenterHostWorkspace(centerServices);
                try
                {
                    CheckCenterPackage(packageSource, windows, apps,
                        CreateFactory(new RelaxKonOS.Client.Apps.Settings.SettingsWindow(services), centerWorkspace));
                }
                finally { ComponentCatalog.UseSources(null); }
            }
            else if (packageSource is not null && serverCenterPackage)
            {
                var ssh = new SshDesktopSession(null!, settings);
                var fixtureRoot = Path.Combine(Path.GetTempPath(), "rk-server-center-" + Guid.NewGuid().ToString("N"));
                var targets = new HostTargetStore(fixtureRoot);
                CheckHistoryIsolation();
                var journal = new ServerCenterOperationJournal(fixtureRoot);
                var target = HostAddressSshFixture.Target;
                var hostKeys = new SshHostKeyTrustStore(fixtureRoot);
                var resolver = DispatchProxy.Create<IServerCenterConnectionResolver, HostAddressSshFixture>();
                if (Environment.GetEnvironmentVariable("RK_TEST_SSH_ADDRESS_PORT") is { Length: > 0 } port)
                {
                    target = ServerHostTargetRules.Create("127.0.0.1", int.Parse(port), "fixture-user", null, DateTimeOffset.UtcNow);
                    var blob = Convert.FromBase64String(Environment.GetEnvironmentVariable("RK_TEST_SSH_ADDRESS_PUBLIC_KEY")
                        ?? throw new InvalidOperationException("The loopback SSH fixture public key is required."));
                    Task.Run(async () =>
                    {
                        await hostKeys.TrustAsync(ServerCenterSshEndpoint.Create(target.SshHost, target.SshPort, target.SshUserName),
                            new(target.SshHost, target.SshPort, "ecdsa-sha2-nistp256", blob));
                        await targets.UpsertAsync(target);
                    }).GetAwaiter().GetResult();
                    resolver = new ServerCenterConnectionResolver(hostKeys, targets, new SshNetServerCenterTransportFactory());
                }
                using var hostServices = new ServiceCollection()
                    .AddSingleton(ssh)
                    .AddSingleton<ISystemLanguage>(localization)
                    .AddTransient(_ => new ServerCenterViewModel(targets,
                        resolver, hostKeys, DispatchProxy.Create<ISshCredentialStore, HostAddressSshFixture>(), ssh, new FileServerCenterReleaseSource(), journal,
                        new LoginLocalizationService(new LocalLanguageStore())))
                    .BuildServiceProvider();
                var hostWorkspace = new ServerCenterHostWorkspace(hostServices, windows);
                CheckServerCenterPackage(packageSource, windows, apps,
                    CreateFactory(new RelaxKonOS.Client.Apps.Settings.SettingsWindow(services), null, hostWorkspace), target, journal);
            }
            else if (packageSource is not null && explorerPackage)
            {
                auth.Logout();
                Pump();
                CheckExplorerPackage(packageSource, windows, apps, factory, auth,
                    (ExplorerPackageFiles)services.GetRequiredService<IExplorerClient>());
            }
            else if (packageSource is not null)
            {
                auth.Logout();
                Pump();
                var ssh = new RelaxKonOS.Client.Services.ServerCenter.SshDesktopSession(null!, settings);
                void CheckInstalledPersonalization(Control root)
                {
                    // A reset needs a server revision. Use the preferences acknowledged by this fixture.
                    settings.Apply(settings.ToPreferences() with { Revision = preferenceService.Value.Revision });
                    Check(settings.PreferencesRevision.HasValue, "The installed reset fixture lacks a preference revision.");
                    T Find<T>(string name) where T : Control =>
                        root.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
                    void Navigate(string page)
                    {
                        var route = new Uri("relaxkonos://settings/personalization/" + page);
                        Check(apps.Activate(new AppActivationRequest(route)).IsAccepted, $"Installed package rejected {route}.");
                        Pump();
                        Check(ReferenceEquals(windows.Windows.Single().View.Content, root), "Personalization replaced the workspace.");
                    }

                    var accent = Find<TextBox>("AccentBox");
                    var applied = settings.Appearance.AccentOverride;
                    accent.Text = "#bad";
                    Pump();
                    var undo = Find<Button>("UndoAccent");
                    Check(undo.IsEffectivelyVisible && settings.Appearance.AccentOverride == applied,
                        "Installed Settings must preserve the applied colour during invalid edits.");
                    undo.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    Pump();
                    Check(!undo.IsVisible && (accent.Text ?? "") == (applied ?? ""), "Installed accent undo lost the applied colour.");

                    Navigate("background");
                    var gallery = Find<ListBox>("WallpaperGrid");
                    Check(gallery.ItemCount == settings.Wallpapers.Count && gallery.SelectedIndex == settings.WallpaperIndex &&
                        gallery.GetVisualDescendants().OfType<TextBlock>().Any(label =>
                            label.Text == localization.Get("settings.wallpaper.obsidian", "[missing]")),
                        "The installed wallpaper gallery must use the host labels and selection.");

                    Navigate("layout");
                    var reset = Find<Button>("ResetLayout");
                    var retry = Find<Button>("RetryLayout");
                    var pending = Find<TextBlock>("LayoutPending");
                    var error = Find<TextBlock>("LayoutFailure");
                    var layout = (IPersonalizationLayout)retry.DataContext!;
                    var initial = settings.SelectedShellId;
                    var other = layout.ShellChoices.First(choice => choice.Id != initial && !choice.HasUnavailableReason);
                    var picker = Find<ComboBox>("LayoutPicker");
                    layoutAttempt = new TaskCompletionSource<bool>();
                    layoutAttempt.SetResult(false);
                    picker.SelectedItem = other;
                    Pump();
                    Check(picker.SelectedItem is RelaxKonOS.Settings.Contracts.PersonalizationOption appliedLayout && appliedLayout.Id == initial &&
                        retry.IsEffectivelyVisible && !pending.IsVisible,
                        "Installed Settings retained the rejected item after synchronous activation failure.");
                    layoutAttempt = new TaskCompletionSource<bool>();
                    picker.SelectedItem = other;
                    Pump();
                    Check(pending.IsEffectivelyVisible && !retry.IsVisible && settings.SelectedShellId == initial,
                        "Installed Settings exposed an unverified desktop.");
                    layoutAttempt.SetResult(false);
                    layoutAttempt = null;
                    Pump();
                    Check(retry.IsEffectivelyVisible && retry.IsEffectivelyEnabled && error.Text!.Contains(other.SelectionDisplayName)
                        && layout.SelectedShellId == initial, "Installed layout rejection did not expose retry.");
                    Check(retry.Focus(), "Installed retry must accept keyboard focus.");
                    retry.Command!.Execute(null);
                    Pump();
                    Check(picker.IsFocused && settings.SelectedShellId == other.Id && !error.IsVisible && !retry.IsVisible,
                        "Installed Settings did not apply the retried choice.");
                    reset.Command!.Execute(null);
                    Pump();
                    Check(settings.SelectedShellId == other.Id && windows.Windows.Count == 2 &&
                        windows.Windows.Last().View.Content is Control { DataContext: RelaxKonOS.Client.Apps.Explorer.Dialogs.ConfirmDialogViewModel },
                        "Installed layout reset missed its confirmation or applied early.");
                    var confirmation = (RelaxKonOS.Client.Apps.Explorer.Dialogs.ConfirmDialogViewModel)
                        ((Control)windows.Windows.Last().View.Content!).DataContext!;
                    confirmation.YesCommand.Execute(null);
                    PumpUntil(() => windows.Windows.Count == 1);
                    Check(settings.SelectedShellId == initial, "Installed layout reset did not restore the default.");
                    Console.WriteLine("PASS: installed Settings accent undo, wallpaper labels, layout rejection, retry and reset.");
                }
                CheckInstalledPackage(packageSource, windows, apps, workspace => CreateFactory(workspace, null), CheckInstalledPersonalization, new ServiceCollection()
                    .AddSingleton<RelaxKonOS.WindowManager.IWindowManager>(windows)
                    .AddSingleton(settings)
                    .AddSingleton(session)
                    .AddSingleton(memory)
                    .AddSingleton(DispatchProxy.Create<IServerCertificates, UnusedPreviewServices>())
                    .AddSingleton<IWorkspaceSettingsService>(preferenceService)
                    .AddSingleton(apps)
                    .AddSingleton(DispatchProxy.Create<IRelaxKonOsClient, UnusedPreviewServices>())
                    .AddSingleton(DispatchProxy.Create<ITaskManagerClient, UnusedPreviewServices>())
                    .AddSingleton(registry)
                    .AddSingleton<IAppPermissionManager>(new RoappCatalogChecks.Permissions())
                    .AddSingleton<IAppDataManager>(sp => new AppDataManager(sp.GetRequiredService<IAppPermissionManager>(),
                        DispatchProxy.Create<RelaxKonOS.Client.Services.AppSettings.IAppSettingsClient, UnusedPreviewServices>(),
                        session, Path.Combine(Path.GetTempPath(), "rk-settings-local-" + Guid.NewGuid().ToString("N"))))
                    .AddSingleton(localization)
                    .AddSingleton(developer)
                    .AddSingleton(inspector)
                    .AddSingleton(new WallpaperService(session, DispatchProxy.Create<IWallpaperClient, UnusedPreviewServices>(), settings, ssh))
                    .AddSingleton(DispatchProxy.Create<IBrowserData, UnusedPreviewServices>())
                    .AddSingleton(editor)
                    .AddSingleton(ssh)
                    .AddSingleton(services.GetRequiredService<IHostTimeService>())
                    .AddSingleton(services.GetRequiredService<IHostIdentityService>())
                    .AddSingleton(services.GetRequiredService<IHostNetworkService>())
                    .AddSingleton(DispatchProxy.Create<IHostEnvironmentService, UnusedPreviewServices>()));
            }
            Console.WriteLine("PASS: Full Settings window drawer, Escape/Ctrl+F, search/back/scroll, save failure/retry/durability/source reset, three languages and magnified access.");
        }
        finally
        {
            window.Close();
            typeof(RelaxKonOS.Client.App).GetProperty(nameof(RelaxKonOS.Client.App.Services))!.SetValue(null, previousServices);
            settings.Apply(original); Pump();
        }
    }

    private sealed class HistoryFixture : IServerCenterOperationJournal
    {
        public Task<IReadOnlyList<ServerCenterOperationRecord>> Records { get; set; } =
            Task.FromResult<IReadOnlyList<ServerCenterOperationRecord>>([]);
        public int Clears { get; private set; }
        public Task<IReadOnlyList<ServerCenterOperationRecord>> LoadAsync(string hostId, CancellationToken cancellationToken = default) => Records;
        public Task RecordAsync(ServerCenterOperationRecord record, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<ServerCenterOperationRecord?> FindAsync(Guid operationId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task ClearCompletedAsync(string hostId, CancellationToken cancellationToken = default)
        {
            Clears++;
            return Task.CompletedTask;
        }
    }

    private static void CheckHistoryIsolation()
    {
        var resolver = DispatchProxy.Create<IServerCenterConnectionResolver, HostAddressSshFixture>();
        var probeModel = new ServerCenterViewModel(null!, resolver, null!, null!, null!,
            DispatchProxy.Create<IServerCenterReleaseSource, HostAddressSshFixture>(), new HistoryFixture(),
            new LoginLocalizationService(new LocalLanguageStore()));
        probeModel.SelectedHost = HostAddressSshFixture.Target;
        probeModel.SshPassword = "one-time-fixture";
        var preflight = probeModel.ProbeHostCommand.ExecuteAsync(null);
        PumpUntil(() => preflight.IsCompleted);
        Check(preflight.IsCompletedSuccessfully && ((HostAddressSshFixture)resolver).Connections == 1 &&
            probeModel.SelectedPlatform?.Platform == RelaxKonOS.Protocol.Common.HostPlatformKind.Linux &&
            !probeModel.DetectingPlatform && probeModel.SshPassword.Length == 0 && probeModel.HasError,
            "The preflight uses one connection, retains the detected platform and clears the password when tools are unavailable.");
        var journal = new HistoryFixture();
        var model = new ServerCenterViewModel(null!, null!, null!, null!, null!, null!, journal,
            new LoginLocalizationService(new LocalLanguageStore()));
        var target = HostAddressSshFixture.Target;
        var other = ServerHostTargetRules.Create("other.example", 22, "other", null, DateTimeOffset.UnixEpoch);
        var now = DateTimeOffset.UtcNow;
        var finished = new ServerCenterOperationRecord(Guid.NewGuid(), target.HostId, ServerDeploymentKind.Probe,
            ServerDeploymentState.Succeeded, ServerDeploymentPhase.Completed, 1, null, null, "complete", now, now, now);
        var pending = finished with { OperationId = Guid.NewGuid(), State = ServerDeploymentState.Running, CompletedAtUtc = null };
        model.SelectedHost = target;
        var late = new TaskCompletionSource<IReadOnlyList<ServerCenterOperationRecord>>();
        journal.Records = late.Task;
        var load = model.LoadOperationHistoryCommand.ExecuteAsync(null);
        model.SelectedHost = other;
        model.SelectedHost = target;
        late.SetResult([finished]);
        PumpUntil(() => load.IsCompleted);
        Check(load.IsCompletedSuccessfully && model.Operations.Count == 0 && !model.HistoryEmpty,
            "A late history read cannot populate a different host selection, even after returning.");
        void Run(Task task)
        {
            PumpUntil(() => task.IsCompleted);
            task.GetAwaiter().GetResult();
        }
        journal.Records = Task.FromResult<IReadOnlyList<ServerCenterOperationRecord>>([finished, pending]);
        Run(model.LoadOperationHistoryCommand.ExecuteAsync(null));
        model.SelectedPlatform = model.Platforms[0];
        model.SelectedOperation = pending;
        Check(model.RefreshOperationCommand.ExecutionTask is null && model.OperationDetailsText.Contains(pending.OperationId.ToString()),
            "Local selection must not initiate SSH.");
        var fresh = pending with { SafeMessage = "updated" };
        journal.Records = Task.FromResult<IReadOnlyList<ServerCenterOperationRecord>>([fresh, finished]);
        Run(model.LoadOperationHistoryCommand.ExecuteAsync(null));
        Check(ReferenceEquals(model.SelectedOperation, fresh), "Refresh reselects by operation ID, not row index.");
        model.ConfirmClearHistoryAsync = (_, _, _) => Task.FromResult(false);
        Run(model.ClearOperationHistoryCommand.ExecuteAsync(null));
        Check(journal.Clears == 0 && model.Operations.Count == 2, "Cancelled clear must leave the journal untouched.");
        model.ConfirmClearHistoryAsync = (_, message, _) => Task.FromResult(message.Contains(target.DisplayName));
        Run(model.ClearOperationHistoryCommand.ExecuteAsync(null));
        Check(journal.Clears == 1 && model.Operations.Single() == fresh && model.SelectedOperation == fresh &&
            !model.ClearOperationHistoryCommand.CanExecute(null), "Clearing completed records preserves the unfinished selection.");
        journal.Records = Task.FromException<IReadOnlyList<ServerCenterOperationRecord>>(new IOException("offline"));
        Run(model.LoadOperationHistoryCommand.ExecuteAsync(null));
        Check(model.HasError && !model.HistoryEmpty && model.SelectedOperation == fresh, "A failed reload keeps the last visible record.");
        journal.Records = Task.FromResult<IReadOnlyList<ServerCenterOperationRecord>>([]);
        Run(model.LoadOperationHistoryCommand.ExecuteAsync(null));
        Check(model.HistoryEmpty && !model.HasError && !model.HasSelectedOperation, "Only a successful empty read shows the empty state.");
    }

    public class HostAddressSshFixture : DispatchProxy
    {
        public int Connections { get; private set; }
        private Task<ServerCenterHostSession> OpenSession()
        {
            Connections++;
            return Task.FromResult(new ServerCenterHostSession(Target, Create<IServerCenterSshTransport, HostAddressSshFixture>()));
        }

        internal static ServerHostTarget Target { get; } = ServerHostTargetRules.Create(
            "fixture.example", 22, "fixture-user", null, DateTimeOffset.UnixEpoch);

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
        {
            nameof(IServerCenterConnectionResolver.ConnectAsync) when Equals(args?[0], Target.HostId) =>
                OpenSession(),
            nameof(IServerCenterSshTransport.RunAsync) when Equals(args?[0], "uname -s") =>
                Task.FromResult(new ServerCenterSshCommandResult(0, "Linux", "")),
            nameof(IServerCenterReleaseSource.ResolveToolsAsync) => Task.FromResult<ServerCenterDeploymentTools?>(null),
            nameof(IServerCenterSshTransport.RunAsync) when Equals(args?[0], "hostname -I") =>
                Task.FromResult(new ServerCenterSshCommandResult(0, "2001:db8::2 invalid 192.0.2.8 192.0.2.8\n", "")),
            nameof(IAsyncDisposable.DisposeAsync) => ValueTask.CompletedTask,
            _ => throw new NotSupportedException(targetMethod?.Name),
        };
    }

    private static void CheckServerCenterPackage(string source, RelaxKonOS.WindowManager.WindowManager windows,
        ApplicationManager applications, ExternalAppContextFactory factory, ServerHostTarget target,
        ServerCenterOperationJournal journal)
    {
        var drive = new RelaxKonOS.Client.Services.VirtualSystemDrive.VirtualSystemDrive(
            Path.Combine(Path.GetTempPath(), "rk-server-center-package-" + Guid.NewGuid().ToString("N")));
        var packages = new DeveloperPackageManager(applications, factory, windows, new RoappCatalogChecks.Permissions(),
            new RoappCatalogChecks.Diagnostics(), drive, source);
        const string id = "relaxkonos.server-center";
        var appId = new AppId(id);
        var archive = Path.Combine(source, id + ".roapp");
        var install = InstallAsync();
        PumpUntil(() => install.IsCompleted);
        install.GetAwaiter().GetResult();
        try
        {
            Check(!applications.IsBuiltIn(appId) && applications.Launch(appId), "Installed Server Center did not launch.");
            PumpUntil(() => windows.Windows.Any(window => window.Info.OwnerAppId == appId));
            var window = windows.Windows.Single(item => item.Info.OwnerAppId == appId);
            Check(window.View.Content is Control { DataContext: ServerCenterViewModel } content
                && content.GetType().Name == "ServerCenterWorkspace"
                && System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(content.GetType().Assembly)?.IsCollectible == true,
                "The installed Server Center did not present the production host workspace.");
            var model = (ServerCenterViewModel)((Control)window.View.Content!).DataContext!;
            PumpUntil(() => !model.IsBusy);
            var inventoryMatches = target == HostAddressSshFixture.Target ? !model.HasHosts
                : model.Hosts.Count == 1 && model.Hosts[0].HostId == target.HostId;
            Check(string.IsNullOrEmpty(model.ErrorMessage) && inventoryMatches && model.ShowInstallationWizardAsync is not null,
                "Server Center failed to load the fixture inventory or wire its deployment wizard.");
            Check(applications.Launch(appId), "Installed Server Center did not accept repeat launch.");
            Pump();
            Check(ReferenceEquals(window, windows.Windows.Single(item => item.Info.OwnerAppId == appId)),
                "Server Center opened a second workspace instead of reusing the existing window.");
            var workspace = (UserControl)window.View.Content!;
            var hostsPage = (UserControl)workspace.FindControl<ContentControl>("ContentHost")!.Content!;
            Check(hostsPage.GetType().Name == "ServerCenterHostsPage" && hostsPage.GetType().Assembly == workspace.GetType().Assembly
                && ReferenceEquals(hostsPage.FindControl<ListBox>("HostsList")!.ItemsSource, model.Hosts),
                "The package must own its default hosts page and bind the host inventory.");
            var hostInput = hostsPage.FindControl<TextBox>("HostInput")!;
            hostInput.SetCurrentValue(TextBox.TextProperty, "fixture.example");
            Pump();
            Check(model.Host == "fixture.example", "Editing the package hosts page did not update the host draft.");
            if (target == HostAddressSshFixture.Target)
            {
                hostsPage.Width = 300;
                hostsPage.Height = 600;
                Pump();
                Check(!model.AddHostCommand.CanExecute(null) && hostInput.Bounds.Width > 180 &&
                    hostsPage.FindControl<TextBox>("UserInput")!.Bounds.Width > 180 &&
                    !hostsPage.FindControl<ListBox>("HostsList")!.IsVisible,
                    "Compact host fields span the card and the empty inventory does not reserve list space.");
                model.UserName = "fixture-user";
                model.Port = "65536";
                model.NewHostPassword = "temporary-test-value";
                model.SaveNewHostPassword = true;
                var invalid = model.AddHostCommand.ExecuteAsync(null);
                PumpUntil(() => invalid.IsCompleted);
                Check(model.HasError && !model.HasHosts && model.Host == "fixture.example", "Invalid input retains the draft.");
                model.Port = "22";
                var added = model.AddHostCommand.ExecuteAsync(null);
                PumpUntil(() => added.IsCompleted);
                added.GetAwaiter().GetResult();
                Check(model.Hosts.Count == 1 && model.SelectedHost?.HostId == target.HostId &&
                    model.NewHostPassword.Length == 0 && !model.HasError && !string.IsNullOrEmpty(model.StatusMessage),
                    "The local record survives a rejected credential write and the password is cleared.");
                Pump();
                var output = Path.Combine(AppContext.BaseDirectory, "preview-qa", "server-center");
                Directory.CreateDirectory(output);
                using var frame = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(300, 600));
                frame.Render(hostsPage);
                frame.Save(Path.Combine(output, "hosts-compact.png"), PngBitmapEncoderOptions.Default);
                var hostList = hostsPage.FindControl<ListBox>("HostsList")!;
                string[] HostLines() => hostList.GetVisualDescendants().OfType<TextBlock>()
                    .Where(text => text.IsEffectivelyVisible).Select(text => text.Text ?? "").ToArray();
                Check(HostLines().SequenceEqual(["fixture-user@fixture.example:22"]),
                    "The default host row reports the login endpoint once.");
                var alias = ServerHostTargetRules.Create("2001:db8::1", 2222, "operator", "Office host", DateTimeOffset.UnixEpoch);
                model.Hosts.Add(alias);
                Pump();
                Check(HostLines().Contains(alias.DisplayName) && HostLines().Contains("operator@[2001:db8::1]:2222"),
                    "Named hosts retain the alias and distinguish IPv6 from the SSH port.");
                var search = hostsPage.FindControl<TextBox>("HostSearch")!;
                var matches = hostsPage.FindControl<ItemsControl>("Matches")!;
                var original = model.SelectedHost;
                var others = Enumerable.Range(1, 3).Select(i => ServerHostTargetRules.Create(
                    $"test-{i}.example", 22, "operator", $"Lab {i}", DateTimeOffset.UnixEpoch)).ToArray();
                foreach (var host in others) model.Hosts.Add(host);
                Pump();
                Check(search.IsEffectivelyVisible && search.Focus(), "Five hosts expose the local search.");
                search.Text = "absent";
                Pump();
                Check(hostsPage.FindControl<TextBlock>("NoMatches")!.IsEffectivelyVisible &&
                    !hostList.IsVisible && model.SelectedHost == original, "Empty search keeps the active target.");
                void SearchKey(Key key)
                {
                    search.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });
                    Pump();
                }
                hostInput.Text = "draft.example";
                Check(hostInput.Focus(), "Host address remains editable while search is open.");
                hostInput.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                Pump();
                Check(hostInput.IsFocused && search.Text == "absent" && model.Host == "draft.example",
                    "Escape in the add form leaves both drafts and focus alone.");
                hostInput.RaiseEvent(new KeyEventArgs
                    { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F, KeyModifiers = KeyModifiers.Control });
                Pump();
                Check(search.IsFocused && search.SelectedText == "absent", "Ctrl+F resumes the existing search from the add form.");
                var clearHost = hostsPage.FindControl<Button>("ClearSearch")!;
                Check(clearHost.Content is Avalonia.Controls.Shapes.Path { Data: not null, Stroke: not null } && clearHost.Focus(),
                    "The host search clear icon is visible and keyboard accessible.");
                clearHost.RaiseEvent(new KeyEventArgs
                    { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F, KeyModifiers = KeyModifiers.Meta });
                Pump();
                Check(search.IsFocused && search.SelectedText == "absent" && model.Host == "draft.example",
                    "Command+F resumes search without changing the address draft.");
                SearchKey(Key.Escape);
                Check(hostList.IsVisible && model.SelectedHost == original && search.IsFocused,
                    "Escape restores the host list without changing targets.");
                search.Text = "OFFICE　operator [2001:db8::1]:2222";
                Pump();
                Check(matches.Items.Count == 1 && Equals(matches.Items[0], alias) && model.SelectedHost == original,
                    "Search matches alias, user and IPv6 endpoint without selecting.");
                frame.Render(hostsPage);
                frame.Save(Path.Combine(output, "host-search-compact.png"), PngBitmapEncoderOptions.Default);
                SearchKey(Key.Down);
                var result = matches.GetVisualDescendants().OfType<Button>().Single();
                Check(result.IsFocused && model.SelectedHost == original, "Down previews a host without selecting it.");
                var extra = ServerHostTargetRules.Create("other.example", 22, "operator", "Other", DateTimeOffset.UnixEpoch);
                model.Hosts.Add(extra);
                Pump();
                Check(result.IsFocused && model.SelectedHost == original, "An unrelated addition preserves the focused match.");
                var inventory = model.Hosts.ToArray();
                model.Hosts.Clear();
                foreach (var host in inventory) model.Hosts.Add(host);
                model.SelectedHost = original;
                Pump();
                Check(result.IsFocused && search.Text == "OFFICE　operator [2001:db8::1]:2222" && matches.Items.Count == 1,
                    "A clear-and-refill inventory update preserves the active query and unchanged match.");
                model.Hosts.Remove(alias);
                Pump();
                Check(search.IsFocused && matches.Items.Count == 0 && model.SelectedHost == original,
                    "Removing the focused match returns to search without switching targets.");
                model.Hosts.Add(alias);
                model.Hosts.Remove(extra);
                Pump();
                SearchKey(Key.Down);
                result = matches.GetVisualDescendants().OfType<Button>().Single();
                result.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Up });
                Pump();
                Check(search.IsFocused, "Up from the first host returns to search.");
                SearchKey(Key.Enter);
                Check(model.SelectedHost == alias && hostList.IsVisible && string.IsNullOrEmpty(search.Text),
                    "Enter selects the matching host and restores the list.");
                search.Text = "fixture.example";
                Pump();
                matches.GetVisualDescendants().OfType<Button>().Single().RaiseEvent(
                    new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Pump();
                Check(model.SelectedHost == original && hostList.IsVisible, "Clicking a match selects that host.");
                foreach (var host in others) model.Hosts.Remove(host);
                model.Hosts.Remove(alias);
                Pump();
                Check(!search.IsEffectivelyVisible, "Small inventories hide host search.");
                var remove = model.RemoveHostCommand.ExecuteAsync(null);
                PumpUntil(() => windows.Windows.Any(item => item.IsModalDialog));
                windows.Close(windows.Windows.Single(item => item.IsModalDialog));
                PumpUntil(() => remove.IsCompleted);
                Check(model.Hosts.Count == 1 && model.HasSelectedHost, "Dismissal must not remove the host.");
                var confirm = model.ConfirmRemoveHostAsync;
                model.ConfirmRemoveHostAsync = (_, message, _) => Task.FromResult(message.Contains("fixture-user@fixture.example:22"));
                remove = model.RemoveHostCommand.ExecuteAsync(null);
                PumpUntil(() => remove.IsCompleted);
                Check(!model.HasHosts && !model.HasSelectedHost, "Only the confirmed local record should be removed.");
                model.ConfirmRemoveHostAsync = confirm;
                hostsPage.Width = hostsPage.Height = double.NaN;
                model.Host = "fixture.example";
                Pump();
            }
            hostInput.SelectionStart = hostInput.SelectionEnd = 4;
            if (target == HostAddressSshFixture.Target)
            {
                var now = DateTimeOffset.UtcNow;
                var seed = journal.RecordAsync(new ServerCenterOperationRecord(Guid.NewGuid(), target.HostId,
                    ServerDeploymentKind.Probe, ServerDeploymentState.Succeeded, ServerDeploymentPhase.Completed,
                    1, null, null, "Host available", now, now, now));
                PumpUntil(() => seed.IsCompleted);
                seed.GetAwaiter().GetResult();
                model.SelectedHost = target;
            }
            var historyButton = workspace.GetLogicalDescendants().OfType<Button>().Single(button => Equals(button.Tag, "history"));
            historyButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump();
            var history = (UserControl)workspace.FindControl<ContentControl>("ContentHost")!.Content!;
            var historyGrid = history.FindControl<DataGrid>("HistoryGrid")!;
            Check(history.GetType().Assembly == workspace.GetType().Assembly
                && Equals(historyGrid.Columns[0].Header, model.HistoryTimeHeader),
                "The package must own the history page and bind its localized columns.");
            if (target == HostAddressSshFixture.Target)
            {
                PumpUntil(() => !model.IsBusy);
                Check(model.Operations.Count == 1, "Opening history loads local records for the selected host.");
                historyGrid.SelectedIndex = 0;
                history.Width = 300;
                history.Height = 540;
                Pump();
                Check(!history.FindControl<TextBlock>("SelectHostHint")!.IsVisible && model.HasSelectedOperation && !historyGrid.Columns[0].IsVisible && historyGrid.Columns[2].IsVisible
                    && model.OperationDetailsText.Contains("Host available")
                    && model.OperationDetailsText.Contains(model.HistoryLabels[ServerDeploymentKind.Probe])
                    && model.OperationDetailsText.Contains(model.HistoryLabels[ServerDeploymentState.Succeeded])
                    && !model.OperationDetailsText.Contains(model.HistoryLabels[ServerDeploymentPhase.Completed])
                    && history.FindControl<Expander>("HistoryCredentials") is { IsExpanded: false }, "Compact history keeps the state and selected message.");
                var output = Path.Combine(AppContext.BaseDirectory, "preview-qa", "server-center");
                Directory.CreateDirectory(output);
                using var frame = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(300, 540));
                frame.Render(history);
                frame.Save(Path.Combine(output, "history-compact.png"), PngBitmapEncoderOptions.Default);
                history.Width = history.Height = double.NaN;
                Pump();
                var clear = model.ClearOperationHistoryCommand.ExecuteAsync(null);
                PumpUntil(() => windows.Windows.Any(item => item.IsModalDialog));
                windows.Close(windows.Windows.Single(item => item.IsModalDialog));
                PumpUntil(() => clear.IsCompleted);
                Check(clear.IsCompletedSuccessfully && model.Operations.Count == 1, "Closing the actual confirmation preserves the record.");
                model.SelectedHost = null;
                model.Host = "fixture.example";
                hostInput.SelectionStart = hostInput.SelectionEnd = 4;
            }
            var deploymentButton = workspace.GetLogicalDescendants().OfType<Button>().Single(button => Equals(button.Tag, "deployment"));
            deploymentButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump();
            var deployment = (UserControl)workspace.FindControl<ContentControl>("ContentHost")!.Content!;
            Check(deployment.GetType().Name == "ServerCenterDeploymentPage" && deployment.GetType().Assembly == workspace.GetType().Assembly
                && ReferenceEquals(deployment.FindControl<ComboBox>("DeploymentHosts")!.ItemsSource, model.Hosts),
                "The package must own the deployment page and use the host inventory.");
            void Navigate(Avalonia.Input.Key key)
            {
                workspace.RaiseEvent(new Avalonia.Input.KeyEventArgs
                {
                    RoutedEvent = Avalonia.Input.InputElement.KeyDownEvent, Key = key, KeyModifiers = Avalonia.Input.KeyModifiers.Alt
                });
                Pump();
            }
            var pageHost = workspace.FindControl<ContentControl>("ContentHost")!;
            Navigate(Avalonia.Input.Key.Left);
            Check(ReferenceEquals(pageHost.Content, history) && historyButton.Classes.Contains("nav-selected"),
                "Back must restore the history page and active navigation state.");
            Navigate(Avalonia.Input.Key.Left);
            Check(ReferenceEquals(pageHost.Content, hostsPage) && hostInput.Text == "fixture.example" && hostInput.SelectionEnd == 4,
                "Returning to hosts keeps the same editor and caret.");
            Navigate(Avalonia.Input.Key.Right);
            Check(ReferenceEquals(pageHost.Content, history), "Forward restores the same history grid.");
            Navigate(Avalonia.Input.Key.Right);
            Check(ReferenceEquals(pageHost.Content, deployment), "Forward restores deployment.");
            if (target == HostAddressSshFixture.Target)
            {
                var addHostButton = deployment.FindControl<Button>("AddHostButton")!;
                Check(addHostButton.IsEffectivelyVisible, "Empty deployment exposes the add-host action.");
                addHostButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Pump();
                Check(ReferenceEquals(pageHost.Content, hostsPage) && hostInput.Text == "fixture.example",
                    "The empty-state action returns to the existing host draft.");
                model.UserName = target.SshUserName;
                var saveHost = model.AddHostCommand.ExecuteAsync(null);
                PumpUntil(() => saveHost.IsCompleted);
                saveHost.GetAwaiter().GetResult();
                Check(model.HasHosts && model.SelectedHost?.HostId == target.HostId, "Adding the host must select it.");
                model.SelectedPlatform = model.Platforms.Single(option => option.Platform == RelaxKonOS.Protocol.Common.HostPlatformKind.Linux);
                deploymentButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                deployment.Width = 300;
                deployment.Height = 600;
                Pump();
                Check(!addHostButton.IsVisible && deployment.FindControl<ComboBox>("DeploymentHosts")!.IsEffectivelyVisible,
                    "The Add action is replaced by the selector after a host is available.");
                var output = Path.Combine(AppContext.BaseDirectory, "preview-qa", "server-center");
                using var frame = new Avalonia.Media.Imaging.RenderTargetBitmap(new Avalonia.PixelSize(300, 600));
                frame.Render(deployment);
                frame.Save(Path.Combine(output, "deployment-compact.png"), PngBitmapEncoderOptions.Default);
                deployment.Width = deployment.Height = double.NaN;
                Pump();
            }
            var managementResult = model.ShowManagementDialogAsync!("details");
            PumpUntil(() => windows.Windows.Any(item => item.IsModalDialog));
            var managementWindow = windows.Windows.Single(item => item.IsModalDialog);
            var management = (UserControl)managementWindow.View.Content!;
            Check(management.GetType().Name == "ServerCenterManagementDialog" && management.GetType().Assembly == workspace.GetType().Assembly,
                "The package must own its management dialog.");
            windows.Close(managementWindow);
            PumpUntil(() => managementResult.IsCompleted && !windows.Windows.Contains(managementWindow));
            managementResult.GetAwaiter().GetResult();
            var rollbackResult = model.ConfirmRollbackAsync!(new ServerRollbackReview("fixture.example", "2.0.0", "1.0.0"));
            PumpUntil(() => windows.Windows.Any(item => item.IsModalDialog));
            var rollbackWindow = windows.Windows.Single(item => item.IsModalDialog);
            var rollback = (UserControl)rollbackWindow.View.Content!;
            Check(rollback.GetType().Name == "ServerRollbackConfirmationView" && rollback.GetType().Assembly == workspace.GetType().Assembly,
                "The package must own its rollback confirmation view.");
            rollback.FindControl<Button>("CancelButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            PumpUntil(() => rollbackResult.IsCompleted && !windows.Windows.Contains(rollbackWindow));
            Check(!rollbackResult.GetAwaiter().GetResult(), "Canceling rollback approved the operation.");
            model.SelectedHost = model.Hosts.Single(host => host.HostId == target.HostId);
            model.SelectedPlatform = model.Platforms.Single(option => option.Platform == RelaxKonOS.Protocol.Common.HostPlatformKind.Linux);
            var wizardResult = model.ShowInstallationWizardAsync!();
            PumpUntil(() => windows.Windows.Any(item => item.IsModalDialog));
            var wizardWindow = windows.Windows.Single(item => item.IsModalDialog);
            Check(wizardWindow.Info.OwnerAppId == appId && wizardWindow.View.Content is ServerInstallationWizardView,
                "Server Center did not open its installation wizard as a package-owned modal.");
            var wizard = (ServerInstallationWizardViewModel)((ServerInstallationWizardView)wizardWindow.View.Content!).DataContext!;
            var sshPassword = target == HostAddressSshFixture.Target ? "fixture-password"
                : Environment.GetEnvironmentVariable("RK_TEST_SSH_ADDRESS_PASSWORD")
                    ?? throw new InvalidOperationException("The loopback SSH fixture password is required.");
            model.SshPassword = sshPassword;
            if (Environment.GetEnvironmentVariable("RK_TEST_SERVER_CENTER_INSTALL_ARCHIVE") is { Length: > 0 } installArchive)
            {
                Check(target != HostAddressSshFixture.Target, "Installation requires the loopback SSH fixture.");
                var mode = Environment.GetEnvironmentVariable("RK_TEST_SERVER_CENTER_SYSTEM_INSTALL") == "1"
                    ? ServerInstallMode.LinuxSystem : ServerInstallMode.LinuxUser;
                var installed = SubmitWizard(installArchive, ServerDeploymentKind.Install, wizard, wizardWindow, wizardResult);
                Console.WriteLine("PASS: installed Server Center wizard submitted and verified a real SSH installation.");
                if (Environment.GetEnvironmentVariable("RK_TEST_SERVER_CENTER_UPGRADE_ARCHIVE") is { Length: > 0 } upgradeArchive)
                {
                    var upgradeResult = model.ShowInstallationWizardAsync();
                    PumpUntil(() => windows.Windows.Any(item => item.IsModalDialog));
                    var upgradeWindow = windows.Windows.Single(item => item.IsModalDialog);
                    var upgrade = (ServerInstallationWizardViewModel)((ServerInstallationWizardView)upgradeWindow.View.Content!).DataContext!;
                    Check(upgrade.IsUpgrade, "Server Center did not recognize the existing installation.");
                    model.SshPassword = sshPassword;
                    var upgraded = SubmitWizard(upgradeArchive, ServerDeploymentKind.Upgrade, upgrade, upgradeWindow, upgradeResult);
                    Check(upgraded.InstallationId == installed.InstallationId && upgraded.Version != installed.Version,
                        "A successful upgrade must retain the installation identity and report the newly served version.");
                    Console.WriteLine("PASS: installed Server Center wizard upgraded the same healthy SSH installation.");

                    model.SshPassword = sshPassword;
                    var probe = model.ProbeHostCommand.ExecuteAsync(null);
                    PumpUntil(() => probe.IsCompleted, TimeSpan.FromMinutes(1));
                    probe.GetAwaiter().GetResult();
                    Check(model.RollbackCommand.CanExecute(null), "The upgraded host did not advertise a rollback target.");
                    model.SshPassword = sshPassword;
                    var restore = model.RollbackCommand.ExecuteAsync(null);
                    PumpUntil(() => restore.IsCompleted || windows.Windows.Any(item => item.IsModalDialog), TimeSpan.FromMinutes(1));
                    Check(!restore.IsCompleted, "Rollback did not ask for confirmation. " + model.ErrorMessage);
                    var confirmation = (UserControl)windows.Windows.Single(item => item.IsModalDialog).View.Content!;
                    confirmation.FindControl<Button>("ConfirmButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    PumpUntil(() => restore.IsCompleted, TimeSpan.FromMinutes(4));
                    restore.GetAwaiter().GetResult();
                    var restored = model.SelectedHost?.LastVerified;
                    Check(restored is { Installed: true, Healthy: true } && restored.InstallationId == installed.InstallationId
                        && restored.Version == installed.Version && string.IsNullOrEmpty(model.ErrorMessage),
                        "Server Center did not verify the restored version. " + model.ErrorMessage);
                    var rollbackRecords = journal.LoadAsync(target.HostId);
                    PumpUntil(() => rollbackRecords.IsCompleted);
                    Check(rollbackRecords.GetAwaiter().GetResult().Any(record => record.Kind == ServerDeploymentKind.Rollback
                        && record.State == ServerDeploymentState.Succeeded && record.InstallationId == installed.InstallationId),
                        "The rollback must journal a successful receipt for the original installation.");
                    Console.WriteLine("PASS: installed Server Center confirmed rollback and verified the previous healthy SSH version.");
                    if (Environment.GetEnvironmentVariable("RK_TEST_SERVER_CENTER_RETAIN_UNINSTALL") == "1")
                    {
                        var uninstallDialog = model.ShowManagementDialogAsync!("uninstall");
                        PumpUntil(() => windows.Windows.Any(item => item.IsModalDialog));
                        var uninstallWindow = windows.Windows.Single(item => item.IsModalDialog);
                        var uninstallView = (UserControl)uninstallWindow.View.Content!;
                        Check(ReferenceEquals(uninstallView.FindControl<Button>("UninstallButton")?.Command, model.UninstallCommand)
                            && !model.DeleteServerData && model.UninstallCommand.CanExecute(null),
                            "The package must present uninstall with data retention selected by default.");
                        model.SshPassword = sshPassword;
                        var uninstall = model.UninstallCommand.ExecuteAsync(null);
                        PumpUntil(() => uninstall.IsCompleted, TimeSpan.FromMinutes(4));
                        uninstall.GetAwaiter().GetResult();
                        Check(model.SelectedHost?.LastVerified is { Installed: false, Healthy: false }
                            && string.IsNullOrEmpty(model.ErrorMessage),
                            "The installed Server Center did not verify that the host was uninstalled. " + model.ErrorMessage);
                        var uninstallRecords = journal.LoadAsync(target.HostId);
                        PumpUntil(() => uninstallRecords.IsCompleted);
                        Check(uninstallRecords.GetAwaiter().GetResult().Any(record => record.Kind == ServerDeploymentKind.Uninstall
                            && record.State == ServerDeploymentState.Succeeded && record.InstallationId == installed.InstallationId),
                            "The uninstall must journal a successful receipt for the original installation.");
                        windows.Close(uninstallWindow);
                        PumpUntil(() => uninstallDialog.IsCompleted);
                        uninstallDialog.GetAwaiter().GetResult();
                        Console.WriteLine("PASS: installed Server Center verified a real SSH uninstall with the retain-data option.");
                    }
                }

                ServerHostVerifiedState SubmitWizard(string bundle, ServerDeploymentKind kind,
                    ServerInstallationWizardViewModel modal, RelaxKonOS.WindowManager.ManagedWindow modalWindow, Task result)
                {
                    modal.SelectedSource = modal.Sources.Single(item => item.Source == ServerPackageSourceKind.LocalBundle);
                    modal.SetLocalBundle(bundle);
                    modal.MoveNextCommand.Execute(null);
                    modal.SelectedMode = modal.Modes.Single(item => item.Mode == mode);
                    if (mode == ServerInstallMode.LinuxSystem) modal.SudoPassword = sshPassword;
                    modal.ServerPortText = "23186";
                    modal.MoveNextCommand.Execute(null);
                    Check(modal.IsReviewStep, "Server Center installation wizard did not reach explicit review.");
                    var deployment = modal.InstallCommand.ExecuteAsync(null);
                    PumpUntil(() => deployment.IsCompleted, TimeSpan.FromMinutes(4));
                    deployment.GetAwaiter().GetResult();
                    var verified = model.SelectedHost?.LastVerified;
                    Check(result.IsCompletedSuccessfully && !windows.Windows.Contains(modalWindow)
                        && verified is { Installed: true, Healthy: true, InstallationId.Length: > 0, Version.Length: > 0 }
                        && verified.Mode == mode,
                        $"The installed Server Center wizard did not verify {mode}. " + modal.ErrorMessage);
                    var records = journal.LoadAsync(target.HostId);
                    PumpUntil(() => records.IsCompleted);
                    Check(records.GetAwaiter().GetResult().Any(record => record.Kind == kind
                        && record.State == ServerDeploymentState.Succeeded && record.InstallationId == verified!.InstallationId),
                        "The installed wizard did not journal the successful SSH operation.");
                    return verified!;
                }
            }
            else
            {
                var showAddresses = wizard.ShowHostAddressesCommand.ExecuteAsync(null);
                PumpUntil(() => showAddresses.IsCompleted || windows.Windows.Count(item => item.IsModalDialog) == 2);
                Check(!showAddresses.IsCompleted, "The host address dialog did not open. " + model.ErrorMessage);
                var addressWindow = windows.Windows.Single(item => item.IsModalDialog && item != wizardWindow);
                var addressView = (Border)addressWindow.View.Content!;
                var addressPanel = (StackPanel)addressView.Child!;
                Check(addressView.GetType().Assembly == workspace.GetType().Assembly
                    && addressPanel.Children.OfType<TextBlock>().Single().Text == string.Join(Environment.NewLine, "192.0.2.8", "2001:db8::2"),
                    "The package must own the address dialog and show only the validated, distinct addresses.");
                addressPanel.Children.OfType<Button>().Single()
                    .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                PumpUntil(() => showAddresses.IsCompleted && !windows.Windows.Contains(addressWindow));
                showAddresses.GetAwaiter().GetResult();
                var cancel = wizard.CancelCommand.ExecuteAsync(null);
                PumpUntil(() => cancel.IsCompleted && wizardResult.IsCompleted && !windows.Windows.Contains(wizardWindow));
                cancel.GetAwaiter().GetResult();
                wizardResult.GetAwaiter().GetResult();
                Check(!windows.Windows.Any(item => item.IsModalDialog), "Canceling the installation wizard left its modal open.");
            }
        }
        finally
        {
            var remove = packages.UninstallAsync(id);
            PumpUntil(() => remove.IsCompleted);
            remove.GetAwaiter().GetResult();
        }
        Check(!applications.IsRegistered(appId) && windows.Windows.All(window => window.Info.OwnerAppId != appId),
            "Uninstalling Server Center did not remove its registration and close its window.");
        Console.WriteLine("PASS: installed Server Center reuses its production workspace and closes on uninstall.");

        async Task InstallAsync()
        {
            var (_, digest) = await packages.InspectAsync(archive, CancellationToken.None);
            await using var stream = File.OpenRead(archive);
            await packages.InstallOfficialAsync(stream, archive, id, digest!, null, CancellationToken.None);
        }
    }

    private static void CheckExplorerPackage(string source, RelaxKonOS.WindowManager.WindowManager windows,
        ApplicationManager applications, ExternalAppContextFactory factory, SettingsWindowSession auth, ExplorerPackageFiles files)
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "rk-explorer-package-" + Guid.NewGuid().ToString("N"));
        var drive = new RelaxKonOS.Client.Services.VirtualSystemDrive.VirtualSystemDrive(Path.Combine(tempRoot, "drive"));
        using var offline = new HttpClient(new NoSettingsNetwork());
        var packages = new DeveloperPackageManager(applications, factory, windows, new RoappCatalogChecks.Permissions(),
            new RoappCatalogChecks.Diagnostics(), drive, source, offline);
        const string id = "relaxkonos.explorer";
        var path = Path.Combine(source, id + ".roapp");
        Check(!applications.IsRegistered(new AppId(id)) && packages.FindInstalled(id) is null,
            "The local install regression must start without Explorer.");
        var hostAssembly = typeof(AppInstallerApp).Assembly;
        Check(!hostAssembly.GetReferencedAssemblies().Any(reference => reference.Name == "RelaxKonOS.App.Explorer")
            && typeof(RelaxKonOS.Client.Apps.Explorer.Views.ServerFilePickerView).Assembly == hostAssembly,
            "The shared file picker must ship in the host independently of Explorer.");
        using var catalog = new ComponentCatalogSourceStore(Path.Combine(tempRoot, "trust"), "explorer-test");
        using var installerServices = new ServiceCollection()
            .AddSingleton(new AppPackageInstallerService(packages,
                DispatchProxy.Create<IExplorerClient, UnusedPreviewServices>(), catalog))
            .BuildServiceProvider();
        var installer = new AppInstallerApp();
        applications.RegisterBuiltIn(installer);
        installer.Activate(new RelaxKonOS.AppSDK.AppContext(installer.Manifest.Id, windows, installerServices));
        var installerWindow = windows.Windows.Single();
        var review = (AppInstallerViewModel)((Control)installerWindow.View.Content!).DataContext!;
        Check(review.RequestLocalPackagesAsync is not null, "App Installer did not wire a local file picker.");
        // Headless input substitutes only the path returned by the desktop storage picker.
        review.RequestLocalPackagesAsync = () => Task.FromResult<IReadOnlyList<string>>([path]);
        review.ShowMessageAsync = (title, message) => throw new InvalidOperationException($"{title} {message}");
        PumpUntil(() => !review.IsBusy);
        var choose = review.ChooseLocalCommand.ExecuteAsync(null);
        PumpUntil(() => choose.IsCompleted);
        choose.GetAwaiter().GetResult();
        Check(review.CurrentPackage?.Manifest.Id == id && !applications.IsRegistered(new AppId(id)),
            "Local selection should review the archive before installation.");
        var install = review.InstallCommand.ExecuteAsync(null);
        PumpUntil(() => install.IsCompleted);
        install.GetAwaiter().GetResult();
        Check(packages.InstalledRecords.Any(record => record.Id == id && record.Origin == PackageOrigin.OfficialDistribution)
            && applications.IsRegistered(new AppId(id)), "App Installer did not install the selected local archive.");
        windows.ForceClose(installerWindow);
        Console.WriteLine("PASS: built-in App Installer reviews and installs a local archive with Explorer absent.");
        try
        {
            var result = applications.Activate(new AppActivationRequest(RelaxKonOsActivationUris.ExplorerPath("/documents")));
            Check(result.Status == AppActivationStatus.Activated, "Installed Explorer did not claim its directory route.");
            PumpUntil(() => windows.Windows.Count > 0);
            Pump();
            var window = windows.Windows.Single();
            Check(window.Info.OwnerAppId.Value == id && window.View.Content is Control content
                && content.GetType().Name == "ExplorerLoginRequiredView"
                && System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(content.GetType().Assembly)?.IsCollectible == true,
                "The installed Explorer must open one package-owned sign-in window.");
            Check(applications.Activate(new AppActivationRequest(new Uri("relaxkonos://explorer/open?path=%2Fa&path=%2Fb"))).Status
                == AppActivationStatus.RouteNotFound, "Explorer accepted an ambiguous directory route.");
            var packageAssembly = window.View.Content!.GetType().Assembly;
            windows.ForceClose(window);
            auth.State = AuthSessionState.Authenticated;
            const string directoryPath = "/documents/project files";
            Check(applications.Activate(new AppActivationRequest(RelaxKonOsActivationUris.ExplorerPath(directoryPath))).IsAccepted,
                "Installed Explorer did not accept an authenticated directory route.");
            PumpUntil(() => windows.Windows.Count > 0);
            var workspace = windows.Windows.Single();
            Check(workspace.Info.OwnerAppId.Value == id && workspace.View.Content is UserControl
                { Content: Control { DataContext: ExplorerViewModel } browser } packageView
                && packageView.GetType().Name == "ExplorerWorkspaceView"
                && browser.GetType().Name == "ExplorerMainView"
                && ReferenceEquals(browser.GetType().Assembly, packageAssembly)
                && ReferenceEquals(packageView.GetType().Assembly, packageAssembly)
                && !packageAssembly.GetReferencedAssemblies().Any(reference => reference.Name == "RelaxKonOS.Client")
                && workspace.View.HeaderTabs is not null && workspace.View.HeaderToolbar is not null
                && System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(packageView.GetType().Assembly)?.IsCollectible == true,
                "The authenticated Explorer route did not compose its workspace in the installed package.");
            var explorer = (ExplorerViewModel)((Control)((UserControl)workspace.View.Content!).Content!).DataContext!;
            PumpUntil(() => !explorer.IsBusy && explorer.AddressbarPath == directoryPath);
            Check(explorer.ActiveTab?.GetType().Assembly == packageAssembly && explorer.ActiveTab.Path == directoryPath,
                "The installed Explorer did not use its package's tab state.");
            var folder = explorer.Entries.Single(item => item.Name == "draft");
            var resetFilter = workspace.View.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ResetEntryFilter");
            var emptyView = workspace.View.GetVisualDescendants().OfType<TextBlock>().Single(b => b.Name == "EmptyView");
            var originalEntries = explorer.Entries.ToArray();
            explorer.SearchText = "no-such-file-in-fixture";
            Pump();
            Check(resetFilter.IsEffectivelyVisible && resetFilter.Focus() && !emptyView.IsEffectivelyVisible &&
                explorer.Entries.Count == 0, "An unmatched filter offers a keyboard-accessible reset instead of an empty folder.");
            var host = (Window)TopLevel.GetTopLevel(workspace.View)!;
            host.UpdateLayout();
            var resetPoint = resetFilter.TranslatePoint(new Point(resetFilter.Bounds.Width / 2, resetFilter.Bounds.Height / 2), host)!.Value;
            host.MouseDown(resetPoint, MouseButton.Left);
            host.MouseUp(resetPoint, MouseButton.Left);
            Pump();
            Check(!resetFilter.IsEffectivelyVisible && explorer.SearchText == string.Empty &&
                explorer.Entries.SequenceEqual(originalEntries) && explorer.AddressbarPath == directoryPath,
                "Clearing the filter restores the original folder and entries.");
            explorer.SelectedEntry = folder;
            explorer.UpdatePickerSelection([folder]);
            var deleting = explorer.DeleteCommand.ExecuteAsync(null);
            PumpUntil(() => windows.Windows.Any(w => w.IsModalDialog));
            var deletion = (RelaxKonOS.Client.Apps.Explorer.Dialogs.DeleteConfirmationView)
                windows.Windows.Single(w => w.IsModalDialog).View.Content!;
            Check(deletion.FindControl<ItemsControl>("Paths")!.Items.Cast<string>().SequenceEqual([folder.Path]) &&
                deletion.FindControl<Button>("Cancel")!.IsFocused, "Delete identifies the selected path and focuses Cancel.");
            host.KeyPress(Key.Escape, default, PhysicalKey.Escape, null);
            host.KeyRelease(Key.Escape, default, PhysicalKey.Escape, null);
            PumpUntil(() => deleting.IsCompleted && !windows.Windows.Any(w => w.IsModalDialog));
            Check(deleting.IsCompletedSuccessfully && !explorer.IsBusy && explorer.SelectedEntry == folder &&
                explorer.Entries.SequenceEqual(originalEntries), "Cancelling deletion must preserve the selected folder.");
            explorer.RenameCommand.Execute(null);
            Pump();
            Check(explorer.EditingEntry == folder, "The installed Explorer could not start renaming.");
            host.UpdateLayout(); Pump();
            var editor = workspace.View.GetVisualDescendants().OfType<TextBox>()
                .Single(box => box.Classes.Contains("inline-rename") && box.IsEffectivelyVisible);
            Check(editor.IsFocused, "Rename must focus the inline editor.");
            editor.Text = "new name";
            Pump();
            Check(explorer.RenameDraft == "new name", "The editor did not update the draft.");
            var close = workspace.View.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "PART_Close");
            using var renameFrame = host.CaptureRenderedFrame();
            host.UpdateLayout();
            var pt = close.TranslatePoint(new Point(close.Bounds.Width / 2, close.Bounds.Height / 2), host)!.Value;
            host.MouseDown(pt, MouseButton.Left); Pump();
            Check(files.RenameCalls == 0 && !editor.IsFocused, "Caption press must not submit the rename.");
            host.MouseUp(pt, MouseButton.Left); Pump();
            Check(files.RenameCalls == 0, "Caption release must not submit the rename.");
            PumpUntil(() => windows.Windows.Any(w => w.IsModalDialog));
            var prompt = (RelaxKonOS.Client.Apps.Explorer.Dialogs.ConfirmDialogViewModel)
                ((Control)windows.Windows.Single(w => w.IsModalDialog).View.Content!).DataContext!;
            Check(prompt.Message.Contains(folder.Name) && explorer.IsRenameBusy, "The close prompt must identify the draft.");
            prompt.NoCommand.Execute(null);
            PumpUntil(() => !explorer.IsRenameBusy);
            Check(windows.Windows.Contains(workspace) && explorer.EditingEntry == folder && explorer.RenameDraft == "new name",
                "Cancelling the window close lost the rename draft.");
            Pump();
            Check(editor.IsFocused && editor.Text == "new name", "The rename editor did not regain focus after cancellation.");
            editor.Text = folder.Name;
            Pump();
            var search = workspace.View.GetVisualDescendants().OfType<TextBox>()
                .Single(box => box.Name == "SearchBox" && box.IsEffectivelyVisible);
            search.Focus();
            Pump();
            Check(!explorer.IsRenaming && files.RenameCalls == 0, "Moving within Explorer must finish an unchanged edit.");
            Console.WriteLine("PASS: installed Explorer title-bar close protects the draft and restores inline focus.");
            explorer.RenameCommand.Execute(null);
            Pump();
            editor.Text = "pending";
            files.PendingRename = new(TaskCreationOptions.RunContinuationsAsynchronously);
            void RenameKey(Key key) => editor.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });
            try
            {
                RenameKey(Key.Enter);
                PumpUntil(() => files.RenameCalls == 1);
                Check(editor.IsReadOnly && explorer.IsRenameBusy, "The submitted filename must stay fixed during the request.");
                RenameKey(Key.Escape);
                RenameKey(Key.Enter);
                Check(explorer.IsRenaming && files.RenameCalls == 1, "Escape and Enter must not interrupt or repeat a submitted rename.");
                var outside = new TextBox();
                var otherWindow = windows.Create(new RelaxKonOS.WindowManager.WindowCreateOptions(
                    new AppId("test.other"), "Other", outside, new RelaxKonOS.Core.Primitives.Rect(0, 0, 420, 300)));
                Pump();
                Check(outside.Focus(), "Another application can take focus while rename is pending.");
                files.PendingRename.SetException(new IOException("Name already exists"));
                PumpUntil(() => !explorer.IsRenameBusy);
                Pump();
                Check(outside.IsFocused && !editor.IsReadOnly && explorer.RenameDraft == "pending" && explorer.IsRenaming,
                    "A late rename refusal must keep the editable draft without stealing focus.");
                windows.ForceClose(otherWindow);
                Pump();
                editor.Focus();
                RenameKey(Key.Escape);
                Pump();
                Check(!explorer.IsRenaming, "The user can cancel the rejected draft.");
            }
            finally
            {
                files.PendingRename.TrySetCanceled();
                PumpUntil(() => !explorer.IsRenameBusy);
                explorer.CancelRename();
                files.PendingRename = null;
            }
            explorer.RenameCommand.Execute(null);
            Pump();
            editor.Text = "accepted";
            files.PendingRename = new(TaskCreationOptions.RunContinuationsAsynchronously);
            RenameKey(Key.Enter);
            PumpUntil(() => files.RenameCalls == 2);
            files.PendingRename.SetResult(folder with { Name = "accepted", Path = directoryPath + "/accepted" });
            PumpUntil(() => !explorer.IsBusy && !explorer.IsRenameBusy);
            Pump();
            Check(!explorer.IsRenaming && workspace.View.IsKeyboardFocusWithin,
                "A successful foreground rename must keep keyboard navigation in Explorer.");
            files.PendingRename = null;
            Console.WriteLine("PASS: installed Explorer preserves pending rename and external keyboard focus.");
            var archive = explorer.InvokeEntryAsync(new FileSystemEntryDto(directoryPath + "/test.zip", "test.zip", 25,
                FileSystemEntryType.File, null, null, null, false, false, null));
            PumpUntil(() => archive.IsCompleted);
            archive.GetAwaiter().GetResult();
            Check(windows.Windows.Count == 2 && windows.Windows.Last().View.Content is Control archiveView
                && archiveView.GetType().Name == "ArchiveBrowserView" && archiveView.GetType().Assembly == packageAssembly,
                $"The authenticated Explorer did not open its installed package's archive browser. {explorer.StatusText}");
            Console.WriteLine("PASS: installed Explorer opens the sign-in prompt, directory routes and the package archive browser.");
        }
        finally
        {
            var remove = packages.UninstallAsync(id);
            PumpUntil(() => remove.IsCompleted);
            remove.GetAwaiter().GetResult();
        }
        Check(windows.Windows.All(window => window.Info.OwnerAppId.Value != id),
            "Uninstalling Explorer left its package windows open.");
    }

    private static void CheckCenterPackage(string source, RelaxKonOS.WindowManager.WindowManager windows,
        ApplicationManager applications, ExternalAppContextFactory factory)
    {
        var drive = new RelaxKonOS.Client.Services.VirtualSystemDrive.VirtualSystemDrive(
            Path.Combine(Path.GetTempPath(), "rk-center-package-" + Guid.NewGuid().ToString("N")));
        var packages = new DeveloperPackageManager(applications, factory, windows, new RoappCatalogChecks.Permissions(),
            new RoappCatalogChecks.Diagnostics(), drive, source);
        const string id = "relaxkonos.component-center";
        Check(!typeof(ComponentCenterHostWorkspace).Assembly.GetReferencedAssemblies()
            .Any(reference => reference.Name == "RelaxKonOS.App.ComponentCenter"),
            "The desktop host must not compile against the Component Center implementation.");
        Check(!System.Runtime.Loader.AssemblyLoadContext.Default.Assemblies
            .Any(assembly => assembly.GetName().Name == "RelaxKonOS.App.ComponentCenter"),
            "The package acceptance process must start without an embedded Component Center assembly.");

        var path = Path.Combine(source, id + ".roapp");
        var install = InstallAsync();
        PumpUntil(() => install.IsCompleted);
        install.GetAwaiter().GetResult();
        try
        {
            var firstUri = ComponentCenterNavigation.Component("test-service", "relaxkonos.proxy-server", "sing-box", ComponentCenterPage.Updates);
            var first = applications.Activate(new AppActivationRequest(firstUri));
            Check(first.Status == AppActivationStatus.Activated, "The installed Component Center did not claim its route.");
            PumpUntil(() => windows.Windows.Count > 0);
            var window = windows.Windows.Single();
            var workspace = window.View.Content as ComponentCenterWorkspace;
            var model = workspace?.DataContext as ComponentCenterViewModel;
            Check(window.Info.OwnerAppId.Value == id && model?.SelectedPage == ComponentCenterPage.Updates,
                "The installed package did not open the production workspace and dispatch navigation.");
            var layout = workspace!.Content as Control;
            var packageAssembly = layout?.GetType().Assembly;
            Check(packageAssembly is not null
                && System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(packageAssembly)?.IsCollectible == true,
                "The main layout must come from the installed package's load context.");
            Check(model?.CatalogSources?.Draft.GetType().Assembly == packageAssembly,
                "The installed Component Center must create its editable catalog draft.");
            Check(model?.SearchState.GetType().Assembly == packageAssembly,
                "The installed Component Center must create its search state.");
            model!.Navigate(ComponentCenterPage.All);
            model.Search = "BOX　category:network  sing";
            Check(model.VisibleRoots.Single().VisibleChildren.Single().ComponentId == "sing-box",
                "Installed component search matches the category and component on the same path.");
            model.Search = "";
            var components = model.VisibleRoots.SelectMany(root => root.VisibleDescendantsAndSelf())
                .Where(node => node.ComponentId != null).ToArray();
            Check(components.Length > 1, "Installed catalog needs multiple distinct components.");
            model.SelectedNode = components[^1];
            model.Search = "missing-component";
            Check(model.SelectedDefinition == null, "An empty installed catalog has no active component.");
            model.Search = "";
            Check(model.SelectedNode == components[^1], "Clearing installed search restores its last component.");
            model.Search = "missing-component";
            model.Navigate(ComponentCenterPage.Installed);
            model.Navigate(ComponentCenterPage.All);
            model.Search = "";
            Check(model.SelectedNode == components[0], "Switching pages discards the previous search selection.");
            model.Navigate(ComponentCenterPage.Updates);
            foreach (var (property, viewName) in new[]
            {
                (nameof(ComponentCenterLayout.NginxView), nameof(CurrentNginxSelectionView)),
                (nameof(ComponentCenterLayout.RuntimeView), nameof(ComponentRuntimeView)),
            })
            {
                var panel = layout!.GetType().GetProperty(property)!.GetValue(layout) as Control;
                Check(panel?.GetType().Name == viewName && panel.GetType().Assembly == packageAssembly,
                    $"The installed Component Center must load {viewName} from the package.");
            }
            var controls = workspace.GetLogicalDescendants().Select(control => control.GetType()).ToArray();
            foreach (var viewName in new[]
            {
                nameof(ComponentCenterHeaderActions), nameof(ComponentCenterNavigationView), nameof(ComponentCenterLayout),
                nameof(ComponentIdentityView), nameof(ComponentDesktopPackageView), nameof(ComponentGitInstallationView),
                nameof(ComponentOfficialDownloadsView), nameof(ComponentPackageCandidateView), nameof(CatalogSourcesView),
                nameof(ServerModulesView), nameof(ServerModulesHeaderView), nameof(ServerModuleStoreView), nameof(ServerModulePackagesView), nameof(ServerModuleSecurityView),
            })
                Check(controls.Any(control => control.Name == viewName && control.Assembly == packageAssembly),
                    $"The installed Component Center must create {viewName} from the package.");
            var secondUri = ComponentCenterNavigation.Component("test-service", "relaxkonos.proxy-server", "sing-box", ComponentCenterPage.Installed);
            var second = applications.Activate(new AppActivationRequest(secondUri));
            Pump();
            Check(second.Status == AppActivationStatus.Activated && windows.Windows.Single() == window
                && model?.SelectedPage == ComponentCenterPage.Installed, "Component Center deep links did not reuse the package window.");
            var rejected = applications.Activate(new AppActivationRequest(new Uri(firstUri + "&action=install")));
            Check(rejected.Status == AppActivationStatus.RouteNotFound && model?.SelectedPage == ComponentCenterPage.Installed,
                "A route with an action parameter reached the Component Center workspace.");
            var modules = model?.ServerModules ?? throw new InvalidOperationException("Module review fixture was not registered.");
            Check(modules.BrowseState.GetType().Assembly == packageAssembly,
                "The installed Component Center must supply its server-module browse state.");
            foreach (var (open, expected) in new[]
            {
                (modules.PlanReviewRequested!, nameof(ServerModulePlanReviewView)),
                (modules.PolicyEditorRequested!, nameof(ServerModulePolicyEditorView)),
                (modules.PrivilegeReviewRequested!, nameof(ServerModulePrivilegeView)),
                (modules.ConsentEditorRequested!, nameof(ServerModuleConsentView)),
            })
            {
                var review = open();
                PumpUntil(() => windows.Windows.Count == 2);
                var dialog = windows.Windows.Last();
                var reviewControl = dialog.View.Content as Control;
                Check(reviewControl?.GetType().Name == expected && reviewControl.GetType().Assembly == packageAssembly
                    && ReferenceEquals(reviewControl.DataContext, modules),
                    $"The installed package must create and bind {expected}.");
                windows.Close(dialog);
                PumpUntil(() => review.IsCompleted && windows.Windows.Count == 1);
                review.GetAwaiter().GetResult();
            }
            var taskWindow = model!.OpenTasksCommand.ExecuteAsync(null);
            PumpUntil(() => windows.Windows.Count == 2);
            var taskDialog = windows.Windows.Last();
            var taskLayout = taskDialog.View.Content as Control;
            Check(taskLayout?.GetType().Name == nameof(ComponentTaskDialogLayout) && taskLayout.GetType().Assembly == packageAssembly,
                "The installed package must create the task window layout and draft controls.");
            var taskRuntime = taskLayout!.GetType().GetProperty(nameof(ComponentTaskDialogLayout.RuntimeView))!.GetValue(taskLayout) as Control;
            Check(taskRuntime?.GetType().Name == nameof(ComponentRuntimeView) && taskRuntime.GetType().Assembly == packageAssembly,
                "Task dialogs must use the runtime panel from the installed package.");

            Check(taskLayout!.GetLogicalDescendants().Any(control =>
                    control.GetType().Name == nameof(ComponentTaskPlanningView) && control.GetType().Assembly == packageAssembly),
                "The installed package must create the workload, inspection and plan controls.");
            Check(taskLayout.GetLogicalDescendants().Any(control =>
                    control.GetType().Name == nameof(ComponentTaskResultsView) && control.GetType().Assembly == packageAssembly),
                "The installed package must create the task history, evidence and recovery controls.");
            windows.Close(taskDialog);
            PumpUntil(() => taskWindow.IsCompleted && windows.Windows.Count == 1);
            taskWindow.GetAwaiter().GetResult();

            var semantics = new TaskPlanSemantics("test-service", Guid.NewGuid().ToString("D"), "app", id, 1,
                [], "stop-on-failure", "safe-boundary", false, TaskPlanLimits.Default);
            var plan = new TaskPlan(Guid.NewGuid(), DateTimeOffset.UtcNow, TaskPlanCanonicalizer.Digest(semantics), semantics);
            foreach (var accept in new[] { false, true })
            {
                var confirmation = model!.ConfirmTaskAsync!(plan);
                PumpUntil(() => windows.Windows.Count == 2);
                var dialog = windows.Windows.Last();
                var content = dialog.View.Content as Control;
                Check(content?.GetType().Name == nameof(TaskPlanConfirmationView) && content.GetType().Assembly == packageAssembly,
                    "The task confirmation view must come from the installed Component Center package.");
                if (accept)
                {
                    var confirm = content!.GetLogicalDescendants().OfType<Button>().Single(button => button.Classes.Contains("primary"));
                    confirm.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                }
                else windows.Close(dialog);
                PumpUntil(() => confirmation.IsCompleted && windows.Windows.Count == 1);
                Check(confirmation.GetAwaiter().GetResult() == accept,
                    "The dialog must return approval only for explicit confirmation.");
            }
            Check(!System.Runtime.Loader.AssemblyLoadContext.Default.Assemblies
                .Any(assembly => assembly.GetName().Name == "RelaxKonOS.App.ComponentCenter"),
                "Opening the installed package must not load the implementation into the default context.");
            Console.WriteLine("PASS: installed Component Center opens its production workspace and dispatches validated deep links.");
        }
        finally
        {
            var remove = packages.UninstallAsync(id);
            PumpUntil(() => remove.IsCompleted);
            remove.GetAwaiter().GetResult();
        }

        async Task InstallAsync()
        {
            var (_, digest) = await packages.InspectAsync(path, CancellationToken.None);
            await using var stream = File.OpenRead(path);
            await packages.InstallOfficialAsync(stream, path, id, digest!, null, CancellationToken.None);
        }
    }

    private sealed class FixtureModuleHttpFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class OfflineModuleHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
    }

    private static void CheckInstalledPackage(string source, RelaxKonOS.WindowManager.WindowManager windows,
        ApplicationManager applications, Func<RelaxKonOS.Settings.Contracts.ISettingsWindow, ExternalAppContextFactory> createFactory,
        Action<Control> checkPersonalization, IServiceCollection hostServices)
    {
        var drive = new RelaxKonOS.Client.Services.VirtualSystemDrive.VirtualSystemDrive(
            Path.Combine(Path.GetTempPath(), "rk-settings-package-" + Guid.NewGuid().ToString("N")));
        var permissions = new RoappCatalogChecks.Permissions();
        var diagnostics = new RoappCatalogChecks.Diagnostics();
        DeveloperPackageManager? packages = null;
        using var host = hostServices.AddSingleton(_ => packages!)
            .AddSingleton(System.Reflection.DispatchProxy.Create<
                RelaxKonOS.Client.Services.WorkspaceSettings.IWorkspaceEnvironmentClient, WorkspaceEnvironmentClientStub>())
            .AddSingleton<RelaxKonOS.Settings.Contracts.ISettingsWindow, RelaxKonOS.Client.Apps.Settings.SettingsWindow>()
            .BuildServiceProvider();
        var factory = createFactory(host.GetRequiredService<RelaxKonOS.Settings.Contracts.ISettingsWindow>());
        packages = new DeveloperPackageManager(applications, factory, windows, permissions, diagnostics, drive, source);
        const string id = "relaxkonos.settings";
        var path = Path.Combine(source, id + ".roapp");
        var install = InstallAsync();
        PumpUntil(() => install.IsCompleted);
        install.GetAwaiter().GetResult();
        try
        {
            var result = applications.Activate(new AppActivationRequest(new Uri("relaxkonos://settings/about")));
            Check(result.Status == AppActivationStatus.Activated, "Installed Settings rejected its About URI.");
            PumpUntil(() => windows.Windows.Count > 0);
            var opened = windows.Windows.Single();
            Check(opened.View.Content is Control { DataContext: ISettingsWorkspace workspace } content
                && workspace.SelectedPage?.Route == "about"
                && System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(content.GetType().Assembly)?.IsCollectible == true,
                "The installed package did not open its own workspace or receive the About route.");
            var about = ((SettingsViewModel)((Control)opened.View.Content!).DataContext!)
                .Pages.OfType<AboutPageViewModel>().Single().Content;
            var packageAssembly = opened.View.Content!.GetType().Assembly;
            Check(about.GetType().Assembly == packageAssembly, "The installed Settings package did not supply its About model.");
            foreach (var (document, marker) in new[]
            {
                (about.ProjectLicense, about.LicenseName),
                (about.ThirdPartyNotices, "# Third-Party Notices"),
            })
            {
                var label = host.GetRequiredService<LocalizationService>().Get(document == about.ProjectLicense
                    ? "settings.about_page.view_license" : "settings.about_page.view_third_party", "");
                var opener = opened.View.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, label));
                Check(opener.Focus(), "The installed About page must expose its legal actions.");
                var legal = about.RequestLegalDocumentAsync!(document);
                PumpUntil(() => windows.Windows.Count == 2 || legal.IsCompleted);
                Check(windows.Windows.Count == 2 && windows.Windows.Last().View.Content is Control legalView
                    && legalView.GetVisualDescendants().OfType<TextBox>()
                        .Any(text => text.Text?.Contains(marker, StringComparison.Ordinal) == true),
                    "The installed Settings package did not render its embedded legal text.");
                var reader = (Control)windows.Windows.Last().View.Content!;
                var query = reader.GetVisualDescendants().OfType<TextBox>().Single(box => !box.IsReadOnly);
                query.Focus();
                query.Text = marker;
                Pump();
                void Escape() => query.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                Escape();
                Pump();
                Check(windows.Windows.Count == 2 && string.IsNullOrEmpty(query.Text), "Escape closed an active legal search.");
                Escape();
                PumpUntil(() => legal.IsCompleted && windows.Windows.Count == 1);
                Check(opener.IsFocused, "Closing a legal document lost its About page opener.");
                legal.GetAwaiter().GetResult();
            }
            var home = applications.Activate(new AppActivationRequest(new Uri("relaxkonos://settings/home")));
            Pump();
            Check(home.Status == AppActivationStatus.Activated && windows.Windows.Single() == opened
                && ((ISettingsWorkspace)((Control)opened.View.Content!).DataContext!).SelectedPage?.Route == "home",
                "A second deep link did not reuse the installed Settings window.");
            var firstWorkspace = (ISettingsWorkspace)((Control)opened.View.Content!).DataContext!;
            Check(firstWorkspace.SelectedPage?.Presentation?.GetType().Assembly == packageAssembly,
                "The installed Settings package did not supply its Home model.");
            Check(firstWorkspace.BackCommand.CanExecute(null), "Installed Settings did not record the previous route.");
            firstWorkspace.BackCommand.Execute(null);
            Check(firstWorkspace.SelectedPage?.Route == "about", "Installed Settings did not restore the previous route.");
            var system = ((SettingsViewModel)firstWorkspace).Pages.OfType<SystemPageViewModel>().Single().Editor;
            bool? originalContents = null;
            for (var round = 0; round < 2; round++)
            {
                var options = system.RequestPerformanceOptionsAsync!();
                PumpUntil(() => windows.Windows.Count == 2 || options.IsCompleted);
                var modal = windows.Windows.Last();
                var effects = (Control)modal.View.Content!;
                Check(effects.GetType().Name == "PerformanceOptionsDialogView" && effects.GetType().Assembly == packageAssembly,
                    "Installed performance dialog was not supplied by Settings.");
                Pump();
                var contents = effects.GetVisualDescendants().OfType<CheckBox>().First();
                if (round == 0)
                {
                    originalContents = contents.IsChecked;
                    contents.IsChecked = !originalContents;
                    Pump();
                }
                else Check(contents.IsChecked == originalContents, "Closing performance options saved a pending change.");
                windows.Close(modal);
                PumpUntil(() => options.IsCompleted);
                options.GetAwaiter().GetResult();
            }
            var environment = system.OpenWorkspaceEnvironmentAsync();
            PumpUntil(() => windows.Windows.Count == 2 || environment.IsCompleted);
            Check(windows.Windows.Count == 2 && windows.Windows.Last().View.Content is Control editor
                && editor.GetType().Assembly == ((Control)opened.View.Content!).GetType().Assembly,
                "The installed Settings package did not open its workspace environment editor.");
            var environmentWindow = windows.Windows.Last();
            var environmentView = (Control)environmentWindow.View.Content!;
            var nameBox = environmentView.FindControl<TextBox>("VariableNameBox")!;
            PumpUntil(() => nameBox.IsEffectivelyEnabled);
            var environmentHost = (Window)TopLevel.GetTopLevel(environmentView)!;
            var filterBox = environmentView.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "HeaderSearchBox");
            Check(filterBox.Focus(), "Installed environment search should take focus.");
            filterBox.SetCurrentValue(TextBox.TextProperty, "NO_SUCH_VARIABLE");
            Pump();
            environmentHost.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            environmentHost.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Pump();
            Check(!environment.IsCompleted && filterBox.IsFocused && string.IsNullOrEmpty(filterBox.Text),
                "Escape in the installed environment editor must clear the filter before dismissing.");
            nameBox.Text = "UNSAVED";
            Pump();
            windows.Close(environmentWindow);
            Pump();
            var discard = environmentView.FindControl<Button>("DiscardButton")!;
            Check(!environment.IsCompleted && discard.IsEffectivelyVisible && nameBox.Text == "UNSAVED",
                "Window close bypassed the installed environment editor's draft guard.");
            discard.Command!.Execute(null);
            PumpUntil(() => environment.IsCompleted);
            environment.GetAwaiter().GetResult();
            var loggedOut = system.OpenServerHttpsAsync();
            PumpUntil(() => loggedOut.IsCompleted || windows.Windows.Count == 2);
            Check(loggedOut.IsCompletedSuccessfully && windows.Windows.Count == 1, "Logged-out HTTPS editor was not refused.");
            var login = (SettingsWindowSession)host.GetRequiredService<IAuthSession>();
            login.LoginForSettings();
            var https = system.OpenServerHttpsAsync();
            PumpUntil(() => windows.Windows.Count == 2 || https.IsCompleted);
            Check(windows.Windows.Count == 2 && windows.Windows.Last().View.Content is Control httpsEditor
                && httpsEditor.GetType().Name == "ServerHttpsDialogView"
                && httpsEditor.GetType().Assembly == ((Control)opened.View.Content!).GetType().Assembly,
                "The installed Settings package did not open its server HTTPS editor.");
            login.Logout();
            PumpUntil(() => https.IsCompleted && windows.Windows.Count == 1);
            https.GetAwaiter().GetResult();
            Console.WriteLine("PASS installed Settings refused logged-out HTTPS, opened for a current login and closed on logout.");
            windows.Close(opened);
            PumpUntil(() => windows.Windows.Count == 0);
            var reopened = applications.Activate(new AppActivationRequest(new Uri("relaxkonos://settings/about")));
            Check(reopened.Status == AppActivationStatus.Activated, "Installed Settings could not reopen after closing.");
            PumpUntil(() => windows.Windows.Count == 1);
            Check(windows.Windows.Single().View.Content is Control { DataContext: ISettingsWorkspace nextWorkspace }
                && !ReferenceEquals(firstWorkspace, nextWorkspace) && nextWorkspace.SelectedPage?.Route == "about",
                "Reopening Settings did not create a fresh workspace and dispatch the deep link.");
            var defaults = applications.Activate(new AppActivationRequest(new Uri("relaxkonos://settings/default-apps")));
            Pump();
            Check(defaults.IsAccepted && windows.Windows.Single().View.Content is Control { DataContext: ISettingsWorkspace defaultWorkspace }
                && defaultWorkspace.SelectedPage?.Presentation is ISettingsDefaultAppsContent defaultApps
                && defaultApps.GetType().Assembly == packageAssembly,
                "The installed Settings package did not supply its default app editor.");
            var colors = applications.Activate(new AppActivationRequest(new Uri("relaxkonos://settings/personalization/colors")));
            Pump();
            Check(colors.IsAccepted && windows.Windows.Single().View.Content is Control { DataContext: ISettingsWorkspace colorWorkspace }
                && colorWorkspace.SelectedPage?.Presentation is IPersonalizationColorsPage colorPage
                && colorPage.Editor.GetType().Assembly == packageAssembly,
                "The installed Settings package did not supply its personalization editor.");
            checkPersonalization((Control)windows.Windows.Single().View.Content!);
            var installedWorkspace = (ISettingsWorkspace)((Control)windows.Windows.Single().View.Content!).DataContext!;
            foreach (var route in new[] { "accessibility", "system/preferences" })
            {
                Check(applications.Activate(new AppActivationRequest(new Uri("relaxkonos://settings/" + route))).IsAccepted,
                    $"The installed Settings package did not accept {route}.");
                Pump();
                Check(installedWorkspace.SelectedPage?.Route == route
                    && installedWorkspace.SelectedPage.Presentation is ISettingsDevicePageContent devicePage
                    && devicePage.GetType().Assembly == packageAssembly,
                    $"The installed Settings package did not supply the device preferences for {route}.");
            }
            var clearPage = ((SettingsViewModel)installedWorkspace).Pages.OfType<AppsPageViewModel>().Single().Editor;
            Check(clearPage.SelectApplication("relaxkonos.taskmanager"), "Cannot select a package for the reset dialog.");
            clearPage.ClearSelectedAppDataCommand.Execute(null);
            PumpUntil(() => windows.Windows.Count == 2 || !clearPage.IsClearingData);
            Check(windows.Windows.Count == 2 && windows.Windows.Last().View.Content is Control clearDialog &&
                clearDialog.GetType().Assembly == packageAssembly && clearDialog.GetType().Name == "AppDataClearDialogView" &&
                clearDialog.FindControl<CheckBox>("ClearServerDataOption") is { IsEnabled: false, IsChecked: false },
                "Installed Settings exposed server deletion while logged out or failed to open the clear dialog.");
            ((Control)windows.Windows.Last().View.Content!).FindControl<Button>("CancelButton")!.Command!.Execute(null);
            PumpUntil(() => !clearPage.IsClearingData && windows.Windows.Count == 1);
            Console.WriteLine("PASS installed Settings local reset dialog disabled server deletion and cancelled cleanly.");
            var permissionRoute = new Uri("relaxkonos://settings/apps/relaxkonos.taskmanager/permissions");
            Check(applications.Activate(new AppActivationRequest(permissionRoute)).IsAccepted,
                "The installed Settings package did not accept the application permission route.");
            PumpUntil(() => installedWorkspace.SelectedPage?.Route == "apps/permissions");
            Check(installedWorkspace.SelectedPage?.Presentation is ISettingsAppPermissionEditor permissionEditor
                && permissionEditor.GetType().Assembly == packageAssembly && permissionEditor.AppId == "relaxkonos.taskmanager",
                "The installed Settings package did not supply the requested app's permission draft.");
            var activeView = windows.Windows.Single().View;
            Pump();
            TextBox PackageField(string name) => activeView.GetVisualDescendants().OfType<TextBox>()
                .Single(field => field.Name == name);
            Check(!PackageField("PermissionSearch").IsEffectivelyVisible,
                "A single permission should not need a search box.");
            Check(applications.Activate(new AppActivationRequest(new Uri("relaxkonos://settings/apps/relaxkonos.settings/permissions"))).IsAccepted,
                "Installed Settings did not accept its own permissions route.");
            PumpUntil(() => installedWorkspace.SelectedPage?.Presentation is ISettingsAppPermissionEditor { AppId: id });
            Pump();
            var permissionQuery = PackageField("PermissionSearch");
            Check(permissionQuery.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(permissionQuery.PlaceholderText) &&
                !permissionQuery.PlaceholderText.StartsWith("settings.", StringComparison.Ordinal),
                "Installed Settings did not localize permission search.");
            permissionQuery.Text = "ｄｅｓｋｔｏｐ．wallpaper.write";
            Pump();
            var choice = activeView.GetVisualDescendants().OfType<ComboBox>().Single(box => box.IsEffectivelyVisible);
            var original = choice.SelectedIndex;
            choice.SelectedIndex = original == 2 ? 0 : 2;
            permissionQuery.Text = "server.certificates.read";
            Pump();
            var showAll = activeView.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "ShowAllPermissions");
            Check(showAll.IsEffectivelyVisible && !choice.IsEffectivelyVisible, "Installed filter concealed pending changes.");
            showAll.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Pump();
            Check(permissionQuery.IsFocused && string.IsNullOrEmpty(permissionQuery.Text) && choice.IsEffectivelyVisible && choice.SelectedIndex != original,
                "Showing the installed permission draft lost its value or search focus.");
            choice.SelectedIndex = original;
            Pump();
            Check(applications.Activate(new AppActivationRequest(new Uri("relaxkonos://settings/apps"))).IsAccepted,
                "The installed Settings package did not accept the apps route.");
            Pump();
            Check(installedWorkspace.SelectedPage?.Presentation is ISettingsInstalledAppsEditor installedApps
                && installedApps.GetType().Assembly == packageAssembly,
                "The installed Settings package did not supply its application list and detail editor.");
            var appQuery = PackageField("AppSearch");
            appQuery.Text = "ＲｅｌａｘＫｏｎＯＳ．taskmanager";
            Pump();
            var appList = (ISettingsInstalledAppsEditor)appQuery.DataContext!;
            appQuery.Focus();
            appQuery.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Pump();
            Check(installedWorkspace.SelectedPage?.Route == "apps/detail" &&
                appList.SelectedApp?.Id.Value == "relaxkonos.taskmanager",
                "Installed Settings did not open the unique application match.");
            Console.WriteLine("PASS: installed Settings permission filters, draft visibility and unique app search.");
            Check(applications.Activate(new AppActivationRequest(RelaxKonOsActivationUris.SettingsTimeLanguage)).IsAccepted,
                "The installed Settings package did not accept the time and language route.");
            Pump();
            Check(installedWorkspace.SelectedPage?.Presentation is ISettingsTimeLanguageEditor timeLanguage
                && timeLanguage.GetType().Assembly == packageAssembly
                && timeLanguage.HostTime.GetType().Assembly == typeof(SettingsViewModel).Assembly,
                "Workspace format editing and authorized host-time operations must use their respective assemblies.");
            foreach (var route in new[] { "system", "network" })
            {
                Check(applications.Activate(new AppActivationRequest(new Uri("relaxkonos://settings/" + route))).IsAccepted,
                    $"The installed Settings package did not accept {route}.");
                Pump();
                Check(installedWorkspace.SelectedPage?.Route == route
                    && installedWorkspace.SelectedPage.Presentation?.GetType().Assembly == packageAssembly,
                    $"The installed Settings package did not supply the overview for {route}.");
            }
            Console.WriteLine("PASS: installed Settings opens the production host workspace and dispatches deep links.");
        }
        finally
        {
            var remove = packages.UninstallAsync(id);
            PumpUntil(() => remove.IsCompleted);
            remove.GetAwaiter().GetResult();
        }

        async Task InstallAsync()
        {
            var (_, digest) = await packages.InspectAsync(path, CancellationToken.None);
            await using var stream = File.OpenRead(path);
            await packages.InstallOfficialAsync(stream, path, id, digest!, null, CancellationToken.None);
        }
    }

    private static void Click(Window window, Control target)
    {
        var point = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); Pump();
    }
    private static void Pump() { Dispatcher.UIThread.RunJobs(); }
    private static void PumpUntil(Func<bool> condition, TimeSpan? wait = null)
    {
        var timeout = DateTime.UtcNow + (wait ?? TimeSpan.FromSeconds(5));
        while (!condition() && DateTime.UtcNow < timeout) { Thread.Sleep(10); Pump(); }
        Check(condition(), "Timed out waiting for controlled preference save."); Pump();
    }
    private static void Capture(Window window, PixelSize size, string path)
    {
        using var screenshot = window.CaptureRenderedFrame() ?? throw new Exception("Settings window did not render a frame.");
        screenshot.Save(path, PngBitmapEncoderOptions.Default);
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

    private static double LeftEdge(Visual visual, Visual ancestor) =>
        visual.TranslatePoint(default, ancestor)!.Value.X;

    private static double RightEdge(Visual visual, Visual ancestor) =>
        LeftEdge(visual, ancestor) + visual.Bounds.Width;

    /// <summary>Horizontal overlap only: the title bar is a single row, so vertical position carries no information.</summary>
    private static bool Overlaps(Visual first, Visual second, Visual ancestor) =>
        LeftEdge(first, ancestor) < RightEdge(second, ancestor) && LeftEdge(second, ancestor) < RightEdge(first, ancestor);
}

public class ExplorerPackageFiles : DispatchProxy, IArchiveClient
{
    public Task<IReadOnlyList<ArchiveEntryDto>> ListArchiveAsync(string path, ArchiveCredentials? credentials, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ArchiveEntryDto>>([new("test.txt", false, 4)]);

    public Task<byte[]> ReadArchiveEntryAsync(string path, string entryName, ArchiveCredentials? credentials, CancellationToken ct) =>
        Task.FromResult("test"u8.ToArray());

    public int RenameCalls { get; private set; }

    public TaskCompletionSource<FileSystemEntryDto>? PendingRename { get; set; }

    private object Rename()
    {
        RenameCalls++;
        if (PendingRename is not null) return PendingRename.Task;
        throw new InvalidOperationException("Unexpected Explorer rename request.");
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
    {
        nameof(IExplorerClient.RenameAsync) => Rename(),
        nameof(IExplorerClient.GetDrivesAsync) => Task.FromResult<IReadOnlyList<DriveDto>>([]),
        nameof(IExplorerClient.GetSpecialLocationsAsync) => Task.FromResult<IReadOnlyList<SpecialLocationDto>>([]),
        nameof(IExplorerClient.ElevateFileAccessAsync) => Task.FromResult(new FileElevationResult(false, false)),
        nameof(IExplorerClient.GetDirectoryAsync) when args?[0] is string path =>
            Task.FromResult(new DirectoryDto(path, "project files", FileSystemEntryType.Directory,
                [new FileSystemEntryDto(path + "/draft", "draft", 0, FileSystemEntryType.Directory, null, null, null, false, false, null)],
                [], null, null)),
        _ => throw new InvalidOperationException("Unexpected Explorer file call: " + method.Name),
    };
}

public class SettingsWindowSession : DispatchProxy
{
    public AuthSessionState State = AuthSessionState.Unauthenticated;
    public UserDto? User { get; set; }
    public string BaseUrl { get; set; } = "http://test.invalid/";
    private event EventHandler<AuthSessionStateChangedEventArgs>? Changed;
    private readonly AuthTokens tokens = new("test", "test", DateTimeOffset.UtcNow.AddHours(1), DateTimeOffset.UtcNow.AddDays(1));
    private WorkspaceDto workspace = new(Guid.NewGuid(), Guid.NewGuid(), "Test workspace", WorkspaceState.Running, DateTimeOffset.UtcNow, null);
    private SessionDto session = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, SessionStatus.Active, Guid.NewGuid(), "test", DateTimeOffset.UtcNow);
    public void LoginForSettings()
    {
        User = new(workspace.UserId, "fixture", RelaxKonOS.Protocol.Common.HostPlatformKind.Linux, "fixture", DateTimeOffset.UtcNow, null);
        session = session with { Id = Guid.NewGuid(), WorkspaceId = workspace.Id, UserId = workspace.UserId };
        State = AuthSessionState.Authenticated;
        Changed?.Invoke(this, new(State));
    }
    public void SwitchWorkspace() { workspace = workspace with { Id = Guid.NewGuid() }; Changed?.Invoke(this, new(State)); }
    public void Logout() { State = AuthSessionState.Unauthenticated; Changed?.Invoke(this, new(State)); }
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method!.Name == "add_StateChanged") { Changed += (EventHandler<AuthSessionStateChangedEventArgs>)args![0]!; return null; }
        if (method.Name == "remove_StateChanged") { Changed -= (EventHandler<AuthSessionStateChangedEventArgs>)args![0]!; return null; }
        return method.Name switch
        {
            "get_State" => State, "get_ServiceId" => "test-service", "get_EffectiveBaseUrl" => BaseUrl,
            "get_Tokens" => tokens, "get_CurrentWorkspace" => workspace, "get_CurrentSession" => session, "get_CurrentUser" => User,
            _ when method.Name.StartsWith("get_") => method.ReturnType.IsValueType ? Activator.CreateInstance(method.ReturnType) : null,
            _ => throw new InvalidOperationException(method.Name)
        };
    }
}
public class SettingsWindowHostService : DispatchProxy
{
    protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
    {
        "CaptureConnection" => new HostSettingsConnection("test-service", Guid.Empty, Guid.Empty),
        "CatalogAsync" => Task.FromResult(new SettingsCatalogSnapshot([], DateTimeOffset.UtcNow)),
        "IsCurrent" => true,
        _ => throw new InvalidOperationException("Unexpected host call: " + method.Name)
    };
}
internal sealed class SettingsWindowPreferences : IWorkspaceSettingsService
{
    public WorkspacePreferencesDto? Submitted { get; private set; }
    public TaskCompletionSource<WorkspacePreferencesDto> Pending = new();
    public WorkspacePreferencesDto Value = WorkspacePreferencesDto.Default;
    public Task<WorkspacePreferencesDto> GetAsync(string url, string token, Guid workspace, CancellationToken ct = default) => Task.FromResult(Value);
    public async Task<WorkspacePreferencesDto> SaveAsync(string url, string token, Guid workspace, WorkspacePreferencesDto value, CancellationToken ct = default)
    {
        Submitted = value;
        return Value = await Pending.Task.WaitAsync(ct);
    }
}
internal sealed class SettingsWindowShellCatalog : IShellCatalog
{
    public IReadOnlyList<ShellDescriptor> Available => BuiltInShells.All;
    public event EventHandler? Changed { add { } remove { } }
    public bool TryGet(string id, out ShellDescriptor descriptor)
    { descriptor = Available.FirstOrDefault(item => item.Id == id)!; return descriptor is not null; }
}
internal sealed class NoSettingsNetwork : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => throw new InvalidOperationException("Full Settings UI checks must not make HTTP requests.");
}

internal sealed class BreadcrumbApplication : RemoteApplicationBase
{
    public BreadcrumbApplication(string id, string name) => Manifest = new(new(id), name, "1.0.0", "⚙",
        RequestedPermissions: [RelaxKonOS.Core.Applications.AppPermissions.ServerMetricsRead]);
    public override ApplicationManifest Manifest { get; }
    public override void Activate(RelaxKonOS.AppSDK.AppContext context) { }
}

public class BreadcrumbPermissions : DispatchProxy
{
    private readonly Dictionary<(string App, string Permission), RelaxKonOS.AppSDK.AppPermissionStatus> _decisions = new();
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        var appId = ((RelaxKonOS.Core.Applications.AppId)args![0]!).Value;
        var permission = (string)args[1]!;
        var key = (appId, permission);
        if (method!.Name == "GetUserDecision") return _decisions.GetValueOrDefault(key, RelaxKonOS.AppSDK.AppPermissionStatus.Undecided);
        if (method.Name == "GetStatus") return _decisions.GetValueOrDefault(key, RelaxKonOS.AppSDK.AppPermissionStatus.Denied);
        if (method.Name == "SetStatus") { _decisions[key] = (RelaxKonOS.AppSDK.AppPermissionStatus)args[2]!; return null; }
        throw new NotSupportedException(method.Name);
    }
}
