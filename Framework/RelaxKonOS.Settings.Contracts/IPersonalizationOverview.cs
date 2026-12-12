using System.ComponentModel;
using Avalonia.Media;

namespace RelaxKonOS.Settings.Contracts;

public interface IPersonalizationOverview : INotifyPropertyChanged, ICurrentWallpaper
{
    Func<string, string> Labels { get; }
    string PaletteName { get; }
    string StyleName { get; }
    string LayoutName { get; }
    ThemePalettePreview PalettePreview { get; }
}

public sealed record ThemePalettePreview(IBrush Background, IBrush Surface, IBrush Accent, IBrush Success, IBrush Danger, string AccentValue);
