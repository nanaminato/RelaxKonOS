using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace RelaxKonOS.Shell;

/// <summary>Decorates a shortcut whose accessible name already describes the application state.</summary>
public sealed class DesktopAvailabilityBadge : Border
{
    public static readonly StyledProperty<bool> CanOpenProperty =
        AvaloniaProperty.Register<DesktopAvailabilityBadge, bool>(nameof(CanOpen));

    static DesktopAvailabilityBadge()
    {
        CanOpenProperty.Changed.AddClassHandler<DesktopAvailabilityBadge>((badge, _) => badge.Child?.InvalidateVisual());
        BorderBrushProperty.Changed.AddClassHandler<DesktopAvailabilityBadge>((badge, _) => badge.Child?.InvalidateVisual());
    }

    public bool CanOpen
    {
        get => GetValue(CanOpenProperty);
        set => SetValue(CanOpenProperty, value);
    }

    public DesktopAvailabilityBadge()
    {
        Width = Height = 16;
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Top;
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(8);
        Child = new Symbol(this);
    }

    private sealed class Symbol(DesktopAvailabilityBadge badge) : Control
    {
        public override void Render(DrawingContext context)
        {
            if (badge.BorderBrush is not { } ink) return;
            // An openable app can still be stopped. Show information, not a success tick.
            context.DrawEllipse(ink, null, new Point(7, badge.CanOpen ? 3.5 : 10.5), 1.2, 1.2);
            context.FillRectangle(ink, new Rect(6, badge.CanOpen ? 6 : 2.5, 2, 5.5));
        }
    }
}
