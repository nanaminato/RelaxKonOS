using Avalonia.Controls;
using Avalonia.Media;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Core.Primitives;
using RelaxKonOS.Core.Windows;

namespace RelaxKonOS.Shell;

/// <summary>Versioned, deliberately small contract shared by the client and desktop-shell packages.</summary>
public static class ShellApi
{
    public const string Version = "1.10";
    public const string DefaultShellId = "relaxkonos.windows-like";

    /// <summary>Returns an explicit shell identifier, using the current built-in default only when no selection exists.</summary>
    public static string ResolveId(string? id) => string.IsNullOrWhiteSpace(id) ? DefaultShellId : id.Trim();
}

public enum ShellSourceKind { BuiltIn, ExternalPackage }

[Flags]
public enum ShellCapabilities
{
    None = 0,
    Desktop = 1,
    AppLauncher = 2,
    RunningApps = 4,
    ShellOverlays = 8,
    All = Desktop | AppLauncher | RunningApps | ShellOverlays,
}

public sealed record ShellDescriptor(string Id, string DisplayName, string Version, ShellSourceKind Source,
    ShellCapabilities Capabilities, string? PackageId = null, string? UnavailableReason = null)
{
    public bool IsAvailable => string.IsNullOrEmpty(UnavailableReason);
}

public interface IShellCatalog
{
    IReadOnlyList<ShellDescriptor> Available { get; }
    event EventHandler? Changed;
    bool TryGet(string id, out ShellDescriptor descriptor);
}

public interface IDesktopShellFactory
{
    ShellDescriptor Descriptor { get; }
    IDesktopShell Create();
}

/// <summary>A launcher owns its visual tree, but never the app, window or file-system truth.</summary>
public interface IDesktopShell : IAsyncDisposable
{
    ShellDescriptor Descriptor { get; }
    Control View { get; }
    Task InitializeAsync(ShellPresentationContext context, CancellationToken cancellationToken);
    Task ActivateAsync(CancellationToken cancellationToken);
    Task DeactivateAsync(CancellationToken cancellationToken);
}

public sealed record ShellPresentationContext(ShellStateStore State, IShellActions Actions,
    IShellOverlayService Overlays, IShellSurfaceRegistry Surfaces, ILocalizationSnapshot Localization);

