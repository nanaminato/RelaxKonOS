using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace RelaxKonOS.Shell;

/// <summary>Shows the configured server date when it fits the tray's width budget.</summary>
public sealed class TrayDateLabel : TextBlock
{
    protected override Type StyleKeyOverride => typeof(TextBlock);

    public static readonly StyledProperty<string> DateTextProperty =
        AvaloniaProperty.Register<TrayDateLabel, string>(nameof(DateText), "—");
    public static readonly StyledProperty<string> CompactDateTextProperty =
        AvaloniaProperty.Register<TrayDateLabel, string>(nameof(CompactDateText), "—");

    public string DateText { get => GetValue(DateTextProperty); set => SetValue(DateTextProperty, value); }
    public string CompactDateText { get => GetValue(CompactDateTextProperty); set => SetValue(CompactDateTextProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        var property = change.Property;
        if (property != DateTextProperty && property != CompactDateTextProperty && property != MaxWidthProperty &&
            property != FontFamilyProperty && property != FontSizeProperty && property != FontWeightProperty &&
            property != FontStyleProperty && property != FontStretchProperty && property != FlowDirectionProperty) return;

        var date = DateText ?? "—";
        var measured = new FormattedText(date, CultureInfo.CurrentCulture, FlowDirection,
            new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), FontSize, Foreground);
        Text = measured.Width > MaxWidth ? CompactDateText : date;
    }
}
