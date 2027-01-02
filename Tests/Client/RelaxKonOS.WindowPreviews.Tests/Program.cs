using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Windows.Input;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using System.Runtime.InteropServices;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Diagnostics;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.Services.Theming;
using RelaxKonOS.Client.Services.SystemUi;
using RelaxKonOS.Client.Views.Shell;
using RelaxKonOS.Client.ViewModels.Shell;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Runtime;
using RelaxKonOS.Protocol.Workspace.SystemStyles;
using RelaxKonOS.UI.Themes.SystemStyle;
using RelaxKonOS.Shell;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.WindowManager;
using WindowManagerService = RelaxKonOS.WindowManager.WindowManager;
using WindowState = RelaxKonOS.Core.Windows.WindowState;
using WindowRect = RelaxKonOS.Core.Primitives.Rect;

if (args is ["--guardian-linux-live"] or ["--guardian-windows-live", _, _, _])
{
    try
    {
        if (args.Length == 1) await GuardianLiveChecks.RunAsync();
        else await GuardianLiveChecks.RunWindowsAsync(int.Parse(args[1]), args[2], args[3]);
    }
    catch (Exception error)
    {
        Console.WriteLine("STOP Guardian client " + error.GetType().Name);
        Environment.ExitCode = 1;
    }
    return;
}

if (args is ["--sftp-runtime-only"])
{
    await SftpRuntimeChecks.RunAsync();
    return;
}

if (args is ["--staging-interruption-worker", var attempt])
{
    await StagingInterruptionChecks.WorkerAsync(Guid.ParseExact(attempt, "N"));
    return;
}

if (args is ["--forward-test-child"])
{
    await Task.Delay(TimeSpan.FromSeconds(30));
    return;
}

if (args is ["--direct-deploy-desktop"])
{
    DirectDeployDesktopHost.Run(args);
    return;
}
if (args.Contains("--desktop-live-review") || args.Contains("--fused-live-review") || args.Contains("--fused-all-apps-review") || args.Contains("--fused-ssh-review"))
{
    LiveFusedApplicationReview.Run(args);
    return;
}