/// <summary>Read-only state projection. The client owns the snapshot and external packages cannot mutate it.</summary>
public sealed class ShellStateStore
{
    private object? _snapshot;
    private ShellDesktopState? _desktop;
    public object? Snapshot => _snapshot;
    /// <summary>
    /// A package-safe projection of the current desktop.  Unlike <see cref="Snapshot"/>, this
    /// never exposes client implementation types to external shell packages.
    /// </summary>
    public ShellDesktopState? Desktop => _desktop;
    public event EventHandler? Changed;
    public void Publish(object? snapshot, ShellDesktopState? desktop = null)
    {
        _snapshot = snapshot;
        _desktop = desktop;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Publishes a refreshed package-safe desktop projection without replacing host state.</summary>
    public void PublishDesktop(ShellDesktopState desktop)
    {
        _desktop = desktop;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>Read-only desktop data made available to external shell packages.</summary>
/// <remarks>
/// <para>
/// <c>Wallpaper</c> — The host-owned brush for the active workspace wallpaper. External shells render this value
/// as-is so built-in presets and downloaded custom images stay consistent whenever the user changes the desktop
/// style.
/// </para>
/// <para>
/// <c>DesktopItemLabelForeground</c> — Wallpaper-label foreground, separate from window surface text. External
/// shells can use the shared TextBlock.desktop-label style for the matching palette-resolved text shadow.
/// </para>
/// </remarks>
public sealed record ShellDesktopState(
    IReadOnlyList<ShellApplicationEntry> Applications,
    IReadOnlyList<ShellDesktopEntry> DesktopEntries,
    bool AreDesktopIconsVisible,
    bool IsWorkspaceDesktop,
    IReadOnlyList<ShellDesktopStyleEntry>? DesktopStyles = null,
    IBrush? Wallpaper = null,
    IBrush? DesktopItemLabelForeground = null,
    IReadOnlyList<ShellTaskbarEntry>? TaskbarEntries = null,
    string? ConnectionUser = null,
    string Clock = "—:—",
    string DateText = "—",
    string HostZoneText = "",
    string FullDateText = "—",
    string CompactDateText = "—");

public sealed record ShellTaskbarWindow(WindowId Id, string Title, bool IsActive, bool IsMinimized, bool HasOpenDialog);

public sealed record ShellTaskbarEntry(AppId Id, string DisplayName, string? IconGlyph, IImage? IconImage, bool IsPinned, int WindowCount, bool IsActive, bool NeedsAttention)
{
    public bool IsRunning => WindowCount > 0;
    public bool HasMultipleWindows => WindowCount > 1;
    public bool HasIconImage => IconImage is not null;
}

/// <summary>Display-only dependency metadata. Null means the app has no independently managed component.</summary>
public sealed record ShellApplicationAvailability(string State, string Label, bool IsReady);

/// <summary>A launchable application in an external shell's Start menu or application list.</summary>
/// <remarks>
/// Use the host-loaded <see cref="IconImage"/> when available and fall back to <see cref="IconGlyph"/>.
/// </remarks>
public sealed record ShellApplicationEntry(
    AppId Id,
    string DisplayName,
    string? IconGlyph,
    string? Description,
    IImage? IconImage = null,
    ShellApplicationAvailability? Availability = null)
{
    public bool HasAvailability => Availability is not null;
    public string AccessibleName => Availability is { Label.Length: > 0 } status
        ? $"{DisplayName} · {status.Label}" : DisplayName;
    /// <summary>Whether application artwork is available instead of a glyph fallback.</summary>
    public bool HasIconImage => IconImage is not null;
}

public enum ShellDesktopEntryKind { Application, File, Folder, Shortcut }

/// <summary>A selectable item on the authenticated user's desktop.</summary>
/// <remarks>
/// Use the host-loaded <see cref="IconImage"/> when available and fall back to <see cref="IconGlyph"/>.
/// </remarks>
public sealed record ShellDesktopEntry(
    string Id,
    string DisplayName,
    ShellDesktopEntryKind Kind,
    string? IconGlyph,
    AppId? ApplicationId = null,
    bool IsSelected = false,
    IImage? IconImage = null,
    bool IsTaskbarPinned = false,
    ShellApplicationAvailability? Availability = null) : System.ComponentModel.INotifyPropertyChanged
{
    public bool HasAvailability => Availability is not null;
    public string AccessibleName => Availability is { Label.Length: > 0 } status
        ? $"{DisplayName} · {status.Label}" : DisplayName;
    private bool _isSelected = IsSelected;
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    /// <summary>Whether the entry has application artwork that should replace its glyph fallback.</summary>
    public bool HasIconImage => IconImage is not null;
    public bool IsShortcut => Kind is ShellDesktopEntryKind.Application or ShellDesktopEntryKind.Shortcut;
}

/// <summary>An installed external desktop style that can be selected from another shell.</summary>
public sealed record ShellDesktopStyleEntry(string Id, string DisplayName, string Version);

public enum SettingsRoute { Root, Personalization, TimeLanguage }
public enum DesktopEntryAction { Open, OpenWith, Copy, Cut, Paste, Delete, ShowInExplorer, Properties, PinToTaskbar, UnpinFromTaskbar, Rename }

public interface IShellActions
{
    Task LaunchAsync(AppId appId, CancellationToken cancellationToken = default);
    Task ActivateDesktopStyleAsync(string shellId, CancellationToken cancellationToken = default);
    Task OpenDesktopEntryAsync(string entryId, CancellationToken cancellationToken = default);
    Task RefreshDesktopAsync(CancellationToken cancellationToken = default);
    Task CreateDesktopFolderAsync(CancellationToken cancellationToken = default);
    Task PasteDesktopAsync(CancellationToken cancellationToken = default);
    void ClearDesktopSelection();
    void SetDesktopSelection(IReadOnlyList<string> entryIds);
    void SetDesktopIconsVisible(bool visible);
    void ShowDesktop();
    /// <summary>
    /// Opens the host's window overview (task view). A shell only exposes an entry point for it -
    /// the host renders the overview and owns its keyboard shortcuts, so no shell can restyle or
    /// re-route window switching.
    /// </summary>
    bool ShowWindowOverview();
    bool HasReadinessFilteredMatches(string query);
    IReadOnlyList<ShellTaskbarWindow> GetTaskbarWindows(AppId appId);
    void ToggleWindowGroup(AppId appId);
    Task SetTaskbarPinnedAsync(AppId appId, bool pinned, CancellationToken cancellationToken = default);
    void ActivateWindow(WindowId windowId);
    void MinimizeWindow(WindowId windowId);
    void CloseWindow(WindowId windowId);
    void OpenSettings(SettingsRoute route);
    void OpenDesktopFolder();
    void OpenFileExplorer();
    void OpenTerminal();
    Task ExecuteDesktopEntryActionAsync(string entryId, DesktopEntryAction action, CancellationToken cancellationToken = default);
}

public enum DesktopSetupResult { Cancelled, Skipped, Saved }

public interface IShellOverlayService
{
    Task ShowDesktopDisplaySettingsAsync(bool focusReadyApps, CancellationToken cancellationToken = default);
    Task<DesktopSetupResult> ShowFirstRunDesktopSetupAsync(CancellationToken cancellationToken = default);
}

public interface ILocalizationSnapshot
{
    /// <summary>Current BCP-47 language selected for the RelaxKonOS workspace.</summary>
    string Language { get; }

    /// <summary>
    /// Resolves a host-owned string. External shells should use this only for host terminology;
    /// package UI strings must come from language files shipped by the package.
    /// </summary>
    string Get(string key, string fallback);

    /// <summary>Raised after the workspace language changes.</summary>
    event EventHandler<ShellLanguageChangedEventArgs>? LanguageChanged;
}

public sealed class ShellLanguageChangedEventArgs(string previousLanguage, string currentLanguage) : EventArgs
{
    public string PreviousLanguage { get; } = previousLanguage;
    public string CurrentLanguage { get; } = currentLanguage;
}

public interface IShellSurfaceRegistry
{
    void Register(ShellSurfaces surfaces);
    void UpdateWorkArea(Rect workArea);
    void Clear();
}

public sealed record ShellSurfaces(Canvas WindowHost, Canvas FullScreenWindowHost,
    Panel ShellOverlayHost, Control InputBackdrop);
