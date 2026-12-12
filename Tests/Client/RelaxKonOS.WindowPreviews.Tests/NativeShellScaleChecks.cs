using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.Services.SystemUi;
using RelaxKonOS.Client.Services.Theming;
using RelaxKonOS.Client.ViewModels.Shell;
using RelaxKonOS.Client.Views;
using RelaxKonOS.Client.Views.Shell;
using RelaxKonOS.Runtime;
using RelaxKonOS.Example.Windows11DesktopShell;
using RelaxKonOS.Example.Windows11DesktopShell.ViewModels;
using RelaxKonOS.Shell;
using RelaxKonOS.UI.Themes.SystemStyle;
using RelaxKonOS.WindowManager;

internal static class NativeShellScaleChecks
{
    public static void Run()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var result = new TaskCompletionSource();
        var thread = new Thread(() =>
        {
            try
            {
                AppBuilder.Configure<PreviewTestApp>().UsePlatformDetect().SetupWithoutStarting();
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                Dispatcher.UIThread.Post(async () =>
                {
                    try { await VerifyAsync(); result.TrySetResult(); }
                    catch (Exception error) { result.TrySetException(error); }
                    finally { stop.Cancel(); }
                });
                Dispatcher.UIThread.MainLoop(stop.Token);
                if (!result.Task.IsCompleted) result.TrySetException(new TimeoutException());
            }
            catch (Exception error) { result.TrySetException(error); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        result.Task.GetAwaiter().GetResult();
    }

    private static void CheckVisible(Button button, ScrollViewer scroller)
    {
        var corner = button.TranslatePoint(default, scroller)!.Value;
        if (!button.IsEffectivelyVisible || button.Bounds.Height <= 0 || corner.Y < -1 || corner.X < -1 ||
            corner.Y + button.Bounds.Height > scroller.Bounds.Height + 1 ||
            corner.X + button.Bounds.Width > scroller.Bounds.Width + 1)
            throw new InvalidOperationException($"Clipped tile {button.Bounds} at {corner} in {scroller.Bounds}.");
    }

    private static async Task VerifyAsync()
    {
        using var appearance = new AppearanceService(Application.Current!, new SystemStyleRegistry());
        var settings = new ShellSettings(appearance);
        var ssh = new SshDesktopSession(null!, settings);
        var language = new LocalizationService(settings, ssh);
        var preferences = new DesktopDevicePreferences(Path.Combine(Path.GetTempPath(),
            Guid.NewGuid().ToString("N"), "desktop-device.json"));
        using var accessibility = new DesktopAccessibilityService(Application.Current!, preferences, appearance);
        var windows = new RelaxKonOS.WindowManager.WindowManager();
        using var overview = new WindowOverviewController(windows);
        using var coordinator = new SystemUiCoordinator(windows, overview);
        using var services = new ServiceCollection().AddSingleton(language).AddSingleton(preferences)
            .AddSingleton<RelaxKonOS.AppSDK.IAppActivationDiagnostics, UriSchemeRoutingDiagnostics>()
            .AddSingleton(DispatchProxy.Create<IAuthSession, DisconnectSessionProxy>())
            .AddSingleton<DesktopNotificationService>().AddSingleton(coordinator).BuildServiceProvider();
        typeof(RelaxKonOS.Client.App).GetProperty("Services")!.SetValue(null, services);
        var apps = new ApplicationManager(windows, services);
        var vm = new DesktopShellViewModel(windows, apps, settings,
            language, DispatchProxy.Create<IAuthSession, UnusedPreviewServices>(), ssh, () => { },
            null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null);
        vm.StartSearchResults.Add(new AppEntryViewModel(new(new("test.native"), "Native", "N"), apps));
        var groups = Enumerable.Range(0, 18).Select(index => new ShellTaskbarEntry(
            new($"test.app{index}"), $"Application {index}", "A", null, true, 0, false, false)).ToArray();
        foreach (var group in groups)
        {
            var entry = new TaskbarGroupViewModel(group.Id, group.DisplayName, []);
            entry.SetApplication(new AppEntryViewModel(new(group.Id, group.DisplayName, "A"), apps), true);
            vm.TaskbarGroups.Add(entry);
        }
        var actions = DispatchProxy.Create<IShellActions, DesktopClipboardProxy>();
        var overlays = DispatchProxy.Create<IShellOverlayService, DesktopClipboardProxy>();
        var state = new ShellStateStore();
        state.Publish(vm);
        state.PublishDesktop(new ShellDesktopState([new(new("test.native"), "Native", "N", null)], [], true, CanConfigureDesktopDisplay: true, TaskbarEntries: groups));
        var snapshot = DispatchProxy.Create<ILocalizationSnapshot, DesktopClipboardProxy>();
        ((DesktopClipboardProxy)(object)snapshot).Handler = (method, args) =>
            method.Name == "get_Language" ? "en-US" : method.Name == "Get" ? args![1] : null;
        var host = new MainWindow { WindowState = WindowState.Normal, Width = 1000, Height = 720,
            ShowInTaskbar = false, ShowActivated = false };
        var surface = host.FindControl<ContentControl>("ShellHost")!;
        var title = host.FindControl<Border>("WindowTitleBar")!;
        host.FindControl<Border>("DesktopLoadingOverlay")!.IsVisible = false;
        host.Show();
        try
        {
            await Task.Delay(200);
            Console.WriteLine($"Screens: {host.Screens.All.Count}, render scale: {host.RenderScaling}");
            host.Width = 800;
            host.Height = 520;
            await Task.Delay(200);
            var normal = host.ClientSize;
            foreach (var shell in new IDesktopShell[] { new WindowsLikeDesktopShell(),
                         new MacosLikeDesktopShell(), new UbuntuLikeDesktopShell(), new Windows11ShellFactory().Create() })
            {
                await using var lifetime = shell;
                var registry = new PreviewSurfaceRegistry(windows);
                await shell.InitializeAsync(new ShellPresentationContext(state, actions, overlays, registry, snapshot), default);
                surface.Content = shell.View;
                windows.Attach(registry.Surfaces!.WindowHost);
                windows.AttachFullScreenHost(registry.Surfaces.FullScreenWindowHost);
                await shell.ActivateAsync(default);
                if (shell.View.DataContext is Windows11ShellViewModel external)
                {
                    external.ToggleStartCommand.Execute(null);
                    external.SearchQuery = "Native";
                }
                else vm.IsStartOpen = true;
                foreach (var scale in DesktopDevicePreferences.ScaleChoices)
                {
                    preferences.Update(p => p with { InterfaceScale = scale });
                    await Task.Delay(120);
                    host.UpdateLayout();
                    var search = shell.View.GetVisualDescendants().OfType<TextBox>().Single(b => b.IsEffectivelyVisible);
                    var start = search.TranslatePoint(default, host)!.Value;
                    var end = search.TranslatePoint(new Point(search.Bounds.Width, search.Bounds.Height), host)!.Value;
                    var scroller = shell.View.GetVisualDescendants().OfType<ItemsControl>()
                        .FirstOrDefault(c => c.IsEffectivelyVisible && (c.Name == "AppTiles" || ReferenceEquals(c.ItemsSource, vm.StartSearchResults)))
                        ?.FindAncestorOfType<ScrollViewer>() ?? throw new InvalidOperationException("Missing launcher result list.");
                    var rowHeight = shell switch
                    {
                        WindowsLikeDesktopShell => 52,
                        Windows11Shell => 96,
                        _ => 128
                    };
                    if (scroller.Bounds.Height < rowHeight)
                        throw new InvalidOperationException($"{shell.Descriptor.Id} at {scale}% clips the first row: {scroller.Bounds}.");
                    var tile = scroller.GetVisualDescendants().OfType<Button>().First(b =>
                        b.Classes.Contains("launcher-app") || b.Classes.Contains("start-tile"));
                    CheckVisible(tile, scroller);
                    Console.WriteLine($"Result area {scroller.Bounds}");
                    var expected = host.ClientSize.Width * 100 / scale;
                    Console.WriteLine($"{shell.Descriptor.Id} {scale}% width={shell.View.Bounds.Width}, search={start}..{end}");
                    if (Math.Abs(shell.View.Bounds.Width - expected) > 2 || end.X - start.X < 100 ||
                        start.X < -1 || start.Y < title.Bounds.Height - 1 || end.X > host.ClientSize.Width + 1 ||
                        end.Y > host.ClientSize.Height + 1)
                        throw new InvalidOperationException("Launcher outside the native client area.");
                }
                if (shell.View.DataContext is Windows11ShellViewModel example)
                {
                    example.SearchQuery = "";
                    await Task.Delay(100);
                    var actionsScroll = shell.View.FindControl<ScrollViewer>("QuickActionsScroll")!;
                    var last = shell.View.FindControl<Button>("StartTaskView")!;
                    last.BringIntoView();
                    await Task.Delay(100);
                    CheckVisible(last, actionsScroll);
                    Console.WriteLine("PASS: last Windows 11 quick action scrolls fully into view.");
                    example.ToggleQuickSettingsCommand.Execute(null);
                    await Task.Delay(120);
                    var quick = shell.View.FindControl<ScrollViewer>("QuickScroll")!;
                    foreach (var name in new[] { "QuickDisplaySettings", "QuickPersonalization", "QuickOpenSettings" })
                        CheckVisible(shell.View.FindControl<Button>(name)!, quick);
                    var top = quick.TranslatePoint(default, host)!.Value;
                    var bottom = quick.TranslatePoint(new Point(quick.Bounds.Width, quick.Bounds.Height), host)!.Value;
                    if (top.Y < title.Bounds.Height || top.X < 0 || bottom.X > host.ClientSize.Width || bottom.Y > host.ClientSize.Height)
                        throw new InvalidOperationException("Quick settings exceed the desktop area.");
                    example.CloseFlyoutsCommand.Execute(null);
                    Console.WriteLine("PASS: all three quick settings fit at 200% scale.");
                }
                vm.IsStartOpen = false;
                await Task.Delay(120);
                var buttons = shell.View.GetVisualDescendants().OfType<Button>()
                    .Where(b => b.CommandParameter is TaskbarGroupViewModel or ShellTaskbarEntry).ToArray();
                if (buttons.Length != groups.Length) throw new InvalidOperationException($"Found {buttons.Length} groups.");
                var strip = buttons[0].FindAncestorOfType<ScrollViewer>()!;
                Console.WriteLine($"Taskbar: {shell.Descriptor.Id} {strip.Bounds}, content {strip.Extent}");
                foreach (var button in new[] { buttons[^1], buttons[0] })
                {
                    button.BringIntoView();
                    await Task.Delay(100);
                    CheckVisible(button, strip);
                }
                var launcher = shell.View.GetVisualDescendants().OfType<Button>().Last(b =>
                    b.Name == "StartButton" || ReferenceEquals(b.Command, vm.ToggleStartCommand));
                var location = launcher.TranslatePoint(default, host)!.Value;
                var edge = launcher.TranslatePoint(new Point(launcher.Bounds.Width, launcher.Bounds.Height), host)!.Value;
                if (!launcher.IsEffectivelyVisible || location.X < -1 || location.Y < -1 ||
                    edge.X > host.ClientSize.Width + 1 || edge.Y > host.ClientSize.Height + 1)
                    throw new InvalidOperationException($"Launcher out of bounds: {location}..{edge}");
                Console.WriteLine($"PASS: {shell.Descriptor.Id} reaches both ends of the taskbar and retains the launcher.");
                host.WindowState = WindowState.FullScreen;
                await Task.Delay(300);
                if (title.IsVisible || host.WindowState != WindowState.FullScreen)
                    throw new InvalidOperationException("Native full screen did not hide the caption.");
                host.WindowState = WindowState.Normal;
                await Task.Delay(300);
                if (!title.IsVisible || Math.Abs(host.ClientSize.Width - normal.Width) > 2 ||
                    Math.Abs(host.ClientSize.Height - normal.Height) > 2)
                    throw new InvalidOperationException($"Expected {normal}, restored {host.ClientSize}.");
                Console.WriteLine($"PASS: {shell.Descriptor.Id} full-screen restore.");
                await shell.DeactivateAsync(default);
                windows.Detach();
                surface.Content = null;
            }
        }
        finally { host.Close(); }
    }
}
