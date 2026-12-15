using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Input;

namespace RelaxKonOS.App.TaskManager.Controls;

/// <summary>Small, dependency-free performance graph used by the task manager.</summary>
public sealed class PerformanceLineChart : Control
{
    public static readonly StyledProperty<IEnumerable<double?>?> ValuesProperty =
        AvaloniaProperty.Register<PerformanceLineChart, IEnumerable<double?>?>(nameof(Values));

    public static readonly StyledProperty<Color> LineColorProperty =
        AvaloniaProperty.Register<PerformanceLineChart, Color>(nameof(LineColor), Color.Parse("#0078D4"));

    public static readonly StyledProperty<double> MaximumProperty =
        AvaloniaProperty.Register<PerformanceLineChart, double>(nameof(Maximum), 100);

    private INotifyCollectionChanged? _observableValues;

    public static readonly StyledProperty<int> SampleIndexProperty =
        AvaloniaProperty.Register<PerformanceLineChart, int>(nameof(SampleIndex), -1);

    public int SampleIndex
    {
        get => GetValue(SampleIndexProperty);
        set => SetValue(SampleIndexProperty, value);
    }

    public PerformanceLineChart()
    {
        Focusable = true;
        IPointer? inspecting = null;
        void StopTracking()
        {
            if (inspecting?.Captured == this) inspecting.Capture(null);
            inspecting = null;
        }
        bool Inspect(PointerEventArgs e)
        {
            var count = Values?.Count() ?? 0;
            if (count == 0) return false;
            var fraction = Math.Clamp((e.GetPosition(this).X - 0.5) / Math.Max(1, Bounds.Width - 1), 0, 1);
            SetCurrentValue(SampleIndexProperty, (int)Math.Round(fraction * (count - 1)));
            return true;
        }
        LostFocus += (_, _) =>
        {
            StopTracking();
            SetCurrentValue(SampleIndexProperty, -1);
        };
        PointerPressed += (_, e) =>
        {
            if (inspecting != null || e.GetCurrentPoint(this).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed ||
                !Inspect(e)) return;
            Focus(NavigationMethod.Pointer);
            inspecting = e.Pointer;
            e.Pointer.Capture(this);
            e.Handled = true;
        };
        PointerMoved += (_, e) =>
        {
            if (e.Pointer != inspecting) return;
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) StopTracking();
            else e.Handled = Inspect(e);
        };
        PointerReleased += (_, e) =>
        {
            if (e.Pointer != inspecting || e.InitialPressMouseButton != MouseButton.Left) return;
            StopTracking();
            e.Handled = true;
        };
        PointerCaptureLost += (_, e) =>
        {
            if (e.Pointer == inspecting) inspecting = null;
        };
        KeyDown += (_, e) =>
        {
            if (e.KeyModifiers != KeyModifiers.None || Values is null) return;
            var last = Values.Count() - 1;
            if (last < 0) return;
            var next = e.Key switch
            {
                Key.Home => 0,
                Key.End => last,
                Key.Left => SampleIndex < 0 ? last : Math.Max(0, SampleIndex - 1),
                Key.Right => Math.Min(last, SampleIndex + 1),
                Key.Escape when SampleIndex >= 0 => -1,
                _ => (int?)null
            };
            if (next is null) return;
            StopTracking();
            SetCurrentValue(SampleIndexProperty, next.Value);
            e.Handled = true;
        };
    }

    static PerformanceLineChart()
    {
        AffectsRender<PerformanceLineChart>(LineColorProperty, MaximumProperty, SampleIndexProperty);
        ValuesProperty.Changed.AddClassHandler<PerformanceLineChart>((chart, change) =>
            chart.OnValuesChanged(change.OldValue as IEnumerable<double?>, change.NewValue as IEnumerable<double?>));
    }

    public IEnumerable<double?>? Values
    {
        get => GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public Color LineColor
    {
        get => GetValue(LineColorProperty);
        set => SetValue(LineColorProperty, value);
    }

    public double Maximum
    {
        get => GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var rect = new Rect(Bounds.Size).Deflate(0.5);
        if (rect.Width <= 1 || rect.Height <= 1) return;

        var lineBrush = new SolidColorBrush(LineColor);
        var gridBrush = new SolidColorBrush(Color.FromArgb(110, LineColor.R, LineColor.G, LineColor.B));
        var border = new Pen(lineBrush, 1);
        var grid = new Pen(gridBrush, 1);
        context.DrawRectangle(Brushes.Transparent, border, rect);

        for (var column = 1; column < 12; column++)
        {
            var x = rect.Left + rect.Width * column / 12;
            context.DrawLine(grid, new Point(x, rect.Top), new Point(x, rect.Bottom));
        }
        for (var row = 1; row < 6; row++)
        {
            var y = rect.Top + rect.Height * row / 6;
            context.DrawLine(grid, new Point(rect.Left, y), new Point(rect.Right, y));
        }

        var values = Values?.ToArray() ?? [];
        if (values.Length == 0) return;

        var maximum = Math.Max(Maximum, 1);
        var fill = new SolidColorBrush(Color.FromArgb(28, LineColor.R, LineColor.G, LineColor.B));
        var line = new Pen(lineBrush, 1.25);
        for (var start = 0; start < values.Length; start++)
        {
            if (values[start] is null) continue;
            var end = start;
            while (end + 1 < values.Length && values[end + 1] is not null) end++;
            var first = ToPoint(start, values, rect, maximum);
            if (end == start)
            {
                var radius = Math.Min(2, Math.Min(rect.Width, rect.Height) / 2);
                var center = new Point(
                    Math.Clamp(first.X, rect.Left + radius, rect.Right - radius),
                    Math.Clamp(first.Y, rect.Top + radius, rect.Bottom - radius));
                context.DrawEllipse(lineBrush, null, center, radius, radius);
                continue;
            }

            var geometry = new StreamGeometry();
            using (var figure = geometry.Open())
            {
                figure.BeginFigure(new Point(first.X, rect.Bottom), true);
                for (var index = start; index <= end; index++)
                    figure.LineTo(ToPoint(index, values, rect, maximum));
                figure.LineTo(new Point(ToPoint(end, values, rect, maximum).X, rect.Bottom));
                figure.EndFigure(true);
            }
            context.DrawGeometry(fill, null, geometry);
            for (var index = start + 1; index <= end; index++)
                context.DrawLine(line, ToPoint(index - 1, values, rect, maximum), ToPoint(index, values, rect, maximum));
            start = end;
        }
        if (SampleIndex >= 0 && SampleIndex < values.Length)
        {
            var x = values.Length == 1 ? rect.Right : rect.Left + rect.Width * SampleIndex / (values.Length - 1);
            x = Math.Clamp(x, rect.Left + 0.5, rect.Right - 0.5);
            context.DrawLine(new Pen(lineBrush, 2), new Point(x, rect.Top), new Point(x, rect.Bottom));
        }
    }

    private void OnValuesChanged(IEnumerable<double?>? oldValue, IEnumerable<double?>? newValue)
    {
        if (_observableValues is not null) _observableValues.CollectionChanged -= OnCollectionChanged;
        _observableValues = newValue as INotifyCollectionChanged;
        if (_observableValues is not null) _observableValues.CollectionChanged += OnCollectionChanged;
        InvalidateVisual();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => InvalidateVisual();

    private static Point ToPoint(int index, IReadOnlyList<double?> values, Rect rect, double maximum)
    {
        var x = values.Count == 1 ? rect.Right : rect.Left + rect.Width * index / (values.Count - 1);
        var ratio = Math.Clamp(values[index]!.Value / maximum, 0, 1);
        return new Point(x, rect.Bottom - rect.Height * ratio);
    }
}
