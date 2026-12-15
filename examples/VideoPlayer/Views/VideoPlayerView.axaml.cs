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
        VideoPlayerHomeView.RestorePickerFocus(this, OpenAnotherVideo, VideoPermissions);
        var rates = new MenuFlyout();
        PlaybackSpeed.Flyout = rates;
        PlaybackSpeed.PropertyChanged += (_, change) =>
        {
            if (change.Property == IsEnabledProperty && !PlaybackSpeed.IsEnabled && rates.IsOpen)
                rates.Hide();
        };
        void CancelSpeedMenu()
        {
            rates.Hide();
            PlaybackSpeed.Focus(NavigationMethod.Directional);
        }
        foreach (var speed in VideoPlayerViewModel.Speeds)
        {
            var option = new MenuItem
            {
                Header = $"{speed:0.##}×", ToggleType = MenuItemToggleType.Radio, Tag = speed
            };
            option.AddHandler(KeyDownEvent, (_, e) =>
            {
                if (!rates.IsOpen || !(e.KeyModifiers == KeyModifiers.None && e.Key is Key.Escape or Key.BrowserBack ||
                    e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.Left)) return;
                e.Handled = true;
                CancelSpeedMenu();
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            option.AddHandler(PointerPressedEvent, (_, e) =>
            {
                if (!rates.IsOpen || e.KeyModifiers != KeyModifiers.None ||
                    e.GetCurrentPoint(option).Properties.PointerUpdateKind != PointerUpdateKind.XButton1Pressed) return;
                e.Handled = true;
                CancelSpeedMenu();
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            option.Click += (_, _) =>
            {
                if (DataContext is VideoPlayerViewModel current) current.ChangeSpeed(speed);
            };
            rates.Items.Add(option);
        }
        rates.Opening += (_, _) =>
        {
            if (DataContext is not VideoPlayerViewModel current) return;
            foreach (var item in rates.Items.OfType<MenuItem>()) item.IsChecked = Equals(item.Tag, current.Speed);
        };
        rates.Opened += (_, _) =>
        {
            var selected = rates.Items.OfType<MenuItem>().FirstOrDefault(item => item.IsChecked);
            if (selected is null) return;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (rates.IsOpen) selected.Focus(NavigationMethod.Directional);
            }, Avalonia.Threading.DispatcherPriority.Loaded);
        };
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
        Timeline.LostFocus += (_, _) =>
        {
            if (!Timeline.IsKeyboardFocusWithin) Finish(false);
        };
        Timeline.PointerCaptureLost += (_, e) =>
        {
            if (e.Pointer == scrubbing) Finish(false);
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!e.Handled && !rates.IsOpen && e.KeyModifiers == KeyModifiers.None &&
                DataContext is VideoPlayerViewModel { CanSeek: true } video)
            {
                var digit = e.Key switch
                {
                    >= Key.D0 and <= Key.D9 => e.Key - Key.D0,
                    >= Key.NumPad0 and <= Key.NumPad9 => e.Key - Key.NumPad0,
                    _ => -1
                };
                if (digit >= 0)
                {
                    Finish(false);
                    video.Position = video.Duration * digit / 10;
                    e.Handled = true;
                    return;
                }
            }
            // Handle rate shortcuts before a focused timeline or volume slider can move.
            if (DataContext is VideoPlayerViewModel { CanChangeSpeed: true } current &&
                !rates.IsOpen && scrubbing is null)
            {
                if (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && e.Key is Key.Up or Key.Down)
                {
                    current.StepSpeed(e.Key == Key.Up);
                    e.Handled = true;
                    return;
                }
                if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.D0 or Key.NumPad0)
                {
                    current.ChangeSpeed(1f);
                    e.Handled = true;
                    return;
                }
            }
            if (scrubbing is null) return;
            if (e.Key == Key.Escape)
            {
                Finish(false);
                e.Handled = true;
            }
            else if (e.KeyModifiers == KeyModifiers.None && Timeline.IsKeyboardFocusWithin &&
                     e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)
            {
                // Let the slider seek from the actual playback time.
                Finish(false);
            }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        void CancelPreview() => Finish(false);
        DataContextChanged += (_, _) =>
        {
            Finish(false);
            if (model != null)
            {
                model.PlaybackStopped -= FocusReplay;
                model.PreviewCancelled -= CancelPreview;
            }
            model = DataContext as VideoPlayerViewModel;
            if (model != null)
            {
                model.PlaybackStopped += FocusReplay;
                model.PreviewCancelled += CancelPreview;
            }
        };
        PlaybackActions.Classes.Set("compact", true);
        SizeChanged += (_, e) =>
        {
            // The compact controls need 200 DIP, sound needs 228, and the panel has 28 DIP of padding.
            // Keep the video viewport stable when only the window height changes.
            var narrow = e.NewSize.Width < 280;
            Classes.Set("narrow", narrow);
            TimeControls.ColumnSpacing = narrow ? 2 : 6;
            var inline = e.NewSize.Width >= 480;
            PlaybackActions.Classes.Set("compact", e.NewSize.Width < 768);
            SoundControls.Width = inline ? 228 : double.NaN;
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
