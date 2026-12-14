using System.Reflection;
using LibVLCSharp.Avalonia;
using LibVLCSharp.Shared;
using RelaxKonOS.AppSDK;

namespace RelaxKonOS.Examples.VideoPlayer.Services;

/// <summary>Owns LibVLC native resources; it contains no window or view-model policy.</summary>
public sealed class LibVlcPlaybackService : IAsyncDisposable
{
    private static int _coreInitialized;
    private VideoView? _videoView;
    private LibVLC? _libVlc;
    private Media? _media;
    private MediaPlayer? _player;
    private IExternalMediaLease? _lease;

    public event Action<VLCState>? StateChanged;
    public long Time => Math.Max(0, _player?.Time ?? 0);
    public long Duration => Math.Max(0, _player?.Length ?? 0);
    public bool CanSeek => _player?.IsSeekable == true && Duration > 0;

    public int Volume
    {
        get => _player?.Volume ?? -1;
        set { if (_player is { } player) player.Volume = Math.Clamp(value, 0, 100); }
    }

    internal float SetSpeed(float speed)
    {
        if (_player is not { } player) return 1f;
        player.SetRate(speed);
        // A new stream may reject the previous stream's rate.
        var actual = player.Rate;
        return float.IsFinite(actual) && actual > 0 ? actual : 1f;
    }

    public void Seek(long milliseconds)
    {
        if (_player is { } player && CanSeek)
            player.Time = Math.Clamp(milliseconds, 0, Duration);
    }

    private void Publish(VLCState state) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() => StateChanged?.Invoke(state));

    public void Attach(VideoView videoView) => _videoView = videoView;

    public void Start(Uri playbackUri, IExternalMediaLease lease, int volume)
    {
        if (_videoView is null)
            throw new InvalidOperationException("A video surface must be attached before playback starts.");

        _lease = lease;
        InitializeCore();
        _libVlc = new LibVLC("--no-video-title-show", "--aout=directsound");
        _player = new MediaPlayer(_libVlc) { EnableHardwareDecoding = true };
        Volume = volume;
        _player.Playing += (_, _) => Publish(VLCState.Playing);
        _player.Paused += (_, _) => Publish(VLCState.Paused);
        _player.Stopped += (_, _) => Publish(VLCState.Stopped);
        _player.EndReached += (_, _) => Publish(VLCState.Ended);
        _player.EncounteredError += (_, _) => Publish(VLCState.Error);
        _videoView.MediaPlayer = _player;
        _media = new Media(_libVlc, playbackUri);
        if (!_player.Play(_media)) Publish(VLCState.Error);
    }

    public void TogglePlayPause()
    {
        if (_player is null) return;
        if (_player.IsPlaying) _player.Pause();
        else
        {
            if (_player.State == VLCState.Ended) _player.Stop();
            if (!_player.Play()) Publish(VLCState.Error);
        }
    }

    public void Stop() => _player?.Stop();

    public void SetSurfaceVisible(bool visible)
    {
        if (_videoView is not null)
            _videoView.IsVisible = visible;
    }

    public async ValueTask DisposeAsync()
    {
        var lease = Interlocked.Exchange(ref _lease, null);
        _player?.Stop();
        if (_videoView is not null)
        {
            _videoView.IsVisible = false;
            _videoView.MediaPlayer = null;
            _videoView = null;
        }
        _media?.Dispose();
        _player?.Dispose();
        _libVlc?.Dispose();
        _media = null;
        _player = null;
        _libVlc = null;
        if (lease is not null) await lease.DisposeAsync();
    }

    private static void InitializeCore()
    {
        if (Interlocked.Exchange(ref _coreInitialized, 1) != 0)
            return;
        var assemblyDirectory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location)!;
        var nativeDirectory = Path.Combine(assemblyDirectory, "libvlc", "win-x64");
        LibVLCSharp.Shared.Core.Initialize(Directory.Exists(nativeDirectory) ? nativeDirectory : assemblyDirectory);
    }
}
