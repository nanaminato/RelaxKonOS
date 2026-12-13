using Avalonia;
using Avalonia.Controls;

namespace RelaxKonOS.UI;

/// <summary>Hides a native child window while managed desktop content covers its host.</summary>
public sealed class NativeSurfaceLayer : Decorator
{
    public static readonly AttachedProperty<bool> FlyoutOpenProperty =
        AvaloniaProperty.RegisterAttached<NativeSurfaceLayer, StyledElement, bool>("FlyoutOpen", inherits: true);
    public static readonly AttachedProperty<bool> HostOverlayOpenProperty =
        AvaloniaProperty.RegisterAttached<NativeSurfaceLayer, StyledElement, bool>("HostOverlayOpen", inherits: true);

    public static bool GetFlyoutOpen(StyledElement host) => host.GetValue(FlyoutOpenProperty);
    public static void SetFlyoutOpen(StyledElement host, bool value) => host.SetValue(FlyoutOpenProperty, value);
    public static bool GetHostOverlayOpen(StyledElement host) => host.GetValue(HostOverlayOpenProperty);
    public static void SetHostOverlayOpen(StyledElement host, bool value) => host.SetValue(HostOverlayOpenProperty, value);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == FlyoutOpenProperty || change.Property == HostOverlayOpenProperty)
            IsVisible = !GetFlyoutOpen(this) && !GetHostOverlayOpen(this);
    }
}
