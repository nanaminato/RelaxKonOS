using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace RelaxKonOS.Client.Views.Shell;

/// <summary>Keep the full title whenever it fits. A search match takes precedence over a folder excerpt.</summary>
public sealed class WindowPathLabel : TextBlock
{
    protected override Type StyleKeyOverride => typeof(TextBlock);

    public static readonly StyledProperty<string?> FullTitleProperty =
        AvaloniaProperty.Register<WindowPathLabel, string?>(nameof(FullTitle));
    public static readonly StyledProperty<string?> ExcerptProperty =
        AvaloniaProperty.Register<WindowPathLabel, string?>(nameof(Excerpt));
    public static readonly StyledProperty<string?> MatchProperty =
        AvaloniaProperty.Register<WindowPathLabel, string?>(nameof(Match));

    public string? FullTitle { get => GetValue(FullTitleProperty); set => SetValue(FullTitleProperty, value); }
    public string? Excerpt { get => GetValue(ExcerptProperty); set => SetValue(ExcerptProperty, value); }
    public string? Match { get => GetValue(MatchProperty); set => SetValue(MatchProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        var property = change.Property;
        if (property != FullTitleProperty && property != MatchProperty && property != ExcerptProperty &&
            property != BoundsProperty && property != FontSizeProperty && property != FontWeightProperty &&
            property != FontFamilyProperty && property != FontStyleProperty && property != FontStretchProperty &&
            property != FlowDirectionProperty) return;

        var text = Match ?? FullTitle;
        if (Match is null && Excerpt is { } excerpt && text is not null && Bounds.Width > 0)
        {
            var measured = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection,
                new Typeface(FontFamily, FontStyle, FontWeight, FontStretch), FontSize, Foreground);
            if (measured.Width > Bounds.Width) text = excerpt;
        }
        Text = text;
    }
}
