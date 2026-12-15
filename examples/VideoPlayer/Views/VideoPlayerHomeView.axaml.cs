using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace RelaxKonOS.Examples.VideoPlayer.Views;

public partial class VideoPlayerHomeView : UserControl
{
    public VideoPlayerHomeView()
    {
        InitializeComponent();
        RestorePickerFocus(this, OpenVideo, OpenPermissions);
    }

    internal static void RestorePickerFocus(UserControl view, Button open, Button settings)
    {
        Button? lastAction = null;
        view.GotFocus += (_, args) => lastAction = args.Source == open ? open : args.Source == settings ? settings : null;
        view.DetachedFromVisualTree += (_, _) => lastAction = null;
        foreach (var action in new[] { open, settings })
        {
            action.PropertyChanged += (_, change) =>
            {
                if (change.Property != IsEffectivelyEnabledProperty || !action.IsEffectivelyEnabled || action != lastAction) return;
                Dispatcher.UIThread.Post(() =>
                {
                    if (lastAction != action || !view.IsEffectivelyVisible || !action.IsEffectivelyEnabled ||
                        TopLevel.GetTopLevel(view) is not { } host || host.FocusManager?.GetFocusedElement() != null) return;
                    (action.IsEffectivelyVisible ? action : open).Focus(NavigationMethod.Tab);
                }, DispatcherPriority.Loaded);
            };
        }
    }
}
