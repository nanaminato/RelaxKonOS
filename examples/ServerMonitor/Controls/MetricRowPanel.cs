using Avalonia;
using Avalonia.Controls;

namespace RelaxKonOS.Examples.ServerMonitor.Controls;

/// <summary>Keep the reading right-aligned when it fits beside the device name.</summary>
public sealed class MetricRowPanel : Panel
{
    private const double Gap = 12;
    private const double RowGap = 3;

    private bool Fits(double width) =>
        Children[0].DesiredSize.Width + Gap + Children[1].DesiredSize.Width <= width;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count != 2) return default;
        foreach (var child in Children) child.Measure(availableSize);
        var name = Children[0].DesiredSize;
        var reading = Children[1].DesiredSize;
        return Fits(availableSize.Width)
            ? new Size(name.Width + Gap + reading.Width, Math.Max(name.Height, reading.Height))
            : new Size(Math.Max(name.Width, reading.Width), name.Height + RowGap + reading.Height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count != 2) return finalSize;
        var name = Children[0].DesiredSize;
        var reading = Children[1].DesiredSize;
        Children[0].Arrange(new Rect(0, 0, name.Width, name.Height));
        var origin = Fits(finalSize.Width)
            ? new Point(finalSize.Width - reading.Width, 0)
            : new Point(0, name.Height + RowGap);
        Children[1].Arrange(new Rect(origin, reading));
        return finalSize;
    }
}
