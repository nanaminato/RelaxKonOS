using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace RelaxKonOS.Shell;

/// <summary>Tracks a desktop selection in content coordinates while the viewport scrolls.</summary>
public sealed class DesktopMarquee
{
    private readonly Control _area;
    private readonly ScrollViewer _scroll;
    private readonly Border _rectangle;
    private readonly Action<Rect> _select;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private IPointer? _pointer;
    private Point _press;
    private Point _position;
    private double _initialOffset;

    public DesktopMarquee(Control area, ScrollViewer scroll, Border rectangle, Action<Rect> select)
    {
        _area = area;
        _scroll = scroll;
        _rectangle = rectangle;
        _select = select;
        _timer.Tick += (_, _) => Scroll();
        scroll.ScrollChanged += (_, _) => { if (_rectangle.IsVisible && _pointer != null) Update(); };
        area.PointerMoved += Move;
        area.PointerReleased += (_, e) =>
        {
            if (_pointer != e.Pointer) return;
            Finish();
            e.Handled = true;
        };
        area.PointerCaptureLost += (_, e) => { if (e.Pointer == _pointer) Finish(); };
        area.DetachedFromVisualTree += (_, _) => Finish();
    }

    public void Begin(PointerPressedEventArgs e)
    {
        _press = _position = e.GetPosition(_area);
        _initialOffset = _scroll.Offset.X;
        _pointer = e.Pointer;
        _pointer.Capture(_area);
        e.Handled = true;
    }

    public void Finish()
    {
        _timer.Stop();
        _rectangle.IsVisible = false;
        var pointer = _pointer;
        _pointer = null;
        if (pointer?.Captured == _area) pointer.Capture(null);
    }

    private void Move(object? sender, PointerEventArgs e)
    {
        if (_pointer != e.Pointer) return;
        _position = e.GetPosition(_area);
        if (!_rectangle.IsVisible && Math.Abs(_position.X - _press.X) < 4 && Math.Abs(_position.Y - _press.Y) < 4) return;
        _rectangle.IsVisible = true;
        Update();
        if (Direction() == 0) _timer.Stop();
        else if (!_timer.IsEnabled) _timer.Start();
        e.Handled = true;
    }

    private int Direction()
    {
        if (_scroll.TranslatePoint(default, _area) is not { } origin || _scroll.Viewport.Width <= 0) return 0;
        var x = _position.X - origin.X;
        var edge = Math.Min(20, _scroll.Viewport.Width / 4);
        if (x < edge && _scroll.Offset.X > 0) return -1;
        if (x > _scroll.Viewport.Width - edge && _scroll.Offset.X < _scroll.Extent.Width - _scroll.Viewport.Width) return 1;
        return 0;
    }

    private void Scroll()
    {
        var direction = Direction();
        if (direction == 0 || _pointer?.Captured != _area) _timer.Stop();
        else _scroll.Offset = new Vector(_scroll.Offset.X + direction * 16, _scroll.Offset.Y);
    }

    private void Update()
    {
        var anchor = new Point(_press.X + _initialOffset - _scroll.Offset.X, _press.Y);
        // Pointer capture can report positions beyond the visible desktop. Only select
        // newly exposed columns as the viewport actually scrolls over them.
        if (_scroll.TranslatePoint(default, _area) is not { } origin) return;
        var end = new Point(Math.Clamp(_position.X, origin.X, origin.X + _scroll.Viewport.Width), _position.Y);
        var bounds = new Rect(anchor, end).Normalize();
        Canvas.SetLeft(_rectangle, bounds.X);
        Canvas.SetTop(_rectangle, bounds.Y);
        _rectangle.Width = bounds.Width;
        _rectangle.Height = bounds.Height;
        _select(bounds);
    }
}
