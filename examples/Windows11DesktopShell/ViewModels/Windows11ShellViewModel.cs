using System.Windows.Input;
using System.Collections.ObjectModel;
using Avalonia.Threading;
using Avalonia.Media;
using RelaxKonOS.Example.Windows11DesktopShell.Commands;
using RelaxKonOS.Example.Windows11DesktopShell.Services;
using RelaxKonOS.Shell;

namespace RelaxKonOS.Example.Windows11DesktopShell.ViewModels;

public sealed class Windows11ShellViewModel : ObservableObject, IDisposable
{
    private readonly ShellPresentationContext _context;
    private readonly ShellLocalizer _localizer;
    private bool _isStartOpen;
    private bool _isAllAppsOpen;
    private string _searchQuery = string.Empty;
    private bool _isQuickSettingsOpen;
    private bool _areDesktopIconsVisible = true;
    private bool _hasDesktopStyles;
    private IBrush? _wallpaper;
    private IBrush? _desktopItemLabelForeground;
    private string _clock = string.Empty;
    private string _hostZoneText = string.Empty;
    private string _date = string.Empty;
    private string _compactDate = "—";
    private string _fullDate = "—";
    private bool _disposed;

    public Windows11ShellViewModel(ShellPresentationContext context, ShellLocalizer localizer)
    {
        _context = context;
        _localizer = localizer;
        _localizer.LanguageChanged += OnLanguageChanged;
        ToggleStartCommand = new DelegateCommand(ToggleStart);
        ToggleAllAppsCommand = new DelegateCommand(ToggleAllApps);
        ToggleQuickSettingsCommand = new DelegateCommand(ToggleQuickSettings);
        CloseFlyoutsCommand = new DelegateCommand(CloseFlyouts);
        OpenSettingsCommand = new DelegateCommand(() => RunAfterClosingFlyouts(() => _context.Actions.OpenSettings(SettingsRoute.Root)));
        OpenPersonalizationCommand = new DelegateCommand(() => RunAfterClosingFlyouts(() => _context.Actions.OpenSettings(SettingsRoute.Personalization)));
        OpenTimeLanguageCommand = new DelegateCommand(() => RunAfterClosingFlyouts(() => _context.Actions.OpenSettings(SettingsRoute.TimeLanguage)));
        OpenDisplaySettingsCommand = new DelegateCommand(() => OpenDisplaySettingsAsync(focusReadyApps: false));
        ConfigureLauncherFilterCommand = new DelegateCommand(() => OpenDisplaySettingsAsync(focusReadyApps: true));
        RefreshDesktopCommand = new DelegateCommand(() => RunAfterClosingFlyoutsAsync(() => _context.Actions.RefreshDesktopAsync()));
        ShowDesktopCommand = new DelegateCommand(() => RunAfterClosingFlyouts(_context.Actions.ShowDesktop));
        ToggleTaskbarApplicationCommand = new DelegateCommand<ShellTaskbarEntry>(entry =>
        {
            if (entry is null) return;
            CloseFlyouts();
            _context.Actions.ToggleWindowGroup(entry.Id);
        });
        ToggleTaskbarPinCommand = new DelegateCommand<ShellTaskbarEntry>(entry => entry is null ? Task.CompletedTask : _context.Actions.SetTaskbarPinnedAsync(entry.Id, !entry.IsPinned));
        PinDesktopEntryCommand = new DelegateCommand<ShellDesktopEntry>(entry => ExecuteDesktopEntryActionAsync(entry, DesktopEntryAction.PinToTaskbar));
        UnpinDesktopEntryCommand = new DelegateCommand<ShellDesktopEntry>(entry => ExecuteDesktopEntryActionAsync(entry, DesktopEntryAction.UnpinFromTaskbar));
        ToggleApplicationPinCommand = new DelegateCommand<ShellApplicationEntry>(entry => entry is null ? Task.CompletedTask :
            _context.Actions.SetTaskbarPinnedAsync(entry.Id, !TaskbarEntries.Any(item => item.Id == entry.Id && item.IsPinned)));
        OpenApplicationCommand = new DelegateCommand<ShellApplicationEntry>(OpenApplicationAsync);
        OpenDesktopEntryCommand = new DelegateCommand<ShellDesktopEntry>(OpenDesktopEntryAsync);
        OpenDesktopStyleCommand = new DelegateCommand<ShellDesktopStyleEntry>(OpenDesktopStyleAsync);
        ToggleDesktopIconsCommand = new DelegateCommand(() => _context.Actions.SetDesktopIconsVisible(!AreDesktopIconsVisible));
        CreateDesktopFolderCommand = new DelegateCommand(() => _context.Actions.CreateDesktopFolderAsync());
        PasteDesktopCommand = new DelegateCommand(() => _context.Actions.PasteDesktopAsync());
        OpenDesktopFolderCommand = new DelegateCommand(_context.Actions.OpenDesktopFolder);
        OpenFileExplorerCommand = new DelegateCommand(_context.Actions.OpenFileExplorer);
        OpenTerminalCommand = new DelegateCommand(_context.Actions.OpenTerminal);
        OpenDesktopEntryWithCommand = new DelegateCommand<ShellDesktopEntry>(entry => ExecuteDesktopEntryActionAsync(entry, DesktopEntryAction.OpenWith));
        CopyDesktopEntryCommand = new DelegateCommand<ShellDesktopEntry>(entry => ExecuteDesktopEntryActionAsync(entry, DesktopEntryAction.Copy));
        CutDesktopEntryCommand = new DelegateCommand<ShellDesktopEntry>(entry => ExecuteDesktopEntryActionAsync(entry, DesktopEntryAction.Cut));
        PasteDesktopEntryCommand = new DelegateCommand<ShellDesktopEntry>(entry => ExecuteDesktopEntryActionAsync(entry, DesktopEntryAction.Paste));
        RenameDesktopEntryCommand = new DelegateCommand<ShellDesktopEntry>(entry => ExecuteDesktopEntryActionAsync(entry, DesktopEntryAction.Rename));
        DeleteDesktopEntryCommand = new DelegateCommand<ShellDesktopEntry>(entry => ExecuteDesktopEntryActionAsync(entry, DesktopEntryAction.Delete));
        ShowDesktopEntryInExplorerCommand = new DelegateCommand<ShellDesktopEntry>(entry => ExecuteDesktopEntryActionAsync(entry, DesktopEntryAction.ShowInExplorer));
        ShowDesktopEntryPropertiesCommand = new DelegateCommand<ShellDesktopEntry>(entry => ExecuteDesktopEntryActionAsync(entry, DesktopEntryAction.Properties));
        _context.State.Changed += OnDesktopStateChanged;
        ReloadDesktopState();
    }

