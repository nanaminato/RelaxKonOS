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
        SizeChanged += (_, e) => PlaybackActions.Classes.Set("compact", e.NewSize.Width < 540);
    }

    private void FocusReplay()
    {
        if (Timeline.IsFocused || SkipForward.IsFocused || SkipBackward.IsFocused || StopVideo.IsFocused)
            PlayPause.Focus(NavigationMethod.Directional);
    }

    public VideoView VideoSurface => PlayerSurface;
}
