using System.ComponentModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Desktop;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Protocol.Workspace.SystemStyles;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.App.Settings.Views;

internal sealed partial class PersonalizationEditor : ObservableObject, ISettingsPersonalizationEditor
{
    private readonly ISettingsPersonalizationSource _source;
    private readonly ISystemLanguage _language;
    private readonly Func<string, string, string> _localize;
    private readonly Action _save;
    private IReadOnlyList<PersonalizationOption> _shellChoices = [];
    private IReadOnlyList<PersonalizationOption> _systemStyleChoices = [];

    public PersonalizationEditor(ISettingsPersonalizationSource source, ISystemLanguage language,
        Func<string, string, string> localize, Action save)
    {
        _source = source;
        _language = language;
        _localize = localize;
        _save = save;
        _accentInput = _source.Appearance.AccentOverride ?? string.Empty;
        RefreshShellChoices();
        RefreshSystemStyleChoices();
        foreach (var choice in CreatePaletteChoices()) _paletteChoices.Add(choice);
        _source.PropertyChanged += OnSourceChanged;
        _language.LanguageChanged += OnLanguageChanged;
    }

    public Func<string, string> Labels => key => T(key, key);

    private string T(string key, string fallback) => _localize(key, fallback);
    private long _editGeneration;
    private bool _disposed;
    public Func<PreferenceResetIntent, Task<bool>>? ConfirmResetAsync { get; set; }

    private async Task<bool> ConfirmAsync(PreferenceResetGroup group, params PreferenceResetChange[] changes)
    {
        if (_disposed || changes.Length == 0 || ConfirmResetAsync is not { } confirm) return false;
        var generation = _editGeneration;
        var revision = _source.Revision;
        return await confirm(new(group, revision, changes)) && !_disposed &&
            generation == _editGeneration && revision == _source.Revision;
    }

    private void Save()
    {
        if (!_disposed) _save();
    }

    private void OnLanguageChanged(object? sender, SystemLanguageChangedEventArgs args)
    {
        RefreshShellChoices();
        RefreshSystemStyleChoices();
        if (HasAccentError) AccentError = T("settings.accent.invalid", "Enter a valid #RRGGBB or #AARRGGBB value.");
        OnPropertyChanged(string.Empty);
    }

