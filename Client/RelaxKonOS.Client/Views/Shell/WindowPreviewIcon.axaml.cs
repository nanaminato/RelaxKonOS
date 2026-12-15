using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace RelaxKonOS.Client.Views.Shell;

/// <summary>Visual identity for a window whose surface cannot be captured.</summary>
public partial class WindowPreviewIcon : UserControl
{
    public static readonly StyledProperty<IImage?> IconImageProperty =
        AvaloniaProperty.Register<WindowPreviewIcon, IImage?>(nameof(IconImage));
    public static readonly StyledProperty<string?> IconGlyphProperty =
        AvaloniaProperty.Register<WindowPreviewIcon, string?>(nameof(IconGlyph));

    public IImage? IconImage { get => GetValue(IconImageProperty); set => SetValue(IconImageProperty, value); }
    public string? IconGlyph { get => GetValue(IconGlyphProperty); set => SetValue(IconGlyphProperty, value); }

    public WindowPreviewIcon()
    {
        InitializeComponent();
        UpdateIcon();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IconImageProperty || change.Property == IconGlyphProperty) UpdateIcon();
    }

    private void UpdateIcon()
    {
        Artwork.Source = IconImage;
        Artwork.IsVisible = IconImage != null;
        Symbol.Text = IconGlyph;
        SymbolSurface.IsVisible = !Artwork.IsVisible && !string.IsNullOrWhiteSpace(IconGlyph);
        DefaultIcon.IsVisible = !Artwork.IsVisible && !SymbolSurface.IsVisible;
    }
}
