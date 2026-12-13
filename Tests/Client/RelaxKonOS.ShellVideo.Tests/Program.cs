using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Example.Windows11DesktopShell.ViewModels;
using RelaxKonOS.Examples.VideoPlayer.Services;
using RelaxKonOS.Examples.VideoPlayer.ViewModels;
using RelaxKonOS.Examples.VideoPlayer.Views;
using RelaxKonOS.Protocol.Desktop;
using RelaxKonOS.WindowManager;

var theme = args is ["--dark"] ? ThemeKind.Dark : ThemeKind.Light;
var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.y4m");
try
{
    NativeVideoChecks.WriteFrames(path);
    NativeShellScaleChecks.RunNative(() => NativeShellScaleChecks.VerifyAsync(false, theme,
        async (host, windows, coordinator, vm, shell) =>
        {
            var launcher = shell.View.GetVisualDescendants().OfType<Button>().Last(b =>
                b.Name == "StartButton" || ReferenceEquals(b.Command, vm.ToggleStartCommand));
            using var localizer = new VideoPlayerLocalizer(new Language());
            var connection = new PlaybackConnection();
            var media = new LocalMedia(path);
            var playback = new LibVlcPlaybackService();
            using var picker = new VideoPlayerHomeViewModel(localizer, connection,
                () => Task.FromResult(new ServerFilePickResult(AppCapabilityResult.Succeeded)),
                () => Task.CompletedTask, _ => throw new InvalidOperationException());
            var model = new VideoPlayerViewModel(media, path, playback, localizer) { Picker = picker };
            var view = new VideoPlayerView { DataContext = model };
            var surface = view.VideoSurface;
            var owner = windows.Create(new WindowCreateOptions(new AppId("test.native"), "Video", view,
                new RelaxKonOS.Core.Primitives.Rect(8, 8, 650, 432)));
            using var lifetime = new VideoPlayerWindowLifetime(owner, playback, model, surface, connection, default);
            try
            {
                await Task.Delay(700);
                var probe = surface.PointToScreen(new Point(surface.Bounds.Width / 2, surface.Bounds.Height * 0.2));
                async Task CheckAsync(string stage, bool covered)
                {
                    await Task.Delay(220);
                    var red = false;
                    var green = false;
                    for (var i = 0; i < (covered ? 12 : 60); i++)
                    {
                        var color = NativeVideoChecks.SampleWindow(host, probe)
                            ?? throw new Exception($"{shell.Descriptor.Id}: test window obscured at {stage}");
                        var r = color & 255;
                        var g = (color >> 8) & 255;
                        red |= r > 180 && g < 70;
                        green |= g > 180 && r < 70;
                        if (red && green) break;
                        await Task.Delay(70);
                    }
                    if ((covered ? red || green : !red || !green) || surface.IsEffectivelyVisible == covered ||
                        !model.IsPlaying || media.Requests != 1)
                        throw new Exception($"{shell.Descriptor.Id}: {stage}, visible={surface.IsEffectivelyVisible}, red={red}, green={green}, {model.StatusText}");
                    Console.WriteLine($"PASS {theme} {shell.Descriptor.Id} {stage}");
                }

                await CheckAsync("playback", false);
                await NativeShellScaleChecks.CheckConnectionPanelAsync(host, probe, CheckAsync);
                if (shell is RelaxKonOS.Client.Views.Shell.WindowsLikeDesktopShell)
                {
                    probe = surface.PointToScreen(new Point(192, surface.Bounds.Height - 12));
                    await NativeShellScaleChecks.CheckNativePreviewAsync(host, shell, vm, owner, probe, CheckAsync);
                }
                await NativeShellScaleChecks.ClickAsync(host, launcher);
                var external = shell.View.DataContext as Windows11ShellViewModel;
                if (!(external?.IsStartOpen ?? vm.IsStartOpen)) throw new Exception($"{shell.Descriptor.Id}: launcher did not open");
                await CheckAsync("launcher", true);
                if (external != null) external.CloseFlyoutsCommand.Execute(null);
                else vm.CloseStartCommand.Execute(null);
                await CheckAsync("launcher dismissed", false);
                if (external != null)
                {
                    probe = surface.PointToScreen(new Point(surface.Bounds.Width * 0.73, surface.Bounds.Height * 0.8));
                    await CheckAsync("before quick settings", false);
                    var quick = shell.View.FindControl<Button>("QuickSettingsButton")!;
                    await NativeShellScaleChecks.ClickAsync(host, quick);
                    var panel = shell.View.FindControl<Border>("QuickPanel")!;
                    if (!external.IsQuickSettingsOpen || !new Rect(panel.Bounds.Size).Contains(panel.PointToClient(probe)))
                        throw new Exception($"Quick settings missed the video probe at {panel.PointToClient(probe)} in {panel.Bounds.Size}");
                    await CheckAsync("quick settings", true);
                    external.CloseFlyoutsCommand.Execute(null);
                    await CheckAsync("quick settings dismissed", false);
                }
                if (!coordinator.ShowOverview()) throw new Exception("Overview unavailable");
                await CheckAsync("overview", true);
                coordinator.HideOverview();
                await CheckAsync("overview dismissed", false);
                await NativeShellScaleChecks.CheckFullScreenSwitchAsync(windows, coordinator, owner, surface, point => probe = point, CheckAsync);
            }
            finally { windows.ForceClose(owner); }
        }));
}
finally { File.Delete(path); }
