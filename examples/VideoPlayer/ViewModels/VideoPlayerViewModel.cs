using Avalonia.Threading;
using LibVLCSharp.Shared;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Examples.VideoPlayer.Services;

namespace RelaxKonOS.Examples.VideoPlayer.ViewModels;

/// <summary>Coordinates the permission-gated media lease and playback service for one file.</summary>
public sealed partial class VideoPlayerViewModel : ObservableObject, IDisposable
{
    public VideoPlayerHomeViewModel? Picker
    {
        get;
        init
        {
            field = value;
            if (value != null) value.PropertyChanged += OnPickerChanged;
        }
    }

    private void OnPickerChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(VideoPlayerHomeViewModel.IsBusy)) NotifyRetry();
    }

    private readonly IExternalMediaService _media;
    private string _path;
    private IDisposable? _observation;
    private CancellationTokenSource? _opening;
    private readonly LibVlcPlaybackService _playback;
    private readonly VideoPlayerLocalizer _localizer;
    private PlaybackStatus _playbackStatus = PlaybackStatus.Preparing;
    private IExternalServerConnection? _connection;
    private CancellationToken _closed;
    public string RetryText => _localizer.Get("command.retry", "Retry");
    public bool CanRetry => ShowRetry && Picker?.IsBusy != true;
    public bool ShowRetry => !_disposed && _connection is { IsCurrent: true } && !_closed.IsCancellationRequested
        && _playbackStatus is PlaybackStatus.PermissionDenied or PlaybackStatus.Unavailable;

    [RelayCommand(CanExecute = nameof(CanRetry))]
    private Task RetryAsync()
    {
        if (!CanRetry || _opening is not null) return Task.CompletedTask;
        Picker?.ClearPlaybackFeedback();
        return RequestLeaseAsync(_connection!, _closed);
    }
    private bool _disposed;
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private double _position;


    public VideoPlayerViewModel(IExternalMediaService media, string path, LibVlcPlaybackService playback, VideoPlayerLocalizer localizer)
    {
        _media = media;
        _path = path;
        _playback = playback;
        _playback.StateChanged += OnPlaybackChanged;
        _clock.Tick += ReadTimeline;
        _localizer = localizer;
        FileName = Path.GetFileName(path);
        _localizer.LanguageChanged += OnLanguageChanged;
        RefreshLocalizedText();
    }

    [ObservableProperty] private string _fileName = string.Empty;
    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty] private string _playPauseText = string.Empty;
    [ObservableProperty] private string _stopText = string.Empty;
    [ObservableProperty] private bool _canControlPlayback;

    [ObservableProperty] private bool _canSeek;
    [ObservableProperty] private double _duration;
    [ObservableProperty] private string _seekLabel = string.Empty;
    [ObservableProperty]
    private string _elapsedText = "0:00";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(TimelineEndText))]
    private string _durationText = "–:––";

    [ObservableProperty] private string _backwardText = string.Empty;
    [ObservableProperty] private string _forwardText = string.Empty;

    partial void OnCanSeekChanged(bool value)
    {
        if (!value) _previewing = false;
        SkipBackwardCommand.NotifyCanExecuteChanged();
        SkipForwardCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanSeek))]
    private void SkipBackward() => Skip(-5);

    [RelayCommand(CanExecute = nameof(CanSeek))]
    private void SkipForward() => Skip(5);

    internal event Action? PreviewCancelled;

    private void Skip(int seconds)
    {
        if (_previewing)
        {
            EndPreview(false);
            PreviewCancelled?.Invoke();
        }
        Position += seconds;
    }

    // Only user input goes through this setter. Clock updates must never seek.
    private bool _previewing;
    private double _previewStart;
    internal void BeginPreview()
    {
        _previewStart = Position;
        _previewing = CanSeek;
    }

    internal void EndPreview(bool commit)
    {
        if (!_previewing) return;
        _previewing = false;
        if (commit && CanSeek && Position != _previewStart) _playback.Seek((long)(Position * 1000));
        else ReadTimeline(null, EventArgs.Empty);
    }

    public double Position
    {
        get => _position;
        set
        {
            if (!CanSeek || !double.IsFinite(value)) return;
            var target = Math.Clamp(value, 0, Duration);
            if (!SetProperty(ref _position, target)) return;
            ElapsedText = FormatTime(target);
            if (ShowRemaining) OnPropertyChanged(nameof(TimelineEndText));
            if (!_previewing) _playback.Seek((long)(target * 1000));
        }
    }

    public sealed class WindowPreferences
    {
        internal int Level = 100;
        internal int AudibleLevel = 100;
        internal bool ShowRemaining;
    }

    public WindowPreferences Preferences { get; init; } = new();

    public int Volume
    {
        get => Preferences.Level;
        set
        {
            var level = Math.Clamp(value, 0, 100);
            if (!CanControlPlayback || !SetProperty(ref Preferences.Level, level)) return;
            if (level > 0) Preferences.AudibleLevel = level;
            _playback.Volume = level;
            OnPropertyChanged(nameof(IsMuted));
            OnPropertyChanged(nameof(MuteText));
        }
    }

    public string VolumeLabel => _localizer.Get("command.volume", "Volume");
    public bool IsMuted => Volume == 0;
    public string MuteText => IsMuted
        ? _localizer.Get("command.unmute", "Unmute")
        : _localizer.Get("command.mute", "Mute");

    [RelayCommand(CanExecute = nameof(CanControlPlayback))]
    private void ToggleMute() => Volume = Volume == 0 ? Preferences.AudibleLevel : 0;

    [RelayCommand(CanExecute = nameof(CanControlPlayback))]
    private void VolumeUp() => Volume += 5;

    [RelayCommand(CanExecute = nameof(CanControlPlayback))]
    private void VolumeDown() => Volume -= 5;

    public bool ShowRemaining => Preferences.ShowRemaining;

    public string TimelineEndText => ShowRemaining && Duration > 0
        ? "−" + FormatTime(Math.Ceiling(Math.Max(0, Duration - Position) / Speed))
        : DurationText;

    public string TimeToggleHint => ShowRemaining
        ? _localizer.Get("command.show_duration", "Show total duration")
        : _localizer.Get("command.show_remaining", "Show remaining time");

    [RelayCommand(CanExecute = nameof(HasDuration))]
    private void ToggleTime()
    {
        if (!HasDuration) return;
        Preferences.ShowRemaining = !ShowRemaining;
        OnPropertyChanged(nameof(ShowRemaining));
        OnPropertyChanged(nameof(TimelineEndText));
        OnPropertyChanged(nameof(TimeToggleHint));
    }

    private bool HasDuration => CanControlPlayback && Duration > 0;

    partial void OnDurationChanged(double value)
    {
        ToggleTimeCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(TimelineEndText));
    }

    private static string FormatTime(double seconds)
    {
        var time = TimeSpan.FromSeconds(seconds);
        return time.TotalHours >= 1
            ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}"
            : $"{time.Minutes}:{time.Seconds:00}";
    }

    private void ReadTimeline(object? sender, EventArgs args)
    {
        var active = _playbackStatus is PlaybackStatus.Playing or PlaybackStatus.Paused;
        if (active)
        {
            Duration = _playback.Duration / 1000d;
            DurationText = Duration > 0 ? FormatTime(Duration) : "–:––";
        }
        CanSeek = active && _playback.CanSeek;
        if (_previewing) return;
        var seconds = active ? _playback.Time / 1000d : 0;
        if (SetProperty(ref _position, seconds, nameof(Position)) && ShowRemaining)
            OnPropertyChanged(nameof(TimelineEndText));
        ElapsedText = FormatTime(seconds);
    }

    public Task OpenAsync(IExternalServerConnection connection, CancellationToken closed)
    {
        if (_disposed || _connection is not null || closed.IsCancellationRequested) return Task.CompletedTask;
        _connection = connection;
        _closed = closed;
        _observation = connection.ObserveInvalidation(ExpireConnection);
        return RequestLeaseAsync(connection, closed);
    }

    private async Task RequestLeaseAsync(IExternalServerConnection connection, CancellationToken closed)
    {
        if (_disposed || closed.IsCancellationRequested) return;
        using var opening = CancellationTokenSource.CreateLinkedTokenSource(closed);
        _opening = opening;
        var cancellationToken = opening.Token;
        if (!connection.IsCurrent) { ExpireConnection(); _opening = null; return; }
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            SetStatus(PlaybackStatus.CreatingLease);
            var result = await _media.OpenPlaybackAsync(_path, cancellationToken);
            if (_disposed || cancellationToken.IsCancellationRequested || !connection.IsCurrent)
            {
                if (result.Lease is not null) await result.Lease.DisposeAsync();
                return;
            }
            if (result.Status == AppCapabilityResult.PermissionDenied)
            {
                Picker?.ReportPermissionDenied();
                SetStatus(PlaybackStatus.PermissionDenied);
                return;
            }
            if (result.Status != AppCapabilityResult.Succeeded || result.Lease is null)
            {
                SetStatus(PlaybackStatus.Unavailable);
                return;
            }

            SetStatus(PlaybackStatus.Starting);
            _playback.Start(result.Lease.PlaybackUri, result.Lease, Volume);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!_disposed && !cancellationToken.IsCancellationRequested)
                SetStatus(_playbackStatus == PlaybackStatus.CreatingLease ? PlaybackStatus.Unavailable : PlaybackStatus.Failed);
        }
        finally { _opening = null; }
    }

    private void ExpireConnection()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(ExpireConnection);
            return;
        }
        if (_disposed || _playbackStatus == PlaybackStatus.Expired) return;
        SetStatus(PlaybackStatus.Expired);
        OnPropertyChanged(nameof(IsExpired));
        _opening?.Cancel();
        _clock.Stop();
        _playback.StateChanged -= OnPlaybackChanged;
        CanControlPlayback = false;
        CanSeek = false;
        _path = FileName = string.Empty;
        Duration = 0;
        DurationText = "–:––";
        ReadTimeline(null, EventArgs.Empty);
        _ = _playback.DisposeAsync().AsTask();
    }

    [RelayCommand(CanExecute = nameof(CanControlPlayback))]
    private void TogglePlayPause() => _playback.TogglePlayPause();

    private bool CanStop => CanControlPlayback && _playbackStatus != PlaybackStatus.Stopped;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private void Stop() => _playback.Stop();

    public event Action? PlaybackStopped;

    private void OnPlaybackChanged(VLCState state)
    {
        if (_playbackStatus == PlaybackStatus.Failed) return;
        switch (state)
        {
            case VLCState.Playing: SetStatus(PlaybackStatus.Playing); break;
            case VLCState.Paused: SetStatus(PlaybackStatus.Paused); break;
            case VLCState.Stopped:
            case VLCState.Ended:
                SetStatus(PlaybackStatus.Stopped);
                PlaybackStopped?.Invoke();
                break;
            case VLCState.Error: SetStatus(PlaybackStatus.Failed); break;
        }
        if (_playbackStatus == PlaybackStatus.Playing) _clock.Start();
        else _clock.Stop();
        ReadTimeline(null, EventArgs.Empty);
        CanControlPlayback = _playbackStatus != PlaybackStatus.Failed;
        if (IsPlaying)
        {
            _playback.Volume = Volume;
            if (Speed != 1f) ChangeSpeed(Speed);
        }
        StopCommand.NotifyCanExecuteChanged();
    }

    public void Dispose()
    {
        _disposed = true;
        if (Picker != null) Picker.PropertyChanged -= OnPickerChanged;
        NotifyRetry();
        _observation?.Dispose();
        _opening?.Cancel();
        _clock.Stop();
        _clock.Tick -= ReadTimeline;
        CanSeek = false;
        CanControlPlayback = false;
        _playback.StateChanged -= OnPlaybackChanged;
        _localizer.LanguageChanged -= OnLanguageChanged;
    }

    partial void OnCanControlPlaybackChanged(bool value)
    {
        ToggleTimeCommand.NotifyCanExecuteChanged();
        TogglePlayPauseCommand.NotifyCanExecuteChanged();
        ToggleMuteCommand.NotifyCanExecuteChanged();
        VolumeUpCommand.NotifyCanExecuteChanged();
        VolumeDownCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
    }

    private void OnLanguageChanged(object? sender, EventArgs args) => RefreshLocalizedText();

    private void NotifyRetry()
    {
        OnPropertyChanged(nameof(ShowRetry));
        OnPropertyChanged(nameof(CanRetry));
        RetryCommand.NotifyCanExecuteChanged();
    }

    internal static readonly float[] Speeds = [0.5f, 0.75f, 1f, 1.25f, 1.5f, 1.75f, 2f];
    private bool _speedFailed;
    internal float Speed { get; private set; } = 1f;
    public bool CanChangeSpeed => !_disposed && _playbackStatus is PlaybackStatus.Playing or PlaybackStatus.Paused;
    public string SpeedText => $"{Speed:0.##}×";
    public string SpeedHint => $"{_localizer.Get("command.speed", "Playback speed")} · {SpeedText}";

    internal void StepSpeed(bool faster)
    {
        var next = faster ? Speeds.FirstOrDefault(rate => rate > Speed)
                          : Speeds.LastOrDefault(rate => rate < Speed);
        if (next > 0) ChangeSpeed(next);
    }

    internal void ChangeSpeed(float speed)
    {
        if (!CanChangeSpeed || !Speeds.Contains(speed)) return;
        UpdatePlaybackSpeed(speed, _playback.SetSpeed(speed));
    }

    internal void UpdatePlaybackSpeed(float requested, float actual)
    {
        _speedFailed = Math.Abs(actual - requested) >= 0.01f;
        Speed = _speedFailed ? actual : requested;
        if (ShowRemaining) OnPropertyChanged(nameof(TimelineEndText));
        RefreshLocalizedText();
    }

    public bool IsExpired => _playbackStatus == PlaybackStatus.Expired;
    public bool IsPlaying => _playbackStatus == PlaybackStatus.Playing;
    public bool ShowInlineState => !_speedFailed && _playbackStatus is PlaybackStatus.Paused or PlaybackStatus.Stopped;
    public bool ShowStatusMessage => !string.IsNullOrEmpty(StatusText) && !ShowInlineState && (!IsPlaying || _speedFailed);

    private void SetStatus(PlaybackStatus status)
    {
        _speedFailed = false;
        _playbackStatus = status;
        OnPropertyChanged(nameof(IsPlaying));
        OnPropertyChanged(nameof(CanChangeSpeed));
        NotifyRetry();
        RefreshLocalizedText();
    }

    private void RefreshLocalizedText()
    {
        OnPropertyChanged(nameof(RetryText));
        OnPropertyChanged(nameof(SpeedText));
        OnPropertyChanged(nameof(SpeedHint));
        OnPropertyChanged(nameof(VolumeLabel));
        OnPropertyChanged(nameof(TimeToggleHint));
        OnPropertyChanged(nameof(MuteText));
        PlayPauseText = _playbackStatus == PlaybackStatus.Playing
            ? _localizer.Get("command.pause", "Pause")
            : _localizer.Get("command.play", "Play");
        BackwardText = _localizer.Get("command.backward", "Back 5 s");
        ForwardText = _localizer.Get("command.forward", "Forward 5 s");
        SeekLabel = _localizer.Get("command.seek", "Playback position");
        StopText = _localizer.Get("command.stop", "Stop");
        StatusText = _playbackStatus switch
        {
            _ when _speedFailed => _localizer.Get("status.speed_failed", "Could not change playback speed."),
            PlaybackStatus.Preparing => _localizer.Get("status.preparing", "Preparing video…"),
            PlaybackStatus.CreatingLease => _localizer.Get("status.creating_lease", "Creating a protected playback connection…"),
            PlaybackStatus.PermissionDenied when Picker != null => string.Empty,
            PlaybackStatus.PermissionDenied => _localizer.Get("status.permission_denied", "Permission to read server files is not granted. Grant it in Settings > Applications > Video Player."),
            PlaybackStatus.Unavailable => _localizer.Get("status.unavailable", "The video is currently unavailable."),
            PlaybackStatus.Starting => _localizer.Get("status.starting", "Starting VLC playback…"),
            PlaybackStatus.Playing => _localizer.Get("status.playing", "Playing"),
            PlaybackStatus.Paused => _localizer.Get("status.paused", "Paused"),
            PlaybackStatus.Stopped => _localizer.Get("status.stopped", "Stopped"),
            PlaybackStatus.Expired => _localizer.Get("status.expired", "Connection changed. Close this window and reopen the video."),
            PlaybackStatus.Failed => _localizer.Get("status.failed", "Unable to play this video."),
            _ => string.Empty,
        };
        OnPropertyChanged(nameof(ShowInlineState));
        OnPropertyChanged(nameof(ShowStatusMessage));
    }

    private enum PlaybackStatus
    {
        Preparing,
        CreatingLease,
        PermissionDenied,
        Unavailable,
        Starting,
        Playing,
        Paused,
        Stopped,
        Expired,
        Failed,
    }
}
