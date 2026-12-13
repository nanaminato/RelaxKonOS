using System.ComponentModel;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Theming;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Protocol.Workspace.SystemStyles;
using RelaxKonOS.Settings.Contracts;
using RelaxKonOS.Shell;

namespace RelaxKonOS.Client.Apps.Settings;

internal sealed class DesktopPersonalizationSource : ISettingsPersonalizationSource, IDisposable
{
    private readonly ShellSettings _settings;
    private readonly IShellCatalog _shells;
    private readonly ActivateDesktopLayout _activateShell;
    private readonly ISystemStyleRegistry _styles;

    public DesktopPersonalizationSource(ShellSettings settings, IShellCatalog shells, ISystemStyleRegistry styles,
        ActivateDesktopLayout activateShell)
    {
        _settings = settings;
        _shells = shells;
        _styles = styles;
        _activateShell = activateShell;
        _settings.PropertyChanged += OnSettingsChanged;
        _shells.Changed += OnShellsChanged;
        _styles.Changed += OnStylesChanged;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public long? Revision => _settings.PreferencesRevision;
    public AppearancePreferencesDto Appearance { get => _settings.Appearance; set => _settings.Appearance = value; }
    public Avalonia.Media.IBrush CurrentWallpaper => _settings.CurrentWallpaper;
    public int WallpaperIndex { get => _settings.WallpaperIndex; set => _settings.WallpaperIndex = value; }
    public IReadOnlyList<PersonalizationWallpaperSource> Wallpapers =>
        _settings.Wallpapers.Select(option => new PersonalizationWallpaperSource(option.Key, option.Name, option.Brush)).ToArray();
    public string SystemStyleId { get => _settings.SystemStyleId; set => _settings.SystemStyleId = value; }
    public IReadOnlyList<PersonalizationOption> SystemStyles => _styles.Available
        .Select(style => new PersonalizationOption(style.Id, style.SelectionDisplayName, style.UnavailableReason)).ToArray();
    public string? GetSystemStyleProblem() => _styles.TryGetManifest(SystemStyleId, out _, out var problem)
        ? null : problem ?? SystemStyleProblems.StyleUnavailable;
    public string SelectedShellId => _settings.SelectedShellId;
    public string DefaultShellId => ShellApi.DefaultShellId;
    public IReadOnlyList<PersonalizationOption> Shells => _shells.Available
        .Select(shell => new PersonalizationOption(shell.Id, shell.DisplayName, shell.UnavailableReason)).ToArray();

    public Task<bool> SelectShellAsync(string id)
    {
        if (!_shells.TryGet(ShellApi.ResolveId(id), out var shell) || !shell.IsAvailable)
            return Task.FromResult(false);
        // Re-selecting the current layout can repair package metadata without reloading it.
        if (shell.Id == _settings.SelectedShellId)
            return Task.FromResult(_settings.SelectShell(shell));
        return _activateShell(shell.Id);
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs args) => PropertyChanged?.Invoke(this, args);
    private void OnShellsChanged(object? sender, EventArgs args) => PropertyChanged?.Invoke(this, new(nameof(Shells)));
    private void OnStylesChanged(object? sender, EventArgs args) => PropertyChanged?.Invoke(this, new(nameof(SystemStyles)));

    public void Dispose()
    {
        _settings.PropertyChanged -= OnSettingsChanged;
        _shells.Changed -= OnShellsChanged;
        _styles.Changed -= OnStylesChanged;
    }
}
