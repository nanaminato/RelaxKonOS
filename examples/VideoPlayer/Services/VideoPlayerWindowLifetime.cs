using System.ComponentModel;
using RelaxKonOS.Examples.VideoPlayer.ViewModels;
using RelaxKonOS.AppSDK;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.Examples.VideoPlayer.Services;

/// <summary>Keeps the native VLC child window aligned with the managed RelaxKonOS window lifecycle.</summary>
public sealed class VideoPlayerWindowLifetime : IDisposable
{
    private readonly IExternalAppWindowHandle _window;
    private readonly LibVlcPlaybackService _playback;
    private readonly VideoPlayerViewModel _model;

    public VideoPlayerWindowLifetime(IExternalAppWindowHandle window, LibVlcPlaybackService playback, VideoPlayerViewModel model)
    {
        _window = window;
        _playback = playback;
        _model = model;
        window.Window.PropertyChanged += OnWindowChanged;
        SyncSurfaceVisibility();
    }

    private void OnWindowChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(ManagedWindow.IsActive) or nameof(ManagedWindow.State))
            SyncSurfaceVisibility();
    }

    private void SyncSurfaceVisibility() => _playback.SetSurfaceVisible(_window.Window.IsActive && _window.Window.IsOnScreen);

    public void Dispose()
    {
        _window.Window.PropertyChanged -= OnWindowChanged;
        _model.Dispose();
        _ = _playback.DisposeAsync().AsTask();
    }
}
