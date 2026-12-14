using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Input;
using RelaxKonOS.UI.Themes;

namespace RelaxKonOS.Examples.ServerMonitor.Controls;

/// <summary>Presentation-only line chart bound to an observable metric history.</summary>
public sealed class HistoryChart : Control
{
    public static readonly StyledProperty<IEnumerable<double?>?> ValuesProperty =
        AvaloniaProperty.Register<HistoryChart, IEnumerable<double?>?>(nameof(Values));

    public static readonly StyledProperty<Color> LineColorProperty =
        AvaloniaProperty.Register<HistoryChart, Color>(nameof(LineColor), Colors.Transparent);

    public static readonly StyledProperty<double> MaximumProperty =
        AvaloniaProperty.Register<HistoryChart, double>(nameof(Maximum), 100);

    public static readonly StyledProperty<int> SampleIndexProperty =
        AvaloniaProperty.Register<HistoryChart, int>(nameof(SampleIndex), -1);

    public int SampleIndex
    {
        get => GetValue(SampleIndexProperty);
        set => SetValue(SampleIndexProperty, value);
    }

    private INotifyCollectionChanged? _observableValues;

    // Leave room for the selection marker at both endpoints and at zero or full scale.
    private Rect PlotBounds => new Rect(Bounds.Size).Deflate(6);

    static HistoryChart()
    {
        AffectsRender<HistoryChart>(MaximumProperty, LineColorProperty, SampleIndexProperty, IsFocusedProperty);
        ValuesProperty.Changed.AddClassHandler<HistoryChart>((chart, change) =>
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

    public HistoryChart()
    {
        Height = 128;
        Focusable = true;
        IPointer? drag = null;
        void StopDrag()
        {
            if (drag?.Captured == this) drag.Capture(null);
            drag = null;
        }
        void Inspect(PointerEventArgs e)
        {
            var count = Values?.Count() ?? 0;
            if (count == 0) return;
            var plot = PlotBounds;
            var fraction = Math.Clamp((e.GetPosition(this).X - plot.Left) / Math.Max(1, plot.Width), 0, 1);
            SetCurrentValue(SampleIndexProperty, (int)Math.Round(fraction * (count - 1)));
            e.Handled = true;
        }
        PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || Values?.Any() != true) return;
            Focus();
            if (e.Pointer.Type == PointerType.Mouse)
            {
                drag = e.Pointer;
                drag.Capture(this);
            }
            Inspect(e);
        };
        PointerMoved += (_, e) =>
        {
            if (e.Pointer == drag && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) Inspect(e);
        };
        PointerReleased += (_, e) =>
        {
            if (e.Pointer != drag || e.InitialPressMouseButton != MouseButton.Left) return;
            StopDrag();
            e.Handled = true;
        };
        PointerCaptureLost += (_, e) => { if (e.Pointer == drag) drag = null; };
        LostFocus += (_, _) => StopDrag();
        KeyDown += (_, e) =>
        {
            if (Values is not { } history) return;
            if (e.KeyModifiers is KeyModifiers.Control or KeyModifiers.Meta && e.Key is Key.Left or Key.Right)
            {
                var samples = history as IReadOnlyList<double?> ?? history.ToArray();
                var step = e.Key == Key.Left ? -1 : 1;
                var start = SampleIndex < 0 && step < 0 ? samples.Count : SampleIndex;
                StopDrag();
                for (var i = start + step; i >= 0 && i < samples.Count; i += step)
                {
                    if (samples[i] is not double value || !double.IsFinite(value)) continue;
                    SetCurrentValue(SampleIndexProperty, i);
                    break;
                }
                e.Handled = true;
                return;
            }
            if (e.KeyModifiers != KeyModifiers.None) return;
            var last = history.Count() - 1;
            if (last < 0) return;
            var page = Math.Max(1, (last + 9) / 10);
            var next = e.Key switch
            {
                Key.Enter => LatestPeakIndex(history),
                Key.Home => 0,
                Key.End => last,
                Key.PageUp => SampleIndex < 0 ? last : Math.Max(0, SampleIndex - page),
                Key.PageDown => SampleIndex < 0 ? 0 : Math.Min(last, SampleIndex + page),
                Key.Left => SampleIndex < 0 ? last : Math.Max(0, SampleIndex - 1),
                Key.Right => Math.Min(last, SampleIndex + 1),
                Key.Escape when SampleIndex >= 0 => -1,
                _ => (int?)null
            };
            if (next is null) return;
            StopDrag();
            SetCurrentValue(SampleIndexProperty, next.Value);
            e.Handled = true;
        };
    }

