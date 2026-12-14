using System.Reflection;
using Avalonia.Interactivity;
using RelaxKonOS.Shell;
using RelaxKonOS.Example.Windows11DesktopShell.Services;
using RelaxKonOS.Example.Windows11DesktopShell.ViewModels;
using RelaxKonOS.Example.Windows11DesktopShell.Views;
using Avalonia;
using RelaxKonOS.AppSDK;
using Avalonia.Controls;
using Avalonia.Media;
using RelaxKonOS.WindowManager;
using ManagedState = RelaxKonOS.Core.Windows.WindowState;
using Avalonia.Threading;
using RelaxKonOS.Examples.VideoPlayer.Services;
using RelaxKonOS.Examples.VideoPlayer.ViewModels;
using RelaxKonOS.Examples.VideoPlayer.Views;

internal static class NativeVideoChecks
{
    public static void Run()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var result = new TaskCompletionSource();
        var thread = new Thread(() =>
        {
            try
            {
                AppBuilder.Configure<Application>().UsePlatformDetect().SetupWithoutStarting();
                Application.Current!.Styles.Add(new Avalonia.Themes.Fluent.FluentTheme());
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(35));
                Dispatcher.UIThread.Post(async () =>
                {
                    try
                    {
                        await VerifyAsync(false);
                        await VerifyAsync(true);
                        result.TrySetResult();
                    }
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

    private static async Task VerifyAsync(bool hosted)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.y4m");
        var view = new VideoPlayerView();
        var cover = new Border { Background = Brushes.Blue, IsVisible = false };
        var state = new ShellStateStore();
        state.PublishDesktop(new ShellDesktopState([], [], true, IsWorkspaceDesktop: true, Wallpaper: Brushes.Black));
        var language = DispatchProxy.Create<ILocalizationSnapshot, VideoShellProxy>();
        using var labels = new ShellLocalizer(language);
        using var desktop = new Windows11ShellViewModel(new ShellPresentationContext(state,
            DispatchProxy.Create<IShellActions, VideoShellProxy>(),
            DispatchProxy.Create<IShellOverlayService, VideoShellProxy>(),
            DispatchProxy.Create<IShellSurfaceRegistry, VideoShellProxy>(), language), labels);
        var shell = new Windows11ShellView { DataContext = desktop };
        var canvas = shell.WindowHostSurface;
        var manager = new WindowManager();
        if (hosted)
        {
            foreach (var theme in new[] { "RelaxKonOS.UI/Themes/RelaxKonOSTheme.axaml", "RelaxKonOS.WindowManager/Themes/RemoteWindowTheme.axaml" })
            {
                var uri = new Uri("avares://" + theme);
                Application.Current!.Styles.Add(new Avalonia.Markup.Xaml.Styling.StyleInclude(uri) { Source = uri });
            }
        }
        Control layers = hosted ? shell : new Grid { Children = { view, cover } };
        var window = new Window { Content = layers, Topmost = true, Width = 800, Height = 480,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Title = "Video frame check" };
        try
        {
            WriteFrames(path);
            using var localizer = new VideoPlayerLocalizer(new Language());
            var playback = new LibVlcPlaybackService();
            var connection = new PlaybackConnection();
            using var picker = new VideoPlayerHomeViewModel(localizer, connection,
                () => Task.FromResult(new ServerFilePickResult(AppCapabilityResult.Succeeded)),
                () => Task.CompletedTask, _ => throw new InvalidOperationException());
            var media = new LocalMedia(path);
            var model = new VideoPlayerViewModel(media, path, playback, localizer) { Picker = picker };
            view.DataContext = model;
            window.Show();
            window.Activate();
            if (hosted) manager.Attach(canvas);
            var content = new ContentControl
            {
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
            };
            var managed = hosted
                ? manager.Create(new WindowCreateOptions(new RelaxKonOS.Core.Applications.AppId("test.video"), "Video", content,
                    new RelaxKonOS.Core.Primitives.Rect(20, 20, 760, 440)))
                : new ManagedWindow(new RelaxKonOS.Core.Windows.WindowInfo(), new RemoteWindow()) { IsActive = true };
            if (hosted)
            {
                var discarded = new VideoPlayerView();
                var unused = new LibVlcPlaybackService();
                var previous = new VideoPlayerViewModel(media, path, unused, localizer);
                using (new VideoPlayerWindowLifetime(managed, unused, previous, discarded.VideoSurface, connection, default)) { }
                content.Content = discarded;
                await Task.Delay(100);
                if (media.Requests != 0) throw new Exception("Discarded surface requested playback");
            }
            using var lifetime = new VideoPlayerWindowLifetime(managed, playback, model, view.VideoSurface, connection, default);
            if (hosted)
            {
                if (media.Requests != 0) throw new Exception("Playback started before surface attachment");
                content.Content = view;
            }
            var surface = view.VideoSurface;
            uint? Sample(PixelPoint point) => SampleWindow(window, point);

            async Task CheckFrames(int width, int height, PixelPoint? probe = null)
            {
                window.Width = width;
                window.Height = height;
                await Task.Delay(350);
                var red = false;
                var green = false;
                var samples = 0;
                uint pixel = 0;
                for (var i = 0; i < 100 && !(red && green); i++)
                {
                    await Task.Delay(50);
                    if (!model.IsPlaying || !surface.IsEffectivelyVisible || surface.Bounds.Height < 48) continue;
                    var center = probe ?? surface.PointToScreen(new Point(surface.Bounds.Width / 2, surface.Bounds.Height / 2));
                    if (Sample(center) is not { } color) continue;
                    samples++;
                    pixel = color;
                    var r = pixel & 255;
                    var g = (pixel >> 8) & 255;
                    red |= r > 180 && g < 70;
                    green |= g > 180 && r < 70;
                }
                if (samples == 0) throw new Exception($"No visible sampling point in {surface.Bounds} at {window.ClientSize}");
                if (!red || !green)
                    throw new Exception($"Missing frames at {window.ClientSize}, {surface.Bounds}, {model.StatusText}, pixel {pixel:X}, samples {samples}, time {playback.Time}");
                Console.WriteLine($"PASS red and green frames at {window.ClientSize}, surface {surface.Bounds.Size}");
            }

            async Task CheckSpeedMenu()
            {
                var button = view.FindControl<Button>("PlaybackSpeed")!;
                var menu = (MenuFlyout)button.Flyout!;
                if (!button.Focus()) throw new Exception("Cannot focus speed control.");
                menu.ShowAt(button);
                await Task.Delay(200);
                var selected = menu.Items.OfType<MenuItem>().Single(item => item.IsChecked);
                if (!menu.IsOpen || !selected.IsFocused || selected.Bounds.Height <= 0 || !model.IsPlaying)
                    throw new Exception($"Native speed menu focus failed at {window.ClientSize}.");
                menu.Hide();
                await Task.Delay(100);
                Console.WriteLine($"PASS native speed menu selection at {window.ClientSize}, hosted={hosted}");
            }

            await CheckFrames(800, 480);
            if (hosted) await CheckSpeedMenu();
            if (hosted)
            {
                if (media.Requests != 1) throw new Exception("Expected one lease after attachment");
                var opener = view.FindControl<Button>("OpenAnotherVideo")!;
                if (!opener.Focus()) throw new Exception("Cannot focus the player opener");
                var center = surface.PointToScreen(new Point(surface.Bounds.Width / 2, surface.Bounds.Height / 2));
                ModalDialog<bool>? modal = null;
                var closed = manager.ShowDialogAsync<bool>(managed, "Owned dialog", dialog =>
                {
                    modal = dialog;
                    return new Border { Background = Brushes.Blue };
                });
                await Task.Delay(350);
                if (modal == null || manager.ActiveWindow != modal.Window || managed.IsActive ||
                    surface.IsEffectivelyVisible || Sample(center) != 0xff0000)
                    throw new Exception($"Modal coverage failed: {managed.IsActive}, {surface.IsEffectivelyVisible}, {Sample(center):X}");
                modal.Cancel();
                await closed;
                await CheckFrames(800, 480);
                if (manager.ActiveWindow != managed || !opener.IsFocused)
                    throw new Exception("Closing the modal did not restore keyboard focus to the player");
                Console.WriteLine("PASS managed dialog covers video and restores opener focus and playback");
                manager.Minimize(managed);
                await Task.Delay(200);
                if (surface.IsEffectivelyVisible) throw new Exception("Minimized player still visible");
                manager.Restore(managed);
                await CheckFrames(800, 480);
                Console.WriteLine("PASS window manager minimize and restore");
                foreach (var buttonName in new[] { "StartButton", "QuickSettingsButton" })
                {
                    var button = shell.FindControl<Button>(buttonName)!;
                    Control flyout = buttonName == "StartButton"
                        ? shell.FindControl<Grid>("StartLayer")!.Children.OfType<Border>().Single()
                        : shell.FindControl<Border>("QuickPanel")!;
                    var probe = surface.PointToScreen(new Point(surface.Bounds.Width * 0.64, surface.Bounds.Height / 2));
                    await CheckFrames(800, 480, probe);
                    if (!button.IsEffectivelyVisible || !button.Focus()) throw new Exception(buttonName);
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Task.Delay(350);
                    if (!flyout.IsEffectivelyVisible || surface.IsEffectivelyVisible || !managed.IsActive ||
                        !new Rect(flyout.Bounds.Size).Contains(flyout.PointToClient(probe)))
                        throw new Exception($"Panel did not cover video: {buttonName} {flyout.Bounds}");
                    for (var i = 0; i < 12; i++)
                    {
                        var sample = Sample(probe) ?? throw new Exception("Panel point not visible");
                        var r = sample & 255;
                        var g = (sample >> 8) & 255;
                        if ((r > 180 && g < 70) || (g > 180 && r < 70))
                            throw new Exception($"Video visible above {buttonName}");
                        await Task.Delay(70);
                    }
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await CheckFrames(800, 480, probe);
                    Console.WriteLine($"PASS Windows 11 {buttonName} covers and releases native frames");
                }
                cover.Width = 800;
                cover.Height = 480;
                cover.ZIndex = int.MaxValue;
                canvas.Children.Add(cover);
                RelaxKonOS.UI.NativeSurfaceLayer.SetFlyoutOpen(canvas, true);
                cover.IsVisible = true;
                await Task.Delay(300);
                if (surface.IsEffectivelyVisible || Sample(center) != 0xff0000 || !managed.IsActive)
                    throw new Exception("An active player obscured the launcher");
                RelaxKonOS.UI.NativeSurfaceLayer.SetHostOverlayOpen(window, true);
                RelaxKonOS.UI.NativeSurfaceLayer.SetFlyoutOpen(canvas, false);
                await Task.Delay(300);
                if (surface.IsEffectivelyVisible || Sample(center) != 0xff0000)
                    throw new Exception("Dismissing the launcher exposed video above overview");
                cover.IsVisible = false;
                RelaxKonOS.UI.NativeSurfaceLayer.SetHostOverlayOpen(window, false);
                await CheckFrames(800, 480);
                if (media.Requests != 1) throw new Exception("Overlay dismissal restarted playback");
                Console.WriteLine("PASS overlapping desktop layers hide video without restarting playback");
                return;
            }
            await CheckFrames(320, 240);
            await CheckSpeedMenu();
            await CheckFrames(540, 240);
            var point = surface.PointToScreen(new Point(surface.Bounds.Width / 2, surface.Bounds.Height / 2));
            foreach (var minimize in new[] { false, true })
            {
                if (minimize) managed.State = ManagedState.Minimized;
                else managed.IsActive = false;
                cover.IsVisible = true;
                await Task.Delay(250);
                for (var i = 0; i < 5; i++)
                {
                    if (surface.IsEffectivelyVisible || Sample(point) != 0xff0000)
                        throw new Exception($"Foreground obscured while minimized={minimize}");
                    await Task.Delay(80);
                }
                Console.WriteLine($"PASS foreground covers native playback while minimized={minimize}");
                if (minimize)
                {
                    managed.IsActive = false;
                    managed.State = ManagedState.Normal;
                    await Task.Delay(250);
                    if (surface.IsEffectivelyVisible || Sample(point) != 0xff0000)
                        throw new Exception("Restoring a background player exposed its native surface");
                    Console.WriteLine("PASS inactive restore leaves foreground visible");
                }
                cover.IsVisible = false;
                managed.IsActive = true;
                await CheckFrames(540, 240);
            }
        }
        finally
        {
            window.Close();
            File.Delete(path);
        }
    }

    internal static uint? SampleWindow(Window window, PixelPoint point) => NativeWindowPixel.SampleWindow(window, point);

    // Planar 4:2:0 at ten frames per second, alternating solid colors every half second.
    internal static void WriteFrames(string path)
    {
        using var file = File.Create(path);
        file.Write("YUV4MPEG2 W160 H90 F10:1 Ip A1:1 C420jpeg\n"u8);
        const int area = 160 * 90;
        var frame = new byte[area * 3 / 2];
        for (var i = 0; i < 240; i++)
        {
            var red = i % 10 < 5;
            Array.Fill(frame, (byte)(red ? 81 : 145), 0, area);
            Array.Fill(frame, (byte)(red ? 90 : 54), area, area / 4);
            Array.Fill(frame, (byte)(red ? 240 : 34), area + area / 4, area / 4);
            file.Write("FRAME\n"u8);
            file.Write(frame);
        }
    }
}

public class VideoShellProxy : DispatchProxy
{
    protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
    {
        "get_Language" => "en-US",
        "Get" => args![1],
        "add_LanguageChanged" or "remove_LanguageChanged" => null,
        _ => throw new NotSupportedException(method?.Name)
    };
}
