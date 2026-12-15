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

    public static readonly StyledProperty<string> FullDateTextProperty =
        AvaloniaProperty.Register<TrayDateLabel, string>(nameof(FullDateText), "—");
    public static readonly StyledProperty<string> HostZoneTextProperty =
        AvaloniaProperty.Register<TrayDateLabel, string>(nameof(HostZoneText), string.Empty);

    public string FullDateText { get => GetValue(FullDateTextProperty); set => SetValue(FullDateTextProperty, value); }
    public string HostZoneText { get => GetValue(HostZoneTextProperty); set => SetValue(HostZoneTextProperty, value); }
    public string DateText { get => GetValue(DateTextProperty); set => SetValue(DateTextProperty, value); }
    public string CompactDateText { get => GetValue(CompactDateTextProperty); set => SetValue(CompactDateTextProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        var property = change.Property;
        if (property == FullDateTextProperty || property == HostZoneTextProperty)
        {
            UpdateTip();
            return;
        }
        if (property != DateTextProperty && property != CompactDateTextProperty && property != MaxWidthProperty &&
            property != FontFamilyProperty && property != FontSizeProperty && property != FontWeightProperty &&
            property != FontStyleProperty && property != FontStretchProperty && property != FlowDirectionProperty) return;

        var date = DateText ?? "—";
        var measured = new FormattedText(date, CultureInfo.CurrentCulture, FlowDirection,
            new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), FontSize, Foreground);
        Text = measured.Width > MaxWidth ? CompactDateText : date;
        UpdateTip();
    }

    private void UpdateTip()
    {
        var full = string.IsNullOrWhiteSpace(FullDateText) || FullDateText == "—" ? DateText : FullDateText;
        var tip = full;
        if (Text != DateText && DateText != full && DateText != "—" && !string.IsNullOrWhiteSpace(DateText))
            tip += Environment.NewLine + DateText;
        if (!string.IsNullOrWhiteSpace(HostZoneText)) tip += Environment.NewLine + HostZoneText;
        ToolTip.SetTip(this, tip);
    }
}
