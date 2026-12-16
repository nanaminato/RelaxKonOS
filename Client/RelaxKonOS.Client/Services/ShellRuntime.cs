using Avalonia.Controls;
using RelaxKonOS.Client.Services.Diagnostics;
using Avalonia.Threading;
using System.Collections.Specialized;
using System.ComponentModel;
using RelaxKonOS.Client.Apps.Explorer.Dialogs;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Files;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services.VirtualSystemDrive;
using RelaxKonOS.Client.Services.SystemUi;
using RelaxKonOS.Client.ViewModels.Shell;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Core.Primitives;
using RelaxKonOS.Core.Windows;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Shell;
using RelaxKonOS.WindowManager;
using RelaxKonOS.Runtime;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.UI.Themes;

namespace RelaxKonOS.Client.Services;

public delegate Task<bool> ActivateDesktopLayout(string shellId);

/// <summary>
/// Serial, rollback-capable launcher transaction coordinator. It moves the existing window
/// visuals between surfaces; it never recreates applications or resets WindowManager truth.
/// </summary>
public sealed class ShellRuntime
{
    private readonly ShellCatalog _catalog;
    private readonly IWindowManager _windows;
    private readonly ShellSettings _settings;
    private readonly ShellPreferenceStore _preferences;
    private readonly DesktopShellOverlayService _overlays;
    private readonly SystemUiCoordinator _systemUi;
    private readonly SemaphoreSlim _switchGate = new(1, 1);
    private readonly ShellStateStore _state = new();
    private ContentControl? _host;
    private IDesktopShell? _active;
    private SurfaceRegistry? _activeSurfaces;
    private DesktopShellStateAdapter? _desktopState;
    private string _activeShellId = ShellApi.DefaultShellId;
    private long _switchIntentVersion;
    private bool _committingSelection;

    public ShellRuntime(ShellCatalog catalog, IWindowManager windows, ShellSettings settings, ShellPreferenceStore preferences,
        DesktopShellOverlayService overlays, SystemUiCoordinator systemUi)
    {
        _catalog = catalog; _windows = windows; _settings = settings; _preferences = preferences; _overlays = overlays; _systemUi = systemUi;
        _settings.ShellSelectionChanged += (_, id) =>
        {
            if (!_committingSelection) QueueSelectedShellSwitch(id);
        };
        _catalog.Changed += (_, _) =>
        {
            if (_active is null) return;
            var requested = ShellApi.ResolveId(_settings.ShellSelection?.ShellId);
            if (requested != _activeShellId && _catalog.TryGet(requested, out var requestedShell) && requestedShell.IsAvailable)
                _ = SwitchAsync(requested, persist: false);
            else if (!_catalog.TryGet(_activeShellId, out _))
                // Keep the selected external shell intent intact: it may be rediscovered when a
                // package install completes, instead of being permanently replaced by default.
                _ = SwitchAsync(ShellApi.DefaultShellId, persist: false);
        };
    }

    public string ActiveShellId => _activeShellId;
    internal string? FailedShellId { get; private set; }
    public event EventHandler<string>? ShellChanged;
    public event EventHandler<string>? ShellActivationFailed;

    /// <summary>Release a closed host while retaining the selected shell for the next sign-in.</summary>
    public async Task DetachHostAsync(ContentControl host)
    {
        await _switchGate.WaitAsync();
        try
        {
            // A replacement window may already have attached while a switch was finishing.
            if (!ReferenceEquals(_host, host)) return;
            _windows.Detach();
            host.Content = null;
            _host = null;
        }
        finally { _switchGate.Release(); }
    }

