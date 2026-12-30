using RelaxKonOS.App.Docker;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media.Imaging;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.App.Docker.Views;
using RelaxKonOS.Client.Apps.AppInstaller.ViewModels;
using RelaxKonOS.Client.Apps.AppInstaller.Views;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services.Developer;
using RelaxKonOS.Client.Services.Installation;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.Services.Theming;
using RelaxKonOS.Protocol.Desktop;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Protocol.Workspace.SystemStyles;

var appBuilder = AppBuilder.Configure<LayoutApp>().UseSkia();
// The focused interaction fixture can run in Linux containers without the desktop Inter font.
if ((args.Contains("--explorer-address-only") || args.Contains("--modules-only")) && OperatingSystem.IsLinux())
    appBuilder.With(new Avalonia.Media.FontManagerOptions { DefaultFamilyName = "DejaVu Sans" });
appBuilder.UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
using var appearance = new AppearanceService(Application.Current!, new SystemStyleRegistry());
var settings = new ShellSettings(appearance);
var localization = new LocalizationService(settings, new SshDesktopSession(null!, new RelaxKonOS.Client.Services.ShellSettings(null!)));
using var services = new ServiceCollection().AddSingleton(localization).BuildServiceProvider();
typeof(RelaxKonOS.Client.App).GetProperty(nameof(RelaxKonOS.Client.App.Services))!.SetValue(null, services);
var dockerText = DockerLocalization.ForLanguage(localization);
var vm = new DockerManagerViewModel(null!, dockerText)
{
    StatusText = dockerText.Ref("docker.status.available", "27.0", "Linux"),
    InventoryLoaded = true, IsDockerAvailable = true, EngineVersion = "27.0", EnginePlatform = "Linux / amd64",
    ContainerLogs = "web-service: started successfully\nweb-service: listening on port 8080",
    ContainerStats = "CPU 0.4%   Memory 64 MB / 512 MB"
};
for (var i = 0; i < 40; i++)
{
    vm.Images.Add(new DockerImageDto($"image-{i}", $"example/long-repository-name-{i}", "latest", "128 MB", "2 days ago"));
    vm.Containers.Add(new DockerContainerDto($"container-{i}", $"web-service-{i}", "example/web:latest", "running", "Up 2 days"));
    vm.Networks.Add(new DockerNetworkDto($"network-{i}", $"application-network-{i}", "bridge", "local"));
    vm.Volumes.Add(new DockerVolumeDto($"volume-{i}", "local", $"/var/lib/docker/volumes/application-data-{i}"));
}
var output = Path.Combine(AppContext.BaseDirectory, "layout-qa");
Directory.CreateDirectory(output);
var host = new Window { Width = 1000, Height = 700 };
host.Show();
if (args.Contains("--proxy-traffic-only"))
{
    ProxyTrafficPollingChecks.Run(host, localization);
    host.Close();
    return;
}
if (args.Contains("--file-progress-only"))
{
    FileOperationProgressChecks.Run(host, settings, output, appearance);
    host.Close();
    return;
}
if (args.Contains("--cloud-browser-only"))
{
    CloudBrowserLayoutChecks.Run(host, settings, output, appearance);
    host.Close();
    return;
}
if (args.Contains("--explorer-cloud-only"))
{
    ExplorerCloudEntryChecks.Run(host, settings, output, appearance);
    host.Close();
    return;
}
if (args.Contains("--timeline-only"))
{
    TimelineChecks.Run(host, output);
    host.Close();
    return;
}
if (args.Contains("--alert-list-only"))
{
    AlertListChecks.Run(host, output);
    host.Close();
    return;
}
if (args.Contains("--task-manager-only"))
{
    foreach (var culture in new[] { "en-US", "zh-CN", "ja-JP" })
    foreach (var theme in new[] { ThemeKind.Light, ThemeKind.Dark })
    {
        settings.Language = culture;
        appearance.Apply(theme, AppearancePreferencesDto.Default, SystemStyleIds.WindowsLike);
        TaskManagerSortingChecks.Run(host, localization, theme.ToString());
        Console.WriteLine($"PASS: Task Manager commands and content at {culture}, {theme}.");
    }
    host.Close();
    return;
}
if (args.Contains("--registry-only"))
{
    var checks = RegistryChecks.RunAsync(settings);
    var deadline = DateTime.UtcNow.AddSeconds(15);
    while (!checks.IsCompleted && DateTime.UtcNow < deadline)
    {
        Dispatcher.UIThread.RunJobs();
        Thread.Sleep(5);
    }
    if (!checks.IsCompleted) throw new TimeoutException("Registry checks did not finish.");
    checks.GetAwaiter().GetResult();
    host.Close();
    return;
}
if (args.Contains("--explorer-address-only"))
{
    foreach (var path in new[] { "/data/a&b+100%/#資料", @"C:\Users\Alice\New folder" })
        Check(RelaxKonOS.AppSDK.RelaxKonOsActivationUris.TryReadExplorerPath(
            RelaxKonOS.AppSDK.RelaxKonOsActivationUris.ExplorerPath(path), out var decoded) && decoded == path,
            "Explorer activation preserves the exact remote path");
    foreach (var url in new[] { "relaxkonos://explorer/open?path=%2Fa&path=%2Fb", "relaxkonos://explorer/open?path=%2Fa#fragment",
        "relaxkonos://explorer/open?path=%00", "relaxkonos://account@explorer/open?path=%2Fa", "/open?path=%2Fa" })
        Check(!RelaxKonOS.AppSDK.RelaxKonOsActivationUris.TryReadExplorerPath(new Uri(url, UriKind.RelativeOrAbsolute), out _),
            "Explorer activation rejects ambiguous or malformed routes");
    var packagedExplorer = new RelaxKonOS.App.Explorer.ExplorerPackageApp();
    Check(packagedExplorer.Manifest.Id.Value == "relaxkonos.explorer"
        && packagedExplorer.CanHandleActivation(RelaxKonOS.AppSDK.RelaxKonOsActivationUris.ExplorerPath("/data"))
        && !packagedExplorer.CanHandleActivation(new Uri("relaxkonos://explorer/open?path=%2Fa&path=%2Fb")),
        "The Explorer package uses the shared directory activation contract.");
    ExplorerAddressChecks.Run(host);
    host.Close();
    return;
}
if (args.Contains("--browser-only"))
{
    BrowserChecks.Run(host, settings, appearance, output);
    host.Close();
    return;
}
if (args.Contains("--modules-only"))
{
    var checks = ServerModuleCatalogChecks.RunAsync(settings);
    var deadline = DateTime.UtcNow.AddSeconds(15);
    while (!checks.IsCompleted && DateTime.UtcNow < deadline)
    {
        Dispatcher.UIThread.RunJobs();
        Thread.Sleep(5);
    }
    if (!checks.IsCompleted) throw new TimeoutException("Module catalog checks did not finish.");
    checks.GetAwaiter().GetResult();
    host.Close();
    return;
}
var cases = 0;
var dockerOnly = args.Contains("--docker-only");
var certificatesOnly = args.Contains("--certificates-only");
if (!certificatesOnly)
foreach (var culture in new[] { "en-US", "zh-CN", "ja-JP" })
foreach (var mode in new[] { ThemeKind.Light, ThemeKind.Dark })
foreach (var style in new[] { SystemStyleIds.WindowsLike, SystemStyleIds.MacOsLike, SystemStyleIds.UbuntuLike })
foreach (var page in new[] { "Containers", "Images", "Networks", "Volumes" })
{
    settings.Language = culture;
    appearance.Apply(mode, AppearancePreferencesDto.Default, style);
    Func<Task> noOp = () => Task.CompletedTask;
    var settingsPage = new TextBlock { Text = "fixture settings" };
    var view = new DockerManagerWorkspace(vm, null!, null!, noOp, noOp, noOp, noOp, noOp, () => settingsPage);
    host.Content = view;
    host.Width = 800;
    host.Height = 520;
    Dispatcher.UIThread.RunJobs();
    var overview = view.GetVisualDescendants().OfType<DockerOverviewView>().Single();
    if (page == "Containers")
    {
        foreach (var width in new[] { 320, 640, 800 })
        {
            host.Width = width;
            Dispatcher.UIThread.RunJobs();
            var links = overview.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("resource-link")).ToList();
            Check(links.Count == 6 && links.All(b => b.Bounds.Width > 0 && b.TranslatePoint(default, overview) is { } origin &&
                origin.X >= 0 && origin.X + b.Bounds.Width <= overview.Bounds.Width + 1),
                $"Docker overview links fit at {width} in {culture}.");
            Check(overview.FindControl<WrapPanel>("EngineActions")!.Children.All(b =>
                b.TranslatePoint(default, overview) is { } point && point.X + b.Bounds.Width <= overview.Bounds.Width + 1),
                $"Engine actions fit at {width} in {culture}.");
            if (width == 320 && mode == ThemeKind.Light && style == SystemStyleIds.WindowsLike)
            {
                using var image = new RenderTargetBitmap(new PixelSize(width, 520));
                image.Render(view);
                image.Save(Path.Combine(output, $"Overview-{culture}.png"), PngBitmapEncoderOptions.Default);
            }
        }
    }
    var navigation = view.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == page.ToLowerInvariant());
    overview.FindControl<Button>(page.ToLowerInvariant() + "Link")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Dispatcher.UIThread.RunJobs();
    Check(navigation.Classes.Contains("nav-selected"), "The selected resource page retains its navigation state.");
    var table = view.GetVisualDescendants().OfType<DataGrid>().Single();
    Check(table.Columns.All(column => column.Header is string text && !string.IsNullOrWhiteSpace(text)
        && !text.Contains("[missing:")), $"{page}: table headers resolve in {culture}.");
    navigation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Dispatcher.UIThread.RunJobs();
    Check(view.GetVisualDescendants().OfType<DataGrid>().Single() == table, "Selecting the current page preserves the table.");
    if (page == "Containers")
    {
        table.SelectedIndex = 0;
        Dispatcher.UIThread.RunJobs();
        vm.ContainerLogs = "web-service: started successfully\nweb-service: listening on port 8080";
        vm.ContainerStats = "CPU 0.4%   Memory 64 MB / 512 MB";
        Dispatcher.UIThread.RunJobs();
    }
    var compactHeight = table.Bounds.Height;
    Check(compactHeight > 40, $"{page}: compact resource list remains usable ({compactHeight}).");
    Check(table.Bounds.Width <= view.Bounds.Width, $"{page}: the table fits its viewport.");
    if (page == "Containers")
    {
        vm.ContainerLogs = string.Empty;
        vm.ContainerStats = string.Empty;
        Dispatcher.UIThread.RunJobs();
        Check(table.Bounds.Height > compactHeight + 60, $"Empty logs and stats return space: {compactHeight} to {table.Bounds.Height}, {culture}, {style}.");
        vm.ContainerLogs = "web-service: started successfully\nweb-service: listening on port 8080";
        vm.ContainerStats = "CPU 0.4%   Memory 64 MB / 512 MB";
        Dispatcher.UIThread.RunJobs();
    }
    Check(view.GetVisualDescendants().OfType<Button>().Where(b => b.IsVisible && b.Classes.Contains("primary"))
        .All(b => b.TranslatePoint(default, view) is { } p && p.Y >= 0 && p.Y + b.Bounds.Height <= view.Bounds.Height + 1),
        $"{page}: create action remains inside the page.");
    Check(!view.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("[missing:") == true),
        $"{page}: all rendered labels resolve in {culture}.");
    host.Height = 800;
    Dispatcher.UIThread.RunJobs();
    Check(table.Bounds.Height > compactHeight + 200, $"{page}: growing the window grows the list.");
    // Capture each page/theme/style once; language combinations still run the layout checks.
    if (culture == "zh-CN")
    {
        using var bitmap = new RenderTargetBitmap(new PixelSize(800, 800));
        bitmap.Render(view);
        bitmap.Save(Path.Combine(output, $"{page}-{mode}-{style}.png"), PngBitmapEncoderOptions.Default);
    }
    if (page == "Containers")
    {
        var settingsButton = view.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == "settings");
        settingsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Check(view.GetVisualDescendants().Contains(settingsPage), "Docker hosts the supplied settings page.");
    }
    cases++;
}
if (!dockerOnly && !certificatesOnly)
foreach (var culture in new[] { "en-US", "zh-CN", "ja-JP" })
foreach (var mode in new[] { ThemeKind.Light, ThemeKind.Dark })
foreach (var style in SystemStyleIds.All)
{
    settings.Language = culture;
    appearance.Apply(mode, AppearancePreferencesDto.Default, style);
    using var installer = new AppInstallerViewModel(null!);
    installer.CurrentPackage = new AppPackageCandidate("sample.roapp", "Local sample",
        new DeveloperPackageManifest("layout.sample", "Sample application", "1.0.0", "Sample.dll", "Sample.App",
            Description: "A package with a long permission list.", RequestedPermissions: AppPermissions.All.Select(p => p.Id).ToArray()),
        null, false);
    var view = new AppInstallerView { DataContext = installer };
    host.Width = 800;
    host.Height = 520;
    host.Content = view;
    Dispatcher.UIThread.RunJobs();
    var scroll = ((Grid)view.Content!).Children.OfType<ScrollViewer>().Single();
    var install = view.GetVisualDescendants().OfType<Button>()
        .Single(button => ReferenceEquals(button.Command, installer.InstallCommand));
    var before = install.TranslatePoint(default, view)!.Value;
    Check(scroll.Extent.Height > scroll.Viewport.Height + 100, "Long package permissions require scrolling.");
    Check(before.Y + install.Bounds.Height <= view.Bounds.Height, "Install remains inside the compact viewport.");
    scroll.Offset = new Vector(0, 10000);
    Dispatcher.UIThread.RunJobs();
    Check(install.TranslatePoint(default, view)!.Value == before, "Scrolling permissions leaves the decision footer fixed.");
    if (culture == "zh-CN")
    {
        using var bitmap = new RenderTargetBitmap(new PixelSize(800, 520));
        bitmap.Render(view);
        bitmap.Save(Path.Combine(output, $"Installer-{mode}-{style}.png"), PngBitmapEncoderOptions.Default);
    }
    installer.CurrentPackage = null; // The sample has no installer service or package file to discard.
    cases++;
}
// Operation activity keeps a compact status row; output is opened only on request.
if (!certificatesOnly)
foreach (var culture in new[] { "en-US", "zh-CN", "ja-JP" })
{
    settings.Language = culture;
    vm.OperationTitle = "Restart test3";
    vm.OperationStatus = dockerText.Ref("docker.operation.running_label");
    vm.OperationLog = string.Join(Environment.NewLine, Enumerable.Range(1, 80).Select(i => $"[{i}] service output"));
    vm.IsOperationRunning = true;
    vm.IsOperationLogExpanded = false;
    var activity = new RelaxKonOS.App.Docker.Views.DockerOperationActivityView();
    activity.DataContext = vm;
    host.Width = 800;
    host.Height = 520;
    host.Content = activity;
    Dispatcher.UIThread.RunJobs();
    Check(activity.Bounds.Height <= 40, $"Collapsed activity uses only one status row ({activity.Bounds}).");
    var toggle = activity.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().Single(b => b.Name == "OperationLogToggle");
    Check(toggle.IsChecked != true, "Logs stay hidden until requested.");
    toggle.IsChecked = true;
    Dispatcher.UIThread.RunJobs();
    Check(vm.IsOperationLogExpanded, "The log entry opens the output panel.");
    Check(activity.Bounds.Height <= 232, "Expanded output remains bounded.");
    Check(activity.GetVisualDescendants().OfType<ProgressBar>().Single().IsVisible, "Running activity has a progress indicator.");
    var log = activity.GetVisualDescendants().OfType<TextBox>().Single();
    Check(log.Text == vm.OperationLog && log.Bounds.Height == 180 && log.IsEffectivelyVisible, "Logs remain readable in a bounded viewport.");
    var outputScroll = log.GetVisualDescendants().OfType<ScrollViewer>().Single();
    bool AtLatest() => outputScroll.Offset.Y > 0 &&
        outputScroll.Offset.Y >= outputScroll.Extent.Height - outputScroll.Viewport.Height - 1;
    Check(AtLatest(), $"Opening the log shows the latest output in {culture}: {outputScroll.Offset} / {outputScroll.Extent}.");
    vm.OperationLog += Environment.NewLine + "next line";
    Dispatcher.UIThread.RunJobs();
    Check(AtLatest(), "Live output follows the last line.");
    outputScroll.Offset = new Vector(0, 100);
    Dispatcher.UIThread.RunJobs();
    vm.OperationLog += Environment.NewLine + "another line";
    Dispatcher.UIThread.RunJobs();
    Check(Math.Abs(outputScroll.Offset.Y - 100) < 1, "New output must not pull the reader back to the end.");
    Check(log.Focus(), "The running log accepts keyboard focus.");
    void EscapeLog(Avalonia.Input.RawInputModifiers modifiers)
    {
        host.KeyPress(Avalonia.Input.Key.Escape, modifiers, Avalonia.Input.PhysicalKey.Escape, null);
        host.KeyRelease(Avalonia.Input.Key.Escape, modifiers, Avalonia.Input.PhysicalKey.Escape, null);
        Dispatcher.UIThread.RunJobs();
    }
    EscapeLog(Avalonia.Input.RawInputModifiers.Control);
    Check(vm.IsOperationLogExpanded && log.IsFocused, "Modified Escape leaves the log alone.");
    EscapeLog(Avalonia.Input.RawInputModifiers.None);
    Check(toggle.IsFocused && !vm.IsOperationLogExpanded && vm.OperationLog.Length > 0, "Escape returns to the log toggle without clearing output.");
    Check(activity.Bounds.Height <= 40 && vm.IsOperationRunning, "Hiding output restores space without stopping the operation.");
    vm.CloseOperationActivityCommand.Execute(null);
    Check(vm.HasOperationActivity, "Running activity cannot be dismissed accidentally.");
    vm.IsOperationRunning = false;
    Dispatcher.UIThread.RunJobs();
    Check(!activity.GetVisualDescendants().OfType<ProgressBar>().Single().IsVisible, "Completed activity stops animating.");
    host.Width = 320;
    vm.OperationTitle = new string('T', 120);
    vm.OperationStatus = new string('S', 200);
    toggle.IsChecked = true;
    Dispatcher.UIThread.RunJobs();
    var target = activity.FindControl<TextBlock>("Target")!;
    var outcome = activity.FindControl<TextBlock>("Outcome")!;
    var dismiss = activity.FindControl<Button>("Dismiss")!;
    Check(target.Bounds.Width > 60 && outcome.Bounds.Width > 60 && outcome.Bounds.Y >= target.Bounds.Bottom,
        $"Compact activity separates the target and the outcome in {culture}.");
    Check(dismiss.TranslatePoint(default, activity) is { } close && close.X + dismiss.Bounds.Width <= activity.Bounds.Width &&
        toggle.TranslatePoint(default, activity) is { } expand && expand.X >= target.TranslatePoint(default, activity)!.Value.X + target.Bounds.Width,
        "Long status text leaves the log toggle and dismiss button accessible.");
    vm.CloseOperationActivityCommand.Execute(null);
    Check(!vm.HasOperationActivity && !vm.IsOperationLogExpanded && vm.OperationLog.Length == 0,
        "Dismissing completed output clears the log and expansion state.");
    host.Width = 800;
    if (culture == "zh-CN")
    {
        appearance.Apply(ThemeKind.Light, AppearancePreferencesDto.Default, SystemStyleIds.WindowsLike);
        Func<Task> noOp = () => Task.CompletedTask;
        var workspace = new DockerManagerWorkspace(vm, null!, null!, noOp, noOp, noOp, noOp, noOp);
        vm.OperationTitle = "Restart test3";
        vm.IsOperationRunning = true;
        vm.OperationStatus = dockerText.Ref("docker.operation.running_label");
        vm.OperationLog = string.Join(Environment.NewLine, Enumerable.Range(1, 80).Select(i => $"[{i}] service output"));
        host.Content = workspace;
        foreach (var expanded in new[] { false, true })
        {
            vm.IsOperationLogExpanded = expanded;
            Dispatcher.UIThread.RunJobs();
            var bar = workspace.GetVisualDescendants().OfType<RelaxKonOS.App.Docker.Views.DockerOperationActivityView>().Single();
            if (expanded)
            {
                host.Width = 320;
                host.Height = 300;
                Dispatcher.UIThread.RunJobs();
                Check(bar.Bounds.Height < 150 && bar.GetVisualDescendants().OfType<TextBox>().Single().Bounds.Height >= 60,
                    "Short workspace retains room for both the page and the expanded log.");
                host.Width = 800;
                host.Height = 520;
                Dispatcher.UIThread.RunJobs();
            }
            var point = bar.TranslatePoint(default, workspace)!.Value;
            Check(Math.Abs(point.Y + bar.Bounds.Height - workspace.Bounds.Height) <= 1, "Activity is docked at the bottom of the workspace.");
            using var bitmap = new RenderTargetBitmap(new PixelSize(800, 520));
            bitmap.Render(workspace);
            bitmap.Save(Path.Combine(output, expanded ? "Activity-expanded.png" : "Activity-compact.png"), PngBitmapEncoderOptions.Default);
        }
        vm.IsOperationRunning = false;
        Dispatcher.UIThread.RunJobs();
        var origin = workspace.FindControl<Button>("OverviewButton")!;
        var closeActivity = workspace.FindControl<RelaxKonOS.App.Docker.Views.DockerOperationActivityView>("Activity")!.FindControl<Button>("Dismiss")!;
        Check(origin.Focus() && closeActivity.Focus(), "Completed activity accepts keyboard dismissal.");
        host.KeyPress(Avalonia.Input.Key.Enter, default, Avalonia.Input.PhysicalKey.Enter, null);
        host.KeyRelease(Avalonia.Input.Key.Enter, default, Avalonia.Input.PhysicalKey.Enter, null);
        Dispatcher.UIThread.RunJobs();
        Check(origin.IsFocused && !vm.HasOperationActivity, "Closing activity restores workspace focus.");
    }
    cases++;
}
if (dockerOnly)
{
    Console.WriteLine($"PASS: {cases} Docker resource and operation layouts.");
    host.Close();
    return;
}
foreach (var culture in new[] { "en-US", "zh-CN", "ja-JP" })
foreach (var mode in new[] { ThemeKind.Light, ThemeKind.Dark })
{
    settings.Language = culture;
    appearance.Apply(mode, AppearancePreferencesDto.Default, SystemStyleIds.WindowsLike);
    string CertificateLabel(string key)
    {
        var text = RelaxKonOS.App.Certificates.CertificateLocalization.Resolve(localization, key);
        Check(text != key, $"Missing {culture} certificate label {key}.");
        return text;
    }
    var certificateVm = new RelaxKonOS.App.Certificates.CertificateManagerViewModel(null!, new LayoutCertificatePermissions(), localization, static () => true);
    var now = DateTimeOffset.UtcNow;
    var certificate = new RelaxKonOS.Protocol.Certificates.CertificateDto(Guid.NewGuid(), "192.168.1.2", ["192.168.1.2", "server.example.test"], "CN=192.168.1.2", "123", "123", now, now.AddDays(365),
        RelaxKonOS.Protocol.Certificates.CertificateStatus.Active, RelaxKonOS.Protocol.Certificates.CertificateChallengeType.Dns01,
        RelaxKonOS.Protocol.Certificates.CertificateKeyAlgorithm.EcdsaP256, null, null, null, null, now, now,
        FingerprintSha256: string.Join(':', Enumerable.Repeat("AB", 32)));
    certificateVm.Certificates.Add(certificate);
    certificateVm.SelectedCertificate = certificate;
    Check(certificateVm.RenewCommand.CanExecute(null) && certificateVm.RevokeCommand.CanExecute(null), "ACME lifecycle actions are available.");
    certificateVm.SelectedCertificate = certificate with { Kind = RelaxKonOS.Protocol.Certificates.CertificateKind.SelfSigned };
    Check(!certificateVm.RenewCommand.CanExecute(null) && !certificateVm.RevokeCommand.CanExecute(null) && certificateVm.DeleteCommand.CanExecute(null), "Self-signed certificates can be deleted but cannot use ACME renewal or revocation.");
    certificateVm.SelectedCertificate = certificate with { Status = RelaxKonOS.Protocol.Certificates.CertificateStatus.Revoked };
    Check(!certificateVm.RenewCommand.CanExecute(null) && !certificateVm.RevokeCommand.CanExecute(null), "Revoked certificates cannot repeat ACME lifecycle actions.");
    certificateVm.SelectedCertificate = certificate;
    var httpsVm = new RelaxKonOS.App.Settings.Views.ServerHttpsViewModel(null!, new LayoutCertificatePermissions(), LocalizedText.Get);
    httpsVm.Certificates.Add(certificate);
    httpsVm.SelectedCertificate = certificate;
    var httpsView = new RelaxKonOS.App.Settings.Views.ServerHttpsDialogView { DataContext = httpsVm, Language = localization };
    host.Width = 660; host.Height = 480; host.Content = httpsView;
    Dispatcher.UIThread.RunJobs();
    Check(ReferenceEquals(httpsView.GetVisualDescendants().OfType<ComboBox>().Single().SelectedItem, certificate), "HTTPS selection uses the managed certificate.");
    var replace = httpsView.GetVisualDescendants().OfType<Button>().Single(button => button.Classes.Contains("primary"));
    Check(replace.TranslatePoint(default, httpsView) is { } point && point.Y >= 0 && point.Y + replace.Bounds.Height <= httpsView.Bounds.Height, "HTTPS replacement action fits the dialog.");
    Check(httpsVm.SelectedCertificateDomains.Contains("192.168.1.2") && httpsVm.SelectedCertificateDomains.Contains("server.example.test"), "HTTPS replacement presents all certificate names.");
    var fingerprintLabel = LocalizedText.Get("settings.server_https.fingerprint.sha256");
    Check(fingerprintLabel != "settings.server_https.fingerprint.sha256" &&
        httpsView.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text == fingerprintLabel) &&
        !httpsView.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Text?.StartsWith("certificates.") == true ||
            text.Text?.StartsWith("settings.server_https.") == true || text.Text?.Contains("[missing:") == true),
        "HTTPS labels resolve from settings in every language.");
    Check(string.IsNullOrEmpty(httpsVm.OperationLog), "Opening HTTPS settings does not change the server certificate.");
    var failure = new RelaxKonOS.Protocol.Certificates.CertificateOperationDto(Guid.NewGuid(), certificate.Id, "renew",
        RelaxKonOS.Protocol.Certificates.CertificateOperationState.Failed, "failed", "certificate.validation_failed", now.AddMinutes(-2), now);
    var renewed = certificate with { Renewal = new(true, 1, now.AddDays(1), false, [new(true, failure)]) };
    certificateVm.Certificates[0] = renewed;
    certificateVm.SelectedCertificate = renewed;
    Check(certificateVm.SelectedRenewalText.Contains(CertificateLabel("certificates.renewal.automatic"))
        && certificateVm.SelectedRenewalText.Contains(CertificateLabel("certificates.renewal.state.failed"))
        && !certificateVm.SelectedRenewalText.Contains("{0}") && !certificateVm.SelectedRenewalText.Contains("[missing:"),
        "Renewal failure has localized source, status and formatted times.");
    var historyRequested = false;
    var renewalView = new RelaxKonOS.App.Certificates.Views.CertificateListView(
        () => Task.CompletedTask, () => Task.CompletedTask, () => historyRequested = true) { DataContext = certificateVm };
    host.Content = renewalView; host.Width = 800; host.Height = 650;
    Dispatcher.UIThread.RunJobs();
    Check(renewalView.GetVisualDescendants().OfType<DataGrid>().Single().Columns[0].Header as string
        == CertificateLabel("certificates.column.domain"), "The application assembly resolves the certificate grid headers.");
    Check(renewalView.GetVisualDescendants().OfType<TextBlock>()
        .Any(text => text.Text == CertificateLabel("certificates.status_value.active")),
        "The application assembly resolves the certificate status cells.");
    Check(!renewalView.GetVisualDescendants().OfType<Expander>().Any(), "Renewal history is a separate view and preserves certificate table space.");
    var historyButton = renewalView.GetVisualDescendants().OfType<Button>().Single(button => button.Content as string == CertificateLabel("certificates.renewal.title"));
    historyButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    Check(historyRequested, "Renewal history action invokes the current navigation callback.");
    var searchBox = renewalView.FindControl<TextBox>("CertificateSearch")!;
    var other = renewed with { Id = Guid.NewGuid(), PrimaryDomain = "other.test",
        SubjectAlternativeNames = ["mail.other.test"], Issuer = "Review CA", SerialNumber = "9090" };
    certificateVm.Certificates.Add(other);
    searchBox.Focus();
    host.KeyTextInput("SERVER.example　123");
    Dispatcher.UIThread.RunJobs();
    Check(certificateVm.VisibleCertificates.Count == 1 && certificateVm.SelectedCertificate == renewed,
        "Domain aliases and serial number retain the selected certificate.");
    certificateVm.CertificateFilter = "mail review 9090";
    Dispatcher.UIThread.RunJobs();
    Check(certificateVm.VisibleCertificates.Count == 1 && certificateVm.VisibleCertificates.Contains(other) &&
        certificateVm.SelectedCertificate == null && !certificateVm.DeleteCommand.CanExecute(null) &&
        !renewalView.FindControl<StackPanel>("SelectionActions")!.IsVisible,
        "A filtered-out selection cannot transfer its actions to another certificate.");
    certificateVm.CertificateFilter = "mail 123";
    Dispatcher.UIThread.RunJobs();
    Check(certificateVm.NoCertificateMatches && certificateVm.Certificates.Count == 2,
        "Terms must match the same certificate without changing the source list.");
    host.KeyPress(Avalonia.Input.Key.Escape, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Escape, null);
    host.KeyRelease(Avalonia.Input.Key.Escape, Avalonia.Input.RawInputModifiers.None, Avalonia.Input.PhysicalKey.Escape, null);
    Dispatcher.UIThread.RunJobs();
    Check(searchBox.IsFocused && !certificateVm.HasCertificateFilter && certificateVm.VisibleCertificates.Count == 2 &&
        certificateVm.SelectedCertificate == null, "Escape restores the list without selecting a new target.");
    certificateVm.Certificates.Remove(other);
    certificateVm.SelectedCertificate = renewed;
    Dispatcher.UIThread.RunJobs();
    Check(historyButton.TranslatePoint(default, renewalView) is { } renewalPoint && renewalPoint.Y + historyButton.Bounds.Height <= renewalView.Bounds.Height,
        "Renewal history action fits the certificate workspace.");
    if (culture == "zh-CN") {
        using var renewalBitmap = new RenderTargetBitmap(new PixelSize(800, 650));
        renewalBitmap.Render(renewalView);
        renewalBitmap.Save(Path.Combine(output, $"CertificateRenewal-{mode}.png"), PngBitmapEncoderOptions.Default);
    }
    var overview = new RelaxKonOS.App.Certificates.Views.CertificateOverviewView(
        () => Task.CompletedTask, () => Task.CompletedTask, () => { }) { DataContext = certificateVm };
    host.Content = overview;
    Dispatcher.UIThread.RunJobs();
    Check(overview.GetVisualDescendants().OfType<TextBlock>()
        .Any(text => text.Text == CertificateLabel("certificates.overview.total")),
        "The application assembly resolves the overview labels.");
    var runs = new RelaxKonOS.App.Certificates.Views.CertificateRenewalRunsView { DataContext = certificateVm };
    host.Content = runs;
    Dispatcher.UIThread.RunJobs();
    Check(runs.GetVisualDescendants().OfType<DataGrid>().Single().Columns[0].Header as string
        == CertificateLabel("certificates.renewal.source"), "The application assembly resolves the renewal grid headers.");
    var loginRequired = new RelaxKonOS.App.Certificates.Views.CertificateLoginRequiredView(localization);
    host.Content = loginRequired;
    Dispatcher.UIThread.RunJobs();
    Check(loginRequired.FindControl<TextBlock>("Notice")!.Text
        == CertificateLabel("certificates.login_required"), "The certificate sign-in prompt resolves from the application assembly.");
    host.Content = httpsView;
    if (culture == "zh-CN")
    {
        using var bitmap = new RenderTargetBitmap(new PixelSize(660, 480));
        bitmap.Render(httpsView);
        bitmap.Save(Path.Combine(output, $"ServerHttps-{mode}.png"), PngBitmapEncoderOptions.Default);
    }
    cases++;
}

