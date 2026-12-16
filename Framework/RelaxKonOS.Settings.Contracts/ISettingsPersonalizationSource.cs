using System.ComponentModel;
using Avalonia.Media;
using RelaxKonOS.Protocol.Desktop;
using RelaxKonOS.Protocol.Workspace;

namespace RelaxKonOS.Settings.Contracts;

public interface ISettingsPersonalizationSource : INotifyPropertyChanged
{
    long? Revision { get; }
    AppearancePreferencesDto Appearance { get; set; }
    IBrush CurrentWallpaper { get; }
    int WallpaperIndex { get; set; }
    IReadOnlyList<PersonalizationWallpaperSource> Wallpapers { get; }
    string SystemStyleId { get; set; }
    IReadOnlyList<PersonalizationOption> SystemStyles { get; }
    string? GetSystemStyleProblem();
    string SelectedShellId { get; }
    string DefaultShellId { get; }
    IReadOnlyList<PersonalizationOption> Shells { get; }
    Task<bool> SelectShellAsync(string id);
}

public sealed record PersonalizationWallpaperSource(string Key, string Name, IBrush Brush);

public interface ISettingsPersonalizationEditor : IPersonalizationColors, IPersonalizationBackground,
    IPersonalizationStyle, IPersonalizationLayout, IDisposable
{
    Func<PreferenceResetIntent, Task<bool>>? ConfirmResetAsync { get; set; }
    ThemeKind Theme { get; set; }
    Func<Task>? RequestCustomWallpaperAsync { get; set; }
    Func<Task>? RequestThemeImportAsync { get; set; }
    Func<ThemePaletteDto, Task>? RequestThemeExportAsync { get; set; }
    Func<ThemePaletteDto, Task<bool>>? RequestThemeDeletionConfirmationAsync { get; set; }
    bool TryImportCustomPalette(ThemePaletteDto? source, out string? error);
}