    public async Task AttachAsync(ContentControl host, DesktopShellViewModel workspace, CancellationToken cancellationToken = default)
    {
        if (ReferenceEquals(_host, host) && ReferenceEquals(_state.Snapshot, workspace) && _active is not null)
            return;

        // A refresh-token rejection closes the desktop window but deliberately keeps this
        // singleton runtime alive for the next sign-in.  Detach the old visual host before
        // moving the active shell view to the replacement window.
        var previousHost = _host;
        // Shell preference synchronization is asynchronous. Selecting before it completes
        // briefly activates the default desktop and can overwrite an external-shell choice.
        await workspace.EnsureWorkspacePreferencesAsync();
        cancellationToken.ThrowIfCancellationRequested();
        if (!ReferenceEquals(previousHost, host) && previousHost is not null)
            previousHost.Content = null;
        _host = host;
        FailedShellId = null;
        _desktopState?.Dispose();
        _desktopState = new DesktopShellStateAdapter(workspace, _state, _catalog);
        _state.Publish(workspace, _desktopState.Current);
        _overlays.Configure(workspace);
        var local = await _preferences.LoadAsync();
        cancellationToken.ThrowIfCancellationRequested();
        var requested = ShellApi.ResolveId(_settings.ShellSelection?.ShellId ?? local.ShellId);
        await ActivateInitialShellAsync(host, requested, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        await workspace.RestoreDesktopStateAsync(cancellationToken);
        // First-time desktop setup shows a modal dialog. It must not run while the host's
        // "Getting your desktop ready" overlay is still covering the shell, or the user
        // cannot interact with it. The caller invokes TryTriggerFirstTimeSetupAsync after
        // hiding that overlay.
    }

    internal async Task ActivateInitialShellAsync(ContentControl host, string requested, CancellationToken cancellationToken)
    {
        if (!_catalog.TryGet(requested, out var descriptor) || !descriptor.IsAvailable)
            requested = ShellApi.DefaultShellId;
        if (await SwitchAsync(requested, persist: false, cancellationToken)) return;
        cancellationToken.ThrowIfCancellationRequested();
        // Discovery checks the manifest, but loading the assembly can still fail. Keep the
        // requested preference so a repaired package can be selected on the next sign-in.
        if (!ReferenceEquals(_host, host) || host.Content is not null || requested == ShellApi.DefaultShellId) return;
        await SwitchAsync(ShellApi.DefaultShellId, persist: false, cancellationToken);
    }

    public async Task<bool> SwitchAsync(string requestedId, bool persist = true, CancellationToken cancellationToken = default,
        long? intentVersion = null)
    {
        if (_host is null) return false;
        await _switchGate.WaitAsync(cancellationToken);
        try
        {
            if (_host is null) return false;
            if (intentVersion is not null && intentVersion != Volatile.Read(ref _switchIntentVersion)) return false;
            var id = ShellApi.ResolveId(requestedId);
            if (_active is not null && id == _activeShellId)
            {
                // Matching the selected shell is not enough after the host window changed.
                // Without this reattachment, the new MainWindow's ShellHost remains empty and
                // becomes a white screen when its loading overlay is removed.
                if (!ReferenceEquals(_host.Content, _active.View))
                {
                    if (_activeSurfaces?.Surfaces is not { } surfaces)
                        return Fail(id, "Active shell has no registered surfaces.");

                    _windows.Detach();
                    _host.Content = _active.View;
                    _windows.Attach(surfaces.WindowHost);
                    _windows.AttachFullScreenHost(surfaces.FullScreenWindowHost);
                    _activeSurfaces.Bind(_windows);
                }
                // A user may explicitly keep the built-in shell after a temporary fallback.
                if (persist && _settings.SelectedShellId != id)
                {
                    await CommitSelectionAsync(_active.Descriptor);
                    FailedShellId = null;
                    ShellChanged?.Invoke(this, id);
                }
                return true;
            }
            if (!_catalog.TryCreate(id, out var candidate, out var createError) || candidate is null)
                return Fail(id, createError ?? "Shell is unavailable.");

            var registry = new SurfaceRegistry();
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(8));
                var actions = new DesktopShellActions(_state, _windows, SelectDesktopStyleAsync, () => _systemUi.ShowOverview());
                var context = new ShellPresentationContext(_state, actions, _overlays, registry, new LocalizationSnapshot());
                await candidate.InitializeAsync(context, timeout.Token);
                if (!registry.IsComplete) throw new InvalidOperationException("Shell did not register a complete surface set.");
                // A selection made while an external package was loading must win. Without this
                // check, the older request can later commit and switch the desktop back.
                if (intentVersion is not null && intentVersion != Volatile.Read(ref _switchIntentVersion))
                {
                    await DisposeQuietly(candidate);
                    return false;
                }

                var old = _active;
                var oldView = _host.Content;
                try
                {
                    if (old is not null) await old.DeactivateAsync(timeout.Token);
                    _windows.Detach();
                    _host.Content = candidate.View;
                    _windows.Attach(registry.Surfaces!.WindowHost);
                    _windows.AttachFullScreenHost(registry.Surfaces.FullScreenWindowHost);
                    registry.Bind(_windows);
                    await candidate.ActivateAsync(timeout.Token);
                    _active = candidate; _activeSurfaces = registry; _activeShellId = candidate.Descriptor.Id;
                    // The caller may be using the built-in desktop as a temporary fallback
                    // while an external package is rediscovered. Only an explicit persisted
                    // selection is allowed to replace the user's stored shell intent.
                    var ownsCurrentIntent = intentVersion is null || intentVersion == Volatile.Read(ref _switchIntentVersion);
                    if (persist && ownsCurrentIntent) await CommitSelectionAsync(candidate.Descriptor);
                    // A temporary startup fallback must leave the requested package retryable.
                    if (persist || FailedShellId != _settings.SelectedShellId || _activeShellId == FailedShellId)
                        FailedShellId = null;
                    ShellChanged?.Invoke(this, _activeShellId);
                    if (old is not null) await DisposeQuietly(old);
                    return true;
                }
                catch
                {
                    _windows.Detach(); _host.Content = oldView;
                    if (old is not null && oldView is not null && _activeSurfaces?.Surfaces is { } oldSurfaces)
                    {
                        _windows.Attach(oldSurfaces.WindowHost);
                        _windows.AttachFullScreenHost(oldSurfaces.FullScreenWindowHost);
                        _activeSurfaces.Bind(_windows);
                        await old.ActivateAsync(CancellationToken.None);
                    }
                    await DisposeQuietly(candidate);
                    throw;
                }
            }
            catch (Exception ex)
            {
                if (intentVersion is not null && intentVersion != Volatile.Read(ref _switchIntentVersion)) return false;
                return Fail(id, $"{id}: {ex.GetType().Name}");
            }
        }
        finally { _switchGate.Release(); }
    }

    private async Task CommitSelectionAsync(ShellDescriptor descriptor)
    {
        _committingSelection = true;
        try { _settings.SelectShell(descriptor); }
        finally { _committingSelection = false; }
        var selection = _settings.ShellSelection;
        await _preferences.SaveAsync(selection.ShellId, selection.PackageId, selection.PackageVersion);
    }

    private bool Fail(string id, string diagnostic)
    {
        FailedShellId = id;
        ShellActivationFailed?.Invoke(this, diagnostic);
        return false;
    }
    private static async Task DisposeQuietly(IDesktopShell shell) { try { await shell.DisposeAsync(); } catch { } }

    private void QueueSelectedShellSwitch(string id)
    {
        var intent = Interlocked.Increment(ref _switchIntentVersion);
        _ = SwitchAsync(id, persist: true, intentVersion: intent);
    }

    internal Task<bool> SelectDesktopStyleAsync(string shellId)
    {
        // An explicit desktop shortcut must not publish a preference for a shell that
        // never activated. SwitchAsync commits the selection after activation succeeds.
        var intent = Interlocked.Increment(ref _switchIntentVersion);
        return SwitchAsync(shellId, persist: true, intentVersion: intent);
    }

    private sealed class SurfaceRegistry : IShellSurfaceRegistry
    {
        private IWindowManager? _windows;
        public ShellSurfaces? Surfaces { get; private set; }
        public bool IsComplete => Surfaces is not null;
        public void Register(ShellSurfaces surfaces)
        {
            if (Surfaces is not null) throw new InvalidOperationException("A shell may register surfaces only once.");
            if (surfaces.WindowHost is null || surfaces.FullScreenWindowHost is null || surfaces.ShellOverlayHost is null || surfaces.InputBackdrop is null)
                throw new InvalidOperationException("Shell surfaces cannot be null.");
            Surfaces = surfaces;
        }
        public void Bind(IWindowManager windows)
        {
            _windows = windows;
            if (Surfaces is null) return;
            void UpdateFullScreenBounds()
            {
                var b = Surfaces.FullScreenWindowHost.Bounds;
                windows.SetFullScreenHostBounds(new Rect(0, 0, b.Width, b.Height));
            }
            Surfaces.FullScreenWindowHost.SizeChanged += (_, _) => Dispatcher.UIThread.Post(UpdateFullScreenBounds);
            UpdateFullScreenBounds();
        }
        public void UpdateWorkArea(Rect workArea) => Dispatcher.UIThread.Post(() => _windows?.SetHostBounds(workArea));
        public void Clear() { Surfaces = null; _windows = null; }
    }

    private sealed class LocalizationSnapshot : ILocalizationSnapshot
    {
        private readonly LocalizationService _service = App.Services.GetRequiredService<LocalizationService>();
        private readonly Dictionary<EventHandler<ShellLanguageChangedEventArgs>, EventHandler<SystemLanguageChangedEventArgs>> _handlers = [];
        public string Language => _service.CurrentLanguage;
        public string Get(string key, string fallback) => _service.Get(key, fallback);

        public event EventHandler<ShellLanguageChangedEventArgs>? LanguageChanged
        {
            add
            {
                if (value is null) return;
                EventHandler<SystemLanguageChangedEventArgs> bridge = (_, args) =>
                    value(this, new ShellLanguageChangedEventArgs(args.PreviousLanguage, args.CurrentLanguage));
                lock (_handlers) _handlers[value] = bridge;
                _service.LanguageChanged += bridge;
            }
            remove
            {
                if (value is null) return;
                EventHandler<SystemLanguageChangedEventArgs>? bridge;
                lock (_handlers)
                {
                    if (!_handlers.Remove(value, out bridge)) return;
                }
                _service.LanguageChanged -= bridge;
            }
        }
    }
}

