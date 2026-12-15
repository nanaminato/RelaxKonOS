using Avalonia.Controls;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Examples.VideoPlayer.Services;
using RelaxKonOS.Examples.VideoPlayer.ViewModels;
using RelaxKonOS.Examples.VideoPlayer.Views;
using RemoteRect = RelaxKonOS.Core.Primitives.Rect;

namespace RelaxKonOS.Examples.VideoPlayer;

/// <summary>Composition root for the Video Player development package.</summary>
public sealed class VideoPlayerApp : IExternalRemoteApplication, IExternalFileOpenApplication
{
    public ApplicationManifest Manifest { get; } = new(
        new AppId("com.relaxkonos.example.video-player"),
        "Video Player",
        "0.2.15-dev",
        "🎞️",
        "VLC-based remote video player for Windows",
        [AppPermissions.ServerFilesRead],
        SupportedFileExtensions: [".mp4", ".m4v", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".flv", ".mpeg", ".mpg", ".3gp", ".ts"],
        LocalizedMetadata: new Dictionary<string, ApplicationLocalizedMetadata>
        {
            ["en-US"] = new("Video Player", "VLC-based remote video player for Windows"),
            ["zh-CN"] = new("视频播放器", "基于 VLC 的 Windows 远程视频播放器"),
            ["ja-JP"] = new("ビデオ プレーヤー", "Windows 向け VLC ベースのリモート ビデオ プレーヤー"),
        });

    public Task ActivateAsync(IExternalAppContext context, CancellationToken cancellationToken = default) =>
        ShowAsync(context, null, cancellationToken);

    public Task OpenFileAsync(IExternalAppContext context, string path, CancellationToken cancellationToken = default) =>
        ShowAsync(context, path, cancellationToken);

    private Task ShowAsync(IExternalAppContext context, string? path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var localizer = new VideoPlayerLocalizer(context.SystemLanguage);
        var host = new ContentControl
        {
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
        };
        var window = context.Windows.ShowWindow(localizer.Get("app.name", "Video Player"), host,
            new RemoteRect(130, 80, 960, 640), Manifest.IconGlyph);
        BindWindowTitle(window, localizer);

        async Task<ServerFilePickResult> PickAsync()
        {
            var permission = context.Permissions.GetStatus(AppPermissions.ServerFilesRead);
            if (permission == AppPermissionStatus.Undecided)
                permission = await context.Permissions.RequestAsync(AppPermissions.ServerFilesRead, window.Closed);
            if (permission != AppPermissionStatus.Granted) return new(AppCapabilityResult.PermissionDenied);
            window.Closed.ThrowIfCancellationRequested();
            if (!context.ServerConnection.IsCurrent) return new(AppCapabilityResult.Unavailable);
            if (!string.IsNullOrWhiteSpace(path))
            {
                var initial = path;
                path = null;
                return new(AppCapabilityResult.Succeeded, initial);
            }
            return await context.ServerFiles.PickAsync(window, new ServerFilePickerOptions(
                localizer.Get("command.open", "Open video"), ServerFilePickerMode.OpenFile,
                [new ServerFilePickerFilter(localizer.Get("home.filter", "Videos"),
                    Manifest.SupportedFileExtensions!.Select(extension => "*" + extension).ToArray())]));
        }

        var preferences = new VideoPlayerViewModel.WindowPreferences();
        VideoPlayerWindowLifetime? current = null;
        VideoPlayerHomeViewModel home = null!;
        home = new VideoPlayerHomeViewModel(localizer, context.ServerConnection, PickAsync,
            context.Permissions.OpenSettingsAsync, Play);

        void Play(string file)
        {
            if (window.Closed.IsCancellationRequested) return;
            var playback = new LibVlcPlaybackService();
            var model = new VideoPlayerViewModel(context.Media, file, playback, localizer) { Picker = home, Preferences = preferences };
            var view = new VideoPlayerView { DataContext = model };
            current?.Dispose();
            current = new VideoPlayerWindowLifetime(window.Window, playback, model,
                view.VideoSurface, context.ServerConnection, window.Closed);
            host.Content = view;
        }

        host.Content = new VideoPlayerHomeView { DataContext = home };
        void ReleasePlayback()
        {
            var lifetime = current;
            current = null;
            lifetime?.Dispose();
        }

        // Closed is signalled after the native child has been detached. Stop VLC first
        // on ordinary closes, keeping the token callback for forced teardown.
        window.Window.CanCloseAsync = () =>
        {
            ReleasePlayback();
            return Task.FromResult(true);
        };
        window.Closed.Register(() =>
        {
            window.Window.CanCloseAsync = null;
            ReleasePlayback();
            home.Dispose();
        });
        return string.IsNullOrWhiteSpace(path) ? Task.CompletedTask : home.OpenCommand.ExecuteAsync(null);
    }

    private static void BindWindowTitle(IExternalAppWindowHandle window, VideoPlayerLocalizer localizer)
    {
        EventHandler refreshTitle = (_, _) => window.Window.Title = localizer.Get("app.name", "Video Player");
        localizer.LanguageChanged += refreshTitle;
        window.Closed.Register(() =>
        {
            localizer.LanguageChanged -= refreshTitle;
            localizer.Dispose();
        });
    }
}
