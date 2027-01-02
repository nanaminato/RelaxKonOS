using System.Diagnostics;
using RelaxKonOS.Protocol.SystemMonitor;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Deployment;
using System.Reflection;
using System.Runtime.Loader;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Developer;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.Services.VirtualSystemDrive;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Runtime;
using WindowManager = RelaxKonOS.WindowManager.WindowManager;

internal static class ExamplePackageChecks
{
    internal enum Official { None, TaskManager, Certificates }

    private sealed class PreviewPermissions(IAppPermissionManager permissions) : IAppPermissionRequestService
    {
        public AppId? Opened { get; private set; }
        public AppPermissionStatus GetStatus(AppId id, string permission) =>
            permissions.IsGranted(id, permission) ? AppPermissionStatus.Granted : AppPermissionStatus.Denied;
        public Task<AppPermissionStatus> RequestAsync(AppId id, string permission, CancellationToken token = default) =>
            Task.FromResult(AppPermissionStatus.Denied);
        public Task RequestUndecidedAsync(AppId id, CancellationToken token = default) => Task.CompletedTask;
        public Task OpenSettingsAsync(AppId id) { Opened = id; return Task.CompletedTask; }
    }

    private sealed class SilentLease(string path, string expectedFile) : IExternalMediaService, IExternalMediaLease
    {
        public Uri PlaybackUri { get; } = new(path);
        public DateTimeOffset ExpiresAt => DateTimeOffset.MaxValue;
        public int Requests { get; private set; }
        public int Releases { get; private set; }
        public Task<ExternalMediaLeaseResult> OpenPlaybackAsync(string file, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (file != expectedFile) throw new InvalidOperationException("Unexpected media path.");
            Requests++;
            return Task.FromResult(new ExternalMediaLeaseResult(AppCapabilityResult.Succeeded, this));
        }
        public ValueTask DisposeAsync() { Releases++; return ValueTask.CompletedTask; }
    }

