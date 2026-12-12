using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Examples.VideoPlayer.Services;
using RelaxKonOS.Examples.VideoPlayer.ViewModels;
using RelaxKonOS.Examples.VideoPlayer.Views;

AppBuilder.Configure<Application>().UseHeadless(new AvaloniaHeadlessPlatformOptions()).SetupWithoutStarting();
var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.wav");
try
{
    // Two seconds of silent, mono PCM. Exercise the packaged native player without a server.
    using (var file = new BinaryWriter(File.Create(path)))
    {
        const int bytes = 32000;
        file.Write("RIFF"u8);
        file.Write(36 + bytes);
        file.Write("WAVEfmt "u8);
        file.Write(16);
        file.Write((short)1);
        file.Write((short)1);
        file.Write(8000);
        file.Write(16000);
        file.Write((short)2);
        file.Write((short)16);
        file.Write("data"u8);
        file.Write(bytes);
        file.Write(new byte[bytes]);
    }

    var language = new Language();
    using var localizer = new VideoPlayerLocalizer(language);
    var source = new LocalMedia(path);
    await using (var player = new LibVlcPlaybackService())
    {
        var view = new VideoPlayerView();
        player.Attach(view.VideoSurface);
        using var model = new VideoPlayerViewModel(source, path, player, localizer);
        view.DataContext = model;
        if (model.TogglePlayPauseCommand.CanExecute(null)) throw new Exception("Enabled before opening");
        await model.OpenAsync(default);
        Expect("Playing", "Pause");
        model.TogglePlayPauseCommand.Execute(null);
        Expect("Paused", "Play");
        language.Change("ja-JP");
        Expect("一時停止中", "再生");
        language.Change("zh-CN");
        Expect("已暂停", "播放");
        model.TogglePlayPauseCommand.Execute(null);
        Expect("正在播放", "暂停");
        language.Change("en-US");
        model.StopCommand.Execute(null);
        Expect("Stopped", "Play");
        model.TogglePlayPauseCommand.Execute(null);
        Expect("Playing", "Pause");
        Expect("Stopped", "Play");
        model.TogglePlayPauseCommand.Execute(null);
        Expect("Playing", "Pause");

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

    var pending = new TaskCompletionSource<ExternalMediaLeaseResult>();
    var late = new LocalMedia(path, pending.Task);
    await using var closedPlayer = new LibVlcPlaybackService();
    var closed = new VideoPlayerViewModel(late, path, closedPlayer, localizer);
    var opening = closed.OpenAsync(default);
    closed.Dispose();
    pending.SetResult(new(AppCapabilityResult.Succeeded, late));
    await opening;
    if (late.Releases != 1 || closed.CanControlPlayback)
        throw new Exception("Late lease was not released on close");
    Console.WriteLine("PASS late lease released");
}
finally { File.Delete(path); }

sealed class LocalMedia(string path, Task<ExternalMediaLeaseResult>? response = null) : IExternalMediaService, IExternalMediaLease
{
    public Uri PlaybackUri => new(path);
    public DateTimeOffset ExpiresAt => DateTimeOffset.MaxValue;
    public int Releases { get; private set; }
    public ValueTask DisposeAsync() { Releases++; return ValueTask.CompletedTask; }
    public Task<ExternalMediaLeaseResult> OpenPlaybackAsync(string file, CancellationToken cancellationToken = default)
        => response ?? Task.FromResult(new ExternalMediaLeaseResult(AppCapabilityResult.Succeeded, this));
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
