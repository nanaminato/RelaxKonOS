using System.ComponentModel;
using Avalonia.Interactivity;
using LibVLCSharp.Avalonia;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Examples.VideoPlayer.ViewModels;
using RelaxKonOS.WindowManager;

namespace RelaxKonOS.Examples.VideoPlayer.Services;

/// <summary>Keeps the native VLC child window aligned with the managed RelaxKonOS window lifecycle.</summary>
public sealed class VideoPlayerWindowLifetime : IDisposable
{
    private readonly ManagedWindow _window;
    private readonly LibVlcPlaybackService _playback;
    private readonly VideoPlayerViewModel _model;

    private readonly VideoView _surface;
    private readonly IExternalServerConnection _connection;
    private readonly CancellationToken _closed;

    public VideoPlayerWindowLifetime(ManagedWindow window, LibVlcPlaybackService playback, VideoPlayerViewModel model,
        VideoView surface, IExternalServerConnection connection, CancellationToken closed)
    {
        _window = window;
        _playback = playback;
        _model = model;
        _surface = surface;
        _connection = connection;
        _closed = closed;
        playback.Attach(surface);
        window.PropertyChanged += OnWindowChanged;
        SyncSurfaceVisibility();
        // A fast lease can otherwise start VLC before the native child window exists.
        if (surface.IsLoaded) Open();
        else surface.Loaded += OnLoaded;
    }

    private void OnLoaded(object? sender, RoutedEventArgs args)
    {
        _surface.Loaded -= OnLoaded;
        Open();
    }

    private void Open()
    {
        if (!_closed.IsCancellationRequested) _ = _model.OpenAsync(_connection, _closed);
    }

    private void OnWindowChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(ManagedWindow.IsActive) or nameof(ManagedWindow.State))
            SyncSurfaceVisibility();
    }

    private void SyncSurfaceVisibility() => _playback.SetSurfaceVisible(_window.IsActive && _window.IsOnScreen);

    public void Dispose()
    {
        _surface.Loaded -= OnLoaded;
        _window.PropertyChanged -= OnWindowChanged;
        _model.Dispose();
        _ = _playback.DisposeAsync().AsTask();
    }
}
