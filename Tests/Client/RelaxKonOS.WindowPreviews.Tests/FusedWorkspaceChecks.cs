using RelaxKonOS.App.ProxyManager;
using RelaxKonOS.App.Tunnels;
using RelaxKonOS.App.ApplicationDeployments;
using RelaxKonOS.App.FileServices.Views;
using RelaxKonOS.App.FileServices;
using RelaxKonOS.App.Git.Views;
using RelaxKonOS.App.Git;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.App.WebServers;
using RelaxKonOS.App.Certificates;
using RelaxKonOS.App.Docker;
using System.Reflection;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.App.Docker.Views;
using RelaxKonOS.Client.Apps.Proxy;
using RelaxKonOS.App.ProxyManager.Views;
using RelaxKonOS.Client.Apps.Tunnels;
using RelaxKonOS.App.Tunnels.Views;
using RelaxKonOS.Client.Apps.PortForwarding;
using RelaxKonOS.App.PortForwarding;
using RelaxKonOS.App.PortForwarding.Views;
using RelaxKonOS.Client.Apps.WebServers;
using RelaxKonOS.App.WebServers.Views;
using RelaxKonOS.Client.Apps.Certificates;
using RelaxKonOS.App.Certificates.Views;
using RelaxKonOS.Client.Apps.ApplicationDeployments;
using RelaxKonOS.App.ApplicationDeployments.Views;
using RelaxKonOS.Client.Apps.FileServices;
using RelaxKonOS.Client.Apps.FileServices.Views;
using RelaxKonOS.App.Notepad;
using RelaxKonOS.App.ImageViewer;
using RelaxKonOS.Client.Apps.TaskManager;
using RelaxKonOS.App.TaskManager.ViewModels;
using RelaxKonOS.App.TaskManager.Views;
using RelaxKonOS.App.Browser.ViewModels;
using RelaxKonOS.App.Browser.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Client.Apps.Git;
using RelaxKonOS.Client.Controls;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.ViewModels.ServerCenter;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.App.ServerCenter.Views;
using RelaxKonOS.Protocol.Desktop;
using RelaxKonOS.Protocol.Workspace.SystemStyles;
using RelaxKonOS.WindowManager;
using CoreRect = RelaxKonOS.Core.Primitives.Rect;

