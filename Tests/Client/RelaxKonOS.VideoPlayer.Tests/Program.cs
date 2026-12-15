using Avalonia.Input;
using Avalonia.VisualTree;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Avalonia.Controls;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Examples.VideoPlayer.Services;
using RelaxKonOS.Examples.VideoPlayer.ViewModels;
using RelaxKonOS.Examples.VideoPlayer.Views;

if (args is ["--native-video"])
{
    NativeVideoChecks.Run();
    return;
}

AppBuilder.Configure<Application>().UseHeadless(new AvaloniaHeadlessPlatformOptions()).SetupWithoutStarting();
Application.Current!.Styles.Add(new Avalonia.Themes.Fluent.FluentTheme());
var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.wav");
try
{
    SilentPlaybackSample.Write(path);

    var language = new Language();
    using var localizer = new VideoPlayerLocalizer(language);
    var homeConnection = new PlaybackConnection();
    var picks = 0;
    TaskCompletionSource<ServerFilePickResult>? pendingOpen = null;
    TaskCompletionSource<bool>? pendingPermissions = null;
    var settings = 0;
    string? selected = null;
    var result = new ServerFilePickResult(AppCapabilityResult.Succeeded);
    using (var home = new VideoPlayerHomeViewModel(localizer, homeConnection,
        () => { picks++; return pendingOpen?.Task ?? Task.FromResult(result); },
        () => { if (++settings == 1) throw new InvalidOperationException(); return pendingPermissions?.Task ?? Task.CompletedTask; }, file => selected = file))
    {
        var homeView = new VideoPlayerHomeView { DataContext = home };
        var host = new Window { Content = homeView, Width = 320, Height = 240 };
        host.Show();
        Dispatcher.UIThread.RunJobs();
        var button = homeView.FindControl<Button>("OpenVideo")!;
        button.Focus();
        host.KeyPress(Key.O, RawInputModifiers.Control, PhysicalKey.O, "o");
        host.KeyRelease(Key.O, RawInputModifiers.Control, PhysicalKey.O, "o");
        Dispatcher.UIThread.RunJobs();
        if (picks != 1 || selected != null || home.HintText != "") throw new Exception("Ctrl+O cancellation failed");
        host.KeyPress(Key.O, RawInputModifiers.Meta, PhysicalKey.O, "o");
        host.KeyRelease(Key.O, RawInputModifiers.Meta, PhysicalKey.O, "o");
        Dispatcher.UIThread.RunJobs();
        if (picks != 2 || selected != null || !Equals(ToolTip.GetTip(button), home.OpenHint) ||
            Avalonia.Automation.AutomationProperties.GetAcceleratorKey(button) != home.OpenShortcut)
            throw new Exception("Home picker shortcut or hint missing");
        result = new(AppCapabilityResult.PermissionDenied);
        await home.OpenCommand.ExecuteAsync(null);
        language.Change("zh-CN");
        Dispatcher.UIThread.RunJobs();
        if (!home.NeedsPermission || !Equals(button.Content, "打开视频") || home.HintText != "请允许读取服务器文件。")
            throw new Exception("Permission recovery or localization failed");
        await home.SettingsCommand.ExecuteAsync(null);
        if (!home.NeedsPermission || !home.ShowPickerFeedback || home.HintText != "无法打开应用权限，请重试。")
            throw new Exception("Settings failure was attributed to playback");
        language.Change("ja-JP");
        Dispatcher.UIThread.RunJobs();
        if (!home.HintText.Contains("アプリの権限")) throw new Exception("Settings error did not follow the language");
        language.Change("zh-CN");
        Dispatcher.UIThread.RunJobs();
        await home.SettingsCommand.ExecuteAsync(null);
        if (home.HintText != "请允许读取服务器文件。") throw new Exception("Settings retry kept the old error");
        Console.WriteLine("PASS permission settings failure and retry");
        var permissions = homeView.FindControl<Button>("OpenPermissions")!;
        pendingPermissions = new();
        var openingSettings = home.SettingsCommand.ExecuteAsync(null);
        host.KeyPress(Key.O, RawInputModifiers.Control, PhysicalKey.O, "o");
        host.KeyRelease(Key.O, RawInputModifiers.Control, PhysicalKey.O, "o");
        Dispatcher.UIThread.RunJobs();
        if (picks != 3 || button.IsEffectivelyEnabled || permissions.IsEffectivelyEnabled)
            throw new Exception("Picker shortcut available during permission request");
        pendingPermissions.SetCanceled();
        Dispatcher.UIThread.RunJobs();
        await openingSettings;
        if (!button.IsEffectivelyEnabled || !permissions.IsEffectivelyEnabled)
            throw new Exception("Canceled permission request left actions disabled");
        button.Focus();
        pendingOpen = new();
        var openingFile = home.OpenCommand.ExecuteAsync(null);
        await home.SettingsCommand.ExecuteAsync(null);
        if (settings != 3 || permissions.IsEffectivelyEnabled)
            throw new Exception("Permission settings opened over the picker");
        pendingOpen.SetResult(new(AppCapabilityResult.Succeeded));
        Dispatcher.UIThread.RunJobs();
        await openingFile;
        pendingOpen = null;
        Dispatcher.UIThread.RunJobs();
        if (!button.IsFocused || !button.IsEffectivelyEnabled || !permissions.IsEffectivelyEnabled || !home.NeedsPermission)
            throw new Exception("Picker cancellation lost permission recovery");
        Console.WriteLine("PASS mutually exclusive picker and permissions with cancellation");
        result = new(AppCapabilityResult.Unavailable);
        await home.OpenCommand.ExecuteAsync(null);
        if (settings != 3 || home.NeedsPermission || !home.HintText.Contains("重试")) throw new Exception("Picker failure did not offer retry");
        result = new(AppCapabilityResult.Succeeded, "/media/sample.mp4");
        await home.OpenCommand.ExecuteAsync(null);
        if (selected != result.Path || home.HintText.Length != 0) throw new Exception("Picked file did not reach playback");
        homeConnection.Expire();
        Dispatcher.UIThread.RunJobs();
        if (button.IsEffectivelyVisible || !homeView.FindControl<TextBlock>("HomeFeedback")!.IsEffectivelyVisible)
            throw new Exception("Expired picker still offers an unusable open button.");
        if (home.OpenCommand.CanExecute(null) || !home.HintText.Contains("连接已更改")) throw new Exception("Expired picker still active");
        host.Close();
        language.Change("en-US");
        Dispatcher.UIThread.RunJobs();
        Console.WriteLine("PASS video home shortcut, cancel, grant recovery, retry and connection replacement");
    }
    var pendingPicker = new TaskCompletionSource<ServerFilePickResult>();
    var switched = new PlaybackConnection();
    selected = null;
    using (var home = new VideoPlayerHomeViewModel(localizer, switched, () => pendingPicker.Task,
        () => Task.CompletedTask, file => selected = file))
    {
        var choosing = home.OpenCommand.ExecuteAsync(null);
        if (home.OpenCommand.CanExecute(null)) throw new Exception("Second picker allowed while choosing");
        switched.Expire();
        pendingPicker.SetResult(new(AppCapabilityResult.Succeeded, "/old/file.mp4"));
        await choosing;
        if (selected != null || home.OpenCommand.CanExecute(null)) throw new Exception("Old picker launched playback");
        Console.WriteLine("PASS late picker result ignored");
    }
    var playbackConnection = new PlaybackConnection();
    var playbackPicks = 0;
    TaskCompletionSource<ServerFilePickResult>? playbackChoice = null;
    var permissionWindow = new TaskCompletionSource<bool>();
    var nextFile = new ServerFilePickResult(AppCapabilityResult.Succeeded);
    using (var picker = new VideoPlayerHomeViewModel(localizer, new PlaybackConnection(),
        () => { playbackPicks++; return playbackChoice?.Task ?? Task.FromResult(nextFile); }, () => permissionWindow.Task, file => selected = file))
    await using (var player = new LibVlcPlaybackService())
    {
        var denied = new LocalMedia(path, Task.FromResult(new ExternalMediaLeaseResult(AppCapabilityResult.PermissionDenied, null)));
        using var model = new VideoPlayerViewModel(denied, "/videos/old.mp4", player, localizer) { Picker = picker };
        var view = new VideoPlayerView { DataContext = model };
        var window = new Window { Width = 320, Height = 240, Content = view };
        window.Show();
        await model.OpenAsync(playbackConnection, default);
        Dispatcher.UIThread.RunJobs();
        if (!picker.NeedsPermission || !picker.ShowPickerFeedback) throw new Exception("Playback permission did not expose settings");
        var open = view.FindControl<Button>("OpenAnotherVideo")!;
        if (!open.IsEffectivelyVisible || !open.IsEffectivelyEnabled || open.Bounds.Width < 40 || open.Bounds.Right > 320)
            throw new Exception("Missing narrow playback picker");
        var retryButton = view.FindControl<Button>("RetryVideo")!;
        async Task CheckBlockedRetry()
        {
            Dispatcher.UIThread.RunJobs();
            if (!picker.IsBusy || !retryButton.IsEffectivelyVisible || retryButton.IsEffectivelyEnabled ||
                model.RetryCommand.CanExecute(null)) throw new Exception("Pending picker or settings left retry available");
            window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, "");
            window.KeyRelease(Key.F5, RawInputModifiers.None, PhysicalKey.F5, "");
            await model.RetryCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            if (denied.Requests != 1 || !picker.NeedsPermission || model.FileName != "old.mp4")
                throw new Exception("Pending interaction retried the old video or cleared permission feedback");
        }
        var permissionButton = view.FindControl<Button>("VideoPermissions")!;
        permissionButton.Focus();
        var settingsTask = picker.SettingsCommand.ExecuteAsync(null);
        await CheckBlockedRetry();
        permissionWindow.SetCanceled();
        Dispatcher.UIThread.RunJobs();
        await settingsTask;
        Dispatcher.UIThread.RunJobs();
        if (!retryButton.IsEffectivelyEnabled || !permissionButton.IsFocused)
            throw new Exception($"Closing app permissions lost retry or focus: {window.FocusManager?.GetFocusedElement()}");
        playbackChoice = new();
        open.Focus();
        window.KeyPress(Key.O, RawInputModifiers.Control, PhysicalKey.O, "o");
        window.KeyRelease(Key.O, RawInputModifiers.Control, PhysicalKey.O, "o");
        Dispatcher.UIThread.RunJobs();
        await CheckBlockedRetry();
        playbackChoice.SetResult(new(AppCapabilityResult.Succeeded));
        Dispatcher.UIThread.RunJobs();
        await picker.OpenCommand.ExecutionTask!;
        playbackChoice = null;
        Dispatcher.UIThread.RunJobs();
        if (!retryButton.IsEffectivelyEnabled || !open.IsFocused)
            throw new Exception($"Cancelling file selection lost retry or focus: {window.FocusManager?.GetFocusedElement()}");
        Console.WriteLine("PASS picker and permission requests block button and F5 retries without clearing feedback");
        if (selected != null || model.FileName != "old.mp4" || !picker.NeedsPermission)
            throw new Exception("Cancelling the playback picker changed the selection");
        window.KeyPress(Key.O, RawInputModifiers.Meta, PhysicalKey.O, "o");
        window.KeyRelease(Key.O, RawInputModifiers.Meta, PhysicalKey.O, "o");
        Dispatcher.UIThread.RunJobs();
        if (playbackPicks != 2 || selected != null || model.FileName != "old.mp4" || !picker.NeedsPermission ||
            !Equals(ToolTip.GetTip(open), picker.OpenHint) ||
            Avalonia.Automation.AutomationProperties.GetAcceleratorKey(open) != picker.OpenShortcut)
            throw new Exception("Playback shortcut must preserve the current video on cancel");
        var retry = retryButton;
        var permissions = view.FindControl<Button>("VideoPermissions")!;
        var name = view.FindControl<TextBlock>("VideoName")!;
        var timeline = view.FindControl<Slider>("Timeline")!;
        void CheckBounds(Control control)
        {
            var origin = control.TranslatePoint(default, window)!.Value;
            if (!control.IsEffectivelyVisible || control.Bounds.Width <= 0 || control.Bounds.Height <= 0 ||
                origin.X < 0 || origin.Y < 0 || origin.X + control.Bounds.Width > window.ClientSize.Width ||
                origin.Y + control.Bounds.Height > window.ClientSize.Height)
                throw new Exception($"Clipped {control.Name} at {origin} {control.Bounds}");
        }
        foreach (var culture in new[] { "zh-CN", "ja-JP", "en-US" })
        {
            language.Change(culture);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            foreach (var control in new Control[] { open, name, permissions, retry }) CheckBounds(control);
            if (name.Bounds.Width < 110 || timeline.IsEffectivelyVisible || !permissions.Focus() || !retry.Focus() ||
                !Equals(retry.Content, model.RetryText) || !Equals(permissions.Content, picker.SettingsText))
                throw new Exception($"Compact permission actions failed in {culture}, name width {name.Bounds.Width}");
        }
        Console.WriteLine("PASS three-language compact permission layout and keyboard focus");
        var pendingRetry = new TaskCompletionSource<ExternalMediaLeaseResult>();
        denied.Response = pendingRetry.Task;
        window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "");
        window.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "");
        Dispatcher.UIThread.RunJobs();
        var attempt = model.RetryCommand.ExecutionTask ?? throw new Exception("Enter did not retry");
        void RetryKey(RawInputModifiers modifiers = RawInputModifiers.None)
        {
            Control target = model.IsExpired ? view.FindControl<ScrollViewer>("ExpiredPanel")! : open;
            if (!target.Focus()) throw new Exception("Cannot focus the active playback surface");
            window.KeyPress(Key.F5, modifiers, PhysicalKey.F5, "");
            window.KeyRelease(Key.F5, modifiers, PhysicalKey.F5, "");
            Dispatcher.UIThread.RunJobs();
        }
        RetryKey();
        if (picker.NeedsPermission || model.CanRetry || model.RetryCommand.CanExecute(null) || denied.Requests != 2 ||
            denied.LastPath != "/videos/old.mp4" || selected != null) throw new Exception("Retry did not isolate the current file");
        pendingRetry.SetResult(new ExternalMediaLeaseResult(AppCapabilityResult.Unavailable, null, "private diagnostic"));
        var retryDeadline = Environment.TickCount64 + 3000;
        while (!attempt.IsCompleted && Environment.TickCount64 < retryDeadline)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
        if (!attempt.IsCompleted) throw new TimeoutException("Keyboard retry did not finish");
        await attempt;
        if (!model.CanRetry || model.StatusText.Contains("private diagnostic")) throw new Exception("Retry did not recover safely");
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        CheckBounds(retry);
        if (permissions.IsEffectivelyVisible || timeline.IsEffectivelyVisible) throw new Exception("Unavailable video shows unrelated controls");
        RetryKey(RawInputModifiers.Control);
        if (denied.Requests != 2) throw new Exception("Modified F5 retried a video");
        RetryKey();
        if (denied.Requests != 3 || denied.LastPath != "/videos/old.mp4" || selected != null || playbackPicks != 2)
            throw new Exception("F5 must retry the current file without reopening the picker");
        if (name is not SelectableTextBlock title) throw new Exception("Video name cannot be selected");
        title.SelectAll();
        if (title.SelectedText != model.FileName) throw new Exception("Video title selection lost the file name");
        title.ClearSelection();
        Console.WriteLine("PASS F5 retries the active video once and preserves the file name");
        playbackChoice = new();
        open.Focus();
        var cancelledChoice = picker.OpenCommand.ExecuteAsync(null);
        if (!title.Focus()) throw new Exception("Cannot focus the current video title");
        playbackChoice.SetCanceled();
        Dispatcher.UIThread.RunJobs();
        await cancelledChoice;
        Dispatcher.UIThread.RunJobs();
        playbackChoice = null;
        if (!title.IsFocused || !retry.IsEffectivelyEnabled || denied.Requests != 3)
            throw new Exception("A cancelled picker stole focus from the video title");
        Console.WriteLine("PASS picker cancellation respects focus moved to the video title");
        nextFile = new(AppCapabilityResult.Succeeded, "/videos/next.mp4");
        window.UpdateLayout();
        var point = open.TranslatePoint(new Point(open.Bounds.Width / 2, open.Bounds.Height / 2), window)!.Value;
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        if (selected != nextFile.Path) throw new Exception("Open another video did not use the new path");
        playbackConnection.Expire();
        await model.RetryCommand.ExecuteAsync(null);
        RetryKey();
        if (model.CanRetry || denied.Requests != 3) throw new Exception("Expired connection retried the original file");
        window.Close();
        Console.WriteLine("PASS narrow playback picker, permission recovery, Ctrl+O cancellation and replacement");
    }
    var builder = WebApplication.CreateSlimBuilder();
    builder.Logging.ClearProviders();
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    await using var server = builder.Build();
    var rangeRequests = 0;
    server.MapGet("/sample.wav", (HttpContext context) =>
    {
        if (context.Request.Headers.ContainsKey("Range")) Interlocked.Increment(ref rangeRequests);
        return Results.File(path, "audio/wav", enableRangeProcessing: true);
    });
    server.StartAsync().GetAwaiter().GetResult();
    foreach (var uri in new[] { path, server.Urls.Single() + "/sample.wav" })
    {
        Console.WriteLine($"Playback over {new Uri(uri).Scheme}");
        var source = new LocalMedia(uri);
        await using (var player = new LibVlcPlaybackService())
        {
            var view = new VideoPlayerView();
            player.Attach(view.VideoSurface);
            var connection = new PlaybackConnection();
            using var picker = new VideoPlayerHomeViewModel(localizer, connection,
                () => Task.FromResult(new ServerFilePickResult(AppCapabilityResult.Succeeded)),
                () => Task.CompletedTask, _ => throw new Exception("Cancelled picker returned a path"));
            using var model = new VideoPlayerViewModel(source, path, player, localizer) { Picker = picker };
            view.DataContext = model;
            var hostWindow = new Window { Width = 640, Height = 420, Content = view };
            hostWindow.Show();
            void Press(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                hostWindow.KeyPress(key, modifiers, PhysicalKey.None, "");
                hostWindow.KeyRelease(key, modifiers, PhysicalKey.None, "");
                Dispatcher.UIThread.RunJobs();
            }
            if (model.TogglePlayPauseCommand.CanExecute(null)) throw new Exception("Enabled before opening");
            if (uri == path) source.Response = Task.FromResult(new ExternalMediaLeaseResult(AppCapabilityResult.PermissionDenied, null));
            await model.OpenAsync(connection, default);
            if (uri == path)
            {
                if (!model.CanRetry || !picker.NeedsPermission) throw new Exception("Missing recovery action");
                source.Response = null;
                await model.RetryCommand.ExecuteAsync(null);
                if (model.CanRetry || picker.ShowPickerFeedback || source.LastPath != path || source.Requests != 2)
                    throw new Exception("Permission recovery did not reopen the same file");
            }
            Expect("Playing", "Pause");
            if (uri == path)
            {
                await using var other = new LibVlcPlaybackService();
                other.Attach(new VideoPlayerView().VideoSurface);
                other.Start(new Uri(path), new LocalMedia(path), 100);
                Thread.Sleep(350);
                var initial = other.Volume;
                player.Volume = 35;
                Thread.Sleep(150);
                if (initial < 0 || other.Volume != initial || Math.Abs(player.Volume - 35) > 1)
                    throw new Exception($"Volume isolation failed: {initial} -> {other.Volume}, target {player.Volume}");
                Console.WriteLine("PASS separate playback volumes");
            }
            await picker.OpenCommand.ExecuteAsync(null);
            if (source.Releases != 0 || !model.CanControlPlayback || model.StatusText != "Playing" || picker.ShowPickerFeedback)
                throw new Exception("Cancelling selection interrupted playback");
            Console.WriteLine("PASS cancellation preserves the playing lease");
            var notice = view.FindControl<TextBlock>("PlaybackNotice")!;
            var inline = view.FindControl<TextBlock>("InlineState")!;
            hostWindow.UpdateLayout();
            var playingHeight = view.VideoSurface.Bounds.Height;
            if (notice.IsEffectivelyVisible || inline.IsEffectivelyVisible || playingHeight <= 0)
                throw new Exception("Playing should leave room for the video without a repeated status.");
            view.FindControl<Slider>("Timeline")!.Focus();
            Press(Key.P, RawInputModifiers.Control);
            Expect("Paused", "Play");
            hostWindow.UpdateLayout();
            if (!inline.IsEffectivelyVisible || inline.Text != "Paused" || notice.IsEffectivelyVisible ||
                view.VideoSurface.Bounds.Height != playingHeight)
                throw new Exception("Pausing must keep the picture height and show the state beside the title.");
            var slider = view.FindControl<Slider>("Timeline")!;
            if (!slider.IsEffectivelyVisible || !slider.IsEnabled || slider.Maximum != 12 || model.DurationText != "0:12")
                throw new Exception($"Unexpected timeline: {slider.IsEnabled} {slider.Maximum} {model.DurationText}");
            slider.SetCurrentValue(Slider.ValueProperty, 1.25d);
            Dispatcher.UIThread.RunJobs();
            if (model.ElapsedText != "0:01" || Math.Abs(player.Time - 1250) > 100)
                throw new Exception($"Seek failed: {model.ElapsedText}, VLC {player.Time}");
            Console.WriteLine("PASS paused seek");
            var speedButton = view.FindControl<Button>("PlaybackSpeed")!;
            var speeds = (MenuFlyout)speedButton.Flyout!;
            void SelectSpeed(float expected, float next)
            {
                var before = player.Time;
                speeds.ShowAt(speedButton);
                Dispatcher.UIThread.RunJobs();
                var options = speeds.Items.OfType<MenuItem>().ToArray();
                if (options.Length != 7 || !Equals(options.Single(item => item.IsChecked).Header, $"{expected:0.##}×"))
                    throw new Exception("The speed menu lost the active rate.");
                options.Single(item => Equals(item.Header, $"{next:0.##}×")).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
                speeds.Hide();
                Dispatcher.UIThread.RunJobs();
                if (!Equals(speedButton.Content, $"{next:0.##}×") || model.IsPlaying || Math.Abs(player.Time - before) > 100)
                    throw new Exception($"Speed change disturbed paused playback: {speedButton.Content}, {player.Time}.");
            }
            foreach (var cancel in new[] { Key.Escape, Key.BrowserBack, Key.Left, Key.None })
            {
                var position = player.Time;
                speedButton.Focus();
                Press(Key.Enter);
                Press(Key.Down);
                var hovered = speeds.Items.OfType<MenuItem>().Single(item => item.IsFocused);
                if (hovered.IsChecked) throw new Exception("Speed navigation must not commit a rate.");
                if (cancel == Key.None)
                {
                    var popup = TopLevel.GetTopLevel(hovered)!;
                    var at = hovered.TranslatePoint(new Point(hovered.Bounds.Width / 2, hovered.Bounds.Height / 2), popup)!.Value;
                    popup.MouseDown(at, MouseButton.XButton1);
                    popup.MouseUp(at, MouseButton.XButton1);
                    Dispatcher.UIThread.RunJobs();
                }
                else Press(cancel, cancel == Key.Left ? RawInputModifiers.Alt : RawInputModifiers.None);
                if (speeds.IsOpen || !speedButton.IsFocused || model.Speed != 1f ||
                    model.IsPlaying || Math.Abs(player.Time - position) > 100)
                    throw new Exception($"Cancelling speed selection with {cancel} disturbed playback or focus.");
            }
            Console.WriteLine("PASS speed menu cancellation preserves focus, pause, rate and position");
            var speedTimeline = view.FindControl<Slider>("Timeline")!;
            if (!speedTimeline.Focus()) throw new Exception("Timeline cannot receive speed shortcuts.");
            var pausedTime = player.Time;
            var savedVolume = model.Volume;
            const RawInputModifiers speedKeys = RawInputModifiers.Control | RawInputModifiers.Shift;
            Press(Key.Up, speedKeys);
            if (model.Speed != 1.25f) throw new Exception("Speed Up skipped the first preset.");
            for (var i = 0; i < 5; i++) Press(Key.Up, speedKeys);
            if (model.Speed != 2f) throw new Exception("Speed Up must stop at 2x.");
            if (!view.FindControl<Slider>("VideoVolume")!.Focus()) throw new Exception("Volume cannot receive speed shortcuts.");
            for (var i = 0; i < 8; i++) Press(Key.Down, speedKeys);
            if (model.Speed != 0.5f) throw new Exception("Speed Down must stop at 0.5x.");
            Press(Key.D0, RawInputModifiers.Control);
            if (model.Speed != 1f || model.Volume != savedVolume || model.IsPlaying || Math.Abs(player.Time - pausedTime) > 100)
                throw new Exception("Speed shortcuts changed volume, playback position or pause state.");
            Console.WriteLine("PASS bounded speed shortcuts preserve pause, time and volume");
            SelectSpeed(1f, 1.5f);
            SelectSpeed(1.5f, 1f);
            Console.WriteLine("PASS paused speed selection and reset");
            var timeToggle = view.FindControl<Button>("ToggleTime")!;
            if (!Equals(timeToggle.Content, "0:12") || !Equals(ToolTip.GetTip(timeToggle), "Show remaining time"))
                throw new Exception("Timeline must initially offer remaining time");
            if (!timeToggle.Focus()) throw new Exception("Time display must be keyboard accessible.");
            Press(Key.Enter, RawInputModifiers.None);
            slider.Focus();
            Dispatcher.UIThread.RunJobs();
            if (!Equals(timeToggle.Content, "−0:11") || !Equals(ToolTip.GetTip(timeToggle), "Show total duration") ||
                Math.Abs(player.Time - 1250) > 100 || model.IsPlaying)
                throw new Exception($"Time display changed paused playback or showed {timeToggle.Content}");
            SelectSpeed(1f, 2f);
            if (!Equals(timeToggle.Content, "−0:06") || model.ElapsedText != "0:01" || model.DurationText != "0:12")
                throw new Exception($"Unexpected time at double speed: {timeToggle.Content}");
            // Simulate a replacement stream accepting only normal speed.
            model.UpdatePlaybackSpeed(2f, 1f);
            Dispatcher.UIThread.RunJobs();
            if (!Equals(speedButton.Content, "1×") || !Equals(timeToggle.Content, "−0:11") ||
                !notice.IsEffectivelyVisible || inline.IsEffectivelyVisible || model.StatusText != "Could not change playback speed.")
                throw new Exception("Rejected speed left the controls or estimate out of sync.");
            SelectSpeed(1f, 0.5f);
            if (model.StatusText != "Paused") throw new Exception("Speed error survived a successful selection.");
            Console.WriteLine("PASS rejected speed updates selection, estimate and feedback");
            if (!Equals(timeToggle.Content, "−0:22"))
                throw new Exception($"Unexpected time at half speed: {timeToggle.Content}");
            slider.Focus();
            slider.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Left });
            Dispatcher.UIThread.RunJobs();
            if (slider.Value != 0 || player.Time > 100)
                throw new Exception($"Keyboard seek did not clamp to start: {slider.Value}, VLC {player.Time}");
            Console.WriteLine("PASS keyboard seek to start");
            hostWindow.UpdateLayout();
            var thumb = slider.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.Thumb>().Single();
            var startPoint = thumb.TranslatePoint(new Point(thumb.Bounds.Width / 2, thumb.Bounds.Height / 2), hostWindow)!.Value;
            var middle = slider.TranslatePoint(new Point(slider.Bounds.Width / 2, slider.Bounds.Height / 2), hostWindow)!.Value;
            IPointer? sliderPointer = null;
            slider.AddHandler(InputElement.PointerPressedEvent, (_, e) => sliderPointer = e.Pointer,
                Avalonia.Interactivity.RoutingStrategies.Tunnel);
            void DragTimeline()
            {
                hostWindow.MouseDown(startPoint, MouseButton.Left);
                hostWindow.MouseMove(middle);
                Thread.Sleep(300);
                Dispatcher.UIThread.RunJobs();
                if (Math.Abs(model.Position - 6) > 1 || player.Time > 100)
                    throw new Exception($"Preview drifted or sought before release: {model.Position}, VLC {player.Time}");
            }
            DragTimeline();
            if (!Equals(timeToggle.Content, $"−0:{Math.Ceiling((12 - model.Position) * 2):00}"))
                throw new Exception($"Remaining time did not follow drag: {timeToggle.Content}");
            var soundSlider = view.FindControl<Slider>("VideoVolume")!;
            if (!soundSlider.Focus()) throw new Exception("Cannot move focus from the timeline.");
            hostWindow.MouseUp(middle, MouseButton.Left);
            hostWindow.UpdateLayout();
            if (!Equals(timeToggle.Content, "−0:24")) throw new Exception("Cancelled preview left stale remaining time.");
            model.ToggleTimeCommand.Execute(null);
            if (!Equals(timeToggle.Content, "0:12")) throw new Exception("Cannot restore duration display.");
            Console.WriteLine("PASS duration and remaining time follow preview and cancellation");
            if (!soundSlider.IsFocused || model.Position > 0.1 || player.Time > 100)
                throw new Exception($"Focus change committed a preview: {model.Position}, VLC {player.Time}");
            SelectSpeed(0.5f, 1f);
            if (!Equals(timeToggle.Content, "0:12")) throw new Exception("Speed reset changed total duration.");
            Console.WriteLine("PASS speed-adjusted remaining time and unscaled timeline");
            foreach (var modifier in new[] { RawInputModifiers.None, RawInputModifiers.Control })
            {
                DragTimeline();
                Press(Key.Right, modifier);
                if (Math.Abs(player.Time - 5000) > 100 || !slider.IsFocused)
                    throw new Exception($"Keyboard seek during preview failed: {modifier}, {model.Position}, VLC {player.Time}");
                hostWindow.MouseMove(startPoint);
                hostWindow.MouseUp(startPoint, MouseButton.Left);
                if (Math.Abs(player.Time - 5000) > 100) throw new Exception("Release overwrote the keyboard seek.");
                Press(Key.Left, modifier);
                hostWindow.UpdateLayout();
                if (player.Time > 100) throw new Exception("Keyboard seek did not return to the start.");
            }
            Console.WriteLine("PASS focus change and keyboard takeover during timeline preview");
            DragTimeline();
            Press(Key.D5);
            hostWindow.MouseUp(startPoint, MouseButton.Left);
            if (Math.Abs(player.Time - 6000) > 100 || !slider.IsFocused || model.IsPlaying)
                throw new Exception("A pointer release overwrote the midpoint shortcut or resumed playback.");
            Press(Key.NumPad9);
            Press(Key.D0, RawInputModifiers.Control);
            Press(Key.D1, RawInputModifiers.Shift);
            if (Math.Abs(player.Time - 10800) > 100 || model.Speed != 1f || model.Volume != savedVolume)
                throw new Exception("Keypad navigation or modified digits disturbed playback.");
            Press(Key.D0);
            if (player.Time > 100 || model.IsPlaying) throw new Exception("Zero must seek to the start without playing.");
            Console.WriteLine("PASS digit seeking, keypad, modifier isolation and drag cancellation");
            DragTimeline();
            sliderPointer!.Capture(null);
            hostWindow.MouseUp(middle, MouseButton.Left);
            hostWindow.UpdateLayout();
            if (model.Position > 0.1 || player.Time > 100) throw new Exception("Lost capture committed a preview.");
            DragTimeline();
            Press(Key.Escape);
            hostWindow.MouseUp(middle, MouseButton.Left);
            hostWindow.UpdateLayout();
            if (model.Position > 0.1 || player.Time > 100) throw new Exception("Escape committed a preview.");
            DragTimeline();
            hostWindow.MouseUp(middle, MouseButton.Left);
            if (Math.Abs(player.Time - 6000) > 1000) throw new Exception($"Release failed to seek: {player.Time}");
            slider.SetCurrentValue(Slider.ValueProperty, 0d);
            Dispatcher.UIThread.RunJobs();
            Console.WriteLine("PASS timeline preview, capture loss, Escape and release");
            var forward = view.FindControl<Button>("SkipForward")!;
            var backward = view.FindControl<Button>("SkipBackward")!;
            var playIcon = view.FindControl<PathIcon>("PlayIcon")!;
            var pauseIcon = view.FindControl<PathIcon>("PauseIcon")!;
            void CheckResponsiveControls()
            {
                CheckControls(800);
                CheckControls(768, 300);
                CheckControls(767, 300);
                CheckControls(660, 300);
                CheckControls(659, 300);
                CheckControls(540, 420);
                CheckControls(480, 299);
                var pictureBeforeResize = view.VideoSurface.FindAncestorOfType<Border>()!.Bounds.Height;
                CheckControls(480, 300);
                if (view.VideoSurface.FindAncestorOfType<Border>()!.Bounds.Height < pictureBeforeResize)
                    throw new Exception("Growing the window reduced the video viewport.");
                CheckControls(479, 300);
                CheckControls(240);
                CheckControls(540);
                CheckControls(480);
            }
            void CheckControls(int width, int height = 240)
            {
                hostWindow.Width = width;
                hostWindow.Height = height;
                Dispatcher.UIThread.RunJobs();
                hostWindow.UpdateLayout();
                var endPoint = timeToggle.TranslatePoint(new Point(timeToggle.Bounds.Width, 0), hostWindow)!.Value;
                if (slider.Bounds.Width < 96 || slider.Bounds.Right > timeToggle.Bounds.Left ||
                    endPoint.X > hostWindow.ClientSize.Width || timeToggle.Bounds.Height < 32)
                    throw new Exception($"Time toggle overlaps or constrains the slider at {width}: {slider.Bounds}, {timeToggle.Bounds}, {endPoint}, {hostWindow.ClientSize}.");
                var sound = view.FindControl<Slider>("VideoVolume")!;
                var group = view.FindControl<Grid>("SoundControls")!;
                var groupLeft = group.TranslatePoint(default, hostWindow)!.Value.X;
                var parent = (Grid)group.Parent!;
                if (group.Bounds.Width > parent.Bounds.Width || groupLeft < 0 || groupLeft + group.Bounds.Width > width)
                    throw new Exception($"Sound controls exceed available width at {width}: {group.Bounds} in {parent.Bounds}.");
                var origin = sound.TranslatePoint(default, hostWindow)!.Value;
                var speedEdge = speedButton.TranslatePoint(new Point(speedButton.Bounds.Width, 0), hostWindow)!.Value;
                if (speedButton.Bounds.Width < 48 || speedEdge.X > hostWindow.ClientSize.Width ||
                    origin.X + sound.Bounds.Width > speedEdge.X - speedButton.Bounds.Width)
                    throw new Exception($"Speed action clipped at {width}.");
                if (sound.Bounds.Width < 48 || origin.Y + sound.Bounds.Height > hostWindow.ClientSize.Height)
                    throw new Exception($"Volume layout {sound.Bounds} in {width}");
                var picture = view.VideoSurface.FindAncestorOfType<Border>()!;
                var inline = width >= 480;
                if (picture.Bounds.Height < (inline ? 96 : 64) || picture.Bounds.Width < width - 1)
                    throw new Exception($"Video area {picture.Bounds} in {hostWindow.ClientSize}");
                Console.WriteLine($"PASS {width}x{height} video area {picture.Bounds.Height}");
                var track = sound.Bounds;
                var playY = forward.TranslatePoint(default, hostWindow)!.Value.Y;
                if ((playY + forward.Bounds.Height > origin.Y && origin.Y + sound.Bounds.Height > playY) != inline)
                    throw new Exception($"Sound row {origin.Y} vs {playY} at {width}");
                foreach (var level in new[] { 100, 7, 0, 40 })
                {
                    model.Volume = level;
                    Dispatcher.UIThread.RunJobs();
                    hostWindow.UpdateLayout();
                    if (track != sound.Bounds || sound.TranslatePoint(default, hostWindow) != origin)
                        throw new Exception($"Volume slider moved at {level}%");
                }
                var compact = width < 768;
                if (playIcon.IsEffectivelyVisible != compact || pauseIcon.IsEffectivelyVisible)
                    throw new Exception($"Wrong paused icon at {width}");
                foreach (var button in ((StackPanel)forward.Parent!).Children.OfType<Button>())
                {
                    var caption = button.GetVisualDescendants().OfType<TextBlock>().Single(b => b.Classes.Contains("caption"));
                    var x = button.TranslatePoint(default, hostWindow)!.Value.X;
                    var soundLeft = view.FindControl<Grid>("SoundControls")!.TranslatePoint(default, hostWindow)!.Value.X;
                    if (button.Bounds.Width < 44 || button.Bounds.Height < 32 || (inline && x + button.Bounds.Width > soundLeft) ||
                        (!compact && caption.TextLayout.TextLines.Any(line => line.HasCollapsed || line.Width > caption.Bounds.Width + 1)))
                        throw new Exception($"Playback action {caption.Text} at {x} ({button.Bounds}) overlaps audio at {soundLeft} or clips text at {width} in {language.CurrentLanguage}.");
                    if (caption.IsEffectivelyVisible == compact || x < 0 || x + button.Bounds.Width > width ||
                        Avalonia.Automation.AutomationProperties.GetName(button) != caption.Text || string.IsNullOrEmpty(caption.Text))
                        throw new Exception($"Playback action {caption.Text} visible={caption.IsEffectivelyVisible} name={Avalonia.Automation.AutomationProperties.GetName(button)} at {x} size={button.Bounds.Width} in {width}");
                }
            }
            var volume = view.FindControl<Slider>("VideoVolume")!;
            var mute = view.FindControl<Button>("MuteVideo")!;
            bool AtVolume(int target) => SpinWait.SpinUntil(() => player.Volume == target, 1000);
            volume.SetCurrentValue(Slider.ValueProperty, 98d);
            if (!slider.Focus()) throw new Exception("Timeline focus unavailable");
            Press(Key.Up, RawInputModifiers.Control);
            if (!AtVolume(100) || volume.Value != 100 || !slider.IsFocused || slider.Value != 0)
                throw new Exception("Volume up must clamp without seeking or moving focus");
            Press(Key.Down, RawInputModifiers.Control);
            if (!AtVolume(95) || volume.Value != 95 || slider.Value != 0)
                throw new Exception("Volume down must take a single five-point step");
            model.Volume = 3;
            Press(Key.Down, RawInputModifiers.Control);
            if (!AtVolume(0) || !model.IsMuted) throw new Exception("Volume down did not clamp to mute");
            Press(Key.M, RawInputModifiers.Control);
            if (!AtVolume(3)) throw new Exception("Mute toggle lost the last audible level");
            Console.WriteLine("PASS volume shortcuts preserve timeline focus, position and mute memory");
            volume.SetCurrentValue(Slider.ValueProperty, 40d);
            if (!AtVolume(40) || model.Volume != 40 || !volume.Focus()) throw new Exception($"Volume {player.Volume}");
            Press(Key.M, RawInputModifiers.Control);
            if (!AtVolume(0) || !Equals(Avalonia.Automation.AutomationProperties.GetName(mute), "Unmute") || !volume.IsFocused)
                throw new Exception($"Mute failed: {player.Volume} {Avalonia.Automation.AutomationProperties.GetName(mute)}");
            Press(Key.M, RawInputModifiers.Control);
            if (!AtVolume(40) || volume.Value != 40) throw new Exception("Unmute lost volume");
            Console.WriteLine("PASS paused volume and mute");
            CheckResponsiveControls();
            CheckControls(260);
            hostWindow.Width = 320;
            Dispatcher.UIThread.RunJobs();
            hostWindow.UpdateLayout();
            if (!forward.IsEffectivelyEnabled || !backward.Focus())
                throw new Exception($"Skip availability: {forward.IsEffectivelyEnabled}, {backward.IsEffectivelyEnabled}");
            foreach (var button in ((StackPanel)forward.Parent!).Children.OfType<Button>())
            {
                var x = button.TranslatePoint(default, hostWindow)!.Value.X;
                if (x < 0 || x + button.Bounds.Width > 320)
                    throw new Exception($"Compact {button.Content} at {x} width {button.Bounds.Width} in {hostWindow.ClientSize}");
            }
            Press(Key.Right, RawInputModifiers.Control);
            if (model.Position != 5 || Math.Abs(player.Time - 5000) > 100 || !backward.IsFocused)
                throw new Exception($"Forward shortcut failed: {model.Position}, {player.Time}");
            Press(Key.Left, RawInputModifiers.Control);
            if (model.Position != 0 || player.Time > 100) throw new Exception("Backward shortcut failed.");
            slider.Focus();
            Console.WriteLine("PASS compact player skip shortcuts");
            language.Change("ja-JP");
            Expect("一時停止中", "再生");
            if (!Equals(ToolTip.GetTip(timeToggle), "残り時間を表示")) throw new Exception("Missing Japanese time action");
            model.ToggleTimeCommand.Execute(null);
            CheckResponsiveControls();
            CheckControls(320);
            language.Change("zh-CN");
            Expect("已暂停", "播放");
            if (!Equals(ToolTip.GetTip(timeToggle), "显示总时长")) throw new Exception("Missing Chinese time action");
            model.ToggleTimeCommand.Execute(null);
            CheckResponsiveControls();
            CheckControls(320);
            if (!slider.IsFocused) throw new Exception("Pause moved focus off the timeline");
            Press(Key.M, RawInputModifiers.Control);
            if (!Equals(Avalonia.Automation.AutomationProperties.GetName(mute), "取消静音") || !AtVolume(0)) throw new Exception("Localized mute failed");
            Press(Key.MediaPlayPause);
            Expect("正在播放", "暂停");
            if (!AtVolume(0)) throw new Exception("Resume lost mute");
            if (!pauseIcon.IsEffectivelyVisible || playIcon.IsEffectivelyVisible)
                throw new Exception("Playing state did not swap the compact icon");
            language.Change("en-US");
            Press(Key.MediaStop);
            Expect("Stopped", "Play");
            if (slider.IsEnabled || slider.Value != 0) throw new Exception("Stopped timeline still active");
            var replay = view.FindControl<Button>("PlayPause")!;
            if (!replay.IsFocused) throw new Exception("Stopping from the timeline lost keyboard focus");
            Press(Key.P, RawInputModifiers.Control);
            Expect("Playing", "Pause");
            if (!AtVolume(0)) throw new Exception("Restart lost mute");
            if (!replay.IsFocused) throw new Exception("Restart lost keyboard focus");
            Press(Key.M, RawInputModifiers.Control);
            if (!AtVolume(40)) throw new Exception($"Restart lost previous volume {model.Volume}/{player.Volume}");
            Console.WriteLine("PASS muted resume and restart");
            if (uri == path)
            {
                model.Volume = 0;
                model.ToggleTimeCommand.Execute(null);
                if (!model.ShowRemaining) throw new Exception("Time preference did not change before replacement");
                await using var replacement = new LibVlcPlaybackService();
                replacement.Attach(new VideoPlayerView().VideoSurface);
                var next = new VideoPlayerViewModel(new LocalMedia(path), path, replacement, localizer)
                    { Preferences = model.Preferences };
                await next.OpenAsync(connection, default);
                var timeout = Environment.TickCount64 + 3000;
                while (!next.IsPlaying && Environment.TickCount64 < timeout)
                {
                    Dispatcher.UIThread.RunJobs();
                    Thread.Sleep(10);
                }
                if (!next.IsPlaying || replacement.Volume != 0) throw new Exception("Replacement lost mute");
                next.ToggleMuteCommand.Execute(null);
                if (!SpinWait.SpinUntil(() => replacement.Volume == 40, 1000))
                    throw new Exception("Replacement lost previous volume");
                if (!next.ShowRemaining || next.TimeToggleHint != "Show total duration")
                    throw new Exception("Replacement lost the selected time display");
                await using var independentPlayback = new LibVlcPlaybackService();
                using (var separate = new VideoPlayerViewModel(new LocalMedia(path), path, independentPlayback, localizer))
                {
                    if (separate.ShowRemaining || separate.Volume != 100)
                        throw new Exception("Playback preferences leaked to a new window");
                }
                next.Dispose();
                next.ToggleTimeCommand.Execute(null);
                if (next.ToggleTimeCommand.CanExecute(null) || !model.ShowRemaining)
                    throw new Exception("A disposed player changed window preferences");
                Console.WriteLine("PASS replacement remembers mute and time display within one window");
            }
            var deadline = Environment.TickCount64 + 3000;
            while (!forward.IsEffectivelyEnabled && Environment.TickCount64 < deadline)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(10);
            }
            if (!forward.Focus()) throw new Exception("Skip forward unavailable after restart");
            Press(Key.Enter);
            Press(Key.Enter);
            if (model.Position < 10) throw new Exception($"Skip buttons failed to advance playback: {model.Position}");
            Expect("Stopped", "Play");
            if (!replay.IsFocused) throw new Exception("End of playback lost skip button focus");
            Press(Key.Enter);
            Expect("Playing", "Pause");
            if (!volume.Focus()) throw new Exception("Volume unavailable after replay");
            Press(Key.MediaStop);
            Expect("Stopped", "Play");
            if (!volume.IsFocused) throw new Exception("Stop stole volume focus");
            Press(Key.P, RawInputModifiers.Control);
            Expect("Playing", "Pause");
            Console.WriteLine("PASS replay focus and volume focus retention");
            if (!speedButton.Focus()) throw new Exception("Cannot focus the speed button.");
            Press(Key.Enter);
            hostWindow.UpdateLayout();
            var currentRate = speeds.Items.OfType<MenuItem>().Single(item => item.IsChecked);
            if (!speeds.IsOpen || !currentRate.IsFocused)
                throw new Exception("Opening speed options did not focus the selected rate.");
            Press(Key.Down);
            Press(Key.Escape);
            if (speeds.IsOpen || !speedButton.IsFocused || model.Speed != 1f)
                throw new Exception("Cancelling speed selection changed the rate or lost focus.");
            Press(Key.Enter);
            Press(Key.End);
            Press(Key.Enter);
            Dispatcher.UIThread.RunJobs();
            if (speeds.IsOpen || !Equals(speedButton.Content, "2×") || !model.IsPlaying)
                throw new Exception("Speed selection did not preserve playback.");
            var startTime = player.Time;
            var elapsed = System.Diagnostics.Stopwatch.StartNew();
            while (elapsed.ElapsedMilliseconds < 1400)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(20);
            }
            var advanced = player.Time - startTime;
            if (advanced < elapsed.ElapsedMilliseconds * 1.35)
                throw new Exception($"2× playback advanced only {advanced} ms in {elapsed.ElapsedMilliseconds} ms.");
            Console.WriteLine($"PASS 2× playback advanced {advanced} ms in {elapsed.ElapsedMilliseconds} ms");

            hostWindow.UpdateLayout();
            var playingThumb = thumb.TranslatePoint(new Point(thumb.Bounds.Width / 2, thumb.Bounds.Height / 2), hostWindow)!.Value;
            var previewPoint = slider.TranslatePoint(new Point(slider.Bounds.Width * 0.75, slider.Bounds.Height / 2), hostWindow)!.Value;
            hostWindow.MouseDown(playingThumb, MouseButton.Left);
            hostWindow.MouseMove(previewPoint);
            var previewPosition = model.Position;
            Thread.Sleep(400);
            Dispatcher.UIThread.RunJobs();
            if (previewPosition < 7 || model.Position != previewPosition || player.Time >= 7000)
                throw new Exception($"Playback overwrote the preview: {previewPosition} -> {model.Position}, VLC {player.Time}");
            if (!model.IsPlaying || player.Time <= startTime || source.Releases != 0)
                throw new Exception("The playback session ended before connection expiry.");
            Console.WriteLine($"PASS {new Uri(uri).Scheme} preview still playing before connection expiry");
            Task.Run(connection.Expire).GetAwaiter().GetResult();
            Dispatcher.UIThread.RunJobs();
            hostWindow.MouseUp(previewPoint, MouseButton.Left);
            if (speedButton.IsEnabled) throw new Exception("Expired playback still allows rate changes.");
            if (model.Position != 0) throw new Exception("Expired preview was committed on release.");
            Console.WriteLine("PASS playing preview survives clock refresh and expires with its connection");
            player.SetSurfaceVisible(true);
            if (view.VideoSurface.IsVisible || model.CanControlPlayback || model.CanSeek || model.Duration != 0
                || model.FileName.Length != 0 || source.Releases != 1 || !model.StatusText.StartsWith("Connection changed"))
                throw new Exception("Expired playback retained media or controls.");
            language.Change("zh-CN");
            if (!model.StatusText.Contains("连接已更改")) throw new Exception("Expired message lost localization.");
            language.Change("en-US");
            Dispatcher.UIThread.RunJobs();
            hostWindow.UpdateLayout();
            var expiredNotice = view.FindControl<TextBlock>("ExpiredNotice")!;
            if (!expiredNotice.IsEffectivelyVisible || expiredNotice.Text != model.StatusText || expiredNotice.Bounds.Height <= 0 ||
                notice.IsEffectivelyVisible || view.FindControl<Button>("OpenAnotherVideo")!.IsEffectivelyVisible)
                throw new Exception("Expired playback must present one localized recovery instruction.");
            if (!view.FindControl<ScrollViewer>("ExpiredPanel")!.Focus()) throw new Exception("Expired notice must accept keyboard focus.");
            Console.WriteLine("PASS expired playback hides stale actions and presents one recovery instruction");
            Press(Key.P, RawInputModifiers.Control);
            Press(Key.MediaPlayPause);
            if (model.VolumeUpCommand.CanExecute(null) || model.VolumeDownCommand.CanExecute(null))
                throw new Exception("Expired playback retained volume shortcuts");
            if (forward.IsEffectivelyEnabled || backward.IsEffectivelyEnabled || model.CanControlPlayback || model.CanSeek) throw new Exception("Expired playback restarted");
            hostWindow.Close();
            Console.WriteLine("PASS active connection replacement");

            void Expect(string status, string action)
            {
                var limit = Environment.TickCount64 + 6000;
                while (Environment.TickCount64 < limit)
                {
                    Dispatcher.UIThread.RunJobs();
                    if (model.StatusText == status && model.PlayPauseText == action && model.TogglePlayPauseCommand.CanExecute(null))
                    {
                        if (model.StopCommand.CanExecute(null) != (status != "Stopped"))
                            throw new Exception("Stop availability does not match playback");
                        Console.WriteLine($"PASS {status} / {action}");
                        return;
                    }
                    Thread.Sleep(15);
                }
                throw new Exception($"Expected {status} / {action}, got {model.StatusText} / {model.PlayPauseText}");
            }
        }
        if (source.Releases != 1) throw new Exception("Lease must be released once");
    }
    if (rangeRequests == 0) throw new Exception("HTTP source never received a range request");
    Console.WriteLine($"PASS {rangeRequests} HTTP range requests");

    var pending = new TaskCompletionSource<ExternalMediaLeaseResult>();
    var late = new LocalMedia(path, pending.Task);
    await using var closedPlayer = new LibVlcPlaybackService();
    var closed = new VideoPlayerViewModel(late, path, closedPlayer, localizer);
    var opening = closed.OpenAsync(new PlaybackConnection(), default);
    closed.Dispose();
    pending.SetResult(new(AppCapabilityResult.Succeeded, late));
    await opening;
    if (late.Releases != 1 || closed.CanControlPlayback)
        throw new Exception("Late lease was not released on close");
    Console.WriteLine("PASS late lease released");
    var delayed = new TaskCompletionSource<ExternalMediaLeaseResult>();
    var media = new LocalMedia(path, delayed.Task);
    var expired = new PlaybackConnection();
    await using var delayedPlayer = new LibVlcPlaybackService();
    using var delayedModel = new VideoPlayerViewModel(media, path, delayedPlayer, localizer);
    var loading = delayedModel.OpenAsync(expired, default);
    expired.Expire();
    delayed.SetResult(new(AppCapabilityResult.Succeeded, media));
    await loading;
    if (media.Releases != 1 || delayedModel.FileName.Length != 0 || !delayedModel.StatusText.StartsWith("Connection changed"))
        throw new Exception("A delayed response revived an expired session.");
    Console.WriteLine("PASS delayed lease after replacement");
}
finally { File.Delete(path); }