if (certificatesOnly)
{
    host.Close();
    Console.WriteLine($"PASS: {cases} certificate and HTTPS settings layouts.");
    return;
}

// Remaining built-in operations share a one-row footer and opt-in output.
foreach (var culture in new[] { "en-US", "zh-CN", "ja-JP" })
{
    settings.Language = culture;
    using var tunnels = new RelaxKonOS.App.Tunnels.TunnelManagerViewModel(null!, true, key => RelaxKonOS.App.Tunnels.TunnelsLocalization.Resolve(localization, key, key));
    tunnels.IsBusy = true;
    tunnels.StatusText = new(() => "Applying tunnel");
    var tunnelView = new RelaxKonOS.App.Tunnels.Views.TunnelManagerView { DataContext = tunnels };
    host.Width = 800; host.Height = 520; host.Content = tunnelView;
    Dispatcher.UIThread.RunJobs();
    var log = tunnelView.GetVisualDescendants().OfType<TextBox>().Single();
    var toggle = tunnelView.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>().Single();
    Check(!log.IsEffectivelyVisible, "Tunnel output is hidden by default.");
    var footer = log.GetVisualAncestors().OfType<Border>().First();
    Check(footer.Bounds.Height <= 40, "Tunnel status uses one row.");
    toggle.IsChecked = true; Dispatcher.UIThread.RunJobs();
    Check(log.IsEffectivelyVisible && log.Text!.Contains("Applying tunnel"), "Tunnel output opens and includes current work.");
    toggle.IsChecked = false; Dispatcher.UIThread.RunJobs();
    Check(tunnels.IsBusy && footer.Bounds.Height <= 40, "Closing tunnel output returns space without stopping work.");
    if (culture == "zh-CN")
    {
        using var bitmap = new RenderTargetBitmap(new PixelSize(800, 520));
        bitmap.Render(tunnelView);
        bitmap.Save(Path.Combine(output, "Tunnels-compact.png"), PngBitmapEncoderOptions.Default);
    }
    cases++;
    // Applications no longer own an installation panel: the shared, observation-only dependency area
    // is the one component surface they keep, so the compact layout check follows that control.
    using (var dependency = new RelaxKonOS.Client.Apps.ComponentCenter.ComponentDependencySettingsViewModel(
        "relaxkonos.tunnels", null, null, null!, () => 0, _ => { }))
    {
        var dependencyView = new RelaxKonOS.Client.Apps.ComponentCenter.ComponentDependencySettingsView { DataContext = dependency };
        host.Content = dependencyView; Dispatcher.UIThread.RunJobs();
        var manageLabel = RelaxKonOS.Client.Localization.LocalizedText.Get("component_center.manage_dependency");
        var manageButtons = dependencyView.GetVisualDescendants().OfType<Button>()
            .Where(button => button.Content?.ToString() == manageLabel).ToList();
        Check(manageButtons.Count == 2, "The shared dependency area offers one Component Center entry per declared component.");
        Check(dependencyView.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                text.Text == RelaxKonOS.Client.Localization.LocalizedText.Get("component_center.dependency.title")),
            "The dependency area names itself instead of reusing an application installation banner.");
        Check(dependencyView.Bounds.Width <= host.Width, "The dependency area fits the application width without horizontal scrolling.");
    }
    cases++;
}
ExplorerAddressChecks.Run(host);
BrowserChecks.Run(host, settings, appearance, output);
ProxyTrafficPollingChecks.Run(host, localization);
host.Close();
Console.WriteLine($"PASS: {cases} real-page layouts across 3 languages, 2 modes and 3 system styles. Screenshots: {output}");
static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}
public sealed class LayoutApp : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        Styles.Add(new StyleInclude(new Uri("avares://Avalonia.Controls.DataGrid/"))
            { Source = new Uri("avares://Avalonia.Controls.DataGrid/Themes/Fluent.xaml") });
        Styles.Add(new StyleInclude(new Uri("avares://RelaxKonOS.UI/"))
            { Source = new Uri("avares://RelaxKonOS.UI/Themes/RelaxKonOSTheme.axaml") });
    }
}
public sealed class LayoutCertificatePermissions : RelaxKonOS.AppSDK.IAppPermissionScope
{
    public RelaxKonOS.AppSDK.AppPermissionStatus GetStatus(string permissionId) => RelaxKonOS.AppSDK.AppPermissionStatus.Granted;
    public bool IsGranted(string permissionId) => true;
    public Task<RelaxKonOS.AppSDK.AppPermissionStatus> RequestAsync(string permissionId, CancellationToken cancellationToken = default) => Task.FromResult(GetStatus(permissionId));
    public Task OpenSettingsAsync() => Task.CompletedTask;
}
