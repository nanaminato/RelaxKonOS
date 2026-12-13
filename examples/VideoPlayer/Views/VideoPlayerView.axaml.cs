using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using RelaxKonOS.Examples.VideoPlayer.ViewModels;
using LibVLCSharp.Avalonia;

namespace RelaxKonOS.Examples.VideoPlayer.Views;

public partial class VideoPlayerView : UserControl
{
    public VideoPlayerView()
    {
        InitializeComponent();
        VideoPlayerViewModel? model = null;
        IPointer? scrubbing = null;
        void Finish(bool commit)
        {
            if (scrubbing is not { } pointer) return;
            scrubbing = null;
            model?.EndPreview(commit);
            if (!commit && (pointer.Captured == Timeline ||
                pointer.Captured is Avalonia.Visual target && Timeline.IsVisualAncestorOf(target)))
                pointer.Capture(null);
        }
        Timeline.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (model?.CanSeek != true || scrubbing != null ||
                e.GetCurrentPoint(Timeline).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;
            scrubbing = e.Pointer;
            model.BeginPreview();
            Timeline.Focus();
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Timeline.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (e.Pointer == scrubbing && e.InitialPressMouseButton == MouseButton.Left) Finish(true);
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Timeline.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsEnabledProperty && !Timeline.IsEnabled) Finish(false);
        };
        Timeline.PointerCaptureLost += (_, e) =>
        {
            if (e.Pointer == scrubbing) Finish(false);
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape || scrubbing is null) return;
            Finish(false);
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        DataContextChanged += (_, _) =>
        {
            Finish(false);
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