internal sealed class DesktopShellActions(ShellStateStore state, IWindowManager windows,
    Func<string, Task<bool>> activateDesktopStyle, Func<bool> showWindowOverview) : IShellActions
{
    private DesktopShellViewModel Vm => state.Snapshot as DesktopShellViewModel ?? throw new InvalidOperationException("Desktop state unavailable.");
    public Task LaunchAsync(AppId appId, CancellationToken cancellationToken = default) { Vm.LaunchCommand.Execute(appId); return Task.CompletedTask; }
    public bool ShowWindowOverview() => showWindowOverview();
    public async Task ActivateDesktopStyleAsync(string shellId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await activateDesktopStyle(shellId);
    }
    public Task OpenDesktopEntryAsync(string entryId, CancellationToken cancellationToken = default)
    {
        switch (Find(entryId))
        {
            case DesktopFileEntryViewModel file:
                Vm.OpenDesktopEntryCommand.Execute(file);
                break;
            case AppEntryViewModel app:
                app.LaunchCommand.Execute(null);
                break;
            case ShortcutEntryViewModel shortcut:
                shortcut.ActivateCommand.Execute(null);
                break;
        }
        return Task.CompletedTask;
    }
    public Task RefreshDesktopAsync(CancellationToken cancellationToken = default) { Vm.RefreshDesktopCommand.Execute(null); return Task.CompletedTask; }
    public Task CreateDesktopFolderAsync(CancellationToken cancellationToken = default) =>
        Vm.CreateDesktopFolderCommand.CanExecute(null) ? Vm.CreateDesktopFolderCommand.ExecuteAsync(null) : Task.CompletedTask;
    public Task PasteDesktopAsync(CancellationToken cancellationToken = default) { Vm.PasteDesktopCommand.Execute(null); return Task.CompletedTask; }
    public void ClearDesktopSelection() => Vm.ClearDesktopSelectionCommand.Execute(null);
    public void SetDesktopSelection(IReadOnlyList<string> entryIds) => Vm.SetDesktopSelection(entryIds.Select(Find).OfType<object>());
    public void SetDesktopIconsVisible(bool visible) => Vm.AreDesktopIconsVisible = visible;
    public void ShowDesktop() => Vm.ShowDesktopCommand.Execute(null);
    public bool HasReadinessFilteredMatches(string query) => Vm.HasReadinessFilteredMatches(query);
    public IReadOnlyList<ShellTaskbarWindow> GetTaskbarWindows(AppId appId) =>
        Vm.TaskbarGroups.FirstOrDefault(group => group.AppId == appId)?.GetTaskbarWindows() ?? [];

    public void ToggleWindowGroup(AppId appId) { var group = Vm.TaskbarGroups.FirstOrDefault(x => x.AppId == appId); if (group is not null) Vm.ToggleTaskbarGroupCommand.Execute(group); }
    public Task SetTaskbarPinnedAsync(AppId appId, bool pinned, CancellationToken cancellationToken = default)
    {
        TaskbarPreviewDiagnostics.Record("pin.shell.request", new { app = appId.Value, requested = pinned, current = Vm.IsTaskbarPinned(appId), canExecute = Vm.ToggleTaskbarPinCommand.CanExecute(appId) });
        return Vm.IsTaskbarPinned(appId) == pinned ? Task.CompletedTask : Vm.ToggleTaskbarPinCommand.ExecuteAsync(appId);
    }
    public void ActivateWindow(WindowId windowId)
    {
        var window = windows.Windows.FirstOrDefault(w => w.Info.Id == windowId);
        if (window is null) return;
        if (!window.IsOnScreen) windows.Restore(window);
        else windows.Focus(window);
    }
    public void MinimizeWindow(WindowId windowId) { var w = windows.Windows.FirstOrDefault(x => x.Info.Id == windowId); if (w is not null) windows.Minimize(w); }
    public void CloseWindow(WindowId windowId) { var w = windows.Windows.FirstOrDefault(x => x.Info.Id == windowId); if (w is { HasOpenDialog: false, IsModalDialog: false }) windows.Close(w); }
    public void OpenSettings(SettingsRoute route)
    {
        var command = route switch
        {
            SettingsRoute.Root => Vm.OpenSettingsCommand,
            SettingsRoute.Personalization => Vm.OpenPersonalizationCommand,
            SettingsRoute.TimeLanguage => Vm.OpenTimeLanguageCommand,
            _ => throw new ArgumentOutOfRangeException(nameof(route))
        };
        command.Execute(null);
    }
    public void OpenDesktopFolder() => Vm.OpenDesktopFolderCommand.Execute(null);
    public void OpenFileExplorer() => Vm.OpenFileExplorerCommand.Execute(null);
    public void OpenTerminal() => Vm.OpenTerminalCommand.Execute(null);
    public Task ExecuteDesktopEntryActionAsync(string entryId, DesktopEntryAction action, CancellationToken cancellationToken = default)
    {
        var entry = Find(entryId);
        if (entry is null) return Task.CompletedTask;
        switch (action)
        {
            case DesktopEntryAction.Rename when entry is DesktopFileEntryViewModel target:
                return Vm.RenameDesktopEntryCommand.ExecuteAsync(target);
            case DesktopEntryAction.Delete:
                return Vm.DeleteDesktopItemsCommand.ExecuteAsync(entry);
            case DesktopEntryAction.PinToTaskbar or DesktopEntryAction.UnpinFromTaskbar:
                return Vm.DesktopApplicationId(entry) is { } appId ? SetTaskbarPinnedAsync(appId, action == DesktopEntryAction.PinToTaskbar, cancellationToken) : Task.CompletedTask;
            case DesktopEntryAction.Open:
                return OpenDesktopEntryAsync(entryId, cancellationToken);
            case DesktopEntryAction.Properties when entry is AppEntryViewModel app:
                Vm.ShowDesktopAppDetailsCommand.Execute(app);
                return Task.CompletedTask;
        }

        if (entry is not DesktopFileEntryViewModel file) return Task.CompletedTask;
        var command = action switch
        {
            DesktopEntryAction.OpenWith => Vm.OpenDesktopEntryWithCommand,
            DesktopEntryAction.Copy => Vm.CopyDesktopEntryCommand,
            DesktopEntryAction.Cut => Vm.CutDesktopEntryCommand,
            DesktopEntryAction.Paste => Vm.PasteDesktopCommand,
            DesktopEntryAction.ShowInExplorer => Vm.ShowDesktopEntryInExplorerCommand,
            DesktopEntryAction.Properties => Vm.ShowDesktopEntryPropertiesCommand,
            _ => null,
        };
        command?.Execute(file);
        return Task.CompletedTask;
    }
    private object? Find(string entryId) => Vm.DesktopItems.FirstOrDefault(x => string.Equals(EntryId(x), entryId, StringComparison.Ordinal));
    private void Entry(string id, System.Windows.Input.ICommand command) { var entry = Find(id); if (entry is not null) command.Execute(entry); }
    private static string EntryId(object item) => item switch { DesktopFileEntryViewModel f => "file:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(f.Entry.Path)))[..16], AppEntryViewModel a => "app:" + a.Id.Value, ShortcutEntryViewModel s => "shortcut:" + s.Shortcut.Id, _ => string.Empty };
}

/// <summary>
/// Keeps the public shell contract in step with the client-owned view model without leaking any
/// client UI types into external desktop packages.
/// </summary>
internal sealed class DesktopShellStateAdapter : IDisposable
{
    private readonly DesktopShellViewModel _workspace;
    private readonly ShellStateStore _state;
    private readonly IShellCatalog _catalog;
    private readonly HashSet<INotifyPropertyChanged> _desktopItems = [];
    private bool _disposed;

    public DesktopShellStateAdapter(DesktopShellViewModel workspace, ShellStateStore state, IShellCatalog catalog)
    {
        _workspace = workspace;
        _state = state;
        _catalog = catalog;
        _workspace.StartApps.CollectionChanged += OnCollectionChanged;
        _workspace.DesktopItems.CollectionChanged += OnCollectionChanged;
        _workspace.TaskbarGroups.CollectionChanged += OnCollectionChanged;
        _workspace.PropertyChanged += OnWorkspacePropertyChanged;
        _workspace.Settings.PropertyChanged += OnSettingsPropertyChanged;
        _catalog.Changed += OnCatalogChanged;
        RefreshDesktopItemSubscriptions();
        Current = CreateSnapshot();
    }

    public ShellDesktopState Current { get; private set; }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _workspace.StartApps.CollectionChanged -= OnCollectionChanged;
        _workspace.DesktopItems.CollectionChanged -= OnCollectionChanged;
        _workspace.TaskbarGroups.CollectionChanged -= OnCollectionChanged;
        _workspace.PropertyChanged -= OnWorkspacePropertyChanged;
        _workspace.Settings.PropertyChanged -= OnSettingsPropertyChanged;
        _catalog.Changed -= OnCatalogChanged;
        foreach (var item in _desktopItems) item.PropertyChanged -= OnDesktopItemPropertyChanged;
        _desktopItems.Clear();
    }

    private void OnCollectionChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        RefreshDesktopItemSubscriptions();
        Publish();
    }
    private void OnCatalogChanged(object? sender, EventArgs args) => Publish();

    private void OnWorkspacePropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_disposed) return;
        if (args.PropertyName is nameof(DesktopShellViewModel.Clock) or nameof(DesktopShellViewModel.DateText)
            or nameof(DesktopShellViewModel.HostZoneText) or nameof(DesktopShellViewModel.FullDateText)
            or nameof(DesktopShellViewModel.CompactDateText))
        {
            Current = Current with { Clock = _workspace.Clock, DateText = _workspace.DateText,
                HostZoneText = _workspace.HostZoneText, FullDateText = _workspace.FullDateText,
                CompactDateText = _workspace.CompactDateText };
            _state.PublishDesktop(Current);
            return;
        }
        if (args.PropertyName is nameof(DesktopShellViewModel.AreDesktopIconsVisible) or nameof(DesktopShellViewModel.ConnectionUser))
            Publish();
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is null or nameof(ShellSettings.CurrentWallpaper) or nameof(ShellSettings.PinnedAppIds))
            Publish();
    }

    private void OnDesktopItemPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(AppEntryViewModel.AvailabilityText) or nameof(AppEntryViewModel.IsReady)
            or nameof(AppEntryViewModel.IsDesktopSelected)
            or nameof(DesktopFileEntryViewModel.IsDesktopSelected)
            or nameof(ShortcutEntryViewModel.IsDesktopSelected))
            Publish();
        else if (sender is TaskbarGroupViewModel) Publish();
    }

    private void RefreshDesktopItemSubscriptions()
    {
        var current = _workspace.DesktopItems.OfType<INotifyPropertyChanged>().Concat(_workspace.StartApps).Concat(_workspace.TaskbarGroups).ToHashSet();
        foreach (var item in _desktopItems.Except(current).ToArray())
        {
            item.PropertyChanged -= OnDesktopItemPropertyChanged;
            _desktopItems.Remove(item);
        }
        foreach (var item in current.Except(_desktopItems))
        {
            item.PropertyChanged += OnDesktopItemPropertyChanged;
            _desktopItems.Add(item);
        }
    }

    private void Publish()
    {
        if (_disposed) return;
        var snapshot = CreateSnapshot();
        if (!(Current.TaskbarEntries ?? []).SequenceEqual(snapshot.TaskbarEntries ?? []))
            TaskbarPreviewDiagnostics.Record("pin.shell.publish", new { entries = snapshot.TaskbarEntries?.Select(entry => new { app = entry.Id.Value, entry.IsPinned, entry.IsRunning }).ToArray() });
        Current = snapshot;
        _state.PublishDesktop(Current);
    }

    private ShellDesktopState CreateSnapshot()
    {
        var applications = _workspace.StartApps
            .Select(app => new ShellApplicationEntry(app.Id, app.DisplayName, app.IconGlyph, app.Description, app.IconImage, ToAvailability(app)))
            .ToArray();
        var entries = _workspace.DesktopItems.Select(ToEntry).Where(entry => entry is not null).Cast<ShellDesktopEntry>().ToArray();
        var desktopStyles = _catalog.Available
            .Where(shell => shell.Source == ShellSourceKind.ExternalPackage && shell.IsAvailable)
            .Select(shell => new ShellDesktopStyleEntry(shell.Id, shell.DisplayName, shell.Version))
            .ToArray();
        return new ShellDesktopState(applications, entries, _workspace.AreDesktopIconsVisible, _workspace.IsWorkspaceDesktop, desktopStyles,
            _workspace.Settings.CurrentWallpaper, ThemeResources.Brush("DesktopItemLabelForegroundBrush"),
            _workspace.TaskbarGroups.Select(group => new ShellTaskbarEntry(group.AppId, group.DisplayName, group.IconGlyph, group.IconImage, group.IsPinned, group.WindowCount, group.IsActive, group.NeedsAttention)).ToArray(),
            _workspace.ConnectionUserName, _workspace.Clock, _workspace.DateText, _workspace.HostZoneText, _workspace.FullDateText, _workspace.CompactDateText);
    }

    private static ShellApplicationAvailability? ToAvailability(AppEntryViewModel app) => app.HasAvailabilityBadge
        ? new ShellApplicationAvailability(app.AvailabilityState!, app.AvailabilityText.Resolve(), app.IsReady) : null;

    private ShellDesktopEntry? ToEntry(object item) => item switch
    {
        AppEntryViewModel app => new ShellDesktopEntry("app:" + app.Id.Value, app.DisplayName,
            ShellDesktopEntryKind.Application, app.IconGlyph, app.Id, app.IsDesktopSelected, app.IconImage, _workspace.IsTaskbarPinned(app.Id), ToAvailability(app)),
        DesktopFileEntryViewModel file => new ShellDesktopEntry("file:" + EntryHash(file.Entry.Path), file.DisplayName,
            file.IsDirectory ? ShellDesktopEntryKind.Folder : ShellDesktopEntryKind.File, file.IconGlyph, null, file.IsDesktopSelected, file.IconImage),
        ShortcutEntryViewModel shortcut => new ShellDesktopEntry("shortcut:" + shortcut.Shortcut.Id, shortcut.DisplayName,
            ShellDesktopEntryKind.Shortcut, shortcut.IconGlyph, _workspace.DesktopApplicationId(shortcut), shortcut.IsDesktopSelected, null, _workspace.DesktopApplicationId(shortcut) is { } appId && _workspace.IsTaskbarPinned(appId)),
        _ => null,
    };

    private static string EntryHash(string path) => Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(path)))[..16];
}