    private void OnSourceChanged(object? sender, PropertyChangedEventArgs args)
    {
        _editGeneration++;
        if (!string.IsNullOrEmpty(args.PropertyName)) OnPropertyChanged(args.PropertyName);
        switch (args.PropertyName)
        {
            case nameof(ISettingsPersonalizationSource.WallpaperIndex):
                OnPropertyChanged(nameof(WallpaperName));
                ResetBackgroundCommand.NotifyCanExecuteChanged();
                break;
            case nameof(ISettingsPersonalizationSource.Appearance):
                OnPropertyChanged(nameof(Theme));
                OnPropertyChanged(nameof(IsLightTheme));
                OnPropertyChanged(nameof(IsDarkTheme));
                OnPropertyChanged(nameof(IsSystemTheme));
                OnPropertyChanged(nameof(PalettePreview));
                if (!HasAccentError) AccentInput = _source.Appearance.AccentOverride ?? string.Empty;
                ResetColorsCommand.NotifyCanExecuteChanged();
                _refreshingPalettes = true;
                try
                {
                    var choices = CreatePaletteChoices();
                    for (var i = 0; i < choices.Count; i++)
                    {
                        if (i == _paletteChoices.Count) _paletteChoices.Add(choices[i]);
                        else if (_paletteChoices[i] != choices[i]) _paletteChoices[i] = choices[i];
                    }
                    while (_paletteChoices.Count > choices.Count) _paletteChoices.RemoveAt(_paletteChoices.Count - 1);
                    OnPropertyChanged(nameof(PaletteId));
                    OnPropertyChanged(nameof(SelectedPalette));
                    OnPropertyChanged(nameof(PaletteName));
                }
                finally
                {
                    _refreshingPalettes = false;
                }
                OnPropertyChanged(nameof(SelectedCustomPalette));
                OnPropertyChanged(nameof(HasSelectedCustomPalette));
                OnPropertyChanged(nameof(HasAccentOverride));
                break;
            case nameof(ISettingsPersonalizationSource.SystemStyleId):
                OnPropertyChanged(nameof(SelectedSystemStyleId));
                OnPropertyChanged(nameof(StyleName));
                OnPropertyChanged(nameof(SystemStyleProblem));
                OnPropertyChanged(nameof(HasSystemStyleProblem));
                RefreshStyleActions();
                break;
            case nameof(ISettingsPersonalizationSource.SelectedShellId):
                SetFailedLayout(null);
                OnPropertyChanged(nameof(SelectedShellId));
                OnPropertyChanged(nameof(LayoutName));
                ResetLayoutCommand.NotifyCanExecuteChanged();
                RefreshStyleActions();
                break;
            case nameof(ISettingsPersonalizationSource.Shells):
                RefreshShellChoices();
                break;
            case nameof(ISettingsPersonalizationSource.SystemStyles):
                RefreshSystemStyleChoices();
                break;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        ConfirmResetAsync = null;
        _source.PropertyChanged -= OnSourceChanged;
        _language.LanguageChanged -= OnLanguageChanged;
    }

    // ── 颜色与模式 ──────────────────────────────────────────────────────────────

    IReadOnlyList<WallpaperPreview> IPersonalizationBackground.Wallpapers =>
        Wallpapers.Select(option => new WallpaperPreview(option.Name, option.Brush)).ToArray();
    System.Windows.Input.ICommand IPersonalizationBackground.ChooseImageCommand => ChooseImageCommand;
    System.Windows.Input.ICommand IPersonalizationBackground.ResetBackgroundCommand => ResetBackgroundCommand;

    public IReadOnlyList<PersonalizationWallpaperSource> Wallpapers => _source.Wallpapers
        .Select(option => option with { Name = T("settings.wallpaper." + option.Key.Replace('-', '_'), option.Name) })
        .ToArray();

    public ThemeKind Theme
    {
        get => _source.Appearance.Mode;
        set
        {
            if (_source.Appearance.Mode == value) return;
            _source.Appearance = _source.Appearance with { Mode = value };
            Save();
        }
    }

    public bool IsLightTheme { get => Theme == ThemeKind.Light; set { if (value) Theme = ThemeKind.Light; } }
    public bool IsDarkTheme { get => Theme == ThemeKind.Dark; set { if (value) Theme = ThemeKind.Dark; } }
    public bool IsSystemTheme { get => Theme == ThemeKind.System; set { if (value) Theme = ThemeKind.System; } }

    /// <summary>Built-ins deliberately share the same semantic token contract in every RelaxKonOS app.</summary>
    System.Windows.Input.ICommand IPersonalizationColors.DeleteThemeCommand => DeleteThemeCommand;
    System.Windows.Input.ICommand IPersonalizationColors.ExportThemeCommand => ExportThemeCommand;
    System.Windows.Input.ICommand IPersonalizationColors.ImportThemeCommand => ImportThemeCommand;
    System.Windows.Input.ICommand IPersonalizationColors.CancelAccentEditCommand => CancelAccentEditCommand;
    System.Windows.Input.ICommand IPersonalizationColors.ResetAccentCommand => ResetAccentCommand;
    System.Windows.Input.ICommand IPersonalizationColors.ResetColorsCommand => ResetColorsCommand;

    private bool _refreshingPalettes;
    private readonly System.Collections.ObjectModel.ObservableCollection<ThemePaletteChoice> _paletteChoices = new();
    public IReadOnlyList<ThemePaletteChoice> PaletteChoices => _paletteChoices;
    private IReadOnlyList<ThemePaletteChoice> CreatePaletteChoices() =>
    [
        new("builtin:relaxkonos-blue", "RelaxKonOS Blue", false),
        new("builtin:nord", "Nord", false),
        new("builtin:catppuccin", "Catppuccin", false),
        .. (_source.Appearance.CustomPalettes ?? [])
            .Select(palette => new ThemePaletteChoice("custom:" + palette.Id, palette.Name, true)),
    ];

    public string PaletteName => SelectedPalette?.Name ?? PaletteId;
    public string LayoutName => ShellChoices.FirstOrDefault(x => x.Id == SelectedShellId)?.SelectionDisplayName ?? SelectedShellId;
    public string StyleName => SystemStyleChoices.FirstOrDefault(x => x.Id == SelectedSystemStyleId)?.SelectionDisplayName ?? SelectedSystemStyleId;

    public ThemePaletteChoice? SelectedPalette
    {
        get => PaletteChoices.FirstOrDefault(choice => choice.Id == PaletteId);
        set { if (!_refreshingPalettes && value is not null) PaletteId = value.Id; }
    }

    public string PaletteId
    {
        get => _source.Appearance.PaletteId;
        set
        {
            if (string.IsNullOrWhiteSpace(value) || value == _source.Appearance.PaletteId) return;
            UpdateAppearance(value, _source.Appearance.AccentOverride);
        }
    }

    /// <summary>Supplied by the Avalonia page so the VM never accesses a TopLevel or filesystem picker.</summary>
    public Func<Task>? RequestCustomWallpaperAsync { get; set; }
    public Func<Task>? RequestThemeImportAsync { get; set; }
    public Func<ThemePaletteDto, Task>? RequestThemeExportAsync { get; set; }
    public Func<ThemePaletteDto, Task<bool>>? RequestThemeDeletionConfirmationAsync { get; set; }

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(ResetBackgroundCommand))]
    private bool _choosingImage;
    public IBrush CurrentWallpaper => _source.CurrentWallpaper;
    public string WallpaperName => WallpaperIndex >= 0 && WallpaperIndex < Wallpapers.Count
        ? Wallpapers[WallpaperIndex].Name : T("settings.wallpaper.custom", "Custom image");

    public int WallpaperIndex
    {
        get => _source.WallpaperIndex;
        set
        {
            // ListBox can emit -1 while rebuilding localized choices or showing a custom
            // image. That is not a user request to change the workspace wallpaper.
            if (ChoosingImage || value < 0 || value >= _source.Wallpapers.Count || value == _source.WallpaperIndex) return;
            _source.WallpaperIndex = value;
            Save();
        }
    }

    private string _accentInput = string.Empty;
    private string? _accentError;

    /// <summary>The editable accent text. Invalid values stay visible instead of being silently discarded.</summary>
    public string AccentInput
    {
        get => _accentInput;
        set
        {
            value ??= string.Empty;
            if (_accentInput == value) return;
            _editGeneration++;
            _accentInput = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasAccentOverride));
            ResetColorsCommand.NotifyCanExecuteChanged();
            var color = string.IsNullOrWhiteSpace(value) ? null : value.Trim().ToUpperInvariant();
            if (color is not null && !ThemePaletteDefaults.IsColor(color))
            {
                AccentError = T("settings.accent.invalid", "Enter a valid #RRGGBB or #AARRGGBB value.");
                return;
            }
            AccentError = null;
            if (color == _source.Appearance.AccentOverride) return;
            UpdateAppearance(_source.Appearance.PaletteId, color);
        }
    }

    public string? AccentError
    {
        get => _accentError;
        private set
        {
            if (_accentError == value) return;
            _accentError = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasAccentError));
        }
    }

    public bool HasAccentError => !string.IsNullOrEmpty(AccentError);
    public bool HasAccentOverride => !string.IsNullOrWhiteSpace(AccentInput);

    /// <summary>Small live swatch strip for the selected palette and its current accent override.</summary>
    public ThemePalettePreview PalettePreview
    {
        get
        {
            var dark = Theme == ThemeKind.Dark;
            var colors = ThemePaletteDefaults.Resolve(_source.Appearance, dark);
            return new ThemePalettePreview(
                Brush(colors["AppBackground"]), Brush(colors["Surface"]), Brush(colors["Accent"]),
                Brush(colors["Success"]), Brush(colors["Danger"]), colors["Accent"]);
        }
    }

    public ThemePaletteDto? SelectedCustomPalette => _source.Appearance.PaletteId.StartsWith("custom:", StringComparison.Ordinal)
        ? _source.Appearance.CustomPalettes?.FirstOrDefault(p => p.Id == _source.Appearance.PaletteId["custom:".Length..])
        : null;

    public bool HasSelectedCustomPalette => SelectedCustomPalette is not null;

    private void UpdateAppearance(string paletteId, string? accent)
    {
        _source.Appearance = _source.Appearance with { PaletteId = paletteId, AccentOverride = accent };
        OnPropertyChanged(nameof(PaletteId));
        OnPropertyChanged(nameof(AccentInput));
        OnPropertyChanged(nameof(HasAccentOverride));
        OnPropertyChanged(nameof(PalettePreview));
        Save();
    }

    /// <summary>Adds a validated imported palette and selects it. Only serialisable colour tokens are accepted.</summary>
    public bool TryImportCustomPalette(ThemePaletteDto? source, out string? error)
    {
        error = null;
        if (source is null || source.FormatVersion != 2
            || string.IsNullOrWhiteSpace(source.Name) || source.Name.Trim().Length > 80)
        {
            error = T("settings.theme_import.invalid", "This file does not contain a valid RelaxKonOS theme.");
            return false;
        }

        var existing = _source.Appearance.CustomPalettes ?? [];
        if (existing.Count >= 20)
        {
            error = T("settings.theme_import.limit", "You can keep up to 20 custom themes.");
            return false;
        }

        if (!ThemePaletteImport.TryNormalize(source, existing.Select(p => p.Id), _source.Appearance.AccentOverride,
                out var imported, out var importError))
        {
            error = importError == ThemePaletteImportError.Inaccessible
                ? T("settings.theme_import.inaccessible", "This theme does not meet the contrast requirements.")
                : T("settings.theme_import.invalid", "This file does not contain a valid RelaxKonOS theme.");
            return false;
        }
        _source.Appearance = _source.Appearance with
        {
            PaletteId = "custom:" + imported!.Id,
            CustomPalettes = [.. existing, imported],
        };
        Save();
        return true;
    }

    public void DeleteSelectedCustomPalette()
    {
        var selected = SelectedCustomPalette;
        if (selected is null) return;
        var remaining = _source.Appearance.CustomPalettes?.Where(p => p.Id != selected.Id).ToList() ?? [];
        _source.Appearance = _source.Appearance with
        {
            PaletteId = AppearancePreferencesDto.DefaultPaletteId,
            CustomPalettes = remaining,
        };
        Save();
    }

    // ── 系统风格 ────────────────────────────────────────────────────────────────

    /// <summary>Device-local list; a style the workspace asked for but this device lacks still appears.</summary>
    System.Windows.Input.ICommand IPersonalizationStyle.ApplyRecommendedStyleCommand => ApplyRecommendedStyleCommand;
    System.Windows.Input.ICommand IPersonalizationStyle.ResetStyleCommand => ResetStyleCommand;

    public IReadOnlyList<PersonalizationOption> SystemStyleChoices => _systemStyleChoices;

    /// <summary>Cross-device intent. Changing it re-applies tokens without touching the palette.</summary>
    public string SelectedSystemStyleId
    {
        get => _source.SystemStyleId;
        set
        {
            // A ComboBox writes null/empty while rebuilding its containers; that is a UI
            // transition, not a request to fall back to the default style.
            if (string.IsNullOrWhiteSpace(value) || value == _source.SystemStyleId) return;
            if (!StyleAvailable(value))
            {
                OnPropertyChanged(nameof(SelectedSystemStyleId));
                return;
            }
            _source.SystemStyleId = value;
            Save();
        }
    }

    /// <summary>Explains an unresolvable selection instead of silently substituting another style.</summary>
    public string? SystemStyleProblem
    {
        get
        {
            if (_source.GetSystemStyleProblem() is not { } problem) return null;
            return T(problem,
                "This device cannot render the selected system style.");
        }
    }

    public bool HasSystemStyleProblem => !string.IsNullOrEmpty(SystemStyleProblem);

    /// <summary>True when the current style already matches what the selected shell recommends.</summary>
    public bool IsUsingRecommendedStyle =>
        string.Equals(_source.SystemStyleId, RecommendedSystemStyleId, StringComparison.Ordinal);

    private string RecommendedSystemStyleId => SystemStyleIds.RecommendedForShell(_source.SelectedShellId);

    /// <summary>
    /// Shell and style stay separate stored choices; this is the explicit, reversible convenience
    /// action the settings page offers instead of coupling them in the data model.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanApplyRecommendedStyle))]
    private void ApplyRecommendedStyle() => SelectedSystemStyleId = RecommendedSystemStyleId;

    public string RecommendedStyleName => SystemStyleChoices.FirstOrDefault(x => x.Id == RecommendedSystemStyleId)
        ?.SelectionDisplayName ?? LocalizeSystemStyleName(RecommendedSystemStyleId, RecommendedSystemStyleId);

    private bool StyleAvailable(string id) => SystemStyleChoices.Any(x => x.Id == id && !x.HasUnavailableReason);
    private bool CanApplyRecommendedStyle => !IsUsingRecommendedStyle && StyleAvailable(RecommendedSystemStyleId);
    private bool CanResetStyle => SelectedSystemStyleId != SystemStyleIds.WindowsLike && StyleAvailable(SystemStyleIds.WindowsLike);

    private void RefreshStyleActions()
    {
        OnPropertyChanged(nameof(RecommendedStyleName));
        OnPropertyChanged(nameof(IsUsingRecommendedStyle));
        ApplyRecommendedStyleCommand.NotifyCanExecuteChanged();
        ResetStyleCommand.NotifyCanExecuteChanged();
    }

    private void RefreshSystemStyleChoices()
    {
        var next = _source.SystemStyles.Select(style =>
        {
            var name = LocalizeSystemStyleName(style.Id, style.SelectionDisplayName);
            var reason = style.UnavailableReason is { } problem
                ? T(problem, "This device cannot render this system style.") : null;
            if (!string.IsNullOrWhiteSpace(reason))
                name = string.Format(T("settings.system_style.unavailable_format", "{0} (not installed)"), name);
            return new PersonalizationOption(style.Id, name, reason);
        }).ToArray();
        if (_systemStyleChoices.SequenceEqual(next)) return;
        _systemStyleChoices = next;
        OnPropertyChanged(nameof(SystemStyleChoices));
        OnPropertyChanged(nameof(SelectedSystemStyleId));
        OnPropertyChanged(nameof(StyleName));
        OnPropertyChanged(nameof(SystemStyleProblem));
        OnPropertyChanged(nameof(HasSystemStyleProblem));
        RefreshStyleActions();
    }

    private string LocalizeSystemStyleName(string id, string fallback) => id switch
    {
        SystemStyleIds.WindowsLike => T("settings.system_style.windows_like", "Windows-like"),
        SystemStyleIds.MacOsLike => T("settings.system_style.macos_like", "macOS-like"),
        SystemStyleIds.UbuntuLike => T("settings.system_style.ubuntu_like", "Ubuntu-like"),
        _ => fallback,
    };

    // ── 桌面布局（Shell）────────────────────────────────────────────────────────

    /// <summary>
    /// A stable snapshot is important here: Avalonia briefly clears SelectedValue while a
    /// ComboBox receives a new ItemsSource. Recreating this list on every getter made that
    /// transient null flow back into the shell setting and repeatedly swap the desktop shell.
    /// </summary>
    System.Windows.Input.ICommand IPersonalizationLayout.ResetLayoutCommand => ResetLayoutCommand;

    public IReadOnlyList<PersonalizationOption> ShellChoices => _shellChoices;

    private string? _pendingShellId;
    private string? _failedShellId;
    private PersonalizationOption? FailedLayout => ShellChoices.FirstOrDefault(choice => choice.Id == _failedShellId);
    public string? LayoutError => _failedShellId is null ? null :
        FailedLayout is { } target
            ? string.Format(T("settings.shell.switch_failed", "Could not switch to {0}."), target.SelectionDisplayName)
            : T("settings.shell.not_installed", "This desktop package is not installed on this device.");
    public bool CanRetryLayout => !IsSwitchingShell && FailedLayout is { HasUnavailableReason: false };
    System.Windows.Input.ICommand IPersonalizationLayout.RetryLayoutCommand => RetryLayoutCommand;

    private void SetFailedLayout(string? id)
    {
        _failedShellId = id;
        OnPropertyChanged(nameof(LayoutError));
        OnPropertyChanged(nameof(CanRetryLayout));
        RetryLayoutCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand(CanExecute = nameof(CanRetryLayout))]
    private void RetryLayout()
    {
        if (CanRetryLayout && _failedShellId is { } id) SelectedShellId = id;
    }

    private bool _isSwitchingShell;
    public bool IsSwitchingShell
    {
        get => _isSwitchingShell;
        private set
        {
            if (SetProperty(ref _isSwitchingShell, value)) ResetLayoutCommand.NotifyCanExecuteChanged();
        }
    }

    public string SelectedShellId
    {
        get => _pendingShellId ?? _source.SelectedShellId;
        set
        {
            // ComboBox writes null/empty while rebuilding its item containers. That is a UI
            // transition, not a request to select the default shell.
            if (string.IsNullOrWhiteSpace(value)) return;

            if (IsSwitchingShell) return;
            _ = ApplyShellAsync(value);
        }
    }

    private async Task ApplyShellAsync(string id)
    {
        IsSwitchingShell = true;
        SetFailedLayout(null);
        var applied = false;
        _pendingShellId = id;
        OnPropertyChanged(nameof(SelectedShellId));
        try
        {
            applied = await _source.SelectShellAsync(id) && _source.SelectedShellId == id;
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceWarning("Desktop layout activation failed: {0}", error.GetType().Name);
        }
        finally
        {
            _pendingShellId = null;
            OnPropertyChanged(nameof(SelectedShellId));
            IsSwitchingShell = false;
        }
        if (applied) Save();
        else if (_source.SelectedShellId != id) SetFailedLayout(id);
    }

    private void RefreshShellChoices()
    {
        var next = _source.Shells.Select(shell =>
        {
            var name = LocalizeShellName(shell.Id, shell.SelectionDisplayName);
            if (shell.Id == _source.DefaultShellId)
                name = string.Format(T("settings.shell.default_format", "{0} (Default)"), name);
            return new PersonalizationOption(shell.Id, name, shell.UnavailableReason);
        }).ToArray();
        if (_shellChoices.SequenceEqual(next)) return;

        _shellChoices = next;
        if (_failedShellId is not null) SetFailedLayout(_failedShellId);
        OnPropertyChanged(nameof(ShellChoices));
        OnPropertyChanged(nameof(LayoutName));
        OnPropertyChanged(nameof(SelectedShellId));
        ResetLayoutCommand.NotifyCanExecuteChanged();
    }

    private string LocalizeShellName(string id, string fallback) => id switch
    {
        "relaxkonos.windows-like" => T("settings.shell.windows_like", "Windows-style desktop"),
        "relaxkonos.macos-like" => T("settings.shell.macos_like", "macOS-style desktop"),
        "relaxkonos.ubuntu-like" => T("settings.shell.ubuntu_like", "Ubuntu-style desktop"),
        _ => fallback,
    };

    private bool CanResetColors => Theme != ThemeKind.Light || PaletteId != AppearancePreferencesDto.DefaultPaletteId
        || HasAccentOverride || _source.Appearance.AccentOverride is not null;

    private PreferenceResetChange AccentChange(string color) =>
        new("settings.accent", color, T("settings.reset.palette_accent", "Use palette colour"));

    [RelayCommand(CanExecute = nameof(CanResetColors))]
    private async Task ResetColorsAsync()
    {
        if (!CanResetColors) return;
        var changes = new List<PreferenceResetChange>();
        if (Theme != ThemeKind.Light)
            changes.Add(new("settings.theme", Theme == ThemeKind.System
                ? T("settings.theme.system", "System") : T("settings.theme.dark", "Dark"), T("settings.theme.light", "Light")));
        if (PaletteId != AppearancePreferencesDto.DefaultPaletteId)
            changes.Add(new("settings.palette", PaletteName,
                PaletteChoices.First(choice => choice.Id == AppearancePreferencesDto.DefaultPaletteId).Name));
        if (_source.Appearance.AccentOverride is { } color) changes.Add(AccentChange(color));
        if (changes.Count == 0)
        {
            CancelAccentEdit();
            return;
        }
        if (!await ConfirmAsync(PreferenceResetGroup.Colors, changes.ToArray())) return;
        AccentError = null;
        _source.Appearance = _source.Appearance with
        {
            Mode = ThemeKind.Light, PaletteId = AppearancePreferencesDto.DefaultPaletteId, AccentOverride = null
        };
        Save();
    }

    [RelayCommand]
    private void CancelAccentEdit() => AccentInput = _source.Appearance.AccentOverride ?? "";

    [RelayCommand(CanExecute = nameof(CanResetStyle))]
    private async Task ResetStyleAsync()
    {
        if (!CanResetStyle) return;
        var target = SystemStyleChoices.First(choice => choice.Id == SystemStyleIds.WindowsLike);
        if (await ConfirmAsync(PreferenceResetGroup.Style,
            new PreferenceResetChange("settings.system_style", StyleName, target.SelectionDisplayName)) && CanResetStyle)
            SelectedSystemStyleId = target.Id;
    }

    private bool CanResetLayout => !IsSwitchingShell && SelectedShellId != _source.DefaultShellId
        && ShellChoices.Any(choice => choice.Id == _source.DefaultShellId && !choice.HasUnavailableReason);
    [RelayCommand(CanExecute = nameof(CanResetLayout))]
    private async Task ResetLayoutAsync()
    {
        if (!CanResetLayout) return;
        var target = ShellChoices.First(choice => choice.Id == _source.DefaultShellId);
        if (await ConfirmAsync(PreferenceResetGroup.Layout,
            new PreferenceResetChange("settings.shell", LayoutName, target.SelectionDisplayName)) && CanResetLayout)
            await ApplyShellAsync(target.Id);
    }

    private bool CanResetBackground => !ChoosingImage && WallpaperIndex != 0 && Wallpapers.Count > 0;
    [RelayCommand(CanExecute = nameof(CanResetBackground))]
    private async Task ResetBackgroundAsync()
    {
        if (CanResetBackground && await ConfirmAsync(PreferenceResetGroup.Background,
            new PreferenceResetChange("settings.wallpaper", WallpaperName, Wallpapers[0].Name)) && CanResetBackground)
            WallpaperIndex = 0;
    }

    [RelayCommand]
    private async Task ResetAccentAsync()
    {
        if (_source.Appearance.AccentOverride is { } color &&
            !await ConfirmAsync(PreferenceResetGroup.Accent, AccentChange(color))) return;
        AccentInput = string.Empty;
    }

    [RelayCommand]
    private async Task ImportThemeAsync()
    {
        if (RequestThemeImportAsync is not null) await RequestThemeImportAsync();
    }

    [RelayCommand]
    private async Task ExportThemeAsync()
    {
        if (SelectedCustomPalette is { } palette && RequestThemeExportAsync is not null)
            await RequestThemeExportAsync(palette);
    }

    [RelayCommand]
    private async Task DeleteThemeAsync()
    {
        if (SelectedCustomPalette is not { } palette) return;
        if (RequestThemeDeletionConfirmationAsync is { } confirm && await confirm(palette) &&
            ReferenceEquals(SelectedCustomPalette, palette))
            DeleteSelectedCustomPalette();
    }

    [RelayCommand]
    private async Task ChooseImageAsync()
    {
        if (ChoosingImage || RequestCustomWallpaperAsync is not { } choose) return;
        ChoosingImage = true;
        try { await choose(); }
        finally { ChoosingImage = false; }
    }

    private static IBrush Brush(string color) => new SolidColorBrush(Color.Parse(color));

}
