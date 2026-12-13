using Avalonia.Controls;
using Avalonia.Input;
using RelaxKonOS.Examples.VideoPlayer.ViewModels;
using LibVLCSharp.Avalonia;

namespace RelaxKonOS.Examples.VideoPlayer.Views;

public partial class VideoPlayerView : UserControl
{
    public VideoPlayerView()
    {
        InitializeComponent();
        VideoPlayerViewModel? model = null;
        DataContextChanged += (_, _) =>
        {
            if (model != null) model.PlaybackStopped -= FocusReplay;
            model = DataContext as VideoPlayerViewModel;
            if (model != null) model.PlaybackStopped += FocusReplay;
        };
        PlaybackActions.Classes.Set("compact", true);
        SizeChanged += (_, e) =>
        {
            var shortWindow = e.NewSize.Height < 300;
            var inline = e.NewSize.Width >= 800 || (shortWindow && e.NewSize.Width >= 480);
            PlaybackActions.Classes.Set("compact", e.NewSize.Width < 540 || (inline && e.NewSize.Width < 800));
            Grid.SetColumn(SoundControls, inline ? 1 : 0);
            Grid.SetRow(SoundControls, inline ? 0 : 1);
        };
    }

    private void FocusReplay()
    {
        if (Timeline.IsFocused || SkipForward.IsFocused || SkipBackward.IsFocused || StopVideo.IsFocused)
            PlayPause.Focus(NavigationMethod.Directional);
    }

    public VideoView VideoSurface => PlayerSurface;
}