/// <summary>Single trusted client adapter for dialogs; packages receive only the narrow overlay contract.</summary>
public sealed class DesktopShellOverlayService : IShellOverlayService
{
    private DesktopShellViewModel? _vm;
    public void Configure(DesktopShellViewModel vm)
    {
        vm.WelcomeRegistry = App.Services.GetRequiredService<RelaxKonOS.AppSDK.IServerRegistry>();
        ConfigureDisplay(vm, App.Services.GetRequiredService<ApplicationManager>());
        vm.RequestDesktopConfirmAsync = (title, message, confirm) => Dialog<bool>(vm, title, new Size(460, 220), done => new ConfirmDialogView
        { DataContext = new ConfirmDialogViewModel(message, done, confirm) }).ContinueWith(task => task.Result == true);
        vm.RequestDesktopFolderNameAsync = directory => Dialog<string>(vm, LocalizedText.Get("explorer.new_folder"), new Size(460, 240), done => new TextInputDialogView
        {
            DataContext = new TextInputDialogViewModel(LocalizedText.Get("explorer.cloud.new_folder"), LocalizedText.Get("explorer.new_folder"),
                done, LocalizedText.Get("common.create"), name => RelaxKonOS.Client.Apps.Explorer.Models.ExplorerPath.IsValidName(name, directory)
                    ? null : LocalizedText.Get("explorer.status.file_name_invalid"))
        });
        vm.RequestDesktopRenameAsync = entry => Dialog<string>(vm, LocalizedText.Get("common.rename"), new Size(460, 220), done => new TextInputDialogView
        { DataContext = TextInputDialogViewModel.ForRename(entry, done) });
        vm.RequestDesktopOpenWithAsync = (apps, extension) => Dialog<OpenWithChoice>(vm, LocalizedText.Get("explorer.open_with"), new Size(500, 360), done => new OpenWithDialogView
        { DataContext = new OpenWithDialogViewModel(apps, extension, done) });
        var metadataClient = App.Services.GetRequiredService<IExplorerClient>();
        var metadataContext = new RelaxKonOS.AppSDK.AppContext(new AppId("relaxkonos.explorer"),
            App.Services.GetRequiredService<RelaxKonOS.WindowManager.IWindowManager>(), App.Services);
        async Task<FilePropertiesDto> SaveMetadataAsync(string path, Func<Task<FilePropertiesDto>> save)
        {
            try { return await save(); }
            catch (RelaxKonOsAuthException error) when (error.Type.EndsWith("/elevation-required", StringComparison.Ordinal))
            {
                if (!await ExplorerHostWorkspace.RequestOperationElevationAsync(metadataContext, metadataClient, [path], FileElevationCapability.Write))
                    throw new OperationCanceledException();
                return await save();
            }
        }
        vm.ShowDesktopPropertiesAsync = properties => vm.WindowManager.ShowShellDialogAsync<bool>(LocalizedText.Get("explorer.properties"),
            dialog => FilePropertiesDialogView.Create(dialog, new FilePropertiesDialogViewModel(properties,
                (mode, recursive) => SaveMetadataAsync(properties.Path, () => vm.SetDesktopUnixPermissionsAsync(properties.Path, mode, recursive)),
                dialog.Cancel,
                App.Services.GetRequiredService<IAuthSession>().CurrentServer?.Host?.Mode == ServerMode.System
                    ? (owner, group, recursive) => SaveMetadataAsync(properties.Path, () => metadataClient.SetUnixOwnershipAsync(properties.Path, owner, group, recursive))
                    : null)), new Size(720, 620));
        vm.ShowDesktopFileErrorAsync = async (title, message) => await Dialog<bool>(vm, title, new Size(460, 210), done =>
        {
            var button = new Button { Content = LocalizedText.Get("common.ok"), HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };
            button.Click += (_, _) => done(true);
            return new StackPanel { Margin = new Avalonia.Thickness(20), Spacing = 16, Children =
                { new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap }, button } };
        });
    }

    internal void ConfigureDisplay(DesktopShellViewModel vm, ApplicationManager applications)
    {
        _vm = vm;
        Task<DesktopSetupResult> ShowDisplayAsync(Func<Task<bool>>? setupCurrent, bool focusReadyApps)
        {
            var firstTime = setupCurrent is not null;
            return vm.WindowManager.ShowShellDialogAsync<DesktopSetupResult>(
                LocalizedText.Get(firstTime ? "shell.desktop_display.welcome_title" : "shell.desktop_display.title"),
                dialog =>
                {
                    var view = new Views.Shell.DesktopDisplayDialogs(vm.Settings, applications, vm.CreateDisplaySave(setupCurrent),
                        dialog.Close, firstTime, focusReadyApps);
                    dialog.CanCancelAsync = () => Task.FromResult(!view.IsSaving);
                    return view;
                }, firstTime ? new Size(580, 560) : new Size(560, 520));
        }
        vm.RequestOpenDesktopDisplaySettingsAsync = focusReadyApps => ShowDisplayAsync(null, focusReadyApps);
        vm.RequestFirstTimeDesktopSetupAsync = setupCurrent => ShowDisplayAsync(setupCurrent, false);
    }
    public Task ShowDesktopDisplaySettingsAsync(bool focusReadyApps, CancellationToken cancellationToken = default) =>
        _vm?.OpenDesktopDisplaySettingsCommand.ExecuteAsync(focusReadyApps) ?? Task.CompletedTask;
    public Task<DesktopSetupResult> ShowFirstRunDesktopSetupAsync(CancellationToken cancellationToken = default) =>
        _vm?.TryTriggerFirstTimeSetupAsync(manual: true, cancellationToken) ?? Task.FromResult(DesktopSetupResult.Cancelled);

    private static Task<TResult?> Dialog<TResult>(DesktopShellViewModel vm, string title, Size size, Func<Action<TResult?>, Control> content) =>
        vm.WindowManager.ShowShellDialogAsync<TResult>(title, dialog => content(result => dialog.Close(result!)), size);
}