    public ObservableCollection<ShellApplicationEntry> Applications { get; } = new();
    public ObservableCollection<ShellApplicationEntry> FilteredApplications { get; } = new();
    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (!SetProperty(ref _searchQuery, value ?? string.Empty)) return;
            OnPropertyChanged(nameof(HasSearchText));
            RefreshSearchResults(queryChanged: true);
            OnPropertyChanged(nameof(IsApplicationListOpen));
            OnPropertyChanged(nameof(IsPinnedOpen));
        }
    }
    public ObservableCollection<ShellDesktopEntry> DesktopEntries { get; } = new();
    public ObservableCollection<ShellDesktopStyleEntry> DesktopStyleEntries { get; } = new();
    public ObservableCollection<ShellTaskbarEntry> TaskbarEntries { get; } = new();
    public IReadOnlyList<ShellTaskbarWindow> GetWindows(ShellTaskbarEntry entry) =>
        _context.Actions.GetTaskbarWindows(entry.Id);
    public string ActiveWindowLabel => T("taskbar.active_window", "Active window");
    public string MinimizedLabel => T("taskbar.minimized", "Minimized");
    public string CloseWindowLabel => T("taskbar.close", "Close window");
    public void CloseWindow(RelaxKonOS.Core.Windows.WindowId id) => _context.Actions.CloseWindow(id);
    public void ActivateWindow(RelaxKonOS.Core.Windows.WindowId id) => _context.Actions.ActivateWindow(id);
    public ICommand ToggleTaskbarApplicationCommand { get; }
    public ICommand ToggleTaskbarPinCommand { get; }
    public ICommand PinDesktopEntryCommand { get; }
    public ICommand UnpinDesktopEntryCommand { get; }
    public ICommand ToggleStartCommand { get; }
    public ICommand ToggleAllAppsCommand { get; }
    public ICommand ToggleQuickSettingsCommand { get; }
    public ICommand CloseFlyoutsCommand { get; }
    public ICommand OpenSettingsCommand { get; }
    public ICommand OpenPersonalizationCommand { get; }
    public ICommand OpenTimeLanguageCommand { get; }
    public ICommand ConfigureLauncherFilterCommand { get; }
    public ICommand OpenDisplaySettingsCommand { get; }
    public ICommand RefreshDesktopCommand { get; }
    public ICommand ShowDesktopCommand { get; }
    public ICommand OpenApplicationCommand { get; }
    public ICommand ToggleApplicationPinCommand { get; }
    public ICommand OpenDesktopEntryCommand { get; }
    public ICommand OpenDesktopStyleCommand { get; }
    public ICommand ToggleDesktopIconsCommand { get; }
    public ICommand CreateDesktopFolderCommand { get; }
    public ICommand PasteDesktopCommand { get; }
    public ICommand OpenDesktopFolderCommand { get; }
    public ICommand OpenFileExplorerCommand { get; }
    public ICommand OpenTerminalCommand { get; }
    public ICommand OpenDesktopEntryWithCommand { get; }
    public ICommand CopyDesktopEntryCommand { get; }
    public ICommand CutDesktopEntryCommand { get; }
    public ICommand PasteDesktopEntryCommand { get; }
    public ICommand RenameDesktopEntryCommand { get; }
    public ICommand DeleteDesktopEntryCommand { get; }
    public ICommand ShowDesktopEntryInExplorerCommand { get; }
    public ICommand ShowDesktopEntryPropertiesCommand { get; }
    public bool IsStartOpen { get => _isStartOpen; private set => SetProperty(ref _isStartOpen, value); }
    public bool IsAllAppsOpen
    {
        get => _isAllAppsOpen;
        private set
        {
            if (!SetProperty(ref _isAllAppsOpen, value)) return;
            OnPropertyChanged(nameof(StartSectionTitle));
            OnPropertyChanged(nameof(AllAppsButtonText));
            OnPropertyChanged(nameof(IsCatalogEmpty));
            OnPropertyChanged(nameof(IsPinnedOpen));
            OnPropertyChanged(nameof(IsApplicationListOpen));
        }
    }
    public bool IsQuickSettingsOpen { get => _isQuickSettingsOpen; private set => SetProperty(ref _isQuickSettingsOpen, value); }
    public bool AreDesktopIconsVisible { get => _areDesktopIconsVisible; private set => SetProperty(ref _areDesktopIconsVisible, value); }
    public bool HasDesktopStyles { get => _hasDesktopStyles; private set => SetProperty(ref _hasDesktopStyles, value); }
    /// <summary>Host-owned wallpaper shared by every desktop shell, including custom images.</summary>
    public IBrush? Wallpaper { get => _wallpaper; private set => SetProperty(ref _wallpaper, value); }
    /// <summary>Theme-resolved label foreground supplied by the host's built-in desktop.</summary>
    public IBrush? DesktopItemLabelForeground { get => _desktopItemLabelForeground ?? Brushes.White; private set => SetProperty(ref _desktopItemLabelForeground, value); }
    public string Clock { get => _clock; private set => SetProperty(ref _clock, value); }
    public string Date { get => _date; private set => SetProperty(ref _date, value); }
    public string CompactDate { get => _compactDate; private set => SetProperty(ref _compactDate, value); }
    public string FullDate { get => _fullDate; private set => SetProperty(ref _fullDate, value); }
    public string HostZoneText
    {
        get => _hostZoneText;
        private set { if (SetProperty(ref _hostZoneText, value)) OnPropertyChanged(nameof(HasHostZone)); }
    }
    public bool HasHostZone => HostZoneText.Length > 0;
    public string ClockSummary
    {
        get
        {
            var date = string.IsNullOrWhiteSpace(FullDate) || FullDate == "—" ? Date : FullDate;
            return HasHostZone ? $"{Clock} · {date} · {HostZoneText}" : $"{Clock} · {date}";
        }
    }

    public string CloseStart => T("taskbar.close_start", "Close Start menu");
    public string CloseQuickSettings => T("taskbar.close_quick_settings", "Close quick settings");
    public string Start => T("taskbar.start", "Start");
    public string Search => T("taskbar.search", "Search");
    public string NoMatchingWindows => T("taskbar.no_matches", "No matching windows");
    public string EmptyTaskView => T("taskbar.empty_view", "No windows are open.");
    public string TaskView => T("taskbar.task_view", "Task view");
    public string Settings => T("common.settings", "Settings");
    public string Personalization => T("common.personalization", "Personalization");
    public string DisplaySettings => T("common.display_settings", "Display settings");
    public string RefreshDesktop => T("common.refresh_desktop", "Refresh desktop");
    public string ShowDesktop => T("common.show_desktop", "Show desktop");
    public string TaskWindows => T("taskbar.windows", "Windows: {0}");
    public string TaskActive => T("taskbar.active", "Active");
    public string TaskAttention => T("taskbar.attention", "Needs attention");
    public string TaskPinned => T("taskbar.pinned", "Pinned");
    public string PreviousApps => T("taskbar.previous_apps", "Previous apps");
    public string NextApps => T("taskbar.next_apps", "Next apps");
    public string QuickSettings => T("taskbar.quick_settings", "Quick settings");
    public string SearchPlaceholder => T("start.search_placeholder", "Search apps");
    public string ClearSearch => T("start.clear_search", "Clear search");
    public string QuickActions => T("start.quick_actions", "Quick actions");
    public string NoMatchingApps => T("start.no_matches", "No matching applications");
    public string AllApps => T("start.all_apps", "All apps");
    public string BackToPinned => T("start.back_to_pinned", "Back");
    public string AllApplications => T("start.all_applications", "All apps");
    public ObservableCollection<ShellApplicationEntry> PinnedApplications { get; } = [];
    public bool HasPinnedApplications => PinnedApplications.Count != 0;
    public bool ShowStartSection => !IsSearching || FilteredApplications.Count > 0;
    public string StartSectionTitle => IsSearching
        ? string.Format(T("start.results", "Results ({0})"), FilteredApplications.Count)
        : IsAllAppsOpen ? AllApplications :
        HasPinnedApplications ? T("start.pinned", "Pinned to taskbar") : QuickActions;
    public string AllAppsButtonText => IsAllAppsOpen ? BackToPinned : AllApps;
    public bool HasSearchText => SearchQuery.Length > 0;
    public bool IsSearching => !string.IsNullOrWhiteSpace(SearchQuery);
    public bool IsWorkspaceDesktop => _context.State.Desktop?.IsWorkspaceDesktop == true;
    public string FilteredApps => T("start.filtered_apps", "Matching apps are hidden by the ready-only filter.");
    public string AdjustFilter => T("start.adjust_filter", "Adjust app filter");
    public bool HasFilteredMatches { get; private set; }
    public bool IsCatalogEmpty => IsAllAppsOpen && !IsSearching && Applications.Count == 0;
    public string EmptyCatalog => T("start.empty_catalog", "No applications available");
    public bool IsSearchEmpty => IsSearching && FilteredApplications.Count == 0 && !HasFilteredMatches;
    public bool IsApplicationListOpen => IsAllAppsOpen || IsSearching;
    public bool IsPinnedOpen => !IsApplicationListOpen;
    public string? ConnectionUser { get; private set; }
    public bool HasConnectionUser => !string.IsNullOrWhiteSpace(ConnectionUser);
    public string TimeLanguage => T("quick.time_language", "Time & language");
    public string OpenSettings => T("quick.open_settings", "Open settings");
    public string DesktopStylesTitle => T("desktop.styles", "Desktop styles");
    public string View => T("common.view", "View");
    public string ShowDesktopIcons => T("desktop.context.show_icons", "Show desktop icons");
    public string NewFolder => T("explorer.new_folder", "New folder");
    public string Paste => T("common.paste", "Paste");
    public string ConfigureDesktopDisplay => T("desktop.context.configure_display", "Configure desktop display...");
    public string OpenDesktopFolder => T("desktop.context.open_folder", "Open desktop folder");
    public string OpenFileExplorer => T("desktop.context.open_explorer", "Open File Explorer");
    public string OpenTerminal => T("desktop.context.open_terminal", "Open Terminal");
    public string PinToTaskbar => T("taskbar.pin", "Pin to taskbar");
    public string UnpinFromTaskbar => T("taskbar.unpin", "Unpin from taskbar");
    public string Open => T("common.open", "Open");
    public string OpenWith => T("desktop.context.open_with", "Open with...");
    public string Copy => T("common.copy", "Copy");
    public string Cut => T("common.cut", "Cut");
    public string RemoveFromDesktop => T("desktop.context.remove", "Remove from desktop");
    public string Delete => T("common.delete", "Delete");
    public string ShowInExplorer => T("desktop.context.show_in_explorer", "Show in File Explorer");
    public string Rename => T("desktop.context.rename", "Rename");
    public string Properties => T("desktop.context.properties", "Properties");
    public string AppDetails => T("desktop.context.app_details", "App details");
    public string ThisPc => T("desktop.this_pc", "This PC");
    public string Documents => T("desktop.documents", "Documents");
    public string ProjectFile => T("desktop.project_file", "Project notes.txt");
    public string RecycleBin => T("desktop.recycle_bin", "Recycle Bin");

    public void Deactivate()
    {
        CloseFlyouts();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _localizer.LanguageChanged -= OnLanguageChanged;
        _context.State.Changed -= OnDesktopStateChanged;
        _localizer.Dispose();
    }

    private string T(string key, string fallback) => _localizer.Get(key, fallback);
    private void RunAfterClosingFlyouts(Action action)
    {
        CloseFlyouts();
        action();
    }
    internal event Action? DisplaySettingsOpening;

    private Task OpenDisplaySettingsAsync(bool focusReadyApps)
    {
        var fromPanel = IsStartOpen || IsQuickSettingsOpen;
        CloseFlyouts();
        if (fromPanel) DisplaySettingsOpening?.Invoke();
        return _context.Overlays.ShowDesktopDisplaySettingsAsync(focusReadyApps);
    }

    private async Task RunAfterClosingFlyoutsAsync(Func<Task> action)
    {
        CloseFlyouts();
        await action();
    }
    public bool TryShowWindowOverview()
    {
        if (!_context.Actions.ShowWindowOverview()) return false;
        CloseFlyouts();
        return true;
    }

    private void ToggleStart()
    {
        IsQuickSettingsOpen = false;
        IsStartOpen = !IsStartOpen;
        if (!IsStartOpen) { IsAllAppsOpen = false; SearchQuery = string.Empty; }
    }
    private void ToggleAllApps()
    {
        IsQuickSettingsOpen = false;
        IsStartOpen = true;
        SearchQuery = string.Empty;
        IsAllAppsOpen = !IsAllAppsOpen;
    }
    private void ToggleQuickSettings()
    {
        var open = !IsQuickSettingsOpen;
        CloseFlyouts();
        IsQuickSettingsOpen = open;
    }
    private void CloseFlyouts() { IsStartOpen = false; IsAllAppsOpen = false; SearchQuery = string.Empty; IsQuickSettingsOpen = false; }
    internal event Action? WorkspaceActionsHiding;
    internal event Action? SearchChanging;
    internal event Action<bool>? LauncherItemsChanging;
    internal event Action<bool>? LauncherItemsChanged;

    private void UpdateLauncherItems(ObservableCollection<ShellApplicationEntry> items, ShellApplicationEntry[] entries)
    {
        if (items.SequenceEqual(entries)) return;
        var pinned = ReferenceEquals(items, PinnedApplications);
        LauncherItemsChanging?.Invoke(pinned);
        AlignItems(items, entries, entry => entry.Id, entry => entry);
        for (var i = 0; i < entries.Length; i++)
            if (items[i] != entries[i]) items[i] = entries[i];
        LauncherItemsChanged?.Invoke(pinned);
    }

    private void RefreshSearchResults(bool queryChanged = false)
    {
        var results = LauncherInteraction.Search(Applications, SearchQuery,
            app => app.DisplayName, app => app.Id.Value, app => app.Description).ToArray();
        if (queryChanged)
        {
            SearchChanging?.Invoke();
            FilteredApplications.Clear();
            foreach (var app in results) FilteredApplications.Add(app);
        }
        else UpdateLauncherItems(FilteredApplications, results);
        OnPropertyChanged(nameof(IsSearching));
        OnPropertyChanged(nameof(StartSectionTitle));
        OnPropertyChanged(nameof(ShowStartSection));
        UpdateSearchNotice();
    }

    private void UpdateSearchNotice()
    {
        HasFilteredMatches = IsWorkspaceDesktop && IsSearching && FilteredApplications.Count == 0
            && _context.Actions.HasReadinessFilteredMatches(SearchQuery);
        OnPropertyChanged(nameof(HasFilteredMatches));
        OnPropertyChanged(nameof(IsSearchEmpty));
        OnPropertyChanged(nameof(IsCatalogEmpty));
    }
    private void OnLanguageChanged(object? sender, EventArgs args) => NotifyAll();
    private void OnDesktopStateChanged(object? sender, EventArgs args)
    {
        if (Dispatcher.UIThread.CheckAccess()) ReloadDesktopState();
        else Dispatcher.UIThread.Post(ReloadDesktopState);
    }
    private void ReloadDesktopState()
    {
        var state = _context.State.Desktop;
        if (IsQuickSettingsOpen && !IsWorkspaceDesktop) WorkspaceActionsHiding?.Invoke();
        OnPropertyChanged(nameof(IsWorkspaceDesktop));
        var previousClock = (Clock, Date, FullDate, HostZoneText);
        Clock = state?.Clock ?? "—:—";
        Date = state?.DateText ?? "—";
        CompactDate = state?.CompactDateText ?? "—";
        FullDate = state?.FullDateText ?? "—";
        HostZoneText = state?.HostZoneText ?? string.Empty;
        if (previousClock != (Clock, Date, FullDate, HostZoneText)) OnPropertyChanged(nameof(ClockSummary));
        if (ConnectionUser != state?.ConnectionUser)
        {
            ConnectionUser = state?.ConnectionUser;
            OnPropertyChanged(nameof(ConnectionUser));
            OnPropertyChanged(nameof(HasConnectionUser));
        }
        var taskbar = state?.TaskbarEntries ?? [];
        var pinned = taskbar.Where(item => item.IsPinned)
            .Join(state?.Applications ?? [], item => item.Id, app => app.Id, (_, app) => app)
            .ToArray();
        if (!PinnedApplications.SequenceEqual(pinned))
        {
            UpdateLauncherItems(PinnedApplications, pinned);
            OnPropertyChanged(nameof(HasPinnedApplications));
            OnPropertyChanged(nameof(StartSectionTitle));
        }
        if (!TaskbarEntries.SequenceEqual(taskbar)) UpdateTaskbar(taskbar);

        if (state is null)
        {
            Applications.Clear();
            RefreshSearchResults();
            DesktopEntries.Clear();
            DesktopStyleEntries.Clear();
            AreDesktopIconsVisible = false;
            HasDesktopStyles = false;
            Wallpaper = null;
            DesktopItemLabelForeground = null;
            return;
        }
        if (!Applications.SequenceEqual(state.Applications))
        {
            Applications.Clear();
            foreach (var application in state.Applications) Applications.Add(application);
            RefreshSearchResults();
        }
        else if (IsSearching && FilteredApplications.Count == 0) UpdateSearchNotice();
        UpdateDesktopEntries(state.DesktopEntries, state.AreDesktopIconsVisible);
        // The catalog includes the running package. Keep unchanged buttons alive across
        // catalog refreshes so adding or removing another style does not steal focus.
        var available = state.DesktopStyles ?? [];
        for (var i = DesktopStyleEntries.Count - 1; i >= 0; i--)
            if (!available.Contains(DesktopStyleEntries[i])) DesktopStyleEntries.RemoveAt(i);
        var position = 0;
        foreach (var style in available)
        {
            if (style.Id == Windows11ShellFactory.ShellId) continue;
            if (position >= DesktopStyleEntries.Count || DesktopStyleEntries[position] != style)
            {
                var existing = DesktopStyleEntries.IndexOf(style);
                if (existing >= position) DesktopStyleEntries.Move(existing, position);
                else DesktopStyleEntries.Insert(position, style);
            }
            position++;
        }
        AreDesktopIconsVisible = state.AreDesktopIconsVisible;
        HasDesktopStyles = DesktopStyleEntries.Count > 0;
        Wallpaper = state.Wallpaper;
        DesktopItemLabelForeground = state.DesktopItemLabelForeground;
    }

    internal event Action? TaskbarChanging;
    internal event Action? TaskbarChanged;

    private void UpdateTaskbar(IReadOnlyList<ShellTaskbarEntry> entries)
    {
        TaskbarChanging?.Invoke();
        AlignItems(TaskbarEntries, entries, entry => entry.Id, entry => entry);
        for (var i = 0; i < entries.Count; i++)
            if (TaskbarEntries[i] != entries[i]) TaskbarEntries[i] = entries[i];
        TaskbarChanged?.Invoke();
    }

    // Reconcile by host identity so unrelated additions and removals leave controls attached.
    private static void AlignItems<T, TKey>(ObservableCollection<T> items, IReadOnlyList<T> entries,
        Func<T, TKey> key, Func<T, T> create) where TKey : notnull
    {
        if (items.Count == entries.Count && items.Select(key).SequenceEqual(entries.Select(key))) return;
        var ids = entries.Select(key).ToHashSet();
        for (var i = items.Count - 1; i >= 0; i--)
            if (!ids.Contains(key(items[i]))) items.RemoveAt(i);

        var retained = items.ToDictionary(key);
        for (var i = 0; i < entries.Count; i++)
        {
            var id = key(entries[i]);
            if (!retained.TryGetValue(id, out var item))
                items.Insert(i, create(entries[i]));
            else if (!EqualityComparer<TKey>.Default.Equals(key(items[i]), id))
                items.Move(items.IndexOf(item), i);
        }
    }

    internal event Action? DesktopIconsChanging;
    internal event Action? DesktopIconsChanged;

    private void UpdateDesktopEntries(IReadOnlyList<ShellDesktopEntry> entries, bool visible)
    {
        if (visible) DesktopIconsChanging?.Invoke();
        AlignItems(DesktopEntries, entries, item => item.Id, item => item with { IsSelected = visible && item.IsSelected });
        for (var i = 0; i < entries.Count; i++)
        {
            var incoming = entries[i];
            var selected = visible && incoming.IsSelected;
            var current = DesktopEntries[i];
            if (current.DisplayName == incoming.DisplayName && current.Kind == incoming.Kind &&
                current.ApplicationId == incoming.ApplicationId && current.IconGlyph == incoming.IconGlyph &&
                current.IsTaskbarPinned == incoming.IsTaskbarPinned && current.Availability == incoming.Availability &&
                ReferenceEquals(current.IconImage, incoming.IconImage))
                current.IsSelected = selected;
            else
                DesktopEntries[i] = incoming with { IsSelected = selected };
        }
        if (visible) DesktopIconsChanged?.Invoke();
    }

    private async Task OpenApplicationAsync(ShellApplicationEntry? application)
    {
        if (application is null) return;
        CloseFlyouts();
        await _context.Actions.LaunchAsync(application.Id);
    }
    /// <summary>Matches the host desktop: a primary click selects an item, and double-click opens it.</summary>
    public ShellDesktopEntry[] SelectionFor(ShellDesktopEntry entry) => entry.IsSelected
        ? DesktopEntries.Where(item => item.IsSelected).ToArray() : [entry];
    public void SelectDesktopEntry(ShellDesktopEntry? entry)
    {
        if (entry is not null) _context.Actions.SetDesktopSelection([entry.Id]);
    }

    public async Task OpenDesktopEntryAsync(ShellDesktopEntry? entry)
    {
        if (entry is null) return;
        await _context.Actions.OpenDesktopEntryAsync(entry.Id);
        _context.Actions.ClearDesktopSelection();
    }
    public void SetDesktopSelection(IEnumerable<string> ids) => _context.Actions.SetDesktopSelection(ids.ToArray());
    public void ClearDesktopSelection() => _context.Actions.ClearDesktopSelection();

    private Task ExecuteDesktopEntryActionAsync(ShellDesktopEntry? entry, DesktopEntryAction action) =>
        entry is null ? Task.CompletedTask : _context.Actions.ExecuteDesktopEntryActionAsync(entry.Id, action);
    private async Task OpenDesktopStyleAsync(ShellDesktopStyleEntry? desktopStyle)
    {
        if (desktopStyle is null || !DesktopStyleEntries.Contains(desktopStyle)) return;
        await _context.Actions.ActivateDesktopStyleAsync(desktopStyle.Id);
    }
}
