using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace RelaxKonOS.Shell;

/// <summary>Keyboard focus for column-major desktop icons, including mirrored desktops.</summary>
public sealed class DesktopIconNavigation
{
    private (int Row, int Rows, int Count)? _preferredRow;

    public DesktopIconNavigation(Control owner)
    {
        owner.LostFocus += (_, _) => _preferredRow = null;
        owner.SizeChanged += (_, _) => _preferredRow = null;
        owner.AddHandler(InputElement.PointerPressedEvent, (_, _) => _preferredRow = null, RoutingStrategies.Tunnel);
    }

    public int Move(Panel panel, int index, Key key, bool fromRight = false)
    {
        var cells = panel.Children;
        if (index < 0 || index >= cells.Count) return -1;
        var rows = 1;
        while (rows < cells.Count && Math.Abs(cells[rows].Bounds.X - cells[0].Bounds.X) < 1) rows++;
        var row = index % rows;
        var horizontal = key is Key.Left or Key.Right or Key.PageUp or Key.PageDown;
        if (!horizontal) _preferredRow = null;
        var preferred = _preferredRow is { } saved && saved.Rows == rows && saved.Count == cells.Count &&
            index == cells.Count - 1 ? saved.Row : row;
        int target;
        if (horizontal)
        {
            var step = 1;
            var page = key is Key.PageUp or Key.PageDown;
            if (page && rows < cells.Count && panel.FindAncestorOfType<ScrollViewer>() is { } scroll)
            {
                var pitch = Math.Abs(cells[rows].Bounds.X - cells[0].Bounds.X);
                step = Math.Max(1, (int)(scroll.Viewport.Width / pitch) - 1);
            }
            var forward = page ? key == Key.PageDown : key == (fromRight ? Key.Left : Key.Right);
            var column = index / rows + (forward ? step : -step);
            var last = (cells.Count - 1) / rows;
            if (!page && (column < 0 || column > last)) return -1;
            target = Math.Min(Math.Clamp(column, 0, last) * rows + preferred, cells.Count - 1);
        }
        else
        {
            target = key switch
            {
                Key.Home => 0,
                Key.End => cells.Count - 1,
                Key.Up when row > 0 => index - 1,
                Key.Down when row + 1 < rows => index + 1,
                _ => -1
            };
        }
        if (target < 0 || target >= cells.Count ||
            cells[target].GetVisualDescendants().OfType<Button>().FirstOrDefault() is not { } button ||
            !button.Focus(NavigationMethod.Directional)) return -1;
        // Focus changes synchronously clear the previous preference.
        _preferredRow = horizontal && target % rows != preferred ? (preferred, rows, cells.Count) : null;
        button.BringIntoView();
        return target;
    }
}
