using System.Runtime.InteropServices;
using Avalonia;
using RelaxKonOS.AppSDK;
using Avalonia.Controls;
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

    private static async Task VerifyAsync()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.y4m");
        var view = new VideoPlayerView();
        var window = new Window { Content = view, Topmost = true, Width = 800, Height = 480,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Title = "Video frame check" };
        try
        {
            WriteFrames(path);
            using var localizer = new VideoPlayerLocalizer(new Language());
            await using var playback = new LibVlcPlaybackService();
            playback.Attach(view.VideoSurface);
            var connection = new PlaybackConnection();
            using var picker = new VideoPlayerHomeViewModel(localizer, connection,
                () => Task.FromResult(new ServerFilePickResult(AppCapabilityResult.Succeeded)),
                () => Task.CompletedTask, _ => throw new InvalidOperationException());
            using var model = new VideoPlayerViewModel(new LocalMedia(path), path, playback, localizer) { Picker = picker };
            view.DataContext = model;
            window.Show();
            window.Activate();
            await model.OpenAsync(connection, default);
            var surface = view.VideoSurface;
            foreach (var (width, height) in new[] { (800, 480), (320, 240), (540, 240) })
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
                    var center = surface.PointToScreen(new Point(surface.Bounds.Width / 2, surface.Bounds.Height / 2));
                    var owner = window.TryGetPlatformHandle()!.Handle;
                    if (GetAncestor(WindowFromPoint(center), 2) != owner) continue;
                    samples++;
                    var dc = GetDC(0);
                    try { pixel = GetPixel(dc, center.X, center.Y); }
                    finally { ReleaseDC(0, dc); }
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
        }
        finally
        {
            window.Close();
            File.Delete(path);
        }
    }

    // Planar 4:2:0 at ten frames per second, alternating solid colors every half second.
    private static void WriteFrames(string path)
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

    [DllImport("user32.dll")] private static extern nint WindowFromPoint(PixelPoint point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(nint dc, int x, int y);
}