internal static class FusedWorkspaceChecks
{
    public static void Run(ShellSettings settings, LocalizationService localization)
    {
        var original = settings.ToPreferences();
        var login = new LoginLocalizationService(new LocalLanguageStore());
        var server = new ServerCenterViewModel(null!, null!, null!, null!, new SshDesktopSession(null!, new RelaxKonOS.Client.Services.ShellSettings(null!)), null!, null!, login);
        var git = new GitClientViewModel(null!, EditorTestLabels.Git) { IsPickerMode = false };
        var serverView = new ServerCenterWorkspace(server);
        using var gitProject = new ProjectEditorViewModel(git, null!, null, true);
        var gitView = GitClientWorkspace.Create(git, gitProject);
        var auth = DispatchProxy.Create<IAuthSession, SiteEditorSession>();
        var permissions = DispatchProxy.Create<IAppPermissionScope, HeaderPreviewPermissions>();
        var proxyModel = new ProxyManagerViewModel(DispatchProxy.Create<IServerProxy, HeaderPreviewPermissions>(), (key, fallback) => ProxyManagerLocalization.Resolve(localization, key, fallback), false, false);
        using var tunnelModel = new TunnelManagerViewModel(null!, false, key => TunnelsLocalization.Resolve(RelaxKonOS.Client.App.Services.GetRequiredService<LocalizationService>(), key, key));
        using var forwardModel = new PortForwardingViewModel(new PortForwardingService(null!, new PortForwardingSettingsStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "unused-forward-settings.json"))), key => PortForwardingLocalization.Resolve(RelaxKonOS.Client.App.Services.GetRequiredService<LocalizationService>(), key, key));
        var dockerModel = new DockerManagerViewModel(DispatchProxy.Create<IServerDockerResources, HeaderPreviewPermissions>(), DockerLocalization.ForLanguage(RelaxKonOS.Client.App.Services.GetRequiredService<LocalizationService>()));
        var certificateModel = new CertificateManagerViewModel(null!, permissions, RelaxKonOS.Client.App.Services.GetRequiredService<LocalizationService>(), static () => true);
        var webModel = new WebServerManagerViewModel(null!, null!, new WebServerWindowConnection(auth), auth.CurrentServer?.Platform, permissions, null!, CurrentNginxChecks.Language);
        var deploymentModel = new ApplicationDeploymentsViewModel(null!, permissions, key => ApplicationDeploymentsLocalization.Resolve(RelaxKonOS.Client.App.Services.GetRequiredService<RelaxKonOS.Client.Services.LocalizationService>(), key, key));
        var filesModel = new FileServicesViewModel(null!, permissions, () => true, key => FileServicesLocalization.Resolve(localization, key));
        using var notepadModel = new NotepadViewModel(new NotepadText(RelaxKonOS.Client.App.Services.GetRequiredService<LocalizationService>()), null, null);
        using var imageModel = new ImageViewerViewModel(RelaxKonOS.Client.App.Services.GetRequiredService<LocalizationService>(), null);
        var tasksModel = new TaskManagerViewModel(null!, null!, new WebServerWindowConnection(auth), RelaxKonOS.Client.App.Services.GetRequiredService<LocalizationService>());
        var browserModel = new BrowserViewModel(DispatchProxy.Create<RelaxKonOS.AppSDK.IBrowserData, HeaderPreviewPermissions>());
        var browserView = new BrowserMainView { DataContext = browserModel };
        var canvas = new Canvas();
        var host = new Window { Width = 1100, Height = 800, Content = canvas };
        var manager = new RelaxKonOS.WindowManager.WindowManager();
        try
        {
            host.Show(); Pump(); manager.Attach(canvas); manager.SetHostBounds(new CoreRect(0, 0, 1100, 800));
            var serverWindow = manager.Create(new WindowCreateOptions(new AppId("test.server-center"), "Server center", serverView, new CoreRect(10, 10, 960, 640)));
            var gitWindow = manager.Create(new WindowCreateOptions(new AppId("test.git"), "Git", gitView, new CoreRect(10, 10, 960, 640)));
            serverView.AttachWindowHeader(serverWindow); gitView.BindWindow(gitWindow);
            git.IsBusy = true;
            Check(gitWindow.CanCloseAsync?.Invoke().GetAwaiter().GetResult() == false,
                "Git prevents closing the bound window while a Git operation is active.");
            git.IsBusy = false;
            var gitDialogs = new GitClientDialogs(new GitDialogPresenter(manager), EditorTestLabels.Git);
            var push = gitDialogs.ShowPushDialogAsync(gitWindow, git);
            Pump();
            var pushWindow = manager.Windows.Single(window => window.IsModalDialog);
            Check(pushWindow.View.Content is Control pushContent && pushContent.GetVisualDescendants().OfType<TextBlock>()
                .Any(text => text.Text == string.Format(EditorTestLabels.Git("git.dialog.push.n_commits_format"), git.PushCommitCount)),
                "The Git push dialog displays the application's localized commit count.");
            manager.ForceClose(pushWindow);
            Check(push.IsCompleted, "Closing the Git push dialog completes the presenter task.");
            var samples = new List<(ManagedWindow window, UserControl view, string name)> { (serverWindow, serverView, "server-center"), (gitWindow, gitView, "git") };
            Add(new DockerManagerWorkspace(dockerModel, new DockerProxyStatusViewModel(null!, DockerLocalization.ForLanguage(RelaxKonOS.Client.App.Services.GetRequiredService<LocalizationService>())), new DockerImageMirrorsViewModel(null!, DockerLocalization.ForLanguage(RelaxKonOS.Client.App.Services.GetRequiredService<LocalizationService>())), Done, Done, Done, Done, Done), "docker", (view, window) => view.AttachWindowHeader(window));
            Add(new ProxyManagerWorkspace(proxyModel), "proxy", (view, window) => view.AttachWindowHeader(window));
            var tunnelDefinitions = new TunnelDefinitionsView { DataContext = tunnelModel };
            Check(tunnelDefinitions.FindControl<DataGrid>("DefinitionsGrid")?.Columns.OfType<DataGridTextColumn>()
                .Single(column => column.SortMemberPath == "State").Binding is Avalonia.Data.Binding { Converter: not null },
                "The migrated tunnel definitions grid binds a localized state column.");
            var tunnelView = new TunnelManagerView { DataContext = tunnelModel };
            Add(tunnelView, "tunnels", (view, window) => view.AttachWindowHeader(window));
            Pump();
            var tunnelToggle = tunnelView.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().Single();
            var tunnelLog = tunnelView.GetVisualDescendants().OfType<TextBox>().Single();
            Check(!tunnelLog.IsEffectivelyVisible && Equals(tunnelToggle.Content, LocalizedText.Get("common.operation_log")),
                "The migrated tunnel log starts collapsed and resolves its toggle label.");
            tunnelModel.IsBusy = true;
            tunnelModel.StatusText = new(() => "Applying tunnel");
            tunnelToggle.IsChecked = true;
            Pump();
            Check(tunnelLog.IsEffectivelyVisible && tunnelLog.Text?.Contains("Applying tunnel", StringComparison.Ordinal) == true,
                "The migrated tunnel workspace can show an in-flight operation log.");
            tunnelToggle.IsChecked = false;
            tunnelModel.IsBusy = false;
            Add(new PortForwardingMainView { DataContext = forwardModel }, "port-forwarding", (view, window) => view.AttachWindowHeader(window));
            Add(WebServerManagerWorkspace.Create(webModel), "webservers", (view, window) => view.AttachWindowHeader(window));
            Add(CertificateManagerWorkspace.Create(certificateModel, Done, Done, () => { }), "certificates", (view, window) => view.AttachWindowHeader(window));
            Add(ApplicationDeploymentsWorkspace.Create(deploymentModel), "application-deployments", (view, window) => view.AttachWindowHeader(window));
            Add(new FileServicesWorkspace(filesModel), "file-services", (view, window) => view.AttachWindowHeader(window));
            Add(new NotepadView { DataContext = notepadModel }, "notepad", (view, window) => view.AttachWindowHeader(window));
            Add(new ImageViewerView { DataContext = imageModel }, "imageviewer", (view, window) => view.AttachWindow(window));
            Add(new TaskManagerMainView { DataContext = tasksModel }, "taskmanager", (view, window) => view.AttachWindowHeader(window));
            Add(browserView, "browser", (view, window) => view.AttachWindowHeader(window));

            void Add<T>(T view, string name, Action<T, ManagedWindow> attach) where T : UserControl
            {
                var window = manager.Create(new WindowCreateOptions(new AppId("test." + name), name, view, new CoreRect(10, 10, 960, 640)));
                attach(view, window); samples.Add((window, view, name));
            }
            static Task Done() => Task.CompletedTask;
            foreach (var style in new[] { SystemStyleIds.WindowsLike, SystemStyleIds.MacOsLike, SystemStyleIds.UbuntuLike })
            foreach (var dark in new[] { false, true })
            foreach (var language in new[] { "zh-CN", "en-US", "ja-JP" })
            foreach (var width in new[] { 960, 640, 320 })
            foreach (var (window, view, name) in samples)
            {
                settings.SystemStyleId = style; settings.Appearance = settings.Appearance with { Mode = dark ? ThemeKind.Dark : ThemeKind.Light }; settings.Language = language;
                foreach (var sample in samples) sample.window.View.IsVisible = ReferenceEquals(sample.window, window);
                window.View.Width = width; window.Info.Bounds = new CoreRect(10, 10, width, 640); Pump(); host.UpdateLayout(); Pump();
                using var frame = host.CaptureRenderedFrame();
                Check(window.View.HasTitleBarContent, $"{name}: no fused header.");
                if (name is not ("browser" or "notepad"))
                {
                    Check(window.View.HeaderLeading is Image { Source: not null }, $"{name}: workspace icon binding was lost after reparenting.");
                    Check(name == "git"
                        ? gitView.FindControl<TextBlock>("ProjectNameLabel") is { Text.Length: > 0 }
                        : window.View.HeaderCenter is TextBlock { Text.Length: > 0 }, $"{name}: workspace title binding was lost after reparenting.");
                }
                if (view.FindControl<Grid>("HeaderHost") is { } oldHeader && name != "application-deployments")
                    Check(oldHeader.Bounds.Height < 1, $"{name}: duplicate header row.");
                Check(!view.GetVisualDescendants().Any(child => child is Control control && control.Classes.Contains("app-header")),
                    $"{name}: duplicate identity bar remains.");
                if (view is GitClientWorkspace projectWorkspace)
                {
                    var editorContent = projectWorkspace.EditorView.FindControl<Grid>("EditorContentGrid")!;
                    Check(projectWorkspace.EditorView.Bounds.Width > Math.Min(200, view.Bounds.Width - 20),
                        "git: the project editor lost its content viewport.");
                    if (view.Bounds.Width < 620)
                        Check(editorContent.ColumnDefinitions[1].Width.Value == 0, "git: project tree still consumes the narrow editor viewport.");
                }
                else if (view is TaskManagerMainView tasks)
                {
                    var content = tasks.FindControl<Grid>("WorkspaceBody")!;
                    var navigation = tasks.FindControl<Border>("NavigationPanel")!;
                    var top = view.Bounds.Width < 916;
                    Check(content.Bounds.Height > 0 && navigation.Bounds.Height > 0 &&
                        (top ? content.Bounds.Y >= navigation.Bounds.Bottom - 1 &&
                               content.Bounds.Width >= view.Bounds.Width - 1
                             : navigation.Bounds.Width > 0 && content.Bounds.X >= navigation.Bounds.Right - 1 &&
                               content.Bounds.Right >= view.Bounds.Width - 1),
                        $"{name}/{width}: task navigation must leave the remaining viewport to the content.");
                }
                else if (view.FindControl<Grid>("WorkspaceBody") is { } body)
                {
                    Check(body.ColumnDefinitions.Count == (view.Bounds.Width < 620 ? 1 : 2), $"{name}: sidebar still consumes the narrow content viewport.");
                    if (view.Bounds.Width >= 620 && body.Children.OfType<Button>().Any(b => b.Name == "CompactWorkspaceMenu"))
                    {
                        var sidebar = body.Children.OfType<Control>().First(c => Grid.GetColumn(c) == 0);
                        Check(sidebar.Bounds.Width > 0 && body.ColumnDefinitions[0].ActualWidth > 0 &&
                            body.Children.OfType<Control>().Where(c => Grid.GetColumn(c) == 1 && c.IsVisible)
                                .All(c => c.Bounds.Height <= body.Bounds.Height + 1 && c.Bounds.X >= sidebar.Bounds.Right - 1),
                            $"{name}/{width}: restoring the sidebar must also restore the content viewport.");
                    }
                }
                var controls = window.View.GetVisualDescendants().OfType<Grid>().Single(control => control.Name == "PART_WindowControls");
                var title = window.View.HeaderCenter ?? window.View.HeaderTabs!;
                var rect = new Rect(title.TranslatePoint(default, window.View)!.Value, title.Bounds.Size);
                Check(rect.Intersect(new Rect(controls.TranslatePoint(default, window.View)!.Value, controls.Bounds.Size)).Width <= 1,
                    $"{name}/{style}/{language}/{width}: title overlaps caption controls.");
                foreach (var slot in new[] { window.View.HeaderLeading, window.View.HeaderCenter, window.View.HeaderTrailing, window.View.HeaderTabs, window.View.HeaderToolbar }.OfType<Control>())
                foreach (var action in slot.GetVisualDescendants().OfType<Button>().Concat(slot is Button self ? [self] : Array.Empty<Button>())
                    .Where(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && button.Bounds.Width > 0))
                {
                    if (action.GetVisualAncestors().OfType<ListBoxItem>().FirstOrDefault() is { IsSelected: false }) continue;
                    var point = action.TranslatePoint(new Point(action.Bounds.Width / 2, action.Bounds.Height / 2), window.View)!.Value;
                    var hit = window.View.GetVisualAt(point);
                    Check(ReferenceEquals(hit, action) || hit?.GetVisualAncestors().Contains(action) == true,
                        $"{name}/{style}/{width}: header button {action.Name} is covered by {hit?.GetType().Name}.");
                }
                if (language == "en-US" && width is 960 or 320)
                {
                    var directory = Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "fused-workspaces"); Directory.CreateDirectory(directory);
                    using var image = new RenderTargetBitmap(new PixelSize(width + 20, 660)); image.Render(host);
                    image.Save(Path.Combine(directory, $"{name}-{style}-{(dark ? "dark" : "light")}-{width}.png"), new PngBitmapEncoderOptions());
                }
            }
            git.IsPickerMode = true; Pump(); Check(!gitWindow.View.HasTitleBarContent, "Git picker retained application chrome.");
            git.IsPickerMode = false; Pump(); Check(gitWindow.View.HasTitleBarContent, "Git repository did not restore fused chrome.");
            git.Status = new RelaxKonOS.Protocol.Git.GitStatusDto(new string('a', 64), "review/main", [], [], [], [], "review"); Pump();
            Check(gitWindow.View.HeaderCenter!.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == "review/main"),
                "Detached Git branch badge did not follow the repository status binding.");
            Check(gitView.FindControl<Button>("RefreshButton")!.Command == gitProject.RefreshCommand,
                "Detached Git refresh button lost its command binding.");
            var identity = gitView.FindControl<WorkspaceWindowHeader>("Header")!;
            identity.Title = "Updated identity"; Pump();
            Check(gitView.FindControl<TextBlock>("ProjectNameLabel")!.Text == "Updated identity", "Detached title no longer follows identity changes.");
            gitView.AttachWindowHeader(gitWindow); Pump();
            Check(gitView.FindControl<TextBlock>("ProjectNameLabel")!.Text == "Updated identity", "Repeated header attachment changed bindings.");
            serverWindow.View.IsVisible = true; gitWindow.View.IsVisible = false;
            var compactNavigation = serverView.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "CompactWorkspaceMenu");
            compactNavigation.Flyout!.ShowAt(compactNavigation); Pump();
            var menu = (MenuFlyout)compactNavigation.Flyout;
            Check(menu.Items.Count == 3 && menu.Items.OfType<MenuItem>().All(item => item.Header is string { Length: > 0 }), "Compact workspace navigation lost localized page entries.");
            menu.Items.OfType<MenuItem>().Last().RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent)); Pump();
            Check(serverView.FindControl<ContentControl>("ContentHost")!.Content is ServerCenterHistoryPage, "Compact navigation did not invoke the existing page action.");
            Console.WriteLine("PASS: 14 fused application views in 3 recipes, themes, languages and widths; Git picker transitions and detached bindings.");
        }
        finally { browserView.ClosePlatformBrowser(); host.Close(); tasksModel.DisposeAsync().AsTask().GetAwaiter().GetResult(); settings.Apply(original); Pump(); }
    }
    private sealed class GitDialogPresenter(IWindowManager windows) : IGitDialogPresenter
    {
        public Task<TResult?> ShowDialogAsync<TResult>(ManagedWindow owner, string title,
            Func<ModalDialog<TResult>, Control> content, RelaxKonOS.Core.Primitives.Size preferredSize) =>
            windows.ShowDialogAsync(owner, title, content, preferredSize);
    }

    private static void Pump() => Dispatcher.UIThread.RunJobs();
    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}

public class HeaderPreviewPermissions : DispatchProxy
{
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        var type = method!.ReturnType;
        if (type == typeof(bool)) return false;
        if (type == typeof(Task)) return Task.FromException(new HttpRequestException("Offline preview fixture."));
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Task<>))
        {
            if (method.Name == "GetTrafficAsync") return Task.FromResult(new RelaxKonOS.Protocol.Proxy.ProxyTrafficDto(0, 0, 0, 0, 0));
            return typeof(Task).GetMethods().Single(candidate => candidate.Name == nameof(Task.FromException) && candidate.IsGenericMethod)
                .MakeGenericMethod(type.GetGenericArguments()[0]).Invoke(null, [new HttpRequestException("Offline preview fixture.")]);
        }
        return type.IsValueType ? Activator.CreateInstance(type) : null;
    }
}
