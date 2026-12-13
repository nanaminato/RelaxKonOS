using Avalonia.Controls;
using LibVLCSharp.Avalonia;

namespace RelaxKonOS.Examples.VideoPlayer.Views;

public partial class VideoPlayerView : UserControl
{
    public VideoPlayerView()
    {
        InitializeComponent();
        PlaybackActions.Classes.Set("compact", true);
        SizeChanged += (_, e) => PlaybackActions.Classes.Set("compact", e.NewSize.Width < 540);
    }

    public VideoView VideoSurface => PlayerSurface;
}