try
{
if (args is ["--video-package-only", var videoArchive])
{
    ExamplePackageChecks.RunIsolated(videoArchive);
    return;
}
if (args is ["--certificates-package-only", var certificatesArchive])
{
    ExamplePackageChecks.RunCertificates(certificatesArchive);
    return;
}
if (args is ["--task-manager-package-only", var taskArchive])
{
    ExamplePackageChecks.RunTaskManager(taskArchive);
    return;
}
if (args is ["--example-packages-only", var imageArchive, var monitorArchive, var helpArchive])
{
    ExamplePackageChecks.RunIsolated(imageArchive, monitorArchive, helpArchive);
    return;
}
if (args is ["--video-package-only", ..])
    throw new ArgumentException("Use --video-package-only <video.roapp>.");
if (args is ["--example-packages-only", ..])
    throw new ArgumentException("Use --example-packages-only <image.roapp> <monitor.roapp> <help.roapp>.");
LanguageSwitchDiagnostics.Initialize(Path.Combine(AppContext.BaseDirectory, "preview-qa", "logs"));
TaskbarPreviewDiagnostics.Initialize(Path.Combine(AppContext.BaseDirectory, "preview-qa", "logs"));
if (args is ["--linux-nginx-uninstall-handoff" or "--nginx-uninstall-handoff" or "--linux-inbound-uninstall-handoff" or "--inbound-uninstall-handoff" or "--remote-certificate-uninstall-handoff" or "--certificate-uninstall-handoff" or "--history-uninstall-handoff" or "--linux-history-uninstall-handoff", var historyServer])
{
    Environment.ExitCode = 64;
    if (!Console.IsInputRedirected || !Console.IsOutputRedirected) return;
    NativeShellScaleChecks.RunNative(async () =>
    {
        using var nativeAppearance = new AppearanceService(Application.Current!, new SystemStyleRegistry());
        var nativeSettings = new ShellSettings(nativeAppearance);
        var nativeLanguage = new LocalizationService(nativeSettings, new SshDesktopSession(null!, nativeSettings));
        using var nativeServices = new ServiceCollection().AddSingleton(nativeLanguage).BuildServiceProvider();
        typeof(RelaxKonOS.Client.App).GetProperty(nameof(RelaxKonOS.Client.App.Services))!.SetValue(null, nativeServices);
        Environment.ExitCode = args[0] is "--nginx-uninstall-handoff" or "--linux-nginx-uninstall-handoff"
            ? await NginxRemovalHandoffChecks.RunAsync(historyServer, nativeSettings, nativeLanguage, args[0] == "--linux-nginx-uninstall-handoff")
            : args[0] is "--inbound-uninstall-handoff" or "--linux-inbound-uninstall-handoff"
            ? await InboundUninstallHandoffChecks.RunAsync(historyServer, nativeSettings, nativeLanguage, args[0] == "--linux-inbound-uninstall-handoff")
            : args[0] is "--certificate-uninstall-handoff" or "--remote-certificate-uninstall-handoff"
            ? await CertificateUninstallHandoffChecks.RunAsync(historyServer, nativeSettings, nativeLanguage, args[0] == "--remote-certificate-uninstall-handoff")
            : await RecordUninstallHandoffChecks.NativeHistoryAsync(historyServer, args[0], nativeLanguage);
    });
    return;
}
if (args is ["--native-browser-shells", var address, var mode])
{
    NativeBrowserShellChecks.Run(new Uri(address), mode);
    return;
}
if (args is ["--native-help-center"])
{
    NativeShellScaleChecks.RunNative(HelpCenterChecks.VerifyNativeAsync, allowX11: true);
    return;
}
if (args is ["--native-squid"])
{
    NativeShellScaleChecks.RunNative(SquidWorkspaceChecks.VerifyNativeAsync);
    return;
}
if (args is ["--native-shell-scale", "en-US" or "zh-CN" or "ja-JP"] or
    ["--native-shell-scale", "en-US" or "zh-CN" or "ja-JP", "--dark"])
{
    NativeShellScaleChecks.Run(false, args.Length == 3, args[1]);
    return;
}
if (args is ["--native-shell-scale" or "--native-shell-close"] or ["--native-shell-scale" or "--native-shell-close", "--dark"])
{
    NativeShellScaleChecks.Run(args[0] == "--native-shell-close", args.Length == 2);
    return;
}
if (args is ["--native-video-package", var videoPackage])
{
    ExamplePackageChecks.RunNativeVideo(videoPackage);
    return;
}
if (args is ["--official-browser-native", _, _] or ["--notepad-focus-native"] or ["--native-file-session"] or ["--native-video-worker", _, _])
{
    if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Native window acceptance requires Windows.");
    var osArchitecture = RuntimeInformation.OSArchitecture;
    var processArchitecture = RuntimeInformation.ProcessArchitecture;
    if (osArchitecture != processArchitecture)
        throw new PlatformNotSupportedException($"Native window acceptance requires a {osArchitecture} test runner. This process is {processArchitecture}.");
    Console.WriteLine($"Native window acceptance on Windows {osArchitecture}, process {processArchitecture}.");
    var result = new TaskCompletionSource();
    var thread = new Thread(() =>
    {
        try
        {
            AppBuilder.Configure<PreviewTestApp>().UsePlatformDetect().SetupWithoutStarting();
            using var nativeAppearance = new AppearanceService(Application.Current!, new SystemStyleRegistry());
            var nativeSettings = new ShellSettings(nativeAppearance);
            var nativeLanguage = new LocalizationService(nativeSettings, new SshDesktopSession(null!, nativeSettings));
            using var nativeServices = new ServiceCollection().AddSingleton(nativeLanguage).BuildServiceProvider();
            typeof(RelaxKonOS.Client.App).GetProperty(nameof(RelaxKonOS.Client.App.Services))!.SetValue(null, nativeServices);
            if (args is ["--native-video-worker", var nativeRoot, var archive])
                ExamplePackageChecks.Run(nativeSettings, nativeLanguage, nativeRoot, [archive], nativeVideo: true);
            else if (args is ["--native-file-session"])
                NotepadWorkspaceChecks.RunLinuxFileSession(nativeSettings, nativeLanguage);
            else if (args is ["--notepad-focus-native"])
                NotepadWorkspaceChecks.Run(nativeSettings, nativeLanguage, nativeFocusOnly: true);
            else
                OfficialRoappChecks.Run(args[1], nativeSettings, nativeLanguage, new Uri(args[2]));
            result.SetResult();
        }
        catch (Exception error) { result.SetException(error); }
    });
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    result.Task.GetAwaiter().GetResult();
    return;
}
AppBuilder.Configure<PreviewTestApp>().UseSkia()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false }).SetupWithoutStarting();
using var appearance = new AppearanceService(Application.Current!, new SystemStyleRegistry());
var settings = new ShellSettings(appearance);
var localization = new LocalizationService(settings, new SshDesktopSession(null!, new RelaxKonOS.Client.Services.ShellSettings(null!)));
using var services = new ServiceCollection().AddSingleton(localization).AddSingleton(new SshDesktopSession(null!, new RelaxKonOS.Client.Services.ShellSettings(null!))).BuildServiceProvider();
// The XAML localization extension resolves the host application's singleton provider.
typeof(RelaxKonOS.Client.App).GetProperty(nameof(RelaxKonOS.Client.App.Services))!.SetValue(null, services);
if (args is ["--git-build-live" or "--database-live" or "--docker-live-resolution" or "--frpc-alert-handoff" or "--docker-alert-handoff" or "--docker-ping-handoff" or "--docker-container-handoff" or "--docker-image-handoff" or "--docker-target-network-handoff" or "--docker-volume-handoff" or "--nginx-live-handoff" or "--nginx-ula-handoff" or "--nginx-private-handoff" or "--nginx-live-publication" or "--tunnels-live-handoff" or "--proxy-live-handoff" or "--smb-live-handoff" or "--smb-removal-live-handoff" or "--windows-firewall-live-handoff" or "--windows-firewall-write-handoff" or "--firewall-live-handoff" or "--firewall-incoming-live-handoff" or "--firewall-outgoing-live-handoff" or "--firewall-incoming-reject-live-handoff" or "--firewall-outgoing-reject-live-handoff" or "--squid-live-handoff" or "--subscription-live-handoff" or "--profile-live-handoff" or "--bookmark-uninstall-handoff" or "--proxy-uninstall-handoff" or "--tunnel-uninstall-handoff" or "--backup-uninstall-handoff" or "--linux-proxy-uninstall-handoff" or "--linux-bookmark-uninstall-handoff" or "--remote-backup-uninstall-handoff" or "--linux-retained-volume" or "--linux-deployment-uninstall-handoff" or "--compose-uninstall-handoff", var handoffServer])
{
    Environment.ExitCode = NativeSiteHandoffChecks.Run(handoffServer, args[0], localization);
    return;
}
if (args is ["--catalog-live-desktop", var liveCatalogServer, var liveCatalogPackage, var liveCatalogPhase]
    && liveCatalogPhase is "absent" or "install")
{
    ApplicationCatalogLiveChecks.Run(liveCatalogServer, liveCatalogPackage, liveCatalogPhase);
    return;
}
if (args.Contains("--grid-palette-only")) { GridPaletteChecks.Run(appearance); return; }
if (args.Contains("--list-palette-only")) { ListPaletteChecks.Run(appearance); return; }
if (args.Contains("--choice-palette-only")) { ChoicePaletteChecks.Run(appearance); return; }
if (args.Contains("--combo-palette-only")) { ComboBoxPaletteChecks.Run(appearance); return; }
if (args.Contains("--field-focus-only")) { CheckFieldFocus(appearance); return; }
static void CheckFieldFocus(AppearanceService appearance)
{
    var output = Path.GetFullPath("artifacts/modern-ui/fields");
    Directory.CreateDirectory(output);
    foreach (var mode in new[] { RelaxKonOS.Protocol.Desktop.ThemeKind.Light, RelaxKonOS.Protocol.Desktop.ThemeKind.Dark })
    foreach (var contrast in new[] { false, true })
    foreach (var scale in new[] { 1d, 2d })
    {
        appearance.SetAccessibility(true, contrast);
        appearance.Apply(mode, null, "relaxkonos.windows-like");
        var first = new TextBox { Text = "服务器名称 · Workspace" };
        var second = new TextBox { Text = "files.example.net" };
        var stack = new StackPanel { Margin = new Thickness(12), Spacing = 12, Children = { first, second } };
        var surface = new Border { Child = stack };
        var host = new Window { Width = 360 * scale, Height = 144 * scale,
            Content = new LayoutTransformControl { Child = surface, LayoutTransform = new ScaleTransform(scale, scale) } };
        host.Show();
        try
        {
            surface.Background = (IBrush)first.FindResource("SurfaceBrush")!;
            second.Focus(NavigationMethod.Tab);
            host.UpdateLayout();
            var outline = first.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_BorderElement");
            var text = first.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.TextPresenter>().Single();
            var origin = text.TranslatePoint(default, host);
            var bounds = (first.Bounds, second.Bounds, text.Bounds);
            Check(first.Focus(NavigationMethod.Tab), "Focus enters the editor.");
            host.UpdateLayout();
            Check(bounds == (first.Bounds, second.Bounds, text.Bounds) && origin == text.TranslatePoint(default, host),
                "Text and adjacent fields stay in place.");
            Check(outline.BorderThickness == new Thickness(1) && outline.BoxShadow.Count == 1 &&
                outline.BoxShadow[0].IsInset && outline.BoxShadow[0].Color == ((ISolidColorBrush)first.FindResource("FocusBorderBrush")!).Color,
                "The field draws its current palette focus line inside the outline.");
            var foreground = ((ISolidColorBrush)first.FindResource("TextPrimaryBrush")!).Color;
            var background = ((ISolidColorBrush)first.FindResource("SurfaceRaisedBrush")!).Color;
            void CheckColors(string state)
            {
                Check(((ISolidColorBrush)text.Foreground!).Color == foreground &&
                    ((ISolidColorBrush)outline.Background!).Color == background,
                    $"{state} field uses the active palette.");
            }
            CheckColors("Focused");
            first.SetValue(DataValidationErrors.ErrorsProperty, new object[] { "Invalid name" });
            host.UpdateLayout();
            var name = $"{mode}-{contrast}-{scale}";
            using var image = new RenderTargetBitmap(new PixelSize((int)host.Width, (int)host.Height));
            image.Render((Control)host.Content!);
            image.Save(Path.Combine(output, name + ".png"));
            CheckColors("Invalid");
            Check(Equals(outline.BorderBrush, first.FindResource("DangerBrush")) && outline.BoxShadow.Count == 1,
                $"Invalid field retains focus and error cues ({name}, {outline.BorderBrush}).");
            second.Focus(NavigationMethod.Tab);
            host.UpdateLayout();
            Check(outline.BoxShadow.Count == 0 && Equals(outline.BorderBrush, first.FindResource("DangerBrush")),
                "Leaving the field removes only the focus indicator.");
            first.ClearValue(DataValidationErrors.ErrorsProperty);
            host.MouseMove(first.TranslatePoint(new Point(20, 12), host)!.Value);
            host.UpdateLayout();
            Check(first.IsPointerOver && !first.IsFocused && !Equals(outline.BorderBrush, first.FindResource("DangerBrush")),
                "Hover keeps keyboard focus on the next field and clears the resolved error.");
            CheckColors("Hovered");
        }
        finally { host.Close(); }
    }
}
if (args.Contains("--button-focus-only")) { CheckActionFocus(appearance); return; }
static void CheckActionFocus(AppearanceService appearance)
{
    foreach (var mode in new[] { RelaxKonOS.Protocol.Desktop.ThemeKind.Light, RelaxKonOS.Protocol.Desktop.ThemeKind.Dark })
    foreach (var scale in new[] { 1d, 2d })
    {
        appearance.Apply(mode, null, "relaxkonos.windows-like");
        var samples = NativeShellScaleChecks.SamplePalettes(mode).ToArray();
        var panel = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal };
        var host = new Window { Width = 960, Height = 200,
            Content = new LayoutTransformControl { Child = panel, LayoutTransform = new Avalonia.Media.ScaleTransform(scale, scale) } };
        var start = new Button { Content = "…" };
        panel.Children.Add(start);
        var buttons = new[] { new Button { Content = "取消" }, new Button { Content = "Save changes", Classes = { "primary" } },
            new Button { Content = "删除", Classes = { "danger" } },
            new Button { Content = "Settings", Classes = { "workspace-nav", "nav-selected" } } };
        foreach (var button in buttons) panel.Children.Add(button);
        host.Show();
        try
        {
            start.Focus(NavigationMethod.Tab);
            host.UpdateLayout();
            var bounds = buttons.Select(button => button.Bounds).ToArray();
            foreach (var button in buttons)
            {
                var ring = button.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PART_ActionFocus");
                var stroke = button.BorderBrush;
                var thickness = button.BorderThickness;
                Check(button.Focus(NavigationMethod.Tab), "Keyboard focus reaches the action.");
                host.UpdateLayout();
                var brush = button.Classes.Contains("primary") ? "TextOnAccentBrush" :
                    button.Classes.Contains("danger") ? "TextOnDangerBrush" : "FocusRingBrush";
                Check(!ring.IsHitTestVisible && ring.BorderThickness == (Thickness)button.FindResource("FocusRingThickness")! &&
                    Equals(ring.BorderBrush, button.FindResource(brush)), $"Focus ring on {button.Content} uses {brush}.");
                Check(bounds.SequenceEqual(buttons.Select(b => b.Bounds)) && Equals(button.BorderBrush, stroke) &&
                    button.BorderThickness == thickness, $"{mode} {scale}x focus preserves button geometry and selection.");
                start.Focus(NavigationMethod.Tab);
                host.UpdateLayout();
                Check(ring.BorderThickness == default, "Focus leaves no stale outline.");
                button.Focus(NavigationMethod.Tab);
                foreach (var (name, palette) in samples)
                {
                    appearance.Apply(mode, palette, "relaxkonos.windows-like");
                    Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                    var colors = RelaxKonOS.Protocol.Workspace.ThemePaletteDefaults.Resolve(palette,
                        mode == RelaxKonOS.Protocol.Desktop.ThemeKind.Dark);
                    var ink = ((ISolidColorBrush)ring.BorderBrush!).Color;
                    var fill = ((ISolidColorBrush)button.Background!).Color;
                    if (fill.A == 0) fill = ((ISolidColorBrush)button.FindResource("SurfaceBrush")!).Color;
                    var ratio = ApplicationReadinessShellChecks.Contrast(ink, fill);
                    var textRatio = ApplicationReadinessShellChecks.Contrast(((ISolidColorBrush)button.Foreground!).Color, fill);
                    Check(textRatio >= 4.5 && (!button.Classes.Contains("nav-selected") ||
                        Equals(button.BorderBrush, button.FindResource("AccentBrush"))),
                        $"{name} {mode} {scale}x {button.Content} text contrast {textRatio:F2}:1.");
                    Check(button.IsFocused && !ring.IsHitTestVisible && ink == Color.Parse(colors[brush[..^5]]) &&
                        ratio >= 3 && ring.BorderThickness == (Thickness)button.FindResource("FocusRingThickness")! &&
                        bounds.SequenceEqual(buttons.Select(b => b.Bounds)) && button.BorderThickness == thickness,
                        $"{name} {mode} {scale}x {button.Content} retains focus and geometry with {ink} on {fill} ({ratio:F2}:1).");
                }
                appearance.Apply(mode, null, "relaxkonos.windows-like");
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                Check(button.IsFocused && Equals(ring.BorderBrush, button.FindResource(brush)),
                    "Restoring the default palette preserves the focused action.");
                start.Focus(NavigationMethod.Tab);
            }

            var baseline = RelaxKonOS.Protocol.Workspace.AppearancePreferencesDto.Default with { Mode = mode };
            foreach (var (name, palette) in samples.Append((Name: "default", Preferences: baseline))
                .Append((Name: "mid-tone", Preferences: baseline with { AccentOverride = "#777777" })))
            {
                appearance.Apply(mode, palette, "relaxkonos.windows-like");
                Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                foreach (var action in buttons.Skip(1).Take(2))
                {
                    var center = action.TranslatePoint(new Point(action.Bounds.Width / 2, action.Bounds.Height / 2), host)!.Value;
                    void CheckState(string state)
                    {
                        Dispatcher.UIThread.RunJobs(); host.UpdateLayout();
                        var fill = ((ISolidColorBrush)action.Background!).Color;
                        var ink = ((ISolidColorBrush)action.Foreground!).Color;
                        var ratio = ApplicationReadinessShellChecks.Contrast(ink, fill);
                        var role = action.Classes.Contains("primary") ? "Accent" : "Danger";
                        Check(Equals(action.Background, action.FindResource(role + state + "Brush")) && ratio >= 4.5,
                            $"{name} {mode} {scale}x {role}{state} text {ink} on {fill} ({ratio:F2}:1).");
                    }
                    host.MouseMove(center);
                    CheckState("Hover");
                    host.MouseDown(center, MouseButton.Left);
                    CheckState("Pressed");
                    host.MouseUp(center, MouseButton.Left);
                    host.MouseMove(new Point(1, 1));
                    CheckState("");
                }
            }
        }
        finally { host.Close(); }
    }
}
if (args.Contains("--window-close-guards-only")) { TopLevelWindowCloseGuardChecks.Run(); return; }
if (args.Contains("--windows11-only")) { Windows11DesktopChecks.RunAsync().GetAwaiter().GetResult(); return; }
if (args.Contains("--memory-lifecycle-only")) { MemoryLifecycleChecks.Run(settings, localization, services); return; }
if (args is ["--shell-package-startup", var startupPackage])
{
    ApplicationReadinessShellChecks.Run(settings, localization, services, startupPackage);
    return;
}
if (args.Contains("--readiness-only"))
{
    RemoteClockChecks.Run(settings, localization, services);
    ApplicationReadinessShellChecks.Run(settings, localization, services);
    return;
}
if (args.Contains("--websites-only"))
{
    var previousLanguage = settings.Language;
    try
    {
        var labels = new HashSet<string>(StringComparer.Ordinal);
        foreach (var culture in new[] { "en-US", "zh-CN", "ja-JP" })
        {
            settings.Language = culture;
            var label = localization.Get("webservers.current.management_hint", "");
            if (string.IsNullOrWhiteSpace(label) || !labels.Add(label))
                throw new InvalidOperationException($"Missing distinct web server text for {culture}.");
        }
        Console.WriteLine("Web Server Manager resources resolved in all three languages.");
    }
    finally { settings.Language = previousLanguage; }
    WebSiteEditorChecks.Run();
    WebSiteReadRecoveryChecks.Run();
    WebSiteScopeChecks.Run();
    CurrentNginxChecks.Run();
    return;
}
// Runs the settings interaction checks in isolation: the full suite stops at an unrelated
// installer wizard failure before reaching them.
if (args.Contains("--settings-only"))
{
    HostTimeCompletionChecks.Run(localization);
    HostIdentityCompletionChecks.Run(localization);
    SettingsInteractionChecks.Run(settings, localization);
    HostNetworkChecks.Run(settings, localization);
    return;
}
if (args.Contains("--language-switch-only")) { LanguageSwitchChecks.Run(settings, localization); return; }
if (args.Contains("--settings-window-only")) { SettingsWindowChecks.Run(settings, localization); return; }
if (args.Contains("--host-network-only")) { HostNetworkChecks.Run(settings, localization); return; }
if (args.Contains("--workspace-environment-only")) { WorkspaceEnvironmentEditorChecks.Run(settings, localization); return; }
if (args is ["--settings-package-only", var settingsSource]) { SettingsWindowChecks.Run(settings, localization, settingsSource); return; }
if (args is ["--explorer-package-only", var explorerSource]) { SettingsWindowChecks.Run(settings, localization, explorerSource, explorerPackage: true); return; }
if (args is ["--server-center-package-only", var serverCenterSource]) { SettingsWindowChecks.Run(settings, localization, serverCenterSource, serverCenterPackage: true); return; }
if (args is ["--component-center-package-only", var centerSource]) { SettingsWindowChecks.Run(settings, localization, centerSource, componentCenter: true); return; }
if (args.Contains("--device-settings-only")) { DesktopDeviceSettingsChecks.Run(settings, appearance); return; }
if (args.Contains("--component-download-preview"))
{
    var downloadOutput = Path.Combine(AppContext.BaseDirectory, "preview-qa", "component-download");
    Directory.CreateDirectory(downloadOutput);
    foreach (var language in new[] { "zh-CN", "en-US", "ja-JP" })
    foreach (var dark in new[] { false, true })
    {
        settings.Language = language;
        settings.Appearance = settings.Appearance with { Mode = dark ? RelaxKonOS.Protocol.Desktop.ThemeKind.Dark : RelaxKonOS.Protocol.Desktop.ThemeKind.Light };
        ComponentDownloadChecks.Render(downloadOutput, language + (dark ? "-dark-" : "-light-"));
    }
    Console.WriteLine(downloadOutput);
    return;
}
if (args.Contains("--database-only")) { DatabaseWorkspaceChecks.Run(settings, localization); PostgreSqlAccountsWorkspaceChecks.Run(settings, localization); return; }
if (args.Contains("--component-installs-only")) { ComponentInstallEntryChecks.Run(); return; }
if (args is ["--help-center-preview", var helpOutput]) { HelpCenterChecks.Render(settings, helpOutput); return; }
if (args.Contains("--help-center-only")) { HelpCenterChecks.Run(); return; }
if (args.Contains("--image-viewer-only")) { ImageViewerWorkspaceChecks.Run(settings, localization); return; }
if (args.Contains("--welcome-only")) { WelcomeWorkspaceChecks.Run(settings, localization, services); return; }
if (args.Contains("--editor-capacity-only")) { NotepadWorkspaceChecks.MeasureCapacity(settings, localization); return; }
if (args.Contains("--notepad-only")) { NotepadWorkspaceChecks.Run(settings, localization); EditorDraftStateChecks.Run(); return; }
if (args.Contains("--file-capability-only")) { Task.Run(FileCapabilitySessionChecks.RunAsync).GetAwaiter().GetResult(); return; }
if (args.Contains("--event-alerts-capability-only")) { Task.Run(() => EventAlertsCapabilityChecks.RunAsync(settings, localization)).GetAwaiter().GetResult(); return; }
if (args.Contains("--certificates-only"))
{
    var previousLanguage = settings.Language;
    try
    {
        var labels = new HashSet<string>(StringComparer.Ordinal);
        var statuses = new HashSet<string>(StringComparer.Ordinal);
        var certificates = new RelaxKonOS.App.Certificates.CertificateManagerViewModel(
            null!, new FirewallTestPermissions(), localization, static () => true);
        foreach (var culture in new[] { "en-US", "zh-CN", "ja-JP" })
        {
            settings.Language = culture;
            var text = RelaxKonOS.App.Certificates.CertificateLocalization.Resolve(localization, "certificates.subtitle", "");
            if (string.IsNullOrWhiteSpace(text) || !labels.Add(text))
                throw new InvalidOperationException($"Missing distinct certificate text for {culture}.");
            var status = certificates.StatusText.Resolve();
            if (status != RelaxKonOS.App.Certificates.CertificateLocalization.Resolve(localization, "certificates.status.loading", "") || !statuses.Add(status))
                throw new InvalidOperationException($"Certificate status did not follow the switch to {culture}.");
            CertificateEditorChecks.ConfirmSelection(localization);
        }
        Console.WriteLine("Certificate Manager resources resolved in all three languages.");
    }
    finally { settings.Language = previousLanguage; }
    CertificateCapabilityChecks.RunAsync(settings, localization).GetAwaiter().GetResult();
    CertificateEditorChecks.Run(localization);
    return;
}
if (args.Contains("--git-capability-only"))
{
    GitCapabilityChecks.RunAsync(settings, localization).GetAwaiter().GetResult();
    return;
}
if (args.Contains("--file-share-dialog-only")) { FileShareDialogChecks.Run(settings); return; }
if (args.Contains("--app-settings-session-only"))
{
    Task.Run(AppSettingsSessionChecks.RunAsync).GetAwaiter().GetResult();
    return;
}
if (args is ["--browser-sync-peer"])
{
    Environment.ExitCode = Task.Run(BrowserSyncPeer.RunAsync).GetAwaiter().GetResult();
    return;
}
if (args.Contains("--browser-capability-only"))
{
    Task.Run(BrowserCapabilityChecks.RunAsync).GetAwaiter().GetResult();
    return;
}
if (args.Contains("--registry-capability-only"))
{
    Task.Run(RegistryCapabilityChecks.RunAsync).GetAwaiter().GetResult();
    Console.WriteLine("PASS: Registry capability checks.");
    return;
}
static void CheckWindowStackFallback()
{
    var desktop = new Canvas();
    var overlay = new Canvas();
    var host = new Window { Width = 800, Height = 520, Content = new Grid { Children = { desktop, overlay } } };
    host.Show();
    try
    {
        var windows = new WindowManagerService();
        windows.Attach(desktop);
        windows.AttachFullScreenHost(overlay);
        windows.SetHostBounds(new WindowRect(0, 0, 800, 470));
        windows.SetFullScreenHostBounds(new WindowRect(0, 0, 800, 520));
        ManagedWindow Open(string title) => windows.Create(new WindowCreateOptions(
            new AppId("preview.stack"), title, new TextBox(), new WindowRect(0, 0, 320, 220)));
        var first = Open("First");
        var second = Open("Second");
        var newest = Open("Newest");
        host.UpdateLayout();
        windows.Focus(first);
        var editor = (TextBox)first.View.Content!;
        editor.Text = "draft";
        Check(editor.Focus(), "Focus the draft before switching windows.");
        editor.SelectionStart = 1;
        editor.SelectionEnd = 4;
        windows.Focus(second);
        windows.Minimize(second);
        Check(editor.IsFocused && editor.SelectionStart == 1 && editor.SelectionEnd == 4,
            "Returning to the editor preserves keyboard focus and the draft selection.");
        Check(windows.ActiveWindow == first && first.IsActive && !second.IsActive,
            "Minimizing returns to the most recently focused visible window.");
        windows.ToggleTaskbar(second);
        windows.Close(second);
        Check(windows.ActiveWindow == first && !second.IsActive && !second.Info.IsFocused,
            "Closing follows stacking order and releases the closed window's focus.");
        Check(editor.IsFocused, "Closing the foreground window returns typing to the previous editor.");
        editor.SelectionStart = 1;
        editor.SelectionEnd = 4;
        windows.Focus(newest);
        editor.Text = "updated";
        windows.Focus(first);
        Check(editor.IsFocused && !(editor.SelectionStart == 1 && editor.SelectionEnd == 4),
            "A background update invalidates the old text selection.");
        windows.Focus(newest);
        editor.IsEnabled = false;
        windows.Focus(first);
        Check(first.View.IsFocused, "A disabled editor falls back to the window frame.");
        editor.IsEnabled = true;
        Check(editor.Focus(), "The editor can take focus again.");
        editor.CaretIndex = 3;
        editor.SelectionStart = editor.SelectionEnd = 3;
        windows.Minimize(first);
        editor.SelectAll();
        windows.ToggleTaskbar(first);
        Check(editor.IsFocused && editor.CaretIndex == 3 && editor.SelectionStart == 3 && editor.SelectionEnd == 3,
            "Restoring from the taskbar resumes typing at the insertion point before minimization.");
        windows.Focus(newest);
        editor.SelectAll();
        windows.Focus(first);
        Check(editor.IsFocused && editor.CaretIndex == 3 && editor.SelectedText == "",
            "Switching windows also restores the insertion point before editing.");
        host.KeyTextInput("!");
        Check(editor.Text == "upd!ated", "Typing on return inserts at the saved caret without replacing the draft.");
        void CheckDraft(string stage) =>
            Check(editor.IsFocused && editor.SelectionStart == 2 && editor.SelectionEnd == 5,
                $"The selected draft survives {stage}.");
        editor.SelectionStart = 2;
        editor.SelectionEnd = 5;
        windows.EnterFullScreen(first);
        CheckDraft("entering full screen");
        windows.ExitFullScreen(first);
        CheckDraft("leaving full screen");
        windows.EnterFullScreen(first);
        using var overview = new WindowOverviewController(windows);
        Check(overview.CycleApplication(1) && newest.IsActive && !overlay.IsHitTestVisible &&
            first.IsFullScreen && !first.View.IsEffectivelyVisible && newest.View.IsEffectivelyVisible,
            "Alt+Tab reveals the regular window without discarding the previous full-screen state.");
        overview.ShowOverview();
        Check(overview.Activate(first.Info.Id) && first.IsActive && first.View.IsEffectivelyVisible &&
            overlay.IsHitTestVisible, "Task view restores the full-screen surface and its input.");
        CheckDraft("switching back through task view");
        windows.Detach();
        windows.Attach(desktop);
        windows.AttachFullScreenHost(overlay);
        CheckDraft("reattaching the full-screen desktop");
        windows.ExitFullScreen(first);
        windows.Detach();
        windows.Attach(desktop);
        windows.AttachFullScreenHost(overlay);
        CheckDraft("reattaching the regular desktop");
        windows.Detach();
        var launcher = new Button { Content = "Launcher" };
        desktop.Children.Add(launcher);
        Check(launcher.Focus(), "The new shell claims focus before the windows attach.");
        windows.Attach(desktop);
        windows.AttachFullScreenHost(overlay);
        Check(launcher.IsFocused, "Reattaching windows preserves the new shell's keyboard focus.");
        desktop.Children.Remove(launcher);
        windows.Focus(first);
        CheckDraft("returning from the new launcher");
        windows.EnterFullScreen(first);
        ModalDialog<bool>? prompt = null;
        var result = windows.ShowDialogAsync<bool>(first, "Unsaved", dialog =>
        {
            prompt = dialog;
            return new TextBox { Text = "pending" };
        });
        var dialogWindow = prompt!.Window!;
        windows.Focus(newest);
        Check(!result.IsCompleted && !dialogWindow.View.IsEffectivelyVisible && !overlay.IsHitTestVisible,
            "Switching away preserves the full-screen dialog without blocking another window.");
        windows.Detach();
        windows.Attach(desktop);
        windows.AttachFullScreenHost(overlay);
        windows.Focus(first);
        Check(dialogWindow.IsActive && dialogWindow.View.IsEffectivelyVisible && overlay.Children.Contains(dialogWindow.View)
            && first.View.IsEffectivelyVisible && overlay.IsHitTestVisible,
            "Switching back after a shell reattach restores the full-screen owner and its modal.");
        prompt.Close(false);
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (windows.Windows.Contains(dialogWindow) && DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
        Check(first.IsActive && !windows.Windows.Contains(dialogWindow), "Dismissing the restored dialog returns to its owner.");
        windows.Minimize(first);
        Check(windows.ActiveWindow == newest && !overlay.IsHitTestVisible,
            "Minimizing a full-screen window releases the overlay.");
        windows.Close(newest);
        Check(windows.ActiveWindow == null && !first.IsActive && !first.Info.IsFocused,
            "Closing the last visible window does not activate a minimized task.");
        windows.ToggleTaskbar(first);
        Check(first.IsFullScreen && first.IsActive && overlay.IsHitTestVisible,
            "The taskbar restores a minimized full-screen task to its overlay.");
        windows.ExitFullScreen(first);
        windows.Minimize(first);
        Check(windows.ActiveWindow == null && !first.IsActive && !first.Info.IsFocused && !overlay.IsHitTestVisible,
            "Minimizing the last task clears both active indicators.");
        Check(overview.CycleApplication(1) && first.IsActive && !overview.CycleApplication(-1),
            "Alt+Tab restores the only minimized window once.");
        windows.Minimize(first);
        var menuTitles = new[]
        {
            new ShellTaskbarWindow(first.Info.Id, "Report", false, true, false),
            new ShellTaskbarWindow(newest.Info.Id, "report", true, false, false)
        };
        foreach (var verb in new string?[] { null, "Close" })
        {
            var selected = first.Info.Id;
            var rows = TaskbarWindowMenu.CreateWindowItems(menuTitles, id => selected = id, "Minimized", "Active", "Waiting", "No matching windows", verb);
            Check(rows[0].Header is Grid header && header.Children.OfType<TextBlock>().Last().Text == "#1" &&
                Equals(ToolTip.GetTip(rows[0]), "Report #1 · Minimized") &&
                Avalonia.Automation.AutomationProperties.GetName(rows[1]) == (verb == null ? "report #2" : "Close report #2"),
                "Switch and close menus distinguish duplicate titles without losing state.");
            rows[1].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Check(selected == newest.Info.Id, "Numbered actions target the correct window ID.");
        }
        var middle = Open("Middle");
        windows.Minimize(middle);
        var latest = Open("Latest");
        windows.Minimize(latest);
        Check(overview.CycleApplication(-1) && first.IsActive,
            "Reverse switching from the desktop starts with the least recently used window.");
        windows.Minimize(first);
        Check(overview.CycleApplication(1) && first.IsActive,
            "Forward switching from the desktop restores the most recently used window.");
    }
    finally { host.Close(); }
}

static void CheckThumbnailTitleChange()
{
    var desktop = new Canvas();
    var host = new Window { Width = 640, Height = 400, Content = desktop };
    host.Show();
    try
    {
        var manager = new WindowManagerService();
        manager.Attach(desktop);
        manager.SetHostBounds(new WindowRect(0, 0, 640, 400));
        var body = new Border { Background = Brushes.Crimson };
        var item = manager.Create(new WindowCreateOptions(new AppId("preview.tests"), "First",
            body, new WindowRect(0, 0, 320, 220)));
        Pump(50);
        item.Thumbnail.Refresh(force: true);
        var initial = item.Thumbnail.Image;
        item.Title = "First";
        Check(initial != null && ReferenceEquals(initial, item.Thumbnail.Image), "Unchanged captions retain the cached preview.");
        item.Title = "Second";
        Check(!item.Thumbnail.HasImage, "A new caption cannot show the previous document.");
        Pump(30);
        manager.Minimize(item);
        Check(item.Thumbnail.HasImage, "Minimize captures a fresh visible frame.");
        body.Background = Brushes.Lime;
        item.Title = "Third";
        item.Thumbnail.Refresh(force: true);
        Check(!item.Thumbnail.HasImage && item.State == WindowState.Minimized,
            "Renaming a minimized window discards the old frame without restoring the window.");
        manager.Restore(item);
        Pump(50);
        item.Thumbnail.Refresh(force: true);
        Check(item.Thumbnail.Image is Bitmap next &&
            ReadPixel(next, next.PixelSize.Width / 2, next.PixelSize.Height / 2) == Color.Parse("Lime"),
            "The restored document supplies its own pixels.");
        manager.ForceClose(item);
    }
    finally { host.Close(); }
}

static void CheckTaskbarFallback()
{
    CheckThumbnailTitleChange();
    var desktop = new Canvas();
    var anchor = new Button { Width = 44, Height = 44, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom };
    var layout = new Grid { Children = { desktop, anchor } };
    var window = new Window { Width = 640, Height = 400, Content = layout };
    window.Show();
    try
    {
        var windows = new WindowManagerService();
        windows.Attach(desktop);
        windows.SetHostBounds(new WindowRect(0, 0, 640, 400));
        var item = windows.Create(new WindowCreateOptions(new AppId("preview.tests"), "Native content",
            new NativeControlHost(), new WindowRect(0, 0, 320, 220)));
        var state = new PreviewContext(windows);
        using var previews = new WindowsTaskbarPreview(layout, state);
        layout.Children.Add(previews.Host);
        var group = new TaskbarGroupViewModel(item.Info.OwnerAppId, "Native", [item]);
        previews.Register(anchor, group);
        Pump(50);
        var input = new TextBox { Text = "draft" };
        layout.Children.Insert(1, input);
        Pump(50);
        input.Focus();
        state.ShowTaskbarPreview(group);
        Pump(80);
        var receivedDown = false;
        input.AddHandler(InputElement.KeyDownEvent, (_, e) => receivedDown |= e.Key == Key.Down,
            Avalonia.Interactivity.RoutingStrategies.Tunnel);
        window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        window.KeyRelease(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
        Check(receivedDown && input.IsFocused && state.OpenTaskbarGroup == group,
            "A pointer-only preview leaves Down with the focused application.");
        var icon = previews.Host.GetVisualDescendants().OfType<WindowPreviewIcon>().Single();
        var mark = icon.GetVisualDescendants().OfType<Grid>().Single(g => g.Classes.Contains("overview-window-icon"));
        Check(!item.Thumbnail.HasImage && mark.IsEffectivelyVisible && mark.Bounds.Height >= 32,
            "A native taskbar preview without artwork shows the window icon.");
        item.IconGlyph = "N";
        Pump(50);
        Check(!mark.IsEffectivelyVisible && icon.GetVisualDescendants().OfType<TextBlock>()
            .Any(label => label.IsEffectivelyVisible && label.Text == "N"), "Taskbar preview follows glyph updates.");
        var symbolSurface = icon.FindControl<Border>("SymbolSurface")!;
        var symbolText = icon.FindControl<TextBlock>("Symbol")!;
        item.IconGlyph = "Long application symbol";
        Pump(50);
        var startPoint = symbolText.TranslatePoint(default, symbolSurface);
        var endPoint = symbolText.TranslatePoint(new Point(symbolText.Bounds.Width, symbolText.Bounds.Height), symbolSurface);
        Check(symbolSurface.IsEffectivelyVisible && symbolSurface.Bounds.Size == new Size(40, 40) &&
            Equals(symbolSurface.Background, symbolSurface.FindResource("AccentBrush")) &&
            Equals(symbolText.Foreground, symbolText.FindResource("TextOnAccentBrush")) &&
            startPoint is { X: >= 4, Y: >= 4 } && endPoint is { X: <= 36, Y: <= 36 } &&
            endPoint.Value.X > startPoint.Value.X && endPoint.Value.Y > startPoint.Value.Y,
            "Long taskbar symbols fit inside the themed icon without changing the preview slot.");
        using var artwork = new RenderTargetBitmap(new PixelSize(96, 96));
        item.IconImage = artwork;
        Pump(50);
        var picture = icon.GetVisualDescendants().OfType<Image>().Single();
        Check(picture.IsEffectivelyVisible && picture.Bounds.Height is > 0 and <= 40 &&
            picture.Bounds.Width == picture.Bounds.Height && !mark.IsEffectivelyVisible &&
            !icon.GetVisualDescendants().OfType<TextBlock>().Any(label => label.IsEffectivelyVisible),
            "Taskbar artwork fits its slot and takes precedence over the glyph.");
        item.IconImage = null;
        Pump(50);
        Check(symbolSurface.IsEffectivelyVisible && !picture.IsEffectivelyVisible && !mark.IsEffectivelyVisible,
            "Removing preview artwork restores the current symbol.");
        item.IconGlyph = null;
        item.View.Content = new Border { Background = Brushes.Crimson };
        Pump(50);
        item.Thumbnail.Refresh(force: true);
        Pump(50);
        Check(item.Thumbnail.HasImage && !icon.IsEffectivelyVisible, "Captured taskbar content replaces the fallback.");
        ModalDialog<bool>? prompt = null;
        _ = windows.ShowDialogAsync<bool>(item, "Pending", dialog =>
        {
            prompt = dialog;
            return new TextBox { Text = "draft" };
        });
        state.ShowTaskbarPreview(group);
        Pump(80);
        var status = previews.Host.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "PreviewStatus");
        var activate = status.GetVisualAncestors().OfType<Button>().First();
        var close = previews.Host.GetVisualDescendants().OfType<Button>()
            .Single(b => ReferenceEquals(b.Command, state.CloseTaskbarWindowCommand));
        Check(item.HasActiveDialog && !item.IsActive && status.IsEffectivelyVisible &&
            status.Child is TextBlock currentLabel &&
            currentLabel.Text == RelaxKonOS.Client.Localization.LocalizedText.Get("shell.overview.active") &&
            Avalonia.Automation.AutomationProperties.GetHelpText(activate) == currentLabel.Text && !close.IsEnabled,
            "The current dialog marks its document active without giving it input focus.");
        var other = windows.Create(new WindowCreateOptions(item.Info.OwnerAppId, "Other document", new Border()));
        Pump(30);
        Check(!item.HasActiveDialog && status.IsEffectivelyVisible && status.Child is TextBlock text &&
            text.Text == RelaxKonOS.Client.Localization.LocalizedText.Get("shell.taskbar.attention") &&
            Avalonia.Automation.AutomationProperties.GetHelpText(activate) == text.Text &&
            !close.IsEnabled && activate.IsEnabled, "The taskbar preview identifies a dialog owner and protects its close button.");
        prompt!.Close(true);
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (item.HasOpenDialog && DateTime.UtcNow < deadline) Pump(10);
        Pump(30);
        Check(!status.IsVisible && close.IsEnabled, "Resolving a dialog updates the existing preview and re-enables close.");
        previews.Dismiss();
        windows.Close(other);
        windows.Close(item);
    }
    finally { window.Close(); }
}

static void CheckOverviewDialogOwner()
{
    var desktop = new Canvas();
    var panel = new Grid { Children = { desktop } };
    var host = new Window { Width = 840, Height = 540, Content = panel };
    host.Show();
    try
    {
        var windows = new WindowManagerService();
        windows.Attach(desktop);
        windows.SetHostBounds(new WindowRect(0, 0, 840, 540));
        var app = new AppId("preview.tests");
        var owner = windows.Create(new WindowCreateOptions(app, "Document", new Border(), new WindowRect(0, 0, 400, 300)));
        var sibling = windows.Create(new WindowCreateOptions(app, "Document", new Border(), new WindowRect(0, 0, 400, 300)));
        using var controller = new WindowOverviewController(windows);
        using var coordinator = new SystemUiCoordinator(windows, controller);
        var overview = new WindowOverviewView { DataContext = coordinator };
        panel.Children.Add(overview);
        ModalDialog<bool>? prompt = null;
        var result = windows.ShowDialogAsync<bool>(owner, "Pending", dialog =>
        {
            prompt = dialog;
            return new TextBox { Text = "draft" };
        });
        windows.Focus(sibling);
        Check(coordinator.ShowOverview(), "An application dialog permits task view.");
        Pump(80); host.UpdateLayout();
        WindowOverviewCard OwnerCard() => coordinator.Cards.Single(item => item.WindowId == owner.Info.Id);
        var card = OwnerCard();
        Check(coordinator.Cards.Count == 2 && card.Item.HasOpenDialog && !card.CanCloseFromOverview &&
            coordinator.Cards.Single(item => item.WindowId == sibling.Info.Id).CanCloseFromOverview,
            "Only the owner of the pending dialog is protected among same-name application windows.");
        var status = overview.GetVisualDescendants().OfType<TextBlock>().Single(label =>
            label.Classes.Contains("overview-status") && ReferenceEquals(label.DataContext, card));
        var close = overview.GetVisualDescendants().OfType<Button>().Single(button =>
            button.Classes.Contains("overview-card-close") && ReferenceEquals(button.DataContext, card));
        Check(status.IsEffectivelyVisible && status.Text == RelaxKonOS.Client.Localization.LocalizedText.Get("shell.taskbar.attention") &&
            !close.IsEffectivelyEnabled, "The overview marks the pending dialog and disables its owner's close button.");
        controller.SelectIndex(coordinator.Cards.ToList().IndexOf(card));
        Pump(220); host.UpdateLayout();
        Check(overview.FindControl<TextBlock>("OverviewDialogHint")!.IsEffectivelyVisible && !coordinator.ShowDefaultHint,
            "The selected owner offers a return to its dialog instead of a close shortcut.");
        using (var frame = host.CaptureRenderedFrame() ?? throw new Exception("Missing dialog owner frame."))
        {
            var directory = Directory.CreateDirectory(Path.Combine(System.AppContext.BaseDirectory, "preview-qa"));
            frame.Save(Path.Combine(directory.FullName, "overview-dialog-owner.png"));
        }
        Check(coordinator.HandleKey(Key.Delete, KeyModifiers.None) && !coordinator.CloseWindow(owner.Info.Id) &&
            windows.Windows.Contains(owner) && !result.IsCompleted && coordinator.IsOverviewVisible,
            "Delete and direct overview close cannot discard a pending dialog.");
        Check(coordinator.ActivateSelection() && windows.ActiveWindow == prompt!.Window && !result.IsCompleted,
            "Activating the marked owner returns to the original dialog.");
        Check(coordinator.ShowOverview(), "Task view reopens with the dialog active.");
        Pump(80); host.UpdateLayout();
        var current = OwnerCard();
        var currentLabel = overview.GetVisualDescendants().OfType<TextBlock>().Single(label =>
            label.Classes.Contains("overview-status") && ReferenceEquals(label.DataContext, current));
        Check(current.Item.IsCurrentTask && !current.Item.IsWaiting && !current.CanCloseFromOverview &&
            currentLabel.Text == RelaxKonOS.Client.Localization.LocalizedText.Get("shell.overview.active") &&
            windows.ActiveWindow == prompt!.Window, "Task view distinguishes a current dialog from a waiting one.");
        prompt!.Close(true);
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (windows.Windows.Contains(prompt.Window!) && DateTime.UtcNow < deadline) Pump(10);
        Check(!OwnerCard().Item.HasOpenDialog && OwnerCard().CanCloseFromOverview && coordinator.CloseWindow(owner.Info.Id) &&
            !windows.Windows.Contains(owner) && windows.Windows.Contains(sibling),
            "Resolving a dialog restores close only for its original owner.");
    }
    finally { host.Close(); }
}

static void CheckOverviewKeyboard(string recipe, bool scaled = false)
{
    var surface = new Canvas();
    var panel = new Grid { Children = { surface } };
    var window = new Window { Width = 680, Height = 480, Content = panel };
    window.Show();
    try
    {
        var windows = new WindowManagerService();
        windows.Attach(surface);
        windows.SetHostBounds(new WindowRect(0, 0, 680, 480));
        var editor = new TextBox { Text = "draft" };
        for (var index = 0; index < 9; index++)
            windows.Create(new WindowCreateOptions(new AppId("preview.tests"), $"Window {index}",
                index == 8 ? editor : new Border(), new WindowRect(0, 0, 320, 220)));
        using var controller = new WindowOverviewController(windows);
        using var systemUi = new SystemUiCoordinator(windows, controller);
        var switcher = new WindowOverviewView { DataContext = systemUi, IsVisible = false };
        switcher.Resources[SystemStyleRecipeKeys.TaskSwitcher] = recipe;
        if (scaled)
        {
            switcher.Resources["OverviewEnterDuration"] = TimeSpan.Zero;
            panel.Children.Add(new LayoutTransformControl { Child = switcher, LayoutTransform = new ScaleTransform(2, 2) });
        }
        else panel.Children.Add(switcher);
        switcher.IsVisible = true;
        if (scaled)
        {
            var cards = switcher.FindControl<ItemsControl>("PART_Cards")!;
            Check(cards.Opacity == 1 && cards.RenderTransform is null, "Reduced motion shows cards immediately.");
        }
        var originalWindow = windows.ActiveWindow;
        foreach (var chord in new[] { KeyModifiers.Control, KeyModifiers.Control | KeyModifiers.Shift,
            KeyModifiers.Control | KeyModifiers.Meta, KeyModifiers.Meta | KeyModifiers.Alt })
            Check(!systemUi.HandleKey(Key.Tab, chord) && !systemUi.IsOverviewVisible &&
                windows.ActiveWindow == originalWindow, $"{chord}+Tab remains available to applications.");
        const KeyModifiers taskView = KeyModifiers.Control | KeyModifiers.Alt;
        Check(systemUi.HandleKey(Key.Tab, taskView) && systemUi.IsOverviewVisible &&
            windows.ActiveWindow == originalWindow, "Ctrl+Alt+Tab opens task view without switching windows.");
        Dispatcher.UIThread.RunJobs();
        var scroll = switcher.FindControl<ScrollViewer>("OverviewScroll")!;
        var heading = switcher.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("overview-heading"));
        Check(heading.IsVisible == (recipe != TaskSwitcherRecipes.MacOsStrip), $"Heading follows {recipe}.");
        var headingSurface = heading.FindAncestorOfType<Border>()!;
        var hint = switcher.FindControl<Border>("OverviewHint")!;
        Check(headingSurface.IsVisible == heading.IsVisible && hint.IsVisible == !scaled,
            "Overview label backgrounds follow recipe and short-window visibility.");
        Check(headingSurface.Background is not null && hint.Background is not null,
            "Overview labels remain readable over desktop content.");
        Check(scroll.Extent.Height > scroll.Viewport.Height, "Test requires overflowing cards.");
        var initialGrid = switcher.FindControl<ItemsControl>("PART_Cards")!;
        var firstRow = initialGrid.ContainerFromIndex(0)!.Bounds;
        var secondCard = initialGrid.ContainerFromIndex(1)!.Bounds;
        Check(scaled ? secondCard.Top >= firstRow.Bottom :
            secondCard.Top == firstRow.Top && secondCard.Left >= firstRow.Right &&
            secondCard.Right <= scroll.Viewport.Width + 1,
            $"{recipe} adapts the first row at {scroll.Viewport}: {firstRow}, {secondCard}.");
        for (var i = systemUi.SelectedIndex; i > 0; i--) systemUi.HandleKey(Key.Left, KeyModifiers.None);
        Check(systemUi.HandleKey(Key.Tab, taskView) && systemUi.IsOverviewVisible &&
            systemUi.SelectedIndex == 0 && windows.ActiveWindow == originalWindow,
            "Holding Ctrl+Alt+Tab preserves the selected card.");
        var activeStatus = switcher.GetVisualDescendants().OfType<TextBlock>()
            .Single(text => text.Classes.Contains("overview-status") && text.IsEffectivelyVisible &&
                text.DataContext is WindowOverviewCard { Item.IsActive: true });
        Check(activeStatus.DataContext is WindowOverviewCard current && current.WindowId == originalWindow!.Info.Id &&
            activeStatus.Text == RelaxKonOS.Client.Localization.LocalizedText.Get("shell.overview.active") &&
            !activeStatus.TextLayout.TextLines.Any(line => line.HasCollapsed),
            "The current window is explicitly labeled independently of keyboard selection.");
        window.UpdateLayout();
        var overviewRoot = switcher.FindControl<Border>("PART_Root")!;
        var deadline = DateTime.UtcNow.AddSeconds(2);
        do
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            if (initialGrid.Opacity == 1 && overviewRoot.Opacity == 1) break;
            Thread.Sleep(10);
        } while (DateTime.UtcNow < deadline);
        Check(initialGrid.Opacity == 1 && overviewRoot.Opacity == 1, "Overview finishes fading in before capture.");
        using (var activeFrame = window.CaptureRenderedFrame() ?? throw new Exception("Missing active window frame."))
        {
            var directory = Directory.CreateDirectory(Path.Combine(System.AppContext.BaseDirectory, "preview-qa"));
            activeFrame.Save(Path.Combine(directory.FullName, $"overview-active-{recipe}-{scaled}.png"));
        }
        var previousCards = systemUi.Cards.ToArray();
        systemUi.HandleKey(Key.Tab, KeyModifiers.Shift);
        Dispatcher.UIThread.RunJobs();
        Check(previousCards.SequenceEqual(systemUi.Cards) && systemUi.Cards.Count(item => item.IsSelected) == 1,
            "Moving the highlight reuses every overview card with a single selection.");
        Check(systemUi.SelectedIndex == 8 && scroll.Offset.Y > 0, "Shift+Tab reveals the last card.");
        Check(activeStatus.IsEffectivelyVisible && activeStatus.DataContext is WindowOverviewCard { IsSelected: false, Item.IsActive: true } &&
            windows.ActiveWindow == originalWindow, "Moving selection leaves the current marker on the original window.");
        var selected = switcher.FindControl<ItemsControl>("PART_Cards")!.ContainerFromIndex(8)!;
        var card = selected.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("overview-card"));
        var title = card.GetVisualDescendants().OfType<TextBlock>().Single(b => b.Classes.Contains("overview-card-title"));
        var close = card.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("overview-card-close"));
        Check(title.Bounds.Height > 0 && title.Bounds.Width > 0 && !string.IsNullOrWhiteSpace(title.Text)
              && close.Bounds.Width >= 24 && close.Bounds.Height >= 24
              && close.TranslatePoint(new Point(0, close.Bounds.Height), card)!.Value.Y
                 <= title.TranslatePoint(default, card)!.Value.Y, "Title and close target are distinct and visible.");
        Check(close.Content is Avalonia.Controls.Shapes.Path { Data: not null, IsHitTestVisible: false } glyph
              && glyph.Bounds.Width > 0 && glyph.Bounds.Height > 0 && Equals(glyph.Stroke, close.Foreground),
            "Overview close uses a visible caption mark matching the button foreground.");
        Check(Avalonia.Automation.AutomationProperties.GetName(close) == $"{close.Tag} {title.Text}" &&
            Equals(ToolTip.GetTip(close), Avalonia.Automation.AutomationProperties.GetName(close)),
            "Overview close identifies its window by title to both pointer and screen reader users.");
        var openCard = card.GetVisualDescendants().OfType<Button>().Single(b => b.Classes.Contains("overview-card-open"));
        var statusLabel = card.GetVisualDescendants().OfType<TextBlock>().Single(b => b.Classes.Contains("overview-status"));
        var projection = systemUi.Cards[8];
        var original = projection.Item;
        var fallback = card.GetVisualDescendants().OfType<Grid>().Single(g => g.Classes.Contains("overview-window-icon"));
        using var preview = new WindowThumbnail(windows.Windows.Single(w => w.Info.Id == original.WindowId).View);
        var noIcon = original with { IconGlyph = " ", IconImage = null, Thumbnail = preview };
        projection.Item = noIcon;
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        using var iconFrame = window.CaptureRenderedFrame();
        var iconPoint = fallback.TranslatePoint(new Point(24, 19), window)!.Value;
        var iconHit = window.GetVisualAt(iconPoint);
        Check(iconHit == openCard || iconHit?.GetVisualAncestors().Contains(openCard) == true,
            $"Clicking the window icon reaches the open action at {iconPoint} (hit {iconHit}).");
        Check(fallback.IsEffectivelyVisible && fallback.Bounds.Width >= 40 &&
            fallback.Bounds.Height >= 32 && fallback.TranslatePoint(new Point(0, fallback.Bounds.Height), card)!.Value.Y
                <= title.TranslatePoint(default, card)!.Value.Y, "An iconless window has a visible fallback above the title.");
        projection.Item = noIcon with { IconGlyph = "A" };
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        var previewSymbol = card.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "SymbolSurface");
        Check(!fallback.IsEffectivelyVisible && previewSymbol.IsEffectivelyVisible &&
            previewSymbol.Bounds.Size == new Size(40, 40) &&
            previewSymbol.TranslatePoint(new Point(0, previewSymbol.Bounds.Height), card)!.Value.Y <= title.TranslatePoint(default, card)!.Value.Y &&
            previewSymbol.GetVisualDescendants().OfType<TextBlock>().Any(label => label.IsEffectivelyVisible && label.Text == "A"),
            "A supplied symbol stays above the window title.");
        var symbolHit = window.GetVisualAt(previewSymbol.TranslatePoint(new Point(20, 20), window)!.Value);
        Check(symbolHit == openCard || symbolHit?.GetVisualAncestors().Contains(openCard) == true,
            "The themed preview symbol leaves the open action clickable.");
        projection.Item = noIcon;
        preview.Refresh(force: true);
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        Check(preview.HasImage && !fallback.IsEffectivelyVisible, "A newly captured thumbnail replaces the fallback.");
        projection.Item = original with { IsActive = true };
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        Check(statusLabel.IsEffectivelyVisible && statusLabel.Text == activeStatus.Text &&
            !statusLabel.TextLayout.TextLines.Any(line => line.HasCollapsed) && !statusLabel.IsHitTestVisible &&
            statusLabel.TranslatePoint(new Point(statusLabel.Bounds.Width, 0), close)!.Value.X <= 0 &&
            statusLabel.TranslatePoint(new Point(0, statusLabel.Bounds.Height), title)!.Value.Y <= 0 &&
            Avalonia.Automation.AutomationProperties.GetHelpText(openCard) == statusLabel.Text,
            "Current status fits beside close and describes the active window without intercepting clicks.");
        projection.Item = original with { IsActive = true, State = WindowState.Minimized };
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        Check(statusLabel.IsEffectivelyVisible && statusLabel.Text == RelaxKonOS.Client.Localization.LocalizedText.Get("shell.overview.minimized") &&
            !statusLabel.TextLayout.TextLines.Any(line => line.HasCollapsed) && !statusLabel.IsHitTestVisible &&
            statusLabel.TranslatePoint(new Point(statusLabel.Bounds.Width, 0), close)!.Value.X <= 0 &&
            statusLabel.TranslatePoint(new Point(0, statusLabel.Bounds.Height), title)!.Value.Y <= 0 &&
            Avalonia.Automation.AutomationProperties.GetHelpText(openCard) == statusLabel.Text,
            "Minimized status fits beside close and describes the window to assistive technology.");
        projection.Item = original;
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        Check(!statusLabel.IsVisible && string.IsNullOrEmpty(Avalonia.Automation.AutomationProperties.GetHelpText(openCard)),
            "Restoring a window clears both minimized indicators.");
        var left = card.TranslatePoint(default, scroll)!.Value.X;
        Check(left >= -1 && left + card.Bounds.Width <= scroll.Viewport.Width + 1, "Card fits horizontally.");
        var top = selected.TranslatePoint(default, scroll)!.Value.Y;
        Check(top >= -1 && top + selected.Bounds.Height <= scroll.Bounds.Height + 1, "Selected card fits the viewport.");
        systemUi.HandleKey(Key.Tab, KeyModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Check(systemUi.SelectedIndex == 0 && scroll.Offset.Y < 10, "Tab wraps to the first visible card.");
        window.Width = scaled ? 2200 : 1100;
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        var grid = switcher.FindControl<ItemsControl>("PART_Cards")!;
        var first = grid.ContainerFromIndex(0)!;
        var columns = Enumerable.Range(0, 9).TakeWhile(i =>
            Math.Abs(grid.ContainerFromIndex(i)!.Bounds.Y - first.Bounds.Y) < 1).Count();
        Check(columns is > 1 and < 9, $"Multi-row test requires wrapping in {recipe}, got {columns} columns.");
        // Nine windows can fill a three-column layout exactly. Force an incomplete row as well.
        if (9 % columns == 0)
        {
            var pitchX = grid.ContainerFromIndex(1)!.Bounds.X - first.Bounds.X;
            window.Width -= pitchX * (scaled ? 2 : 1);
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            columns = Enumerable.Range(0, 9).TakeWhile(i =>
                Math.Abs(grid.ContainerFromIndex(i)!.Bounds.Y - first.Bounds.Y) < 1).Count();
        }
        Check(columns > 1 && 9 % columns != 0, $"{recipe} has a partial final row at {columns} columns (scaled={scaled}).");
        systemUi.HandleKey(Key.Down, KeyModifiers.None);
        Check(systemUi.SelectedIndex == columns, "Down keeps the visual column.");
        systemUi.HandleKey(Key.Up, KeyModifiers.None);
        Check(systemUi.SelectedIndex == 0, "Up returns to the previous row.");
        for (var i = 1; i < columns; i++) systemUi.HandleKey(Key.Right, KeyModifiers.None);
        systemUi.HandleKey(Key.Up, KeyModifiers.None);
        Check(systemUi.SelectedIndex == 8, "Up wraps to the closest available card on the last row.");
        systemUi.HandleKey(Key.Down, KeyModifiers.None);
        Check(systemUi.SelectedIndex == columns - 1, "Down restores the requested column after wrapping through a short row.");
        systemUi.HandleKey(Key.Home, KeyModifiers.None);
        for (var i = 1; i < columns; i++) systemUi.HandleKey(Key.Right, KeyModifiers.None);
        var rowHeight = grid.ContainerFromIndex(columns)!.Bounds.Y - first.Bounds.Y;
        var pageRows = Math.Max(1, (int)(scroll.Viewport.Height / rowHeight));
        systemUi.HandleKey(Key.PageDown, KeyModifiers.None);
        Check(systemUi.SelectedIndex == Math.Min(8, pageRows * columns + columns - 1),
            "Paging across a grid keeps the requested column when available.");
        for (var i = 0; i < 9; i++) systemUi.HandleKey(Key.PageDown, KeyModifiers.None);
        Check(systemUi.SelectedIndex == 8, "Paging from the rightmost column clamps to the final card.");
        systemUi.HandleKey(Key.PageUp, KeyModifiers.None);
        Check(systemUi.SelectedIndex == Math.Max(0, 8 / columns - pageRows) * columns + columns - 1,
            "Page Up restores the rightmost column after repeated paging at the bottom.");
        for (var i = 0; i < 9; i++) systemUi.HandleKey(Key.PageDown, KeyModifiers.None);
        systemUi.HandleKey(Key.End, KeyModifiers.None);
        systemUi.HandleKey(Key.Up, KeyModifiers.None);
        Check(systemUi.SelectedIndex == 8 - columns, "Explicit End starts navigation from the last card's actual column.");
        window.Width = scaled ? 720 : 360;
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        systemUi.HandleKey(Key.Home, KeyModifiers.None);
        systemUi.HandleKey(Key.Down, KeyModifiers.None);
        Check(systemUi.SelectedIndex == 1, "After narrowing to one column, Down advances one window.");
        var activeBeforePaging = windows.ActiveWindow;
        window.Height = scaled ? 1580 : 790;
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        var pitch = grid.ContainerFromIndex(1)!.Bounds.Y - grid.ContainerFromIndex(0)!.Bounds.Y;
        var step = (int)(scroll.Viewport.Height / pitch);
        Check(step is > 1 and < 8, $"{recipe} has multiple visible rows for paging ({step}).");
        Check(systemUi.HandleKey(Key.PageDown, KeyModifiers.None), "Task view handles Page Down.");
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        var paged = grid.ContainerFromIndex(systemUi.SelectedIndex)!;
        var pageTop = paged.TranslatePoint(default, scroll)!.Value.Y;
        Check(systemUi.SelectedIndex == 1 + step && pageTop >= -1 &&
            pageTop + paged.Bounds.Height <= scroll.Viewport.Height + 1, "Page Down reveals the next page of cards.");
        systemUi.HandleKey(Key.PageUp, KeyModifiers.None);
        Check(systemUi.SelectedIndex == 1, "Page Up returns to the same card.");
        for (var i = 0; i < 9; i++) systemUi.HandleKey(Key.PageUp, KeyModifiers.None);
        Check(systemUi.SelectedIndex == 0, "Page Up stops at the first row.");
        for (var i = 0; i < 9; i++) systemUi.HandleKey(Key.PageDown, KeyModifiers.None);
        Check(systemUi.SelectedIndex == 8 && windows.ActiveWindow == activeBeforePaging && systemUi.IsOverviewVisible,
            "Page Down stops on the final row without activating a window.");
        window.Height = 480;
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        systemUi.HandleKey(Key.End, KeyModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Check(systemUi.SelectedIndex == 8, "End highlights the last window.");
        systemUi.HandleKey(Key.Home, KeyModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Check(systemUi.SelectedIndex == 0 && scroll.Offset.Y < 10, "Home reveals the first window.");
        scroll.Offset = new Vector(0, scroll.Extent.Height);
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        Check(scroll.Offset.Y > 10, "Manual scrolling can move away from the first card.");
        systemUi.HandleKey(Key.Home, KeyModifiers.None);
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        Check(scroll.Offset.Y < 10 && systemUi.SelectedIndex == 0 && windows.ActiveWindow == activeBeforePaging,
            "Repeated Home reveals the selected window after manual scrolling without activating it.");
        systemUi.HandleKey(Key.End, KeyModifiers.None);
        Dispatcher.UIThread.RunJobs();
        foreach (var boundaryKey in new[] { Key.End, Key.PageDown })
        {
            scroll.Offset = default;
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            Check(scroll.Offset.Y < 1, "Manual scrolling leaves the final selection intact.");
            systemUi.HandleKey(boundaryKey, KeyModifiers.None);
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            var last = grid.ContainerFromIndex(8)!;
            Check(systemUi.SelectedIndex == 8 && last.TranslatePoint(default, scroll)!.Value.Y + last.Bounds.Height <= scroll.Viewport.Height + 1 &&
                windows.ActiveWindow == activeBeforePaging, $"{boundaryKey} brings the last selected card back into view.");
        }
        var previousCard = systemUi.Cards[7].WindowId;
        systemUi.HandleKey(Key.Delete, KeyModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Check(systemUi.Cards.Count == 8 && systemUi.SelectedIndex == 7 && controller.SelectedWindowId == previousCard,
            "Closing the last card keeps the adjacent window highlighted.");
        systemUi.HandleKey(Key.Left, KeyModifiers.None);
        Dispatcher.UIThread.RunJobs();
        systemUi.HandleKey(Key.Delete, KeyModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Check(systemUi.Cards.Count == 7 && systemUi.SelectedIndex == 6 && controller.SelectedWindowId == previousCard,
            "Closing a middle card selects the window that took its place.");
        var remaining = grid.ContainerFromIndex(systemUi.SelectedIndex)!;
        var remainingTop = remaining.TranslatePoint(default, scroll)!.Value.Y;
        Check(remainingTop >= -1 && remainingTop + remaining.Bounds.Height <= scroll.Bounds.Height + 1,
            "The new selection remains visible after closing a window.");
        systemUi.CloseWindow(systemUi.Cards[1].WindowId);
        Dispatcher.UIThread.RunJobs();
        Check(systemUi.SelectedIndex == 5 && controller.SelectedWindowId == previousCard,
            "Closing another card preserves the selected window by identity.");
        systemUi.HideOverview();
        switcher.IsVisible = false;
        Dispatcher.UIThread.RunJobs();
        Check(editor.Focus(), "The active window accepts editing focus.");
        editor.SelectionStart = 1;
        editor.SelectionEnd = 4;
        systemUi.Changed += (_, _) => switcher.IsVisible = systemUi.IsOverviewVisible;
        systemUi.ShowOverview();
        Dispatcher.UIThread.RunJobs();
        Check(switcher.IsKeyboardFocusWithin, "Task view takes focus while browsing.");
        var activeBeforeSearch = windows.ActiveWindow;
        var titleTarget = systemUi.Cards.Last();
        var targetWindow = windows.Windows.Single(item => item.Info.Id == titleTarget.WindowId);
        var sibling = windows.Windows.Single(item => item.Info.Id == systemUi.Cards[1].WindowId);
        var previousTitle = sibling.Title;
        var folderPath = "/" + new string('W', 100) + "/";
        targetWindow.Title = sibling.Title = folderPath + "Report.txt";
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        var duplicateContainer = grid.ContainerFromIndex(systemUi.Cards.Count - 1)!;
        var numberLabel = duplicateContainer.GetVisualDescendants().OfType<TextBlock>()
            .Single(block => block.Classes.Contains("overview-number"));
        Check(numberLabel.Text == "#1" && numberLabel.Bounds.Width > 0 &&
            systemUi.Cards[1].DuplicateNumber == "#2", "Identical long titles retain visible creation-order numbers.");
        foreach (var action in duplicateContainer.GetVisualDescendants().OfType<Button>()
            .Where(button => button.Classes.Contains("overview-card-open") || button.Classes.Contains("overview-card-close")))
            Check(Avalonia.Automation.AutomationProperties.GetName(action)?.EndsWith("Report.txt #1") == true,
                "The accessible action identifies its numbered window.");
        window.KeyTextInput("Report.txt #2");
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        Check(systemUi.SelectedIndex == 1 && systemUi.MatchPosition == "1 / 1" && systemUi.Cards[1].IsTitleMatch,
            "A displayed window number can narrow a title query to the second duplicate.");
        systemUi.HandleKey(Key.Back, KeyModifiers.None);
        systemUi.HandleKey(Key.F3, KeyModifiers.None);
        Check(systemUi.SelectedIndex == systemUi.Cards.Count - 1 && systemUi.HasMultipleMatches,
            "Removing the number lets F3 cycle through numbered windows.");
        systemUi.ResetSearch();
        window.KeyTextInput("2");
        Check(!systemUi.Cards[1].IsTitleMatch, "A plain digit does not search generated window numbers.");
        systemUi.ResetSearch();
        window.KeyTextInput("＃１");
        Check(systemUi.SelectedIndex == systemUi.Cards.Count - 1 && systemUi.SelectedMatch == titleTarget,
            "Full-width input finds the visible duplicate number.");
        systemUi.ResetSearch();
        targetWindow.Title = folderPath + "North.txt";
        sibling.Title = folderPath + "South.txt";
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        Check(titleTarget.DuplicateNumber == null && systemUi.Cards[1].DuplicateNumber == null &&
            titleTarget.AccessibleTitle == targetWindow.Title, "Renaming removes both redundant numbers.");
        var pathLabel = grid.ContainerFromIndex(systemUi.Cards.Count - 1)!.GetVisualDescendants().OfType<TextBlock>()
            .Single(block => block.Classes.Contains("overview-card-title"));
        Check(pathLabel.TextTrimming == Avalonia.Media.TextTrimming.LeadingCharacterEllipsis &&
            pathLabel.TextLayout.TextLines.Any(line => line.HasCollapsed), "Shared paths expose the filename in task view.");
        targetWindow.Title = folderPath + "North/report.txt";
        sibling.Title = folderPath + "South/report.txt";
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        Check(pathLabel.TextTrimming == Avalonia.Media.TextTrimming.LeadingCharacterEllipsis &&
            pathLabel.Text == targetWindow.Title && systemUi.Cards.Count(card => card.ShowFileName) == 2,
            "Identical filenames under a long common root retain their distinguishing folders.");
        var backupCard = systemUi.Cards[0];
        var backupWindow = windows.Windows.Single(item => item.Info.Id == backupCard.WindowId);
        var backupTitle = backupWindow.Title;
        backupWindow.Title = @"D:\Backup\Report.txt";
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        Check(!backupCard.ShowFileName && titleTarget.ShowFileName && systemUi.Cards[1].ShowFileName,
            "A copy on another drive leaves both neighbouring folders distinguishable.");
        var buildPath = "/" + new string('W', 80) + "/out/report.txt";
        targetWindow.Title = folderPath + "North" + buildPath;
        sibling.Title = folderPath + "South" + buildPath;
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        Check(pathLabel.Text == "…/North/…/report.txt" && titleTarget.AccessibleTitle == targetWindow.Title,
            "Task view retains the middle folder for shared build paths and exposes the entire title.");
        window.KeyTextInput("North");
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        Check(titleTarget.MatchedTitle?.Contains("North") == true, "Search reveals a match in the complete build path.");
        systemUi.ResetSearch();
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        Check(pathLabel.Text == "…/North/…/report.txt", "Clearing search restores the distinguishing path.");
        var peerWindow = windows.Windows.Single(item => item.Info.Id == systemUi.Cards[2].WindowId);
        var peerTitle = peerWindow.Title;
        targetWindow.Title = folderPath + "A/Dev" + buildPath;
        sibling.Title = folderPath + "A/Test" + buildPath;
        peerWindow.Title = folderPath + "B/Dev" + buildPath;
        backupWindow.Title = folderPath + "B/Test" + buildPath;
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        Check(pathLabel.Text == "…/A/Dev/…/report.txt" && titleTarget.AccessibleTitle == targetWindow.Title,
            "Task view includes the project when build directories repeat.");
        peerWindow.Title = peerTitle;
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        Check(pathLabel.Text == "…/Dev/…/report.txt", "Task view drops the extra parent when the collision disappears.");
        backupWindow.Title = backupTitle;
        sibling.Title = previousTitle;
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        Check(pathLabel.TextTrimming == Avalonia.Media.TextTrimming.CharacterEllipsis,
            "Renaming a sibling restores normal overview trimming.");
        targetWindow.Title = new string('W', 100) + "月报";
        Dispatcher.UIThread.RunJobs();
        Check(titleTarget.Item.Title == targetWindow.Title, "Renamed windows update their overview title.");
        window.KeyTextInput("月");
        if (!scaled && recipe == TaskSwitcherRecipes.WindowsGrid) Thread.Sleep(1050);
        window.KeyTextInput("报");
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        var match = grid.ContainerFromIndex(systemUi.SelectedIndex)!;
        var matchedTitle = match.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Classes.Contains("overview-card-title"));
        var matchButtons = match.GetVisualDescendants().OfType<Button>().ToArray();
        var matchedOpen = matchButtons.Single(b => b.Classes.Contains("overview-card-open"));
        var matchedClose = matchButtons.Single(b => b.Classes.Contains("overview-card-close"));
        void CheckFullTitleTips()
        {
            Check(Equals(ToolTip.GetTip(matchedOpen), targetWindow.Title) &&
                Equals(ToolTip.GetTip(matchedClose), $"{matchedClose.Tag} {targetWindow.Title}"),
                "A shortened search result exposes the full current title on both overview actions.");
        }
        CheckFullTitleTips();
        var matchTop = match.TranslatePoint(default, scroll)!.Value.Y;
        Check(controller.SelectedWindowId == titleTarget.WindowId && matchedTitle.Text == "…月报" &&
            matchTop >= -1 && matchTop + match.Bounds.Height <= scroll.Bounds.Height + 1 &&
            windows.ActiveWindow == activeBeforeSearch && editor.Text == "draft",
            "Typing a hidden title suffix reveals the card without activating it or editing the draft.");
        var queryDisplay = switcher.FindControl<TextBlock>("OverviewQuery")!;
        var counter = switcher.FindControl<TextBlock>("OverviewPosition")!;
        Check(!systemUi.HasMultipleMatches && queryDisplay.IsEffectivelyVisible && queryDisplay.Text == "月报" &&
            counter.Text == "1 / 1", "Single results show the title query and its position.");
        void CheckMatchMarks(int count, int rings)
        {
            var borders = grid.GetVisualDescendants().OfType<Border>().ToArray();
            var marks = borders.Where(b => b.Classes.Contains("overview-match") && b.IsEffectivelyVisible).ToArray();
            Check(marks.Length == count && marks.All(b => b.Background != null && b.Bounds.Height >= 3 && !b.IsHitTestVisible) &&
                borders.Count(b => b.Classes.Contains("overview-card") && b.Classes.Contains("selected")) == rings,
                $"Overview shows {count} title marks and {rings} actionable selection rings.");
        }
        CheckMatchMarks(1, 1);
        var otherCard = systemUi.Cards[1];
        var otherWindow = windows.Windows.Single(item => item.Info.Id == otherCard.WindowId);
        var originalTitle = otherWindow.Title;
        otherWindow.Title = new string('Z', 100) + "月报 2";
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        using (var frame = window.CaptureRenderedFrame() ?? throw new Exception("No overview frame."))
        {
            var directory = Directory.CreateDirectory(Path.Combine(System.AppContext.BaseDirectory, "preview-qa"));
            frame.Save(Path.Combine(directory.FullName, $"overview-find-{recipe}-{scaled}.png"));
        }
        CheckMatchMarks(2, 1);
        Check(counter.Text == "2 / 2" && systemUi.HasMultipleMatches && hint.GetVisualDescendants().OfType<TextBlock>()
            .Single(t => t.IsVisible).Text!.Contains("Shift+F3"), "A renamed match exposes title navigation.");
        var previousMatch = switcher.FindControl<Button>("PreviousOverviewMatch")!;
        var nextMatch = switcher.FindControl<Button>("NextOverviewMatch")!;
        void ClickMatch(Button button)
        {
            var point = button.TranslatePoint(new Point(16, 16), window)!.Value;
            Check(button.IsEffectivelyVisible && point.X > 0 && point.X < window.Bounds.Width &&
                !string.IsNullOrEmpty(Avalonia.Automation.AutomationProperties.GetName(button)),
                "A visible overview match action has an accessible name.");
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        }
        ClickMatch(nextMatch);
        Check(counter.Text == "1 / 2" && controller.SelectedWindowId == otherCard.WindowId && switcher.IsFocused,
            "Pointer navigation wraps to the first matching window and retains typing focus.");
        ClickMatch(previousMatch);
        Check(counter.Text == "2 / 2" && controller.SelectedWindowId == titleTarget.WindowId && windows.ActiveWindow == activeBeforeSearch,
            "Previous match returns without activating the window.");
        Check(systemUi.HandleKey(Key.F3, KeyModifiers.None), "F3 is consumed by the overview.");
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        Check(counter.Text == "1 / 2" && controller.SelectedWindowId == otherCard.WindowId && otherCard.DisplayTitle == "…月报 2" &&
            titleTarget.DisplayTitle == targetWindow.Title, "F3 wraps and reveals the other hidden suffix.");
        systemUi.HandleKey(Key.F3, KeyModifiers.Shift);
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        Check(controller.SelectedWindowId == titleTarget.WindowId && titleTarget.DisplayTitle == "…月报" &&
            windows.ActiveWindow == activeBeforeSearch && editor.Text == "draft", "Shift+F3 returns without activation.");
        foreach (var modifier in new[] { KeyModifiers.Control, KeyModifiers.Meta })
        {
            Check(systemUi.HandleKey(Key.G, modifier) && controller.SelectedWindowId == otherCard.WindowId &&
                systemUi.HandleKey(Key.G, modifier | KeyModifiers.Shift) && controller.SelectedWindowId == titleTarget.WindowId &&
                windows.ActiveWindow == activeBeforeSearch && editor.Text == "draft",
                $"{modifier}+G cycles overview matches without activation.");
        }
        var matchedBeforeRename = targetWindow.Title;
        targetWindow.Title = "Renamed";
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        var selectMatch = switcher.FindControl<Button>("SelectOverviewMatch")!;
        Check(!counter.IsEffectivelyVisible && selectMatch.IsEffectivelyVisible && !nextMatch.IsEffectivelyVisible &&
            !previousMatch.IsEffectivelyVisible && systemUi.CanCycleMatches &&
            switcher.FindControl<TextBlock>("OverviewResumeHint")!.IsVisible,
            "A single remaining match offers selection instead of a zero position and two equivalent arrows.");
        Check(systemUi.HandleKey(Key.Enter, KeyModifiers.None) && systemUi.IsOverviewVisible &&
            windows.ActiveWindow == activeBeforeSearch, "Enter cannot activate an unmatched card.");
        using (var recovery = window.CaptureRenderedFrame() ?? throw new Exception("Missing recovery frame."))
            recovery.Save(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", $"overview-recovery-{recipe}-{scaled}.png"));
        backupWindow.Title = "月报 3";
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        Check(counter.Text == "– / 2" && !selectMatch.IsEffectivelyVisible &&
            previousMatch.IsEffectivelyVisible && nextMatch.IsEffectivelyVisible && systemUi.NeedsMatchSelection &&
            !systemUi.ShowCycleHint, "Multiple remaining candidates offer both directions without suggesting Enter.");
        backupWindow.Title = backupTitle;
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        ClickMatch(selectMatch);
        Check(controller.SelectedWindowId == otherCard.WindowId && counter.Text == "1 / 1" &&
            !selectMatch.IsEffectivelyVisible && switcher.IsFocused && windows.ActiveWindow == activeBeforeSearch,
            "The recovery button selects the remaining match without activating it.");
        targetWindow.Title = matchedBeforeRename;
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        systemUi.HandleKey(Key.F3, KeyModifiers.Shift);
        targetWindow.Title = "Renamed";
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        Check(selectMatch.IsEffectivelyVisible, "A second rename offers keyboard recovery.");
        systemUi.HandleKey(Key.F3, KeyModifiers.None);
        Check(controller.SelectedWindowId == otherCard.WindowId && counter.Text == "1 / 1",
            "F3 reaches a sole remaining match after a rename.");
        targetWindow.Title = matchedBeforeRename;
        Dispatcher.UIThread.RunJobs();
        systemUi.HandleKey(Key.F3, KeyModifiers.Shift);
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        var sharedPath = new string('W', 100);
        targetWindow.Title = sharedPath + "南区 月报";
        otherWindow.Title = sharedPath + "北区 月报";
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        Check(titleTarget.DisplayTitle.Contains("南区") && titleTarget.DisplayTitle.EndsWith("…月报"),
            "Renaming another window updates the selected title before cycling.");
        systemUi.HandleKey(Key.F3, KeyModifiers.None);
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        Check(otherCard.DisplayTitle.Contains("北") && otherCard.DisplayTitle.EndsWith("…月报"),
            "The title excerpt differentiates identical matches after a shared path.");
        systemUi.HandleKey(Key.F3, KeyModifiers.Shift);
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        Check(titleTarget.DisplayTitle.Contains("南") && titleTarget.DisplayTitle.EndsWith("…月报") &&
            !matchedTitle.TextLayout.TextLines.Any(line => line.HasCollapsed),
            "The selected card keeps its distinguishing text and matching suffix visible.");
        var caption = targetWindow.Title;
        targetWindow.Title = sharedPath + "南区 月报" + sharedPath;
        otherWindow.Title = sharedPath + "北区 月报" + sharedPath;
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        CheckFullTitleTips();
        Check(titleTarget.DisplayTitle.Contains("南") && titleTarget.DisplayTitle.Contains("月报") &&
            !matchedTitle.TextLayout.TextLines.Any(line => line.HasCollapsed),
            "A long trailing path cannot hide the unique folder before the matching word.");
        targetWindow.Title = caption;
        otherWindow.Title = originalTitle;
        Dispatcher.UIThread.RunJobs();
        Check(!systemUi.HasMultipleMatches && titleTarget.DisplayTitle == "…月报",
            "Renaming away removes the match navigation hint and extra prefix.");
        window.KeyTextInput("👩‍💻");
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        var noMatches = switcher.FindControl<TextBlock>("OverviewNoMatches")!;
        Check(noMatches.IsEffectivelyVisible && !counter.IsEffectivelyVisible &&
            !string.IsNullOrWhiteSpace(noMatches.Text) && !noMatches.Text.StartsWith("shell.") &&
            ToolTip.GetTip(noMatches) is string editHint && !editHint.Contains(noMatches.Text),
            "The query shows a localized no-match message with separate editing guidance.");
        Check(systemUi.HandleKey(Key.Enter, KeyModifiers.None) &&
            systemUi.IsOverviewVisible && windows.ActiveWindow == activeBeforeSearch, "Unmatched queries must not switch windows.");
        var beforeDelete = windows.Windows.Count;
        Check(systemUi.HandleKey(Key.Delete, KeyModifiers.None) && windows.Windows.Count == beforeDelete &&
            systemUi.HasUnmatchedSelection && !systemUi.ShowDefaultHint, "Unmatched queries cannot close the selected window.");
        systemUi.HandleKey(Key.Back, KeyModifiers.None);
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        Check(!previousMatch.IsEffectivelyVisible && !nextMatch.IsEffectivelyVisible,
            "A sole selected match needs no cycling actions.");
        Check(queryDisplay.Text == "月报" && counter.Text == "1 / 1" && editor.Text == "draft",
            "Backspace must remove one complete character and restore the title match.");
        window.KeyTextInput("missing");
        Check(controller.SelectedWindowId == titleTarget.WindowId && titleTarget.DisplayTitle == targetWindow.Title,
            "Unmatched input preserves the overview selection and removes the old suffix.");
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        CheckMatchMarks(0, 0);
        var clearQuery = switcher.FindControl<Button>("ClearOverviewQuery")!;
        var clearPoint = clearQuery.TranslatePoint(new Point(16, 16), window)!.Value;
        window.MouseDown(clearPoint, MouseButton.Left);
        window.MouseUp(clearPoint, MouseButton.Left);
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        CheckMatchMarks(0, 1);
        Check(!systemUi.IsSearching && switcher.IsFocused && systemUi.IsOverviewVisible && windows.ActiveWindow == activeBeforeSearch,
            "Clear must leave the overview ready for another query.");
        var candidates = systemUi.Cards.Where(card => card.WindowId != controller.SelectedWindowId).Take(2)
            .Select(card => windows.Windows.Single(item => item.Info.Id == card.WindowId)).ToArray();
        var savedTitles = candidates.Select(item => item.Title).ToArray();
        void CheckTitlePriority(string earlier, string later, string query)
        {
            candidates[0].Title = earlier;
            candidates[1].Title = later;
            Dispatcher.UIThread.RunJobs();
            window.KeyTextInput(query);
            Check(controller.SelectedWindowId == candidates[1].Info.Id && windows.ActiveWindow == activeBeforeSearch,
                $"Title lookup prefers {later} over {earlier} without activation.");
            systemUi.HandleKey(Key.F3, KeyModifiers.None);
            Check(controller.SelectedWindowId == candidates[0].Info.Id && windows.ActiveWindow == activeBeforeSearch,
                "F3 still reaches the earlier partial match.");
            systemUi.HandleKey(Key.Back, KeyModifiers.Control);
        }
        CheckTitlePriority("report.txt.bak", "/work/report.txt", "ｒeport.txt");
        CheckTitlePriority(@"C:\work\report.txt", "report.txt", "report.txt");
        CheckTitlePriority("/work/oldreport.txt", "/work/report.txt.bak", "report");
        CheckTitlePriority("Intermediate", "Intermediate-Terminal", "term");
        candidates[0].Title = "/report.txt/" + sharedPath + "/report.txt.bak";
        candidates[1].Title = @"C:\report.txt\" + sharedPath + @"\Report.txt";
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        window.KeyTextInput("ｒeport.txt");
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        Check(controller.SelectedWindowId == candidates[1].Info.Id &&
            systemUi.Cards[systemUi.SelectedIndex].DisplayTitle == "…Report.txt",
            "The excerpt shows the matching filename instead of its identically named ancestor.");
        systemUi.HandleKey(Key.F3, KeyModifiers.None);
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        Check(controller.SelectedWindowId == candidates[0].Info.Id &&
            systemUi.Cards[systemUi.SelectedIndex].DisplayTitle == "…report.txt.bak",
            "F3 reveals the backup extension even when its parent matches the query.");
        systemUi.HandleKey(Key.Back, KeyModifiers.Control);
        candidates[0].Title = "Notes - Project42";
        candidates[1].Title = "Project42 - Plan";
        Dispatcher.UIThread.RunJobs();
        void PasteTitle(string text)
        {
            window.Clipboard!.SetTextAsync(text).GetAwaiter().GetResult();
            window.KeyPress(Key.V, RawInputModifiers.Control, PhysicalKey.V, null);
            window.KeyRelease(Key.V, RawInputModifiers.Control, PhysicalKey.V, null);
            Dispatcher.UIThread.RunJobs();
        }
        var pendingTitle = new TaskCompletionSource<string?>();
        var paste = switcher.PasteTitleAsync(systemUi, () => pendingTitle.Task);
        window.KeyTextInput("x");
        Check(systemUi.SearchText == "x", "A new search begins while the clipboard is pending.");
        systemUi.HandleKey(Key.Back, KeyModifiers.None);
        pendingTitle.SetResult("Project42");
        Dispatcher.UIThread.RunJobs();
        Check(paste.IsCompletedSuccessfully && !systemUi.IsSearching && windows.ActiveWindow == activeBeforeSearch,
            "Erasing a new query invalidates a pending paste even when the original text returns.");
        window.KeyTextInput("wrong");
        Check(systemUi.HandleKey(Key.A, KeyModifiers.Control) && queryDisplay.Classes.Contains("query-selected"),
            "Ctrl+A highlights the overview query.");
        window.KeyTextInput("月报");
        Check(systemUi.SearchText == "月报" && !systemUi.IsQuerySelected, "Typing replaces the selected title query.");
        var countBeforeClear = windows.Windows.Count;
        var queryMenu = switcher.FindControl<ScrollViewer>("QueryViewport")!.ContextMenu!;
        void QueryAction(int index)
        {
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            var point = queryDisplay.TranslatePoint(new Point(3, 3), window)!.Value;
            window.MouseDown(point, MouseButton.Right);
            window.MouseUp(point, MouseButton.Right);
            Dispatcher.UIThread.RunJobs();
            var actions = queryMenu.Items.OfType<MenuItem>().ToArray();
            Check(queryMenu.IsOpen && systemUi.IsQuerySelected && actions.Length == 3 &&
                actions.All(item => item.Header is string label && label.Length > 0 && !label.StartsWith("common.")),
                "Right-click selects the title query and exposes three localized clipboard actions.");
            actions[index].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Check(!queryMenu.IsOpen && switcher.IsFocused && windows.Windows.Count == countBeforeClear &&
                windows.ActiveWindow == activeBeforeSearch, "Query commands restore overview focus without acting on a window.");
        }
        void RouteHostKey(object? sender, KeyEventArgs e)
        {
            if (!e.Handled && !switcher.IsQueryMenuOpen)
                e.Handled = systemUi.HandleKey(e.Key, e.KeyModifiers);
        }
        panel.AddHandler(InputElement.KeyDownEvent, RouteHostKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        void MenuKey(Key key, PhysicalKey physical, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, physical, null);
            window.KeyRelease(key, modifiers, physical, null);
            Dispatcher.UIThread.RunJobs();
        }
        var originalSelection = systemUi.SelectedIndex;
        MenuKey(Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        Check(queryMenu.IsOpen && systemUi.IsQuerySelected,
            $"Shift+F10 opens the query menu with the whole query selected (open={queryMenu.IsOpen}, selected={systemUi.IsQuerySelected}).");
        var queryItems = queryMenu.Items.OfType<MenuItem>().ToArray();
        Check(queryItems[0].IsFocused, "Keyboard opening focuses the first clipboard action.");
        MenuKey(Key.Down, PhysicalKey.ArrowDown);
        Check(queryItems[1].IsFocused && systemUi.SelectedIndex == originalSelection,
            "Down moves through the clipboard menu without moving the overview selection.");
        MenuKey(Key.Escape, PhysicalKey.Escape);
        Check(!queryMenu.IsOpen && switcher.IsFocused && systemUi.IsOverviewVisible && systemUi.SearchText == "月报",
            "Escape dismisses only the menu and returns to the query.");
        MenuKey(Key.F10, PhysicalKey.F10, RawInputModifiers.Shift);
        MenuKey(Key.Down, PhysicalKey.ArrowDown);
        MenuKey(Key.Enter, PhysicalKey.Enter);
        panel.RemoveHandler(InputElement.KeyDownEvent, RouteHostKey);
        Check(!queryMenu.IsOpen && switcher.IsFocused && systemUi.IsOverviewVisible &&
            window.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult() == "月报" && windows.ActiveWindow == activeBeforeSearch,
            "Enter copies the query without activating the selected window.");
        QueryAction(1);
        Check(window.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult() == "月报", "Query menu copies selected text.");
        window.Clipboard.SetTextAsync("Project42").GetAwaiter().GetResult();
        QueryAction(2);
        Check(systemUi.SearchText == "Project42", "Query menu paste replaces the selection.");
        QueryAction(0);
        Check(!systemUi.IsSearching && window.Clipboard.TryGetTextAsync().GetAwaiter().GetResult() == "Project42",
            "Query menu cut clears only the search.");
        window.KeyTextInput("月报");
        void ClipboardKey(Key key, PhysicalKey physical)
        {
            window.KeyPress(key, RawInputModifiers.Control, physical, null);
            window.KeyRelease(key, RawInputModifiers.Control, physical, null);
            Dispatcher.UIThread.RunJobs();
        }
        systemUi.HandleKey(Key.A, KeyModifiers.Control);
        ClipboardKey(Key.C, PhysicalKey.C);
        Check(window.Clipboard!.TryGetTextAsync().GetAwaiter().GetResult() == "月报" &&
            systemUi.IsQuerySelected && systemUi.SearchText == "月报", "Copy preserves the selected overview query.");
        var failedCut = switcher.CopyQueryAsync(systemUi, true, _ => Task.FromException(new IOException()));
        Check(failedCut.IsCompletedSuccessfully && systemUi.IsQuerySelected && systemUi.SearchText == "月报",
            "A clipboard failure preserves the selected query.");
        var failure = switcher.FindControl<Border>("ClipboardFailure")!;
        Check(failure.IsEffectivelyVisible && switcher.IsFocused, "Failed cut reports the error without taking focus.");
        var failedPaste = switcher.PasteTitleAsync(systemUi, () => Task.FromException<string?>(new IOException()));
        Check(failedPaste.IsCompletedSuccessfully && failure.IsEffectivelyVisible && systemUi.SearchText == "月报",
            "Failed paste preserves the query and reports the error.");
        window.KeyTextInput("月报");
        Check(!failure.IsVisible && systemUi.SearchText == "月报", "Editing the query dismisses the clipboard error.");
        systemUi.HandleKey(Key.A, KeyModifiers.Control);
        switcher.CopyQueryAsync(systemUi, false, _ => Task.FromException(new IOException())).GetAwaiter().GetResult();
        Check(failure.IsVisible, "Failed copy reports the error too.");
        var latePaste = new TaskCompletionSource<string?>();
        var obsoletePaste = switcher.PasteTitleAsync(systemUi, () => latePaste.Task);
        Check(!failure.IsVisible, "Retry clears the previous error.");
        var pendingCut = new TaskCompletionSource();
        var cut = switcher.CopyQueryAsync(systemUi, true, _ => pendingCut.Task);
        window.KeyTextInput("Ｐroject42");
        systemUi.HandleKey(Key.A, KeyModifiers.Control);
        latePaste.SetException(new IOException());
        pendingCut.SetResult();
        Dispatcher.UIThread.RunJobs();
        Check(obsoletePaste.IsCompletedSuccessfully && !failure.IsVisible, "An obsolete failure cannot replace current feedback.");
        Check(cut.IsCompletedSuccessfully && systemUi.SearchText == "Ｐroject42" && systemUi.IsQuerySelected,
            "A delayed cut cannot erase a newly selected replacement.");
        ClipboardKey(Key.X, PhysicalKey.X);
        Check(window.Clipboard.TryGetTextAsync().GetAwaiter().GetResult() == "Ｐroject42" &&
            !systemUi.IsSearching && systemUi.IsOverviewVisible && windows.Windows.Count == countBeforeClear &&
            windows.ActiveWindow == activeBeforeSearch, "Cut copies the original width and clears only the selected query.");
        window.KeyTextInput("月报");
        foreach (var clear in new[] { Key.Delete, Key.Back, Key.Space })
        {
            systemUi.HandleKey(Key.A, KeyModifiers.Meta);
            Check(systemUi.HandleKey(clear, KeyModifiers.None) && !systemUi.IsSearching && systemUi.IsOverviewVisible &&
                windows.Windows.Count == countBeforeClear && windows.ActiveWindow == activeBeforeSearch,
                $"{clear} clears selected text without acting on a window.");
            window.KeyTextInput("wrong");
        }
        systemUi.HandleKey(Key.A, KeyModifiers.Control);
        PasteTitle(" Project42\r\n");
        Check(systemUi.SearchText == "Project42" && controller.SelectedWindowId == candidates[1].Info.Id &&
            systemUi.IsOverviewVisible && windows.ActiveWindow == activeBeforeSearch,
            "Pasting a copied title selects its prefix match without activating it.");
        PasteTitle("line one\nline two");
        var invalidPaste = switcher.FindControl<TextBlock>("InvalidPaste")!;
        var accessError = switcher.FindControl<TextBlock>("ClipboardAccessError")!;
        Check(systemUi.SearchText == "Project42" && invalidPaste.IsEffectivelyVisible && !accessError.IsEffectivelyVisible,
            "Multiline clipboard data leaves window search unchanged and explains the format.");
        foreach (var data in new string?[] { null, "  ", "one\u2028two", "one\u2029two", "one\ttwo" })
        {
            switcher.PasteTitleAsync(systemUi, () => Task.FromResult(data)).GetAwaiter().GetResult();
            Check(invalidPaste.IsEffectivelyVisible && systemUi.SearchText == "Project42" &&
                controller.SelectedWindowId == candidates[1].Info.Id && switcher.IsFocused,
                "Unsupported clipboard data preserves the highlighted window, query and focus.");
        }
        switcher.PasteTitleAsync(systemUi, () => Task.FromException<string?>(new IOException())).GetAwaiter().GetResult();
        Check(!invalidPaste.IsEffectivelyVisible && accessError.IsEffectivelyVisible,
            "An access error replaces the formatting guidance.");
        systemUi.HandleKey(Key.Back, KeyModifiers.Control);
        window.KeyTextInput("Ｐroject42x");
        Check(systemUi.HasNoMatches, "An unmatched draft starts outside both candidate windows.");
        systemUi.HandleKey(Key.Back, KeyModifiers.None);
        Check(controller.SelectedWindowId == candidates[1].Info.Id && systemUi.SearchText == "Ｐroject42",
            "Correcting a typo prefers a title prefix over an earlier substring.");
        systemUi.HandleKey(Key.F3, KeyModifiers.None);
        systemUi.HandleKey(Key.Back, KeyModifiers.None);
        Check(controller.SelectedWindowId == candidates[0].Info.Id && windows.ActiveWindow == activeBeforeSearch,
            "Shortening a query keeps an explicit matching selection without activating it.");
        systemUi.HandleKey(Key.Back, KeyModifiers.Control);
        for (var i = 0; i < candidates.Length; i++) candidates[i].Title = savedTitles[i];
        var longQuery = new string('W', 70) + "月报";
        targetWindow.Title = longQuery + " A";
        otherWindow.Title = longQuery + " B";
        Dispatcher.UIThread.RunJobs();
        window.KeyTextInput(longQuery);
        void CheckQueryTail(string expected)
        {
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            var feedback = systemUi.HasNoMatches ? noMatches : counter;
            var right = queryDisplay.TranslatePoint(new Point(queryDisplay.Bounds.Width, 0), feedback)!.Value.X;
            Check(queryDisplay.Text == expected && !queryDisplay.TextLayout.TextLines.Any(line => line.HasCollapsed) &&
                right <= 1 && right >= -10 && feedback.IsEffectivelyVisible && feedback.Bounds.Width >= feedback.TextLayout.Width - 1 &&
                clearQuery.TranslatePoint(new Point(clearQuery.Bounds.Width, 0), switcher)!.Value.X <= switcher.Bounds.Width,
                $"The newest query characters and controls remain visible ({right}, {expected.Length}).");
        }
        CheckQueryTail(longQuery);
        var viewport = switcher.FindControl<ScrollViewer>("QueryViewport")!;
        Check(Equals(ToolTip.GetTip(viewport), longQuery) && viewport.Viewport.Width >= 60 && viewport.Offset.X > 0,
            "A clipped query keeps the full title available and leaves space for the typed suffix.");
        var originalWidth = window.Width;
        window.Width = scaled ? 1280 : 640;
        CheckQueryTail(longQuery);
        window.Width = originalWidth;
        CheckQueryTail(longQuery);
        Check(systemUi.HasMultipleMatches && nextMatch.IsEffectivelyVisible, "Long titles retain cycling actions.");
        window.KeyTextInput("X");
        CheckQueryTail(longQuery + "X");
        var blockedClose = grid.ContainerFromIndex(systemUi.SelectedIndex)!.GetVisualDescendants()
            .OfType<Button>().Single(b => b.Classes.Contains("overview-card-close"));
        Check(!blockedClose.IsEffectivelyEnabled && systemUi.Cards.All(card => !card.CanCloseFromOverview),
            "No matches disables every close action.");
        var blockedOpen = grid.ContainerFromIndex(systemUi.SelectedIndex)!.GetVisualDescendants()
            .OfType<Button>().Single(b => b.Classes.Contains("overview-card-open"));
        var blockedId = systemUi.Cards[systemUi.SelectedIndex].WindowId;
        Check(!blockedOpen.IsEffectivelyEnabled && !systemUi.ActivateWindow(blockedId) &&
            !systemUi.CloseWindow(blockedId) && !systemUi.ActivateSelection() && !systemUi.CloseSelection(),
            "An unmatched window rejects both direct and selection actions.");
        var bodyPoint = blockedOpen.TranslatePoint(new Point(blockedOpen.Bounds.Width / 2, blockedOpen.Bounds.Height / 2), window)!.Value;
        var blockedCard = blockedOpen.GetVisualAncestors().OfType<Border>().First(b => b.Classes.Contains("overview-card"));
        var inactiveSurface = blockedCard.Background;
        window.MouseMove(bodyPoint);
        Dispatcher.UIThread.RunJobs();
        Check(!blockedCard.IsEffectivelyEnabled && Equals(inactiveSurface, blockedCard.Background),
            "An unmatched card has no actionable hover highlight.");
        window.MouseDown(bodyPoint, MouseButton.Left);
        window.MouseUp(bodyPoint, MouseButton.Left);
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        Check(systemUi.HasNoMatches && systemUi.IsOverviewVisible && windows.ActiveWindow == activeBeforeSearch,
            "An unmatched card cannot activate a window or dismiss the search.");
        var blockedPoint = blockedClose.TranslatePoint(new Point(blockedClose.Bounds.Width / 2, blockedClose.Bounds.Height / 2), window)!.Value;
        var countBeforeClick = windows.Windows.Count;
        window.MouseDown(blockedPoint, MouseButton.Left);
        window.MouseUp(blockedPoint, MouseButton.Left);
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        Check(systemUi.HasNoMatches && systemUi.IsOverviewVisible && windows.Windows.Count == countBeforeClick &&
            windows.ActiveWindow == activeBeforeSearch, $"Disabled close in {recipe} (scaled={scaled}) must not activate or dismiss: " +
            $"visible={systemUi.IsOverviewVisible}, unmatched={systemUi.HasNoMatches}, count={windows.Windows.Count}, active={windows.ActiveWindow == activeBeforeSearch}.");
        using (var frame = window.CaptureRenderedFrame() ?? throw new Exception("Missing empty search frame."))
            frame.Save(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", $"overview-empty-{recipe}-{scaled}.png"));
        systemUi.HandleKey(Key.Back, KeyModifiers.None);
        CheckQueryTail(longQuery);
        Check(systemUi.Cards.Count(card => card.CanActivateFromOverview) == 2 &&
            systemUi.Cards.All(card => card.CanActivateFromOverview == card.IsTitleMatch),
            "Editing the query restores activation only on matching windows.");
        Check(systemUi.Cards.Count(card => card.CanCloseFromOverview) == 2 &&
            systemUi.Cards.All(card => card.CanCloseFromOverview == card.IsTitleMatch),
            "Backspace restores only the two matching close actions.");
        systemUi.HandleKey(Key.Back, KeyModifiers.Control);
        targetWindow.Title = caption;
        otherWindow.Title = originalTitle;
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        window.KeyTextInput("月报");
        Check(systemUi.IsSearching && systemUi.HandleKey(Key.Back, KeyModifiers.Control) && !systemUi.IsSearching,
            "Ctrl+Backspace clears the query without closing the overview.");
        systemUi.HandleKey(Key.Home, KeyModifiers.None);
        Check(titleTarget.DisplayTitle == targetWindow.Title, "Moving away restores the complete card title.");
        targetWindow.Title = "Q4 月报";
        Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
        window.KeyTextInput("Q4");
        Check(systemUi.HandleKey(Key.Space, KeyModifiers.None) && systemUi.IsOverviewVisible &&
            windows.ActiveWindow == activeBeforeSearch, "Space must not activate a partial title match.");
        window.KeyTextInput("月报");
        Dispatcher.UIThread.RunJobs();
        Check(queryDisplay.Text == "Q4 月报" && controller.SelectedWindowId == titleTarget.WindowId && titleTarget.DisplayTitle == "Q4 月报",
            "Short matching titles remain complete.");
        systemUi.HandleKey(Key.Escape, KeyModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Check(editor.IsFocused && editor.SelectedText == "raf", $"Escape restores the original editor and selection: {editor.IsFocused} {editor.SelectionStart}-{editor.SelectionEnd} active={windows.ActiveWindow?.Title}.");
        editor.CaretIndex = 2;
        editor.SelectionStart = editor.SelectionEnd = 2;
        systemUi.ShowOverview();
        Dispatcher.UIThread.RunJobs();
        editor.SelectAll();
        systemUi.HandleKey(Key.Escape, KeyModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Check(editor.IsFocused && editor.CaretIndex == 2 && editor.SelectionStart == 2 && editor.SelectionEnd == 2,
            "Leaving overview restores a single insertion point even if the editor selected all on blur.");
        editor.SelectionStart = 1;
        editor.SelectionEnd = 4;
        systemUi.ShowOverview();
        Dispatcher.UIThread.RunJobs();
        editor.Text = "updated";
        systemUi.HideOverview();
        Dispatcher.UIThread.RunJobs();
        Check(editor.IsFocused && editor.SelectedText != "pda", "Changed text does not inherit the old selection.");
        systemUi.ShowOverview();
        Dispatcher.UIThread.RunJobs();
        editor.IsEnabled = false;
        systemUi.HideOverview();
        Dispatcher.UIThread.RunJobs();
        Check(!editor.IsFocused && windows.ActiveWindow?.View.IsKeyboardFocusWithin == true,
            "A disabled editor falls back to its active window.");
        systemUi.ShowOverview();
        systemUi.HandleKey(Key.End, KeyModifiers.None);
        Dispatcher.UIThread.RunJobs();
        var target = systemUi.Cards.Last().WindowId;
        var targetClose = grid.ContainerFromIndex(systemUi.SelectedIndex)!.GetVisualDescendants()
            .OfType<Button>().Single(b => b.Classes.Contains("overview-card-close"));
        var center = targetClose.TranslatePoint(new Point(targetClose.Bounds.Width / 2, targetClose.Bounds.Height / 2), window)!.Value;
        window.MouseDown(center, MouseButton.Left);
        window.MouseUp(center, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Check(systemUi.IsOverviewVisible && systemUi.Cards.Count == 5 && systemUi.Cards.All(item => item.WindowId != target),
            "Clicking the caption mark closes only its card and keeps task view open.");
        var closeCandidate = systemUi.Cards.Last(card => card.WindowId != windows.ActiveWindow?.Info.Id);
        windows.Windows.Single(item => item.Info.Id == closeCandidate.WindowId).Title = "Report-4382";
        Dispatcher.UIThread.RunJobs();
        Check(switcher.IsFocused, "Closing a card by pointer returns typing focus to the overview.");
        window.KeyTextInput("Report-4382");
        Dispatcher.UIThread.RunJobs();
        Check(controller.SelectedWindowId == closeCandidate.WindowId && systemUi.MatchPosition == "1 / 1",
            "The unique title selects only the intended window before closing.");
        foreach (var modifier in new[] { KeyModifiers.Control, KeyModifiers.Shift, KeyModifiers.Alt, KeyModifiers.Meta })
        {
            foreach (var navigation in new[] { Key.Left, Key.Right, Key.Up, Key.Down, Key.Home, Key.End, Key.PageUp, Key.PageDown, Key.Tab })
            {
                if (navigation == Key.Tab && modifier == KeyModifiers.Shift) continue;
                Check(systemUi.HandleKey(navigation, modifier) && systemUi.IsOverviewVisible &&
                    systemUi.SearchText == "Report-4382" && controller.SelectedWindowId == closeCandidate.WindowId,
                    $"{modifier}+{navigation} must preserve the title query and highlighted window.");
            }
            foreach (var action in new[] { Key.Enter, Key.Space })
                Check(systemUi.HandleKey(action, modifier) && systemUi.IsOverviewVisible &&
                    systemUi.SearchText == "Report-4382" && controller.SelectedWindowId == closeCandidate.WindowId,
                    $"{modifier}+{action} must preserve the title query and highlighted window.");
            Check(systemUi.HandleKey(Key.Delete, modifier) && systemUi.Cards.Count == 5 &&
                systemUi.SearchText == "Report-4382" && controller.SelectedWindowId == closeCandidate.WindowId,
                $"{modifier}+Delete must not close a window or discard the title query.");
        }
        systemUi.HandleKey(Key.Delete, KeyModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Check(systemUi.IsOverviewVisible && systemUi.Cards.Count == 4 && systemUi.HasNoMatches &&
            systemUi.SearchText == "Report-4382" && systemUi.Cards.All(card => card.WindowId != closeCandidate.WindowId),
            "Closing the last match keeps the query and marks the empty result.");
        Check(systemUi.HandleKey(Key.Delete, KeyModifiers.None) && systemUi.HandleKey(Key.Enter, KeyModifiers.None)
            && systemUi.IsOverviewVisible && systemUi.Cards.Count == 4,
            "Another Delete or Enter cannot target an unrelated adjacent window.");
        var otherMatch = systemUi.Cards.First(card => card.WindowId != controller.SelectedWindowId);
        windows.Windows.Single(item => item.Info.Id == otherMatch.WindowId).Title = "Report-4382 revised";
        Dispatcher.UIThread.RunJobs();
        Check(systemUi.CanCycleMatches && systemUi.HasUnmatchedSelection &&
            systemUi.HandleKey(Key.F3, KeyModifiers.None) && controller.SelectedWindowId == otherMatch.WindowId &&
            systemUi.MatchPosition == "1 / 1", "F3 resumes the retained query when another matching title appears.");
        systemUi.HandleKey(Key.Back, KeyModifiers.Control);
        Check(!systemUi.IsSearching && systemUi.Cards.Count == 4, "Clearing the retained query restores normal navigation.");
        Console.WriteLine("PASS: overview keyboard selection scrolls in both directions.");
    }
    finally { window.Close(); }
}

if (args.Contains("--overview-keyboard-only"))
{
    CheckOverviewDialogOwner();
    CheckWindowStackFallback();
    CheckTaskbarFallback();
    foreach (var recipe in new[] { TaskSwitcherRecipes.WindowsGrid, TaskSwitcherRecipes.MacOsStrip, TaskSwitcherRecipes.GnomeOverview })
    {
        CheckOverviewKeyboard(recipe);
        CheckOverviewKeyboard(recipe, scaled: true);
    }
    return;
}
if (args.Contains("--server-monitor-only"))
{
    ServerMonitorCapabilityChecks.CheckWorkspaceLayout(args.Contains("--measure-intervals"));
    Task.Run(ServerMonitorCapabilityChecks.RunAsync).GetAwaiter().GetResult();
    return;
}
if (args.Contains("--docker-inventory-only"))
{
    DockerNativeInventoryChecks.Layout(localization);
    Task.Run(async () =>
    {
        await DockerNativeInventoryChecks.RunAsync();
        await DockerInventoryCapabilityChecks.RunAsync();
        DockerSubmissionChecks.Run(localization);
    }).GetAwaiter().GetResult();
    return;
}
if (args is ["--certificates-package-worker", var certRoot, var certPackage])
{
    ExamplePackageChecks.Run(settings, localization, certRoot, [certPackage], official: ExamplePackageChecks.Official.Certificates);
    return;
}
if (args is ["--task-manager-package-worker", var taskRoot, var taskPackage])
{
    ExamplePackageChecks.Run(settings, localization, taskRoot, [taskPackage], official: ExamplePackageChecks.Official.TaskManager);
    return;
}
if (args is ["--example-packages-worker", var packageRoot, .. var archives] && archives.Length is 1 or 3)
{
    ExamplePackageChecks.Run(settings, localization, packageRoot, archives);
    return;
}
if (args is ["--editor-loopback-client", var editorArtifact])
{
    var target = System.Text.Json.JsonSerializer.Deserialize<NotepadWorkspaceChecks.LoopbackTarget>(Console.ReadLine()!)!;
    OfficialRoappChecks.Run(editorArtifact, settings, localization, loopback: target);
    return;
}
if (args is ["--official-roapp-only", var artifact]) { OfficialRoappChecks.Run(artifact, settings, localization); return; }
if (args is ["--desktop-distribution-only", var distribution]) { DesktopDistributionChecks.Run(distribution); return; }
if (args is ["--direct-dependencies-only", var directArtifact]) { DirectDeployDependencyChecks.Run(directArtifact); return; }
if (args is ["--official-store-only", var storeArtifact]) { OfficialStoreChecks.Run(storeArtifact); return; }
if (args is ["--offline-bundle-only", var offlineArtifact]) { OfflineSoftwareBundleChecks.Run(offlineArtifact); return; }
if (args is ["--offline-bundle-only", var offlineInitial, var offlineUpgrade])
{ OfflineSoftwareBundleChecks.Run(offlineInitial, offlineUpgrade, settings, localization); return; }
if (args is ["--official-store-only", var indexedStoreArtifact, var storeCatalog])
{ OfficialStoreChecks.Run(indexedStoreArtifact, storeCatalog); return; }
if (args.Contains("--nginx-native-only")) { NativeSitesChecks.Run(); return; }
if (args.Contains("--current-nginx-only"))
{
    Task.Run(NativeTransportChecks.RunAsync).GetAwaiter().GetResult();
    CurrentNginxChecks.Run();
    return;
}
if (args.Contains("--roapp-catalog-only")) { RoappCatalogChecks.Run(settings); return; }
if (args.Contains("--developer-release-only")) { DeveloperReleaseChecks.Run(); return; }
if (args.Contains("--component-center-only")) { RoappCatalogChecks.Run(settings); ComponentCenterWorkspaceChecks.Run(settings); return; }
if (args.Contains("--installer-only")) { InstallerIconChecks.Run(); InstallerIconChecks.CheckReview(settings); return; }
if (args.Contains("--git-dock-only")) { GitDockChecks.Run(settings); return; }
if (args.Contains("--project-editor-only"))
{
    ProjectEditorChecks.Run(settings);
    EditorDraftStateChecks.Run();
    return;
}
if (args.Contains("--login-review-only")) { LoginReviewChecks.Run(); return; }
if (args.Contains("--network-inspector-only"))
{
    NetworkInspectorChecks.Run(settings, localization);
    return;
}
if (args.Contains("--squid-only"))
{
    SquidWorkspaceChecks.Run(settings, localization);
    Task.Run(SquidWorkspaceChecks.VerifyCapabilityAsync).GetAwaiter().GetResult();
    return;
}
if (args.Contains("--proxy-only"))
{
    ProxyWorkspaceChecks.Run(settings, localization);
    Task.Run(ProxyScopeChecks.RunAsync).GetAwaiter().GetResult();
    Task.Run(ProxyServerTransportChecks.RunAsync).GetAwaiter().GetResult();
    Task.Run(ProxyServerTransportChecks.VerifyScopeAsync).GetAwaiter().GetResult();
    ProxyServerTransportChecks.VerifyLocalization();
    return;
}
if (args.Contains("--guardian-reconnect-only")) { Task.Run(GuardianReconnectChecks.RunAsync).GetAwaiter().GetResult(); return; }
if (args.Contains("--guardian-capability-only")) { GuardianCapabilityChecks.VerifyViews(localization, settings); GuardianCapabilityChecks.VerifyHostInteraction(localization, settings); Task.Run(GuardianCapabilityChecks.RunAsync).GetAwaiter().GetResult(); return; }
if (args.Contains("--firewall-only"))
{
    FirewallSubmissionChecks.Run();
    FirewallWorkspaceChecks.Run(settings);
    return;
}
if (args.Contains("--database-scope-only"))
{
    Task.Run(DatabaseScopeChecks.RunAsync).GetAwaiter().GetResult();
    Task.Run(DatabaseCapabilityChecks.RunAsync).GetAwaiter().GetResult();
    DatabaseViewChecks.Run(settings, localization);
    DatabaseWindowSessionChecks.Run(settings, localization);
    return;
}
if (args.Contains("--tailscale-scope-only")) { Task.Run(TailscaleScopeChecks.RunAsync).GetAwaiter().GetResult(); return; }
if (args.Contains("--tunnels-scope-only")) { Task.Run(FrpcCapabilityChecks.RunAsync).GetAwaiter().GetResult(); FrpcViewChecks.Run(settings, localization); TunnelCapabilityChecks.CheckEditor(settings, localization); Task.Run(TunnelCapabilityChecks.RunAsync).GetAwaiter().GetResult(); return; }
if (args.Contains("--deployments-only"))
{
    Task.Run(DeploymentTransportChecks.RunAsync).GetAwaiter().GetResult();
    Task.Run(ApplicationDeploymentsWorkspaceChecks.CheckSdkAsync).GetAwaiter().GetResult();
    ApplicationDeploymentsWorkspaceChecks.Run(settings);
    return;
}
if (args.Contains("--desktop-actions-only"))
{
    var checks = DesktopActionsChecks.RunAsync(new ShellSettings(appearance), localization, services);
    var deadline = DateTime.UtcNow.AddSeconds(30);
    while (!checks.IsCompleted && DateTime.UtcNow < deadline) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(1); }
    if (!checks.IsCompleted) throw new TimeoutException("Desktop actions checks did not complete.");
    checks.GetAwaiter().GetResult();
    return;
}
if (args.Contains("--desktop-shell-switch-only"))
{
    DesktopShellSwitchChecks.RunAsync(settings, localization, services).GetAwaiter().GetResult();
    return;
}
if (args.Contains("--desktop-clipboard-only"))
{
    DesktopClipboardChecks.RunAsync(settings, localization, services).GetAwaiter().GetResult();
    return;
}
if (args.Contains("--terminal-disconnect-only")) { TerminalDisconnectChecks.Run(); return; }
if (args.Contains("--terminal-tabs-only"))
{
    TerminalWorkspaceChecks.Run(settings);
    return;
}
if (args.Contains("--tabstrip-only"))
{
    TabStripLayoutChecks.Run();
    return;
}
if (args.Contains("--tabstrip-preview"))
{
    TabStripPreviewCapture.Run(Path.Combine(AppContext.BaseDirectory, "preview-qa"));
    return;
}
if (args.Contains("--file-operations-window-only"))
{
    FileOperationWindowChecks.Run(settings);
    return;
}
if (args.Contains("--explorer-dialogs-only")) { ExplorerDialogChecks.Run(settings); return; }
if (args.Contains("--docker-dialogs-only"))
{
    ModalCancellationChecks.Run();
    ModalCancellationChecks.RunDocker(settings, localization);
    return;
}
if (args.Contains("--ssh-files-only")) { SshFileBrowserLayoutChecks.Run(settings); return; }
if (args.Contains("--fused-apps-only"))
{
    FusedWindowHeaderChecks.Run(settings);
    FusedApplicationChecks.Run(settings, appearance);
    FusedWorkspaceChecks.Run(settings, localization);
    SshFileBrowserLayoutChecks.Run(settings);
    EditorDraftStateChecks.Run();
    return;
}
if (args.Contains("--host-titlebar-only"))
{
    HostTitleBarChecks.Run(settings, localization);
    DesktopDisconnectChecks.Run(settings);
    return;
}
if (args.Contains("--server-installation-dialogs-only"))
{
    ServerCenterDialogChecks.Run();
    InstallationWizardDialogChecks.Run();
    LocalInstallationCloseChecks.Run();
    return;
}
if (args.Contains("--forward-submission-only"))
{
    PortForwardSubmissionChecks.Run(settings, localization);
    PortForwardOwnershipChecks.Run(settings);
    return;
}
if (args.Contains("--forward-runtime-only"))
{
    SynchronizationContext.SetSynchronizationContext(null);
    PortForwardRuntimeChecks.RunAsync().GetAwaiter().GetResult();
    return;
}
WelcomeWorkspaceChecks.Run(settings, localization, services);
ExplorerDialogChecks.Run(settings);
ModalCancellationChecks.Run();
ModalCancellationChecks.RunDocker(settings, localization);
DockerSubmissionChecks.Run(localization);
FirewallSubmissionChecks.Run();
ServerCenterDialogChecks.Run();
InstallationWizardDialogChecks.Run();
LocalInstallationCloseChecks.Run();
WebSiteEditorChecks.Run();
WebSiteReadRecoveryChecks.Run();
CurrentNginxChecks.Run();
ComponentInstallEntryChecks.Run();
WebSiteScopeChecks.Run();
CertificateEditorChecks.Run(localization);
FileShareDialogChecks.Run(settings);
PortForwardSubmissionChecks.Run(settings, localization);
TopLevelWindowCloseGuardChecks.Run();
EditorDraftStateChecks.Run();
if (args.Contains("--ui-review-only")) return;
SettingsInteractionChecks.Run(settings, localization);
SettingsWindowChecks.Run(settings, localization);
FusedWindowHeaderChecks.Run(settings);
FusedApplicationChecks.Run(settings, appearance);
FusedWorkspaceChecks.Run(settings, localization);
SshFileBrowserLayoutChecks.Run(settings);
HostTitleBarChecks.Run(settings, localization);
RemoteClockChecks.Run(settings, localization, services);
DesktopClipboardChecks.RunAsync(settings, localization, services).GetAwaiter().GetResult();
DesktopShellSwitchChecks.RunAsync(settings, localization, services).GetAwaiter().GetResult();
var desktopActions = DesktopActionsChecks.RunAsync(new ShellSettings(appearance), localization, services);
var actionsDeadline = DateTime.UtcNow.AddSeconds(30);
while (!desktopActions.IsCompleted && DateTime.UtcNow < actionsDeadline) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(1); }
if (!desktopActions.IsCompleted) throw new TimeoutException("Desktop actions regression timed out.");
desktopActions.GetAwaiter().GetResult();
DesktopDeviceSettingsChecks.Run(settings, appearance);
HostTimeCompletionChecks.Run(localization);
HostIdentityCompletionChecks.Run(localization);
HostNetworkChecks.Run(settings, localization);
WorkspaceEnvironmentEditorChecks.Run(settings, localization);
if (args.Contains("--settings-interaction-only")) return;
DesktopDisconnectChecks.Run(settings);
CheckWindowStackFallback();
CheckTaskbarFallback();
CheckOverviewDialogOwner();
foreach (var recipe in new[] { TaskSwitcherRecipes.WindowsGrid, TaskSwitcherRecipes.MacOsStrip, TaskSwitcherRecipes.GnomeOverview })
    CheckOverviewKeyboard(recipe);

var canvas = new Canvas { Width = 1200, Height = 800 };
var root = new Grid();
root.Children.Add(canvas);
var host = new Window { Width = 1200, Height = 800, Content = root };
host.Show();
Dispatcher.UIThread.RunJobs();
var manager = new WindowManagerService();
manager.Attach(canvas);
manager.SetHostBounds(new WindowRect(0, 0, 1200, 800));
var content = new Border { Background = Brushes.Crimson };
var first = manager.Create(new WindowCreateOptions(new AppId("preview.tests"), "Preview document", content,
    new WindowRect(30, 30, 1000, 700), IconGlyph: "□"));
var second = manager.Create(new WindowCreateOptions(new AppId("preview.tests"), "Second document",
    new Border { Background = Brushes.RoyalBlue }, new WindowRect(100, 80, 600, 400), IconGlyph: "□"));
Dispatcher.UIThread.RunJobs();

first.Thumbnail.Refresh(force: true);
var frame = first.Thumbnail.Image as Bitmap ?? throw new Exception("Visible window did not produce a thumbnail.");
Check(frame.PixelSize.Width <= 480 && frame.PixelSize.Height <= 300, "Capture dimensions are bounded.");
Check(ReadPixel(frame, frame.PixelSize.Width / 2, frame.PixelSize.Height / 2) == Color.Parse("Crimson"),
    "Thumbnail includes the window's rendered content, not a blank image.");
first.Thumbnail.Refresh();
Check(ReferenceEquals(frame, first.Thumbnail.Image), "Rapid consumers share the same frame.");
manager.Minimize(first);
var minimizedFrame = first.Thumbnail.Image;
Check(minimizedFrame is not null, "Minimizing caches the last visible frame.");
content.Background = Brushes.Lime;
first.Thumbnail.Refresh(force: true);
Check(ReferenceEquals(minimizedFrame, first.Thumbnail.Image), "Hidden windows retain their cache without capture or restoration.");
Check(first.State == WindowState.Minimized, "Capture does not restore a minimized window.");

using var overview = new WindowOverviewController(manager);
using var coordinator = new SystemUiCoordinator(manager, overview);
Check(coordinator.ShowOverview(), "Task view opens.");
Check(ReferenceEquals(overview.Items.Single(item => item.WindowId == first.Info.Id).Thumbnail, first.Thumbnail),
    "Task view shares the taskbar's thumbnail cache.");
var overviewView = new WindowOverviewView { DataContext = coordinator };
root.Children.Add(overviewView);
Dispatcher.UIThread.RunJobs();
var output = Path.Combine(AppContext.BaseDirectory, "preview-qa");
Directory.CreateDirectory(output);
using (var screenshot = new RenderTargetBitmap(new PixelSize(1200, 800)))
{
    screenshot.Render(overviewView);
    screenshot.Save(Path.Combine(output, "overview.png"), PngBitmapEncoderOptions.Default);
}
Check(coordinator.ActivateWindow(first.Info.Id), "A thumbnail restores and activates its window.");
Check(first.State == WindowState.Normal && first.IsActive && !overview.IsOverviewVisible,
    "Activation restores the minimized window and dismisses task view.");
Dispatcher.UIThread.RunJobs();
first.Thumbnail.Refresh(force: true);
frame = (Bitmap)first.Thumbnail.Image!;
Check(ReadPixel(frame, frame.PixelSize.Width / 2, frame.PixelSize.Height / 2) == Colors.Lime,
    "Restored windows refresh changed content.");
coordinator.ShowOverview();
manager.Minimize(second);
Check(coordinator.Cards.Single(card => card.WindowId == second.Info.Id).Item.IsMinimized,
    "Task view reflects changes to an inactive window without waiting for focus to change.");
manager.Restore(second);
coordinator.HideOverview();
manager.Focus(first);

root.Children.Remove(overviewView);
var previewState = new PreviewContext(manager);
using var taskbarPreviews = new WindowsTaskbarPreview(root, previewState);
var bar = new Grid { Height = 50, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom, Background = Brushes.WhiteSmoke };
var left = new Button { Content = "A", Width = 46, Height = 46, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, Margin = new Thickness(80, 0, 0, 0) };
var right = new Button { Content = "B", Width = 46, Height = 46, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Margin = new Thickness(0, 0, 12, 0) };
bar.Children.Add(left);
bar.Children.Add(right);
root.Children.Add(bar);
root.Children.Add(taskbarPreviews.Host);
var single = new TaskbarGroupViewModel(first.Info.OwnerAppId, "First app", [first]);
var multiple = new TaskbarGroupViewModel(second.Info.OwnerAppId, "Second app", [first, second]);
taskbarPreviews.Register(left, single);
taskbarPreviews.Register(right, multiple);
PointerEventArgs? lastIconExit = null;
PointerEventArgs? lastRightExit = null;
left.PointerExited += (_, args) => lastIconExit = args;
right.PointerExited += (_, args) => lastRightExit = args;
Pump(30);
var leftPoint = left.TranslatePoint(new Point(20, 20), host)!.Value;
host.MouseMove(leftPoint);
Pump(120);
Check(previewState.OpenTaskbarGroup is null, "Passing briefly over an icon does not open a preview.");
Pump(350);
Check(ReferenceEquals(previewState.OpenTaskbarGroup, single), "Hover opens a single-window preview after the delay.");
var panel = taskbarPreviews.Host.Children.OfType<Border>().Single(border => border.Child is ScrollViewer);
PointerEventArgs? lastPanelExit = null;
panel.PointerExited += (_, args) => lastPanelExit = args;
var gapPoint = left.TranslatePoint(new Point(20, -3), host)!.Value;
host.MouseMove(gapPoint);
Pump(320);
Check(ReferenceEquals(previewState.OpenTaskbarGroup, single),
    "Crossing slowly through the gap between the icon and its preview does not dismiss the strip.");
var panelPoint = panel.TranslatePoint(new Point(80, 70), host)!.Value;
host.MouseMove(panelPoint);
Pump(500);
Check(ReferenceEquals(previewState.OpenTaskbarGroup, single), "Moving from the icon into its preview keeps it open.");
foreach (var localPoint in new[] { new Point(20, 20), new Point(180, 20), new Point(80, 120), new Point(4, 80) })
{
    host.MouseMove(panel.TranslatePoint(localPoint, host)!.Value);
    Pump(320);
    Check(ReferenceEquals(previewState.OpenTaskbarGroup, single),
        "Moving between preview title, controls, image and padding keeps the strip open.");
}
// Model an icon's leave notification arriving after the panel has already received enter.
left.RaiseEvent(lastIconExit ?? throw new Exception("The icon did not receive a pointer exit."));
Pump(320);
Check(ReferenceEquals(previewState.OpenTaskbarGroup, single),
    "A stale icon-exit timer cannot dismiss a preview while the pointer is still inside it.");
var rightPoint = right.TranslatePoint(new Point(20, 20), host)!.Value;
host.MouseMove(rightPoint);
Pump(50);
Check(ReferenceEquals(previewState.OpenTaskbarGroup, multiple), "Hovering another icon switches an open strip to that application's windows.");
Check(panel.Bounds.Right <= root.Bounds.Width && panel.Bounds.X >= 0, "Previews at the screen edge stay within the host.");
using (var screenshot = new RenderTargetBitmap(new PixelSize(1200, 800)))
{
    screenshot.Render(root);
    screenshot.Save(Path.Combine(output, "taskbar.png"), PngBitmapEncoderOptions.Default);
}
host.MouseMove(new Point(10, 10));
Pump(320);
Check(previewState.OpenTaskbarGroup is null, "Leaving the icon and strip dismisses after a short delay.");
host.MouseMove(leftPoint);
Pump(550);
Check(ReferenceEquals(previewState.OpenTaskbarGroup, single), "Hover reopens the preview after leaving the strip.");
host.KeyPress(Key.Escape, RawInputModifiers.Control, PhysicalKey.Escape, null);
host.KeyRelease(Key.Escape, RawInputModifiers.Control, PhysicalKey.Escape, null);
Check(ReferenceEquals(previewState.OpenTaskbarGroup, single), "Ctrl+Escape preserves the hover preview.");
host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
Check(previewState.OpenTaskbarGroup is null, "Escape dismisses the hover preview.");
host.MouseMove(leftPoint + new Vector(1, 0));
Pump(500);
Check(previewState.OpenTaskbarGroup is null, "Moving within the same icon does not undo Escape.");
host.MouseMove(new Point(10, 10));
left.Focus(NavigationMethod.Tab);
host.KeyPress(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
host.KeyRelease(Key.Up, RawInputModifiers.None, PhysicalKey.ArrowUp, null);
Pump(30);
Check(ReferenceEquals(previewState.OpenTaskbarGroup, single), "Up opens the focused taskbar preview before Escape handling.");
host.KeyPress(Key.Escape, RawInputModifiers.Control, PhysicalKey.Escape, null);
host.KeyRelease(Key.Escape, RawInputModifiers.Control, PhysicalKey.Escape, null);
Check(previewState.OpenTaskbarGroup is not null, "Ctrl+Escape preserves the open taskbar preview.");
host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
Check(previewState.OpenTaskbarGroup is null, "Escape dismisses the preview.");
host.MouseMove(new Point(10, 10));
host.MouseMove(leftPoint);
Pump(100);
var escapeReachedButton = false;
void ObserveEscape(object? sender, KeyEventArgs e) => escapeReachedButton |= e.Key == Key.Escape && !e.Handled;
left.KeyDown += ObserveEscape;
host.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
host.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
left.KeyDown -= ObserveEscape;
Pump(450);
Check(escapeReachedButton && previewState.OpenTaskbarGroup is null,
    "Escape cancels a delayed preview without stealing the focused control's key.");
host.MouseMove(new Point(10, 10));
host.MouseMove(leftPoint);
Pump(100);
// A native window can receive leave without a matching exit on the button.
host.RaiseEvent(new PointerEventArgs(InputElement.PointerExitedEvent, host, lastIconExit!.Pointer,
    host, leftPoint, lastIconExit.Timestamp, lastIconExit.GetCurrentPoint(host).Properties, KeyModifiers.None));
Pump(450);
Check(previewState.OpenTaskbarGroup is null, "Leaving the host cancels the pending preview even without an icon exit.");
host.MouseMove(new Point(10, 10));
host.MouseMove(leftPoint);
Pump(100);
taskbarPreviews.Dismiss();
Pump(450);
Check(previewState.OpenTaskbarGroup is null, "Deactivation cancels a pending hover without reopening the strip.");

manager.Focus(second);
previewState.ShowTaskbarPreview(multiple);
Pump(50);
var activateButton = panel.GetVisualDescendants().OfType<Button>().Single(button =>
    ReferenceEquals(button.Command, previewState.ActivateTaskbarWindowCommand) && ReferenceEquals(button.CommandParameter, first));
var activatePoint = activateButton.TranslatePoint(new Point(80, 60), host)!.Value;
host.MouseMove(activatePoint);
Pump(30);
host.MouseDown(activatePoint, MouseButton.Left);
host.MouseUp(activatePoint, MouseButton.Left);
Check(first.IsActive && previewState.OpenTaskbarGroup is null, "Clicking a taskbar thumbnail activates the window and dismisses the strip.");
host.MouseMove(leftPoint);
Pump(30);
Check(left.IsPointerOver, "The next icon receives a fresh hover after the thumbnail click.");
right.RaiseEvent(lastRightExit ?? throw new Exception("The second icon did not receive a pointer exit."));
left.RaiseEvent(lastIconExit ?? throw new Exception("The first icon did not receive a pointer exit."));
Pump(450);
Check(ReferenceEquals(previewState.OpenTaskbarGroup, single),
    "After a thumbnail click, a late leave event from the previous application cannot cancel the next hover.");
host.MouseMove(panel.TranslatePoint(new Point(80, 70), host)!.Value);
Pump(320);
Check(ReferenceEquals(previewState.OpenTaskbarGroup, single), "The next preview remains usable after reopening by hover.");
// Replay the production trace: after a click, the parent hover flag becomes false
// although native input coordinates remain inside the thumbnail. Headless normally
// keeps that flag correct, so inject only the contradictory flag/leave notification.
typeof(InputElement).GetProperty(nameof(InputElement.IsPointerOver))!.SetValue(panel, false);
Check(!panel.IsPointerOver, "Regression fixture reproduces the false parent hover flag from the Windows trace.");
panel.RaiseEvent(lastPanelExit ?? throw new Exception("The panel did not receive a pointer exit."));
Pump(320);
Check(ReferenceEquals(previewState.OpenTaskbarGroup, single),
    "A false panel hover flag after a thumbnail click cannot close a preview while input coordinates are inside.");
host.MouseMove(new Point(10, 10));
typeof(InputElement).GetProperty(nameof(InputElement.IsPointerOver))!.SetValue(panel, true);
Pump(320);
Check(previewState.OpenTaskbarGroup is null,
    "Leaving the preview closes it even when its parent hover flag is stale and true.");
taskbarPreviews.Dismiss();
var disposableWindow = manager.Create(new WindowCreateOptions(new AppId("preview.closable"), "Closable document",
    new Border { Background = Brushes.Gold }, new WindowRect(150, 130, 500, 350), IconGlyph: "□"));
multiple.Update([first, disposableWindow]);
previewState.ShowTaskbarPreview(multiple);
Pump(50);
var closeButton = panel.GetVisualDescendants().OfType<Button>().Single(button =>
    ReferenceEquals(button.Command, previewState.CloseTaskbarWindowCommand) && ReferenceEquals(button.CommandParameter, disposableWindow));
var closePoint = closeButton.TranslatePoint(new Point(15, 15), host)!.Value;
host.MouseMove(closePoint);
Pump(50);
Check(closeButton.IsPointerOver && closeButton.Content is Avalonia.Controls.Shapes.Path closeMark
    && Equals(closeMark.Stroke, closeButton.Foreground)
    && Equals(closeButton.Foreground, closeButton.FindResource("TextOnDangerBrush"))
    && Equals(closeButton.Background, closeButton.FindResource("DangerBrush")),
    "Taskbar preview close follows the caption hover colors.");
host.MouseDown(closePoint, MouseButton.Left);
host.MouseUp(closePoint, MouseButton.Left);
Check(manager.Windows.All(window => window.Info.Id != disposableWindow.Info.Id), "A preview close button closes only its own window.");
taskbarPreviews.Dismiss();

first.View.Content = new NativeControlHost();
Dispatcher.UIThread.RunJobs();
first.Thumbnail.Refresh(force: true);
Check(!first.Thumbnail.HasImage, "Native child surfaces use the icon/title presentation and clear stale images.");
coordinator.ShowOverview();
Check(coordinator.CloseWindow(second.Info.Id), "Task view can close a specific window.");
Check(!second.Thumbnail.HasImage, "Closing releases the frame cache.");
Check(overview.Items.All(item => item.WindowId != second.Info.Id), "Closed windows disappear from task view.");
manager.Close(first);
Check(!overview.IsOverviewVisible, "Closing the final window dismisses task view.");
// Earlier shell-switch checks also activate windows through the same command.
static IEnumerable<string> ReadPreviewTrace()
{
    var current = TaskbarPreviewDiagnostics.FilePath;
    var previous = current + ".previous";
    return File.Exists(previous) ? File.ReadLines(previous).Concat(File.ReadLines(current)) : File.ReadLines(current);
}
var thumbnailTraceStart = ReadPreviewTrace().Count();
RunDesktopShellInteractionRegression(host, settings, localization, services);
host.Close();
var traceLines = ReadPreviewTrace().ToArray();
using (var startup = JsonDocument.Parse(traceLines.First()))
{
    Check(startup.RootElement.GetProperty("event").GetString() == "session.start"
        && startup.RootElement.GetProperty("data").GetProperty("buildId").GetGuid() != Guid.Empty,
        "Trace identifies the running executable and client build.");
}
var traceEvents = new List<string>();
long previousSequence = 0;
foreach (var line in traceLines)
{
    using var entry = JsonDocument.Parse(line);
    var sequence = entry.RootElement.GetProperty("seq").GetInt64();
    CheckSequence(sequence == ++previousSequence);
    traceEvents.Add(entry.RootElement.GetProperty("event").GetString()!);
}
var thumbnailEvents = traceEvents.Skip(thumbnailTraceStart).ToArray();
Check(thumbnailEvents.Count(name => name == "vm.activate.begin") == 6
    && thumbnailEvents.Count(name => name == "vm.activate.end") == 6,
    "Trace records all six real-shell thumbnail activations from start to completion.");
Check(new[] { "view.created", "icon.enter", "host.pointerMove", "card.press", "card.release", "card.click", "card.captureLost",
        "open.timerOrSwitch", "close.timer", "dismiss.begin", "group.changed.hidden", "manager.activeChanged" }
    .All(traceEvents.Contains), "Trace covers pointer capture, timers, dismissal and activation in event order.");
Check(!traceLines.Any(line => line.Contains("Preview document") || line.Contains("First real document")),
    "Trace excludes window titles and document content.");
Console.WriteLine($"Interaction trace: {TaskbarPreviewDiagnostics.FilePath}");
LanguageSwitchChecks.Run(settings, localization);
MemoryLifecycleChecks.Run(settings, localization, services);
Console.WriteLine($"PASS: window preview rendering, caching, native fallback, activation and close lifecycle. QA image: {output}");
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception);
    Environment.Exit(1);
}

static void CheckSequence(bool valid)
{
    if (!valid) throw new Exception("Trace sequence is incomplete or unordered.");
}

static void Pump(int milliseconds)
{
    using var cancellation = new CancellationTokenSource(milliseconds);
    Dispatcher.UIThread.MainLoop(cancellation.Token);
    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    Dispatcher.UIThread.RunJobs();
}

static void RunDesktopShellInteractionRegression(Window host, ShellSettings settings,
    LocalizationService localization, IServiceProvider services)
{
    var windows = new WindowManagerService();
    var session = System.Reflection.DispatchProxy.Create<IAuthSession, UnusedPreviewServices>();
    // This fixture exercises only the actual window/taskbar commands; no remote file,
    // workspace persistence, application launch or desktop restoration operation is invoked.
    var vm = new DesktopShellViewModel(windows, new ApplicationManager(windows, services), settings,
        localization, session, new SshDesktopSession(null!, new RelaxKonOS.Client.Services.ShellSettings(null!)), () => { },
        null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null);
    var store = new ShellStateStore();
    store.Publish(vm);
    var surfaces = new PreviewSurfaceRegistry(windows);
    var shell = new WindowsLikeDesktopShell();
    shell.InitializeAsync(new ShellPresentationContext(store, null!, null!, surfaces, null!), CancellationToken.None)
        .GetAwaiter().GetResult();
    host.Content = shell.View;
    windows.Attach(surfaces.Surfaces!.WindowHost);
    windows.AttachFullScreenHost(surfaces.Surfaces.FullScreenWindowHost);
    shell.ActivateAsync(CancellationToken.None).GetAwaiter().GetResult();
    Pump(50);
    var app = new AppId("real.preview.tests");
    var first = windows.Create(new WindowCreateOptions(app, "First real document",
        new Border { Background = Brushes.Crimson }, new WindowRect(30, 30, 500, 350), IconGlyph: "□"));
    var second = windows.Create(new WindowCreateOptions(app, "Second real document",
        new Border { Background = Brushes.RoyalBlue }, new WindowRect(80, 80, 500, 350), IconGlyph: "□"));
    Pump(50);
    var group = vm.TaskbarGroups.Single();
    vm.ShowTaskbarPreview(group);
    Pump(50);
    var beforeFocus = shell.View.GetVisualDescendants().OfType<Button>().Single(button =>
        ReferenceEquals(button.Command, vm.ActivateTaskbarWindowCommand) && ReferenceEquals(button.CommandParameter, first));
    windows.Focus(first);
    Pump(50);
    var afterFocus = shell.View.GetVisualDescendants().OfType<Button>().Single(button =>
        ReferenceEquals(button.Command, vm.ActivateTaskbarWindowCommand) && ReferenceEquals(button.CommandParameter, first));
    Check(ReferenceEquals(beforeFocus, afterFocus), "Real shell: activating a window preserves the existing preview controls and pointer state.");
    vm.CloseTaskbarPreviewCommand.Execute(null);
    var other = windows.Create(new WindowCreateOptions(new AppId("real.preview.other"), "Another application",
        new Border { Background = Brushes.Gold }, new WindowRect(120, 120, 500, 350), IconGlyph: "□"));
    var otherGroup = vm.TaskbarGroups.Single(item => item.AppId == other.Info.OwnerAppId);
    for (var round = 0; round < 6; round++)
    {
        if (round == 4) windows.Close(second);
        var currentGroup = round == 2 ? otherGroup : group;
        host.MouseMove(new Point(1100, 100));
        Pump(320);
        var icon = shell.View.GetVisualDescendants().OfType<Button>().Single(button =>
            ReferenceEquals(button.Command, vm.ToggleTaskbarGroupCommand) && ReferenceEquals(button.CommandParameter, currentGroup));
        var point = icon.TranslatePoint(new Point(20, 20), host)!.Value;
        host.MouseMove(point);
        if (round == 0)
        {
            Pump(30);
            host.MouseDown(point, MouseButton.Left);
            host.MouseUp(point, MouseButton.Left);
            Pump(50);
        }
        else Pump(450);
        Check(ReferenceEquals(vm.OpenTaskbarGroup, currentGroup), $"Real shell round {round + 1}: preview opens again after the previous thumbnail click.");
        Check(RelaxKonOS.UI.NativeSurfaceLayer.GetFlyoutOpen(surfaces.Surfaces.WindowHost),
            "Taskbar previews cover native content during pointer interaction.");
        var target = round == 2 ? other : round >= 4 || round % 2 == 0 ? first : second;
        var card = shell.View.GetVisualDescendants().OfType<Button>().Single(button =>
            ReferenceEquals(button.Command, vm.ActivateTaskbarWindowCommand) && ReferenceEquals(button.CommandParameter, target));
        Check(card.Bounds.Width >= 210 && card.Bounds.Height >= 130,
            "The preview action fills the card below its header.");
        var cardPoint = card.TranslatePoint(new Point(80, 60), host)!.Value;
        host.MouseMove(cardPoint);
        Pump(500);
        Check(ReferenceEquals(vm.OpenTaskbarGroup, currentGroup), $"Real shell round {round + 1}: hovering the thumbnail keeps the preview usable.");
        var activeChanges = !target.IsActive;
        var previewCollapsedBeforeActivation = false;
        EventHandler<ManagedWindow?> observedActivation = (_, window) =>
        {
            if (ReferenceEquals(window, target)) previewCollapsedBeforeActivation = vm.OpenTaskbarGroup is null;
        };
        windows.ActiveWindowChanged += observedActivation;
        host.MouseDown(cardPoint, MouseButton.Left);
        host.MouseUp(cardPoint, MouseButton.Left);
        windows.ActiveWindowChanged -= observedActivation;
        Pump(50);
        Check(target.IsActive && vm.OpenTaskbarGroup is null, $"Real shell round {round + 1}: clicking the thumbnail activates the window.");
        Check(!RelaxKonOS.UI.NativeSurfaceLayer.GetFlyoutOpen(surfaces.Surfaces.WindowHost),
            "Activating the thumbnail releases native content.");
        if (activeChanges) Check(previewCollapsedBeforeActivation, "Real shell: the preview releases focus before application activation.");
    }
    windows.Close(first);
    windows.Close(second);
    windows.Close(other);
    shell.DisposeAsync().GetAwaiter().GetResult();
}

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
    Console.WriteLine($"PASS: {message}");
}

static Color ReadPixel(Bitmap bitmap, int x, int y)
{
    // Decode the encoded frame to normalize Skia's native BGRA/RGBA pixel format.
    using var stream = new MemoryStream();
    bitmap.Save(stream, PngBitmapEncoderOptions.Default);
    stream.Position = 0;
    using var decoded = SkiaSharp.SKBitmap.Decode(stream);
    var pixel = decoded.GetPixel(x, y);
    return Color.FromArgb(pixel.Alpha, pixel.Red, pixel.Green, pixel.Blue);
}

public sealed class PreviewTestApp : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        Styles.Add(new StyleInclude(new Uri("avares://Avalonia.Controls.DataGrid/"))
            { Source = new Uri("avares://Avalonia.Controls.DataGrid/Themes/Fluent.xaml") });
        Styles.Add(new StyleInclude(new Uri("avares://AvaloniaEdit/"))
            { Source = new Uri("avares://AvaloniaEdit/Themes/Fluent/AvaloniaEdit.xaml") });
        Styles.Add(new StyleInclude(new Uri("avares://RelaxKonOS.UI/"))
            { Source = new Uri("avares://RelaxKonOS.UI/Themes/RelaxKonOSTheme.axaml") });
        Styles.Add(new StyleInclude(new Uri("avares://RelaxKonOS.WindowManager/"))
            { Source = new Uri("avares://RelaxKonOS.WindowManager/Themes/RemoteWindowTheme.axaml") });
    }
}

internal sealed class PreviewContext : ObservableObject, ITaskbarPreviewContext
{
    private TaskbarGroupViewModel? _group;
    public TaskbarGroupViewModel? OpenTaskbarGroup
    {
        get => _group;
        private set => SetProperty(ref _group, value);
    }
    public bool IsStartOpen => false;
    public ICommand ActivateTaskbarWindowCommand { get; }
    public ICommand CloseTaskbarWindowCommand { get; }
    public ICommand CloseTaskbarPreviewCommand { get; }

    public PreviewContext(WindowManagerService manager)
    {
        ActivateTaskbarWindowCommand = new RelayCommand<ManagedWindow>(window =>
        {
            if (window is null) return;
            if (window.State == WindowState.Minimized) manager.Restore(window);
            else manager.Focus(window);
            OpenTaskbarGroup = null;
        });
        CloseTaskbarWindowCommand = new RelayCommand<ManagedWindow>(window =>
        {
            if (window is not null) manager.Close(window);
        });
        CloseTaskbarPreviewCommand = new RelayCommand(() => OpenTaskbarGroup = null);
    }

    public void ShowTaskbarPreview(TaskbarGroupViewModel group) => OpenTaskbarGroup = group;
}

public class UnusedPreviewServices : System.Reflection.DispatchProxy
{
    protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
    {
        if (method!.Name.StartsWith("add_", StringComparison.Ordinal) || method.Name.StartsWith("remove_", StringComparison.Ordinal)) return null;
        if (method.Name.StartsWith("get_", StringComparison.Ordinal))
            return method.ReturnType.IsValueType ? Activator.CreateInstance(method.ReturnType) : null;
        throw new InvalidOperationException($"Unexpected remote service invocation in a taskbar test: {method.Name}");
    }
}

internal sealed class PreviewSurfaceRegistry(WindowManagerService windows) : IShellSurfaceRegistry
{
    public ShellSurfaces? Surfaces { get; private set; }
    public void Register(ShellSurfaces surfaces) => Surfaces = surfaces;
    public void Clear() => Surfaces = null;
    public void UpdateWorkArea(WindowRect workArea) => windows.SetHostBounds(workArea);
}
