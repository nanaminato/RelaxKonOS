using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using RelaxKonOS.Shell;

namespace RelaxKonOS.Client.Views.Shell;

/// <summary>Desktop column ordering, mirrored for macOS without mirroring labels or artwork.</summary>
internal sealed class DesktopIconPanel(bool fromRight) : Panel
{
    public DesktopSelectionRange<object> SelectionRange { get; } = new();
    internal const double CellWidth = 102;
    private const double CellHeight = 104;

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children) child.Measure(new Size(CellWidth, CellHeight));
        var rows = Rows(availableSize.Height);
        var columns = (int)Math.Ceiling((double)Children.Count / rows);
        return new Size(double.IsFinite(availableSize.Width) ? availableSize.Width : columns * CellWidth,
            double.IsFinite(availableSize.Height) ? availableSize.Height : Children.Count * CellHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var rows = Rows(finalSize.Height);
        for (var index = 0; index < Children.Count; index++)
        {
            var column = index / rows;
            var x = fromRight ? finalSize.Width - (column + 1) * CellWidth : column * CellWidth;
            Children[index].Arrange(new Rect(x, index % rows * CellHeight, CellWidth, CellHeight));
        }
        return finalSize;
    }

    public int Neighbor(int index, Key key)
    {
        var rows = Rows(Bounds.Height);
        var nextColumn = (index / rows + 1) * rows;
        var forward = nextColumn < Children.Count ? Math.Min(index + rows, Children.Count - 1) : -1;
        var next = key switch
        {
            Key.PageUp or Key.PageDown => LauncherInteraction.DesktopPageIndex(this, index, key),
            Key.Home => 0,
            Key.End => Children.Count - 1,
            Key.Up when index % rows > 0 => index - 1,
            Key.Down when index % rows < rows - 1 => index + 1,
            Key.Left => fromRight ? forward : index - rows,
            Key.Right => fromRight ? index - rows : forward,
            _ => -1
        };
        return next >= 0 && next < Children.Count ? next : -1;
    }

    private int Rows(double height) => double.IsFinite(height)
        ? Math.Max(1, (int)(height / CellHeight)) : Math.Max(1, Children.Count);
}