sealed class LocalMedia(string path, Task<ExternalMediaLeaseResult>? response = null) : IExternalMediaService, IExternalMediaLease
{
    public Uri PlaybackUri => new(path);
    public DateTimeOffset ExpiresAt => DateTimeOffset.MaxValue;
    public int Releases { get; private set; }
    public ValueTask DisposeAsync() { Releases++; return ValueTask.CompletedTask; }
    public Task<ExternalMediaLeaseResult> OpenPlaybackAsync(string file, CancellationToken cancellationToken = default)
    {
        Requests++;
        LastPath = file;
        return Response ?? Task.FromResult(new ExternalMediaLeaseResult(AppCapabilityResult.Succeeded, this));
    }
    public int Requests { get; private set; }
    public string? LastPath { get; private set; }
    public Task<ExternalMediaLeaseResult>? Response { get; set; } = response;
}

sealed class Language : ISystemLanguage
{
    public string CurrentLanguage { get; private set; } = "en-US";
    public event EventHandler<SystemLanguageChangedEventArgs>? LanguageChanged;
    public void Change(string language)
    {
        var old = CurrentLanguage;
        CurrentLanguage = language;
        LanguageChanged?.Invoke(this, new(old, language));
    }
}

sealed class PlaybackConnection : IExternalServerConnection
{
    private Action? _expired;
    public bool IsCurrent { get; private set; } = true;
    public bool IsController => false;
    public RelaxKonOS.Protocol.Common.HostPlatformKind? Platform => null;
    public IReadOnlyList<string> Capabilities => [];
    public IDisposable ObserveInvalidation(Action invalidated)
    {
        _expired += invalidated;
        return new Observation(() => _expired -= invalidated);
    }
    public void Expire()
    {
        IsCurrent = false;
        _expired?.Invoke();
    }
    private sealed class Observation(Action dispose) : IDisposable { public void Dispose() => dispose(); }
}