    public void TogglePeak()
    {
        var next = SampleIndex >= 0 ? -1 : Values is null ? null : LatestPeakIndex(Values);
        if (next is null) return;
        Focus(NavigationMethod.Pointer);
        SetCurrentValue(SampleIndexProperty, next.Value);
    }

    private static int? LatestPeakIndex(IEnumerable<double?> history)
    {
        int? peakIndex = null;
        var peak = double.NegativeInfinity;
        var index = 0;
        foreach (var sample in history)
        {
            if (sample is double value && double.IsFinite(value) && value >= peak)
            {
                peak = value;
                peakIndex = index;
            }
            index++;
        }
        return peakIndex;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var rect = PlotBounds;
        var border = new Pen(ThemeResources.Brush(IsFocused ? "FocusRingBrush" : "BorderDefaultBrush"));
        context.DrawRectangle(ThemeResources.Brush("SurfaceRaisedBrush"), border, new Rect(Bounds.Size).Deflate(1));
        if (rect.Width <= 1 || rect.Height <= 1)
            return;

        var grid = new Pen(ThemeResources.Brush("ChartGridLineBrush"));
        for (var row = 1; row < 4; row++)
        {
            var y = rect.Top + rect.Height * row / 4;
            context.DrawLine(grid, new Point(rect.Left, y), new Point(rect.Right, y));
        }

        var values = Values?.ToArray() ?? [];
        if (values.Length == 0)
            return;
        if (SampleIndex >= 0 && SampleIndex < values.Length)
        {
            var x = rect.Left + rect.Width * SampleIndex / Math.Max(values.Length - 1, 1);
            context.DrawLine(new Pen(ThemeResources.Brush("TextPrimaryBrush")), new Point(x, rect.Top), new Point(x, rect.Bottom));
        }
        var maximum = Math.Max(Maximum, 1);
        var lineBrush = LineColor == Colors.Transparent ? ThemeResources.Brush("ChartSeries1Brush") : new SolidColorBrush(LineColor);
        var line = new Pen(lineBrush, 2);
        for (var index = 0; index < values.Length; index++)
        {
            if (values[index] is null) continue;
            var point = ToPoint(index, values, rect, maximum);
            if (index > 0 && values[index - 1] is not null)
                context.DrawLine(line, ToPoint(index - 1, values, rect, maximum), point);
            else if (index + 1 == values.Length || values[index + 1] is null)
                context.DrawEllipse(lineBrush, null, point, 2, 2);
        }
        if (SampleIndex >= 0 && SampleIndex < values.Length && values[SampleIndex] is double selected && double.IsFinite(selected))
        {
            var point = ToPoint(SampleIndex, values, rect, maximum);
            context.DrawEllipse(lineBrush, new Pen(ThemeResources.Brush("SurfaceRaisedBrush"), 1.5), point, 3.5, 3.5);
        }
    }

    private void OnValuesChanged(IEnumerable<double?>? oldValue, IEnumerable<double?>? newValue)
    {
        if (_observableValues is not null)
            _observableValues.CollectionChanged -= OnCollectionChanged;
        _observableValues = newValue as INotifyCollectionChanged;
        if (_observableValues is not null)
            _observableValues.CollectionChanged += OnCollectionChanged;
        InvalidateVisual();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs args) => InvalidateVisual();

    private static Point ToPoint(int index, IReadOnlyList<double?> values, Rect rect, double maximum)
    {
        var x = rect.Left + rect.Width * index / Math.Max(values.Count - 1, 1);
        var ratio = Math.Clamp(values[index]!.Value / maximum, 0, 1);
        return new Point(x, rect.Bottom - rect.Height * ratio);
    }
}