    private sealed class OfflineHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            throw new InvalidOperationException("The package preview must remain offline.");
    }

    // Windows keeps loaded DLLs locked until the preview host exits.
    public static void RunIsolated(params string[] archives) => LaunchWorker("--example-packages-worker", archives);
    public static void RunCertificates(string archive) => LaunchWorker("--certificates-package-worker", [archive]);
    public static void RunTaskManager(string archive) => LaunchWorker("--task-manager-package-worker", [archive]);
    public static void RunNativeVideo(string archive) => LaunchWorker("--native-video-worker", [archive]);

    private static void LaunchWorker(string worker, string[] archives)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Missing test host.");
        var start = new ProcessStartInfo(executable) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(ExamplePackageChecks).Assembly.Location);
        var root = Directory.CreateTempSubdirectory("RelaxKonOS-example-");
        try
        {
            start.ArgumentList.Add(worker);
            start.ArgumentList.Add(root.FullName);
            foreach (var archive in archives) start.ArgumentList.Add(Path.GetFullPath(archive));
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start the preview host.");
            // Forward diagnostics as they arrive instead of printing all errors after uninstall.
            process.OutputDataReceived += (_, e) => { if (e.Data is not null) Console.WriteLine(e.Data); };
            process.ErrorDataReceived += (_, e) => { if (e.Data is not null) Console.Error.WriteLine(e.Data); };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            process.WaitForExit();
            if (process.ExitCode != 0) throw new InvalidOperationException($"Package check failed ({process.ExitCode}).");
        }
        finally { root.Delete(recursive: true); }
        Console.WriteLine("PASS: removed the temporary package drive after host exit.");
    }

    public static void Run(ShellSettings settings, ISystemLanguage language, string root, string[] archives, bool nativeVideo = false, Official official = Official.None)
    {
        var task = CheckAsync(settings, language, root, archives, nativeVideo, official);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        _ = task.ContinueWith(_ => timeout.Cancel(), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        if (!task.IsCompleted) Dispatcher.UIThread.MainLoop(timeout.Token);
        if (!task.IsCompleted) throw new TimeoutException("Example package launch timed out.");
        task.GetAwaiter().GetResult();
    }

    private static async Task CheckCertificateList(Control view, Window host, CertificateEditorClient server)
    {
        T Find<T>(string name) where T : Control =>
            view.GetVisualDescendants().OfType<T>().Single(control => control.Name == name);
        async Task Click(string name)
        {
            var button = Find<Button>(name);
            if (!button.IsEffectivelyVisible || !button.IsEffectivelyEnabled)
                throw new InvalidOperationException($"Unavailable certificate action: {name}");
            button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
        }
        await Click("ShowListButton");
        var search = Find<TextBox>("CertificateSearch");
        var grid = Find<DataGrid>("CertificatesGrid");
        bool HasDomain(string label) => grid.GetVisualDescendants().OfType<TextBlock>()
            .Any(block => block.IsEffectivelyVisible && block.Text == label);
        search.Text = " ALIAS1 second ";
        await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
        if (!grid.ItemsSource.Cast<CertificateDto>().SequenceEqual(server.Rows.Skip(1)) ||
            !HasDomain("alias1.test · second.example.test"))
            throw new InvalidOperationException("Installed certificate search did not explain the alternate domain match.");
        search.Text = "second.example.test";
        await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
        if (!grid.ItemsSource.Cast<CertificateDto>().SequenceEqual(server.Rows.Skip(1)) || !HasDomain("second.example.test"))
            throw new InvalidOperationException("Installed certificate search did not isolate the second row.");
        await Click("OverviewButton");
        await Click("ListButton");
        if (search.Text != "second.example.test")
            throw new InvalidOperationException("Sidebar navigation lost the installed certificate filter.");
        search.Text = "absent.example.test";
        await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
        if (grid.IsEffectivelyVisible) throw new InvalidOperationException("An empty filter left the table visible.");
        await Click("OverviewButton");
        var overview = Find<Button>("ShowListButton").GetVisualAncestors().OfType<UserControl>().First();
        var refresh = overview.GetVisualDescendants().OfType<Button>().Single(button => button.Command != null);
        server.Rows = [server.Rows[1]];
        refresh.Command!.Execute(null);
        await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
        var titles = overview.GetVisualDescendants().OfType<TextBlock>().Select(block => block.Text).ToArray();
        if (titles.Contains("first.example.test") || !titles.Contains("second.example.test"))
            throw new InvalidOperationException("Installed expiry overview retained a removed certificate.");
        await Click("ShowListButton");
        if (!string.IsNullOrEmpty(search.Text) || !grid.IsEffectivelyVisible ||
            !grid.ItemsSource.Cast<CertificateDto>().SequenceEqual(server.Rows) || grid.SelectedItem != null || server.Calls != 0)
            throw new InvalidOperationException("View all failed to restore the current read-only certificate list.");
        Console.WriteLine("PASS: installed certificate filters, overview refresh and View all with read-only access.");
    }

    // Exercise the installed view without connecting to a server or granting process permissions.
    private static async Task CheckTaskManagerSamples(Control view, Window host)
    {
        var model = view.DataContext ?? throw new InvalidOperationException("Missing installed Task Manager model.");
        var type = model.GetType();
        if (type.Assembly != view.GetType().Assembly)
            throw new InvalidOperationException("Task Manager model did not come from the installed assembly.");
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        type.GetProperty("Info")!.SetValue(model, new PerformanceInfoDto(new("CPU", 1, 1, null, null),
            new(100, null), [], [], [], new(false, false, false, false, false, false, false, false)));
        type.GetMethod("BuildPerformanceItems", flags)!.Invoke(model, null);
        var apply = type.GetMethod("ApplySnapshot", flags)!;
        var start = DateTimeOffset.UtcNow.AddMinutes(-5);
        async Task Sample(long sequence, double cpu, string? error)
        {
            var sample = new PerformanceRealtimeSnapshotDto(sequence, start.AddSeconds(sequence),
                new(cpu, null, null, null, null, [], null), new(100, 20, 80, null, null, null, null),
                [], [], [], 10, new(false, start, error));
            apply.Invoke(model, [sample, false]);
            await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
        }
        bool Displays(string text) => view.GetVisualDescendants().OfType<TextBlock>()
            .Any(block => block.IsEffectivelyVisible && block.Bounds.Width > 0 && block.Text?.Contains(text) == true);
        await Sample(1, 99, "private sampler detail");
        if (!Displays("Sampler error") || !Displays(start.LocalDateTime.ToString("HH:mm:ss")) ||
            Displays("private sampler detail") || Displays("99%"))
            throw new InvalidOperationException("Installed sampler error did not replace live readings.");
        await Sample(2, 40, null);
        if (Displays("Sampler error") || !Displays("40%"))
            throw new InvalidOperationException("Installed Task Manager did not recover its CPU reading.");
        Console.WriteLine("PASS: installed Task Manager renders sample failure, last success and recovery.");
    }

    private static async Task CheckAsync(ShellSettings settings, ISystemLanguage language, string root, string[] archives, bool nativeVideo, Official official)
    {
        using var services = new ServiceCollection().BuildServiceProvider();
        var windows = new WindowManager();
        var apps = new ApplicationManager(windows, services);
        var permissions = new RoappCatalogChecks.Permissions
        {
            Grant = (id, permission) => official == Official.Certificates && id.Value == "relaxkonos.certificates" &&
                permission == RelaxKonOS.Core.Applications.AppPermissions.ServerCertificatesRead
        };
        var auth = official == Official.TaskManager ? WorkspaceRecoveryChecks.Login()
            : DispatchProxy.Create<IAuthSession, EventAlertsAuthFixture>();
        IServerCertificates? certificates = null;
        if (official == Official.Certificates)
        {
            ((EventAlertsAuthFixture)(object)auth).Server = new(RelaxKonOS.Protocol.Common.HostPlatformKind.Linux,
                [RelaxKonOS.Protocol.Common.ServerCapabilities.Certificates]);
            certificates = DispatchProxy.Create<IServerCertificates, CertificateEditorClient>();
            var now = DateTimeOffset.UtcNow;
            ((CertificateEditorClient)(object)certificates).Rows = new[] { "first.example.test", "second.example.test" }
                .Select((domain, index) => new CertificateDto(Guid.NewGuid(), domain, [domain, $"alias{index}.test"], null,
                    null, null, now, now.AddDays(10 + index), CertificateStatus.Active, CertificateChallengeType.Dns01,
                    CertificateKeyAlgorithm.EcdsaP256, null, null, null, null, now, now)).ToArray();
        }
        var memory = new UsageMemoryStore(Path.Combine(root, "memory.json"));
        var ssh = new SshDesktopSession(null!, settings, root);
        using var http = new HttpClient(new OfflineHandler());
        var requests = new PreviewPermissions(permissions);
        var context = new ExternalAppContextFactory(permissions, requests, language, settings, null!, auth, null!,
            windows, new RelaxKonOS.Client.Apps.TaskManager.TaskManagerClient(http, auth), new ExplorerClient(http, auth, memory), ssh, new SshExplorerClient(ssh),
            DispatchProxy.Create<ISettingsNavigation, UnusedPreviewServices>(), null!, null!, apps, memory,
            null!, null!, null!, null!, certificates: certificates);
        var packages = new DeveloperPackageManager(apps, context, windows, permissions,
            new RoappCatalogChecks.Diagnostics(), new VirtualSystemDrive(Path.Combine(root, "drive")), official != Official.None ? Path.GetDirectoryName(archives.Single())! : root);
        var canvas = new Canvas();
        var host = new Window { Width = 1100, Height = 800, Content = canvas, Topmost = nativeVideo, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        try
        {
            host.Show();
            windows.Attach(canvas);
            windows.SetHostBounds(new RelaxKonOS.Core.Primitives.Rect(0, 0, 1100, 800));
            if (official == Official.Certificates)
            {
                await Verify(archives.Single(), "relaxkonos.certificates", "ShowListButton");
                return;
            }
            if (official == Official.TaskManager)
            {
                settings.Language = "en-US";
                await Verify(archives.Single(), "relaxkonos.taskmanager", "WorkspaceBody");
                return;
            }
            if (archives.Length == 1)
            {
                settings.Language = "zh-CN";
                await Verify(archives[0], "com.relaxkonos.example.video-player", "OpenVideo");
                return;
            }
            await Verify(archives[0], "com.relaxkonos.example.image-viewer", "EmptyHint");
            await Verify(archives[1], "com.relaxkonos.example.server-monitor", "OpenPermissions");
            await Verify(archives[2], "com.relaxkonos.example.help-center", "GuideBack");
            if (apps.Activate(new AppActivationRequest(new Uri("help://guide/docker/install"))).Status != AppActivationStatus.NoHandler ||
                windows.Windows.Count != 0)
                throw new InvalidOperationException("Uninstalled Help Center retained a URI handler.");
        }
        finally
        {
            foreach (var window in windows.Windows.ToArray()) windows.ForceClose(window);
            host.Close();
        }

        static string LocalPath(string path) => OperatingSystem.IsWindows() && path.StartsWith(@"\\?\", StringComparison.Ordinal)
            ? path[4..] : path;

        async Task Verify(string path, string id, string expected)
        {
            await using var archive = File.OpenRead(path);
            var installed = official != Official.None
                ? await packages.InstallOfficialAsync(archive, path, id,
                    (await packages.InspectAsync(path, CancellationToken.None)).Item2!, null, CancellationToken.None,
                    verifyDeployment: official == Official.Certificates ? (manifest, token) =>
                    {
                        token.ThrowIfCancellationRequested();
                        var module = new DeploymentPackageKey(DeploymentPackageKind.ServerModule, id);
                        var expectedModule = new DeploymentRequirement(module,
                            Capability: RelaxKonOS.Protocol.Common.ServerCapabilities.Certificates);
                        if (manifest.Dependencies?.Required is not [var required] || required != expectedModule ||
                            auth.CurrentServer?.Capabilities.Contains(required.Capability!) != true)
                            throw new InvalidOperationException("The offline certificate fixture cannot satisfy the package dependencies.");
                        Console.WriteLine("Using a simulated certificate module deployment receipt for the isolated UI test.");
                        return Task.FromResult(new AppDeploymentReceipt(Guid.NewGuid(), null));
                    } : null)
                : await packages.InstallAsync(archive, launch: false);
            if (installed.Id != id || windows.Windows.Count != 0 || !await packages.LaunchAsync(id))
                throw new InvalidOperationException($"Failed to install and start {id}.");
            await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
            var window = windows.Windows.Single();
            var view = (Control)window.View.Content!;
            if (expected == "OpenVideo")
                view = view.GetVisualDescendants().OfType<UserControl>().Single(control => control.GetType().Name == "VideoPlayerHomeView");
            var assembly = view.GetType().Assembly;
            if (AssemblyLoadContext.GetLoadContext(assembly)?.IsCollectible != true ||
                !LocalPath(assembly.Location).StartsWith(Path.TrimEndingDirectorySeparator(LocalPath(installed.InstallationPath))
                    + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidOperationException($"Unexpected view for {id}: {assembly.Location} under {installed.InstallationPath}, collectible={AssemblyLoadContext.GetLoadContext(assembly)?.IsCollectible}");
            if (view.GetVisualDescendants().OfType<Control>().SingleOrDefault(item => item.Name == expected) is not { IsEffectivelyVisible: true, Bounds.Width: > 0, Bounds.Height: > 0 })
                throw new InvalidOperationException($"Missing visible {expected} in {id}.");
            if (official == Official.Certificates)
                await CheckCertificateList(view, host, (CertificateEditorClient)(object)certificates!);
            if (official == Official.TaskManager)
            {
                var metadata = System.Text.Json.Nodes.JsonNode.Parse(
                    File.ReadAllBytes(Path.Combine(installed.InstallationPath, "manifest.json")))!;
                var entry = (IExternalRemoteApplication)Activator.CreateInstance(
                    assembly.GetType(metadata["entryType"]!.GetValue<string>(), throwOnError: true)!)!;
                if (entry.Manifest.Version != metadata["version"]!.GetValue<string>())
                    throw new InvalidOperationException("Installed Task Manager version differs from its package.");
                await CheckTaskManagerSamples(view, host);
            }
            if (expected == "EmptyHint" && (view.FindControl<TextBlock>(expected)?.Text is not { Length: > 0 } ||
                view.FindControl<LayoutTransformControl>("OrientedImage") is null))
                throw new InvalidOperationException("Expected the current image viewer with rotation and an empty-state message.");
            if (expected == "EmptyHint")
            {
                view.Width = 320;
                view.Height = 220;
                host.UpdateLayout();
                var more = view.FindControl<Button>("ViewerMore")!;
                var flyout = (MenuFlyout)more.Flyout!;
                flyout.ShowAt(more);
                await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
                var restore = view.FindControl<MenuItem>("ResetRotationAction")!;
                foreach (var (locale, label) in new[] { ("en-US", "Restore original orientation"), ("ja-JP", "元の向きに戻す"), ("zh-CN", "恢复原始方向") })
                {
                    settings.Language = locale;
                    await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
                    if (!flyout.IsOpen || restore.IsEffectivelyEnabled || !Equals(restore.Header, label))
                        throw new InvalidOperationException($"Installed rotation reset in {locale}: {restore.Header}.");
                }
                Console.WriteLine("PASS: Installed rotation reset stays disabled and follows language changes.");
                var zoom = view.FindControl<MenuItem>("ZoomLevels")!;
                var levels = zoom.Items.OfType<MenuItem>().ToArray();
                if (!flyout.IsOpen || zoom.IsEffectivelyEnabled || levels.Any(item => item.IsChecked || item.ToggleType != MenuItemToggleType.Radio) ||
                    !levels.Select(item => item.Header?.ToString()).SequenceEqual(new[] { "25%", "50%", "75%", "100%", "150%", "200%", "300%", "400%" }))
                    throw new InvalidOperationException("Installed image viewer must disable all zoom presets until an image opens.");
                flyout.Hide();
                Console.WriteLine("PASS: Installed image viewer exposes eight inactive zoom presets before opening.");
                var open = view.FindControl<Button>("OpenImage")!;
                var access = view.FindControl<Button>("ImagePermissions")!;
                if (!open.Focus() || access.IsEffectivelyVisible || !open.Classes.Contains("primary"))
                    throw new InvalidOperationException("Installed image viewer did not offer the open action.");
                host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
                if (!access.IsEffectivelyVisible || !access.Classes.Contains("primary") || open.Classes.Contains("primary") ||
                    requests.Opened != null || !access.Focus())
                    throw new InvalidOperationException("Image permission denial must offer explicit recovery.");
                host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                if (requests.Opened != new AppId(id)) throw new InvalidOperationException("Image permissions targeted another app.");
            }
            if (expected == "OpenPermissions")
            {
                foreach (var (locale, cpu, memoryLabel, network) in new[]
                {
                    ("en-US", "CPU usage", "Memory usage", "Network throughput"),
                    ("ja-JP", "CPU 使用率", "メモリ使用率", "ネットワーク速度"),
                    ("zh-CN", "CPU 使用率", "内存使用率", "网络吞吐量")
                })
                {
                    settings.Language = locale;
                    await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
                    foreach (var (key, label) in new[] { ("Cpu", cpu), ("Memory", memoryLabel), ("Network", network) })
                    {
                        var chart = view.FindControl<Control>(key + "Chart")!;
                        var reading = view.FindControl<Button>(key + "Reading")!;
                        var chartPeer = Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(chart)!;
                        var buttonPeer = Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(reading)!;
                        var value = ((TextBlock)reading.Content!).Text;
                        if (string.IsNullOrWhiteSpace(value) || chartPeer.GetName() != $"{label} · {value}" ||
                            buttonPeer.GetName() != chartPeer.GetName() || string.IsNullOrWhiteSpace(buttonPeer.GetHelpText()) ||
                            chartPeer.GetHelpText()?.Contains("Enter") != true)
                            throw new InvalidOperationException($"Installed {locale} {key} chart: {chartPeer.GetName()}.");
                    }
                }
                Console.WriteLine("PASS: Installed chart labels track the visible readings in three languages.");
                var auto = view.FindControl<CheckBox>("AutoRefreshToggle")!;
                if (!auto.IsEffectivelyVisible || auto.IsChecked != true || !auto.Focus())
                    throw new InvalidOperationException("Installed monitor must start with automatic refresh enabled.");
                host.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
                host.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
                if (auto.IsChecked != false) throw new InvalidOperationException("Space did not pause the installed monitor.");
                var permissions = view.FindControl<Button>(expected)!;
                if (!permissions.Focus() || requests.Opened == new AppId(id))
                    throw new InvalidOperationException("Monitor permissions must wait for explicit activation.");
                host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
                if (requests.Opened != new AppId(id))
                    throw new InvalidOperationException("Monitor permission recovery targeted another app.");
                host.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
                host.KeyRelease(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
                var filter = view.FindControl<TextBox>("DeviceFilter")!;
                if (!filter.IsFocused) throw new InvalidOperationException("Installed monitor search did not receive focus.");
                host.KeyTextInput("disk 1");
                await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
                var clear = view.FindControl<Button>("ClearDeviceFilter")!;
                if (!clear.IsEffectivelyVisible || filter.Text != "disk 1")
                    throw new InvalidOperationException("Installed monitor did not expose its inline clear command.");
                host.KeyPress(Key.Escape, default, PhysicalKey.Escape, null);
                host.KeyRelease(Key.Escape, default, PhysicalKey.Escape, null);
                if (!filter.IsFocused || !string.IsNullOrEmpty(filter.Text))
                    throw new InvalidOperationException("First Escape must clear the filter before leaving search.");
                host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                if (!permissions.IsFocused)
                    throw new InvalidOperationException("Installed monitor failed to restore focus after search.");
            }
            if (expected == "OpenVideo" && !nativeVideo)
            {
                view.Width = 320;
                view.Height = 180;
                host.UpdateLayout();
                var packageDir = Path.GetDirectoryName(assembly.Location)!;
                foreach (var culture in new[] { "zh-CN", "en-US", "ja-JP" })
                {
                    var resourcePath = Path.Combine(packageDir, "Localization", culture + ".json");
                    var labels = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllBytes(resourcePath))!["strings"]!;
                    foreach (var key in new[] { "command.speed", "status.speed_failed", "command.show_remaining" })
                        if (string.IsNullOrWhiteSpace(labels[key]?.GetValue<string>()))
                            throw new InvalidOperationException($"Missing {culture} playback label {key}.");
                }
                var playback = (Control)Activator.CreateInstance(assembly.GetType(
                    "RelaxKonOS.Examples.VideoPlayer.Views.VideoPlayerView", throwOnError: true)!)!;
                var speed = playback.FindControl<Button>("PlaybackSpeed")!;
                if (speed.Flyout is not MenuFlyout menu || !menu.Items.OfType<MenuItem>().Select(item => item.Tag)
                    .SequenceEqual(new object[] { 0.5f, 0.75f, 1f, 1.25f, 1.5f, 1.75f, 2f }))
                    throw new InvalidOperationException("Installed video package has incomplete speed options.");
                Console.WriteLine("PASS: Installed playback view exposes seven rates and three language bundles.");
                var open = view.FindControl<Button>("OpenVideo")!;
                if (!Equals(open.Content, "打开视频") || !open.Classes.Contains("primary") || !open.Focus())
                    throw new InvalidOperationException($"Installed player cannot open a video: {open.Content}, enabled={open.IsEffectivelyEnabled}.");
                host.KeyPress(Key.O, RawInputModifiers.Control, PhysicalKey.O, null);
                host.KeyRelease(Key.O, RawInputModifiers.Control, PhysicalKey.O, null);
                await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
                var recovery = view.FindControl<Button>("OpenPermissions")!;
                var hint = view.FindControl<TextBlock>("HomeFeedback")!;
                if (hint.Text != "请允许读取服务器文件。" || !hint.IsEffectivelyVisible || !recovery.IsEffectivelyVisible || !recovery.IsEffectivelyEnabled ||
                    !Equals(recovery.Content, "应用权限") || requests.Opened != null ||
                    open.Classes.Contains("primary") || !recovery.Classes.Contains("primary"))
                    throw new InvalidOperationException("Denied video access must offer explicit permission recovery.");
                void CheckCompact(string culture)
                {
                    foreach (var width in new[] { 240, 320 })
                    {
                        view.Width = width;
                        host.UpdateLayout();
                        foreach (var control in new Control[] { hint, open, recovery })
                        {
                            var start = control.TranslatePoint(default, view)!.Value;
                            if (start.X < 0 || start.Y < 0 || start.X + control.Bounds.Width > view.Bounds.Width + 1 ||
                                start.Y + control.Bounds.Height > view.Bounds.Height + 1)
                                throw new InvalidOperationException($"Clipped video recovery in {culture}: {start} {control.Bounds} in {view.Bounds}.");
                        }
                        var output = Directory.CreateDirectory(Path.Combine(System.AppContext.BaseDirectory, "preview-qa"));
                        using var frame = new RenderTargetBitmap(new PixelSize(width, 180));
                        frame.Render(view);
                        var suffix = width == 320 ? "" : $"-{width}";
                        frame.Save(Path.Combine(output.FullName, $"video-recovery-{culture}{suffix}.png"), PngBitmapEncoderOptions.Default);
                    }
                }
                CheckCompact("zh-CN");
                settings.Language = "en-US";
                await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
                CheckCompact("en-US");
                settings.Language = "ja-JP";
                await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
                CheckCompact("ja-JP");
                if (hint.Text != "サーバー ファイルの読み取りを許可してください。" || !Equals(open.Content, "動画を開く") ||
                    !Equals(recovery.Content, "アプリの権限") || !recovery.Focus())
                    throw new InvalidOperationException("Permission recovery did not follow the installed player language.");
                host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                if (requests.Opened != new AppId(id)) throw new InvalidOperationException("Permission recovery targeted another app.");
            }
            if (expected == "GuideBack")
            {
                Button Action(string name) => view.GetVisualDescendants().OfType<Button>().Single(item => item.Name == name);
                async Task VerifyGuide(string title)
                {
                    await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
                    var reader = view.GetVisualDescendants().OfType<UserControl>()
                        .Single(item => item.GetType().Name == "MarkdownDocumentView" && item.GetType().Assembly == assembly);
                    if (windows.Windows.Single() != window || !reader.IsEffectivelyVisible ||
                        !reader.GetVisualDescendants().OfType<TextBlock>().Any(block => block.Text == title))
                        throw new InvalidOperationException($"Installed guide did not render {title} in the existing window.");
                }
                async Task Navigate(string route, string title)
                {
                    var result = apps.Activate(new AppActivationRequest(new Uri("help://guide/" + route)));
                    if (!result.IsAccepted || result.TargetAppId != new AppId(id))
                        throw new InvalidOperationException($"Installed Help Center rejected {route}: {result}.");
                    await VerifyGuide(title);
                }
                const string install = "Docker をインストールする";
                const string remove = "Docker をアンインストールする";
                await Navigate("desktop/windows?lang=en", "Use two windows side by side");
                await Navigate("desktop/windows?lang=ja-JP", "2 つのウィンドウを左右に並べる");
                await Navigate("desktop/windows?lang=zh-CN", "并排使用两个窗口");
                await Navigate("desktop/folders?lang=zh-CN", "在桌面新建文件夹");
                await Navigate("desktop/folders?lang=en", "Create a folder on the desktop");
                await Navigate("desktop/folders?lang=ja-JP", "デスクトップにフォルダーを作成する");
                await Navigate("docker/install?lang=en", "Install Docker");
                await Navigate("docker/install?lang=ja-JP", install);
                await Navigate("docker/uninstall", remove);
                await Navigate("docker/uninstall", remove);
                if (!Action("GuideBack").Focus()) throw new InvalidOperationException("History is not keyboard accessible.");
                host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                await VerifyGuide(install);
                if (!Action("GuideForward").Focus()) throw new InvalidOperationException("Forward history is unavailable.");
                host.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                host.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                await VerifyGuide(remove);
                await Navigate("docker/install?lang=zh-CN", "安装 Docker");
                if (Action("GuideForward").IsEffectivelyEnabled || Action("GuideBack").IsEffectivelyEnabled)
                    throw new InvalidOperationException("Changing language retained the previous guide history.");
                var document = view.GetVisualDescendants().OfType<UserControl>()
                    .Single(item => item.GetType().Name == "MarkdownDocumentView");
                var scroll = document.FindAncestorOfType<ScrollViewer>()!;
                scroll.Focus();
                host.KeyPress(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
                host.KeyRelease(Key.F, RawInputModifiers.Control, PhysicalKey.F, null);
                var search = view.GetVisualDescendants().OfType<TextBox>().Single(box => box.IsFocused);
                host.KeyTextInput("Ｄｏｃｋｅｒ　卸载");
                await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
                if (!Action("ClearGuideSearch").IsEffectivelyVisible || search.Text != "Ｄｏｃｋｅｒ　卸载" ||
                    view.GetVisualDescendants().OfType<TreeView>().Single().ItemCount != 1)
                    throw new InvalidOperationException("Installed Help Center search did not show its clear action.");
                host.KeyPress(Key.Escape, default, PhysicalKey.Escape, null);
                host.KeyRelease(Key.Escape, default, PhysicalKey.Escape, null);
                if (!search.IsFocused || !string.IsNullOrEmpty(search.Text))
                    throw new InvalidOperationException("Clearing guide search must preserve input focus.");
                host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                if (!scroll.IsFocused) throw new InvalidOperationException("Installed Help Center did not resume reading.");
            }
            windows.Close(window);
            (IExternalFileOpenApplication App, IExternalAppContext Context, ImageViewerPackageFixture Fixture) FileEntry()
            {
                // Use the installed entry assembly with an isolated, in-memory SDK file service.
                var manifest = System.Text.Json.Nodes.JsonNode.Parse(
                    File.ReadAllBytes(Path.Combine(installed.InstallationPath, "manifest.json")))!;
                var entry = AssemblyLoadContext.GetLoadContext(assembly)!.Assemblies.Single(candidate =>
                    candidate.GetName().Name == Path.GetFileNameWithoutExtension(manifest["entryAssembly"]!.GetValue<string>()));
                var pilot = (IExternalFileOpenApplication)Activator.CreateInstance(
                    entry.GetType(manifest["entryType"]!.GetValue<string>(), throwOnError: true)!)!;
                var files = DispatchProxy.Create<IExternalAppContext, ImageViewerPackageFixture>();
                var fixture = (ImageViewerPackageFixture)(object)files;
                fixture.Initialize(windows, language, new AppId(id));
                fixture.Connection = new ExternalServerConnection(memory.Capture(auth));
                return (pilot, files, fixture);
            }

            if (expected == "OpenVideo")
            {
                var (pilot, files, fixture) = FileEntry();
                await using var stream = nativeVideo ? new SilentVideoStream() : null;
                var sample = Path.Combine(root, "silent.wav");
                if (stream != null) await stream.StartAsync();
                else SilentPlaybackSample.Write(sample);
                var file = nativeVideo ? "/test/sample.avi" : "/test/silent.mp4";
                var lease = new SilentLease(stream?.Url ?? sample, file);
                fixture.Media = lease;
                // Put phase markers on the same stream as native VLC diagnostics.
                void Phase(string phase)
                {
                    if (nativeVideo) Console.Error.WriteLine($"[video] {phase}");
                }
                Phase("open");
                await pilot.OpenFileAsync(files, file);
                await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
                var player = windows.Windows.Single();
                var surface = ((Control)player.View.Content!).GetVisualDescendants().OfType<UserControl>()
                    .Single(control => control.GetType().Name == "VideoPlayerView" && control.GetType().Assembly == assembly);
                var timeline = surface.FindControl<Slider>("Timeline")!;
                var pause = surface.FindControl<Button>("PlayPause")!;
                var playing = surface.FindControl<PathIcon>("PauseIcon")!;
                async Task Until(Func<bool> condition, string action)
                {
                    var elapsed = Stopwatch.StartNew();
                    while (!condition())
                    {
                        if (elapsed.Elapsed > TimeSpan.FromSeconds(8))
                            throw new TimeoutException($"Installed player: {action}, time={timeline.Value}/{timeline.Maximum}.");
                        await Task.Delay(40);
                    }
                }
                if (nativeVideo)
                {
                    var video = surface.FindControl<Control>("PlayerSurface")!;
                    var red = false;
                    var green = false;
                    bool AlternatingFrames()
                    {
                        if (!playing.IsVisible || !video.IsEffectivelyVisible || video.Bounds.Height < 48) return false;
                        var center = video.PointToScreen(new Point(video.Bounds.Width / 2, video.Bounds.Height / 2));
                        if (NativeWindowPixel.SampleWindow(host, center) is not { } pixel) return false;
                        var r = pixel & 255;
                        var g = (pixel >> 8) & 255;
                        red |= r > 180 && g < 70;
                        green |= g > 180 && r < 70;
                        return red && green;
                    }
                    await Until(AlternatingFrames, "visible red and green frames");
                    await Until(() => timeline.IsEnabled && timeline.Maximum == 24, "24-second seekable video");
                    Phase("seek forward");
                    timeline.SetCurrentValue(Slider.ValueProperty, 18d);
                    await Until(() =>
                    {
                        var center = video.PointToScreen(new Point(video.Bounds.Width / 2, video.Bounds.Height / 2));
                        return timeline.Value >= 18 && NativeWindowPixel.SampleWindow(host, center) is { } color &&
                            ((color >> 16) & 255) > 180 && (color & 255) < 70;
                    }, "blue frame after seek");
                    await Until(() => playing.IsVisible && timeline.Value >= 19, "continued playback after forward seek");
                    red = green = false;
                    Phase("seek backward");
                    timeline.SetCurrentValue(Slider.ValueProperty, 2d);
                    await Until(() => timeline.Value is >= 2 and < 12 && AlternatingFrames(), "red and green after backward seek");
                    await Until(() => playing.IsVisible && timeline.Value is >= 4 and < 12, "continued playback after backward seek");
                    Phase("playback verified");
                    var stop = surface.FindControl<Button>("StopVideo")!;
                    Phase("stop with window open");
                    await NativeShellScaleChecks.ClickAsync(host, stop);
                    await Until(() => !playing.IsVisible && timeline.Value == 0 && pause.IsFocused, "stop and focus replay");
                    Phase("replay");
                    red = green = false;
                    await NativeShellScaleChecks.ClickAsync(host, pause);
                    await Until(() => playing.IsVisible && timeline.Value is > 0 and < 12 && AlternatingFrames(),
                        "visible playback after stop");
                    Phase("replay verified");
                    if (stream!.RangeRequests == 0) throw new InvalidOperationException("Missing HTTP range request.");
                    Console.WriteLine($"PASS: Installed MJPEG playback at {video.Bounds.Size}, HTTP ranges={stream.RangeRequests}, forward and backward seeks.");
                }
                else
                {
                    void Enter(Button button)
                    {
                        if (!button.Focus()) throw new InvalidOperationException("Playback button cannot receive focus.");
                        host.KeyPress(Key.Enter, default, PhysicalKey.Enter, null);
                        host.KeyRelease(Key.Enter, default, PhysicalKey.Enter, null);
                    }
                    await Until(() => playing.IsVisible && timeline.Maximum == 12 && timeline.Value > 0, "start");
                    Enter(pause);
                    await Until(() => !playing.IsVisible, "pause");
                    var position = timeline.Value;
                    var speed = surface.FindControl<Button>("PlaybackSpeed")!;
                    if (!timeline.Focus()) throw new InvalidOperationException("Installed timeline cannot receive focus.");
                    void Shortcut(Key key, PhysicalKey physical, RawInputModifiers modifiers)
                    {
                        host.KeyPress(key, modifiers, physical, null);
                        host.KeyRelease(key, modifiers, physical, null);
                    }
                    Shortcut(Key.Up, PhysicalKey.ArrowUp, RawInputModifiers.Control | RawInputModifiers.Shift);
                    if (!Equals(speed.Content, $"{1.25f:0.##}×") || timeline.Value != position || playing.IsVisible)
                        throw new InvalidOperationException("Installed speed shortcut moved the paused timeline.");
                    Shortcut(Key.D0, PhysicalKey.Digit0, RawInputModifiers.Control);
                    if (!Equals(speed.Content, "1×") || timeline.Value != position || playing.IsVisible)
                        throw new InvalidOperationException("Installed speed reset moved the paused timeline.");
                    Console.WriteLine("PASS: Installed playback speed shortcuts preserve the paused timeline.");
                    Enter(speed);
                    await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
                    Shortcut(Key.Down, PhysicalKey.ArrowDown, RawInputModifiers.None);
                    if (speed.Flyout is not MenuFlyout { IsOpen: true } rates ||
                        !rates.Items.OfType<MenuItem>().Any(item => item.IsFocused && !item.IsChecked))
                        throw new InvalidOperationException("Installed speed menu did not focus another preset.");
                    Shortcut(Key.BrowserBack, PhysicalKey.BrowserBack, RawInputModifiers.None);
                    await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
                    if (rates.IsOpen || !speed.IsFocused || !Equals(speed.Content, "1×") || timeline.Value != position || playing.IsVisible)
                        throw new InvalidOperationException("Installed speed cancellation disturbed focus or playback.");
                    Console.WriteLine("PASS: Installed speed menu returns to the button without committing a rate.");
                    Enter(speed);
                    await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
                    host.KeyPress(Key.End, default, PhysicalKey.End, null);
                    host.KeyRelease(Key.End, default, PhysicalKey.End, null);
                    host.KeyPress(Key.Enter, default, PhysicalKey.Enter, null);
                    host.KeyRelease(Key.Enter, default, PhysicalKey.Enter, null);
                    await Task.Delay(400);
                    if (!Equals(speed.Content, "2×") || timeline.Value != position || playing.IsVisible)
                        throw new InvalidOperationException("Installed speed selection disturbed pause.");
                    Enter(pause);
                    await Until(() => playing.IsVisible && timeline.Value > position + 0.25, "resume");
                    var start = timeline.Value;
                    var timer = Stopwatch.StartNew();
                    await Task.Delay(1500);
                    if (timeline.Value - start < timer.Elapsed.TotalSeconds * 1.35)
                        throw new InvalidOperationException("Installed double speed did not advance.");
                }
                using var process = Process.GetCurrentProcess();
                foreach (var name in new[] { "libvlc.dll", "libvlccore.dll" })
                {
                    var native = Path.Combine(Path.GetDirectoryName(assembly.Location)!, "libvlc", "win-x64", name);
                    if (!process.Modules.Cast<ProcessModule>().Any(module =>
                        string.Equals(LocalPath(module.FileName), LocalPath(native), StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidOperationException($"Installed player did not load its own {name}.");
                }
                var videoSurface = surface.FindControl<Control>("PlayerSurface")!;
                var mediaPlayer = videoSurface.GetType().GetProperty("MediaPlayer")!;
                if (mediaPlayer.GetValue(videoSurface) == null)
                    throw new InvalidOperationException("Expected the installed player to be bound before close.");
                bool? detachedWithoutPlayer = null;
                surface.DetachedFromVisualTree += (_, _) => detachedWithoutPlayer = mediaPlayer.GetValue(videoSurface) == null;
                Phase("close");
                windows.Close(player);
                await Until(() => lease.Releases > 0, "release");
                if (detachedWithoutPlayer != true || windows.Windows.Contains(player))
                    throw new InvalidOperationException("VLC must be unbound before its host is detached.");
                Console.WriteLine("PASS: Installed player detached only after VLC unbound the native surface.");
                if (lease.Requests != 1 || lease.Releases != 1) throw new InvalidOperationException("Unexpected lease count.");
                Phase("lease released");
                Console.WriteLine("PASS: Installed player loaded its native libraries and released its lease once.");

                Phase("force-close setup");
                var forcedLease = new SilentLease(stream?.Url ?? sample, file);
                fixture.Media = forcedLease;
                await pilot.OpenFileAsync(files, file);
                await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
                var forcedWindow = windows.Windows.Single();
                var forcedSurface = ((Control)forcedWindow.View.Content!).GetVisualDescendants().OfType<UserControl>()
                    .Single(control => control.GetType().Name == "VideoPlayerView" && control.GetType().Assembly == assembly);
                var forcedVideo = forcedSurface.FindControl<Control>("PlayerSurface")!;
                await Until(() => forcedSurface.FindControl<PathIcon>("PauseIcon")!.IsVisible &&
                    mediaPlayer.GetValue(forcedVideo) != null, "playback before forced close");
                Phase("force close");
                windows.ForceClose(forcedWindow);
                await Until(() => forcedLease.Releases > 0, "release after forced close");
                if (forcedLease.Requests != 1 || forcedLease.Releases != 1 || lease.Releases != 1 ||
                    mediaPlayer.GetValue(forcedVideo) != null || windows.Windows.Contains(forcedWindow))
                    throw new InvalidOperationException("Forced close left a player bound or released a lease more than once.");
                Console.WriteLine("PASS: Forced close unbound VLC and released only the new lease once.");
            }
            if (expected == "EmptyHint")
            {
                var (pilot, files, fixture) = FileEntry();
                await pilot.OpenFileAsync(files, "/test/pilot.svg");
                await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
                var document = windows.Windows.Single();
                var viewer = (Control)document.View.Content!;
                var image = viewer.FindControl<Image>("PreviewImage")!;
                if (viewer.GetType().Assembly != assembly || fixture.ReadPath != "/test/pilot.svg" ||
                    image.Source == null || !image.IsEffectivelyVisible)
                    throw new InvalidOperationException("Installed image package failed to display its SDK file.");

                var more = viewer.FindControl<Button>("ViewerMore")!;
                var menu = (MenuFlyout)more.Flyout!;
                menu.ShowAt(more);
                await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
                var zoom = viewer.FindControl<MenuItem>("ZoomLevels")!;
                zoom.Open();
                await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
                var preset = zoom.Items.OfType<MenuItem>().Single(item => item.CommandParameter is 150);
                if (!preset.Focus()) throw new InvalidOperationException("Installed 150% action was unreachable.");
                host.KeyPress(Key.Enter, default, PhysicalKey.Enter, null);
                host.KeyRelease(Key.Enter, default, PhysicalKey.Enter, null);
                await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
                if (menu.IsOpen || !preset.IsChecked || image.Width != 180 || image.Height != 90)
                    throw new InvalidOperationException($"Unexpected installed zoom: {image.Width}x{image.Height}, checked={preset.IsChecked}.");

                void CheckRenderedImage(bool rotated)
                {
                    var bounds = image.TranslatePoint(new Point(image.Bounds.Width / 2, image.Bounds.Height / 2), viewer)!.Value;
                    using var frame = new RenderTargetBitmap(PixelSize.FromSize(viewer.Bounds.Size, 1));
                    frame.Render(viewer);
                    using var stream = new MemoryStream();
                    frame.Save(stream, PngBitmapEncoderOptions.Default);
                    stream.Position = 0;
                    using var pixels = SkiaSharp.SKBitmap.Decode(stream);
                    bool Red(int dx, int dy) => pixels.GetPixel((int)bounds.X + dx, (int)bounds.Y + dy)
                        is { Red: > 230, Green: < 30, Blue: < 30, Alpha: > 230 };
                    // At 150% the red rectangle extends 90 pixels along its long axis and 45 along its short axis.
                    if (!Red(0, 0) || Red(65, 0) == rotated || Red(0, 65) != rotated)
                        throw new InvalidOperationException($"Wrong rendered SVG orientation at {bounds}, rotated={rotated}.");
                }
                CheckRenderedImage(false);
                void Shortcut(Key key, KeyModifiers mods)
                {
                    document.View.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key, KeyModifiers = mods });
                    document.View.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyUpEvent, Key = key, KeyModifiers = mods });
                    host.UpdateLayout();
                }
                Shortcut(Key.R, KeyModifiers.Control);
                var oriented = viewer.FindControl<LayoutTransformControl>("OrientedImage")!;
                if (oriented.LayoutTransform is not Avalonia.Media.RotateTransform { Angle: 90 })
                    throw new InvalidOperationException("Installed image viewer did not rotate the document.");
                CheckRenderedImage(true);
                menu.ShowAt(more);
                await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
                var reset = viewer.FindControl<MenuItem>("ResetRotationAction")!;
                if (!reset.Focus()) throw new InvalidOperationException("Installed rotation reset was unreachable.");
                host.KeyPress(Key.Enter, default, PhysicalKey.Enter, null);
                host.KeyRelease(Key.Enter, default, PhysicalKey.Enter, null);
                await Dispatcher.UIThread.InvokeAsync(host.UpdateLayout, DispatcherPriority.Background);
                if (menu.IsOpen || !preset.IsChecked || image.Width != 180 || image.Height != 90 ||
                    oriented.LayoutTransform is not Avalonia.Media.RotateTransform { Angle: 0 })
                    throw new InvalidOperationException("Installed orientation reset changed the zoom or failed to rotate back.");
                CheckRenderedImage(false);
                Console.WriteLine("PASS: Installed viewer restored the rendered orientation at 150%.");
                Shortcut(Key.R, KeyModifiers.Control);
                Shortcut(Key.W, KeyModifiers.None);
                if (!viewer.FindControl<MenuItem>("FitWidthAction")!.IsChecked || preset.IsChecked)
                    throw new InvalidOperationException("Installed viewer failed to switch to fit width.");
                Shortcut(Key.F, KeyModifiers.None);
                if (!viewer.FindControl<MenuItem>("FitAction")!.IsChecked || preset.IsChecked)
                    throw new InvalidOperationException("Fit did not replace the installed viewer's manual preset.");
                Console.WriteLine("PASS: Installed pilot opened SVG, applied 150%, rotated and restored fit.");
                windows.Close(document);
            }
            if (windows.Windows.Count != 0 || !await packages.UninstallAsync(id) || packages.FindInstalled(id) != null ||
                apps.IsRegistered(new AppId(id)))
                throw new InvalidOperationException($"Failed to close and uninstall {id}.");
            Console.WriteLine($"PASS: installed {id}, rendered {expected} from its package and uninstalled it.");
        }
    }
}
