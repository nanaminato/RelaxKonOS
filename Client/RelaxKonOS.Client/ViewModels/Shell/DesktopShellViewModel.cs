using RelaxKonOS.Client.Apps.ComponentCenter;
using RelaxKonOS.Client.Services.HostSettings;
using RelaxKonOS.Client.Services.WorkspaceSettings;
using System.Collections.ObjectModel;
using Avalonia.Threading;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Diagnostics;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.Services.DesktopRestore;
using RelaxKonOS.Protocol.Desktop;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Client.Services.VirtualSystemDrive;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Shell;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Core.VirtualSystemDrive;
using RelaxKonOS.Runtime;
using WindowManagerService = RelaxKonOS.WindowManager.WindowManager;

namespace RelaxKonOS.Client.ViewModels.Shell;

/// <summary>
/// Root view-model for the RelaxKonOS desktop shell. Owns the window manager facade exposed to
/// the view, the desktop / start menu application entries, the taskbar window list and the clock.
/// </summary>
public partial class DesktopShellViewModel : ObservableObject, ITaskbarPreviewContext
{
    private readonly WindowManagerService _windowManager;
    private readonly ApplicationManager _applications;
    private readonly ShellSettings _settings;
    private readonly LocalizationService _localization;
    private readonly Action _shutdown;
    private readonly IAuthSession _session;
    private readonly SshDesktopSession _sshDesktop;
    private readonly DesktopRestoreOrchestrator _desktopRestore;
    private readonly IExplorerClient _files;
    private readonly IRemoteFileClipboard _fileClipboard;
    private readonly DefaultAppRegistry _defaultApps;
    private readonly IWorkspaceSettingsService _settingsClient;
    private readonly IAppActivationDiagnostics _activationDiagnostics;
    private readonly ITextFileSniffer _textSniffer;
    private readonly PreferencesSync _preferencesSync;
    private readonly DesktopSetupFlow _setup;
    internal IServerRegistry? WelcomeRegistry { get; set; }
    private readonly ShortcutStore _shortcuts;
    private readonly ShortcutActivationRouter _shortcutRouter;
    private int _desktopFileLoadGeneration;
    private int _shortcutLoadGeneration;
    private readonly IHostTimeService _hostTime;
    private readonly IApplicationAvailabilityProvider? _availability;
    private List<AppEntryViewModel> _allApplications = [];
    public IReadOnlyList<AppEntryViewModel> AllApplications => _allApplications;
    private bool _availabilityRefreshRunning;
    private bool _availabilityRefreshRequested;
    private long _lastAvailabilityRefresh;

    public bool IsSshDesktop => _sshDesktop.IsConnected;
    public bool IsWorkspaceDesktop => !IsSshDesktop;
    public bool IsServerConnected => _session.State == AuthSessionState.Authenticated || _sshDesktop.IsConnected;
    public string ServerConnectionStatus => IsServerConnected ? ConnectionServer : T("shell.connection.not_connected", "Not connected");

    /// <summary>打开桌面显示配置窗口的回调。由 View 层设置。</summary>
    public Func<bool, Task>? RequestOpenDesktopDisplaySettingsAsync { get; set; }

    /// <summary>请求首次桌面配置引导弹窗的回调。由 View 层设置。</summary>
    internal Func<Func<Task<bool>>, Task<DesktopSetupResult>>? RequestFirstTimeDesktopSetupAsync { get; set; }

    /// <summary>请求切换宿主远程桌面窗口的全屏状态。由 MainWindow 设置。</summary>
    public Action? RequestToggleHostFullScreen { get; set; }

    public DesktopShellViewModel(
        WindowManagerService windowManager,
        ApplicationManager applications,
        ShellSettings settings,
        LocalizationService localization,
        IAuthSession session,
        SshDesktopSession sshDesktop,
        Action shutdown,
        DesktopRestoreOrchestrator desktopRestore,
        IExplorerClient files,
        IRemoteFileClipboard fileClipboard,
        DefaultAppRegistry defaultApps,
        IWorkspaceSettingsService settingsClient,
        IAppActivationDiagnostics activationDiagnostics,
        ITextFileSniffer textSniffer,
        PreferencesSync preferencesSync,
        DesktopWelcomePreferenceStore desktopWelcomePreferences,
        ShortcutStore shortcuts,
        ShortcutActivationRouter shortcutRouter,
        IHostTimeService hostTime,
        IApplicationAvailabilityProvider? availability)
    {
        _windowManager = windowManager;
        _applications = applications;
        _settings = settings;
        _localization = localization;
        _session = session;
        _sshDesktop = sshDesktop;
        _shutdown = shutdown;
        _desktopRestore = desktopRestore;
        _files = files;
        _fileClipboard = fileClipboard;
        _defaultApps = defaultApps;
        _settingsClient = settingsClient;
        _activationDiagnostics = activationDiagnostics;
        _textSniffer = textSniffer;
        _preferencesSync = preferencesSync;
        _setup = new(desktopWelcomePreferences);
        _shortcuts = shortcuts;
        _shortcutRouter = shortcutRouter;
        _hostTime = hostTime;
        _availability = availability;
        if (_availability is not null) _availability.Changed += (_, _) => Dispatcher.UIThread.Post(PopulateDesktop);

        _windowManager.WindowOpened += (_, window) =>
        {
            TraceTaskbar("manager.windowOpened");
            // A close guard can open a dialog while the pointer is still over its thumbnail.
            if (window.IsModalDialog) OpenTaskbarGroup = null;
            RefreshTaskbarGroups();
        };
        _windowManager.WindowClosed += (_, _) => { TraceTaskbar("manager.windowClosed"); RefreshTaskbarGroups(); };
        _windowManager.ActiveWindowChanged += (_, _) => { TraceTaskbar("manager.activeChanged"); RefreshTaskbarGroups(); };
        _applications.RegistryChanged += (_, _) => Dispatcher.UIThread.Post(PopulateDesktop);
        _session.StateChanged += (_, state) => Dispatcher.UIThread.Post(() =>
        {
            if (state.State != AuthSessionState.Authenticated)
                _fileClipboard.Clear();
            ResetHostClock();
            OnPropertyChanged(nameof(IsServerConnected));
            NotifyConnectionDetails();
            PopulateDesktop();
        });
        _localization.LanguageChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            PopulateDesktop();
            OnPropertyChanged(nameof(HostFullScreenMenuText));
            NotifyConnectionDetails();
        });
        _settings.DesktopDisplayChanged += (_, _) => Dispatcher.UIThread.Post(PopulateDesktop);
        _settings.VisualEffectsChanged += (_, _) => Dispatcher.UIThread.Post(ApplyVisualEffects);
        ApplyVisualEffects();

        StartClock();
    }

    /// <summary>首次桌面配置引导。仅在回调已就绪且需要时触发。
    /// 由 View 的 Loaded 回调调用，确保对话框基础设施（WindowManager/回调委托）已就绪。</summary>
    public async Task<DesktopSetupResult> TryTriggerFirstTimeSetupAsync(bool manual = false, CancellationToken ct = default)
    {
        if (_sshDesktop.IsConnected || WelcomeLogin.Capture(_session) is not { } login ||
            WelcomeRegistry is not { } registry || RequestFirstTimeDesktopSetupAsync is not { } show)
            return DesktopSetupResult.Cancelled;
        ct.ThrowIfCancellationRequested();
        await EnsureWorkspacePreferencesAsync();
        if (_preferencesSync.AppliedGeneration is not { } generation) return DesktopSetupResult.Cancelled;
        bool Current() => !ct.IsCancellationRequested && !generation.IsCancellationRequested &&
            !_sshDesktop.IsConnected && WelcomeLogin.Capture(_session) == login;
        async Task<DesktopSetupResult> Show(WelcomeScope scope)
        {
            async Task<bool> VerifyAsync() => Current() &&
                (scope.ServerInstanceId == Guid.Empty || await login.ResolveAsync(registry) == scope) && Current();
            return await show(VerifyAsync);
        }
        var result = await _setup.RunAsync(login, Current, () => _settings.HasCompletedFirstTimeSetup,
            () => login.ResolveAsync(registry), Show, manual);
        if (!Current()) return DesktopSetupResult.Cancelled;
        if (result == DesktopSetupResult.Saved)
        {
            _settings.HasCompletedFirstTimeSetup = true;
            PopulateDesktop();
        }
        return result;
    }

    /// <summary>Loads the workspace-owned shell preference before a desktop shell is selected.</summary>
    public Task EnsureWorkspacePreferencesAsync() => _sshDesktop.IsConnected
        ? Task.CompletedTask : _preferencesSync.EnsureCurrentWorkspacePreferencesAsync();

    public WindowManagerService WindowManager => _windowManager;
    public ShellSettings Settings => _settings;
    private void NotifyConnectionDetails()
    {
        OnPropertyChanged(nameof(ServerConnectionStatus));
        OnPropertyChanged(nameof(ConnectionBarHost));
        OnPropertyChanged(nameof(ConnectionBarPort));
        OnPropertyChanged(nameof(ConnectionServer));
        OnPropertyChanged(nameof(ConnectionUser));
        OnPropertyChanged(nameof(ConnectionWorkspace));
        OnPropertyChanged(nameof(CanCopyServer));
        OnPropertyChanged(nameof(CanCopyUser));
        OnPropertyChanged(nameof(CanCopyWorkspace));
    }

    private static string? NonBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
    private string? ConnectionAddress => NonBlank(_sshDesktop.Endpoint?.DisplayName ?? _session.EffectiveBaseUrl);
    internal string? ConnectionUserName => NonBlank(_sshDesktop.Endpoint?.UserName ?? _session.CurrentUser?.Username);
    private string? WorkspaceName => IsWorkspaceDesktop ? NonBlank(_session.CurrentWorkspace?.Name) : null;
    public bool CanCopyServer => ConnectionAddress is not null;
    public bool CanCopyUser => ConnectionUserName is not null;
    public bool CanCopyWorkspace => WorkspaceName is not null;
    public string ConnectionServer => ConnectionAddress ?? T("shell.connection.not_connected", "Not connected");
    public string ConnectionBarHost => BarEndpoint.Host;
    public string ConnectionBarPort => BarEndpoint.Port;

    private (string Host, string Port) BarEndpoint
    {
        get
        {
            if (_sshDesktop.Endpoint is { } ssh)
            {
                var address = ssh.DisplayName;
                var separator = address.LastIndexOf(':');
                return (address[..separator], address[separator..]);
            }
            if (!Uri.TryCreate(ConnectionAddress, UriKind.Absolute, out var uri) ||
                uri.Scheme is not ("https" or "http") || uri.PathAndQuery != "/" || uri.Fragment.Length != 0)
                return (ConnectionServer, string.Empty);

            var host = uri.Scheme == "http" ? "http://" + uri.Host : uri.Host;
            return (host, uri.IsDefaultPort ? string.Empty : $":{uri.Port}");
        }
    }

    public string ConnectionUser => ConnectionUserName ?? T("shell.connection.unknown_user", "Unknown user");
    public string ConnectionWorkspace => WorkspaceName ?? T("shell.connection.default_workspace", "Default workspace");

    /// <summary>Called by the view after WindowManager has attached the desktop window host.</summary>
    public Task RestoreDesktopStateAsync(CancellationToken cancellationToken = default) =>
        _sshDesktop.IsConnected ? Task.CompletedTask : _desktopRestore.RestoreAsync(cancellationToken);

    public ObservableCollection<AppEntryViewModel> DesktopIcons { get; } = new();
    public ObservableCollection<ShortcutEntryViewModel> DesktopShortcuts { get; } = new();
    /// <summary>Entries from the authenticated user's remote Desktop special folder.</summary>
    public ObservableCollection<DesktopFileEntryViewModel> DesktopFiles { get; } = new();
    /// <summary>Application launchers and remote desktop files in the shared icon grid.</summary>
    public ObservableCollection<object> DesktopItems { get; } = new();
    public ObservableCollection<AppEntryViewModel> StartApps { get; } = new();
    /// <summary>Application-only results for shells that expose an application overview search.</summary>
    public ObservableCollection<AppEntryViewModel> StartSearchResults { get; } = new();

    [ObservableProperty] private bool _isStartOpen;
    [ObservableProperty] private string _startSearchQuery = string.Empty;
    [ObservableProperty] private bool _areDesktopIconsVisible = true;

    partial void OnAreDesktopIconsVisibleChanged(bool value)
    {
        if (!value) SetDesktopSelection([]);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HostFullScreenMenuText))]
    private bool _isHostFullScreen;

    /// <summary>macOS-style Window menu label for the host remote-desktop window.</summary>
    public string HostFullScreenMenuText => T(
        IsHostFullScreen ? "shell.full_screen.exit" : "shell.full_screen.enter",
        IsHostFullScreen ? "Exit full screen" : "Full screen");

    [RelayCommand]
    private void Shutdown() => _shutdown.Invoke();

    /// <summary>Refreshes application launchers and the authenticated user's desktop files.</summary>
    [RelayCommand]
    private void RefreshDesktop() => PopulateDesktop();

    [RelayCommand]
    private void SelectDesktopItem(object? item)
    {
        SetDesktopSelection(item is null ? [] : [item]);
    }

    public static bool IsDesktopItemSelected(object item) => item switch
    {
        AppEntryViewModel app => app.IsDesktopSelected,
        ShortcutEntryViewModel shortcut => shortcut.IsDesktopSelected,
        DesktopFileEntryViewModel file => file.IsDesktopSelected,
        _ => false,
    };

    public void SetDesktopSelection(IEnumerable<object> items)
    {
        var selected = AreDesktopIconsVisible ? items.ToHashSet() : [];
        foreach (var item in DesktopItems)
        {
            var value = selected.Contains(item);
            switch (item)
            {
                case AppEntryViewModel app: app.IsDesktopSelected = value; break;
                case ShortcutEntryViewModel shortcut: shortcut.IsDesktopSelected = value; break;
                case DesktopFileEntryViewModel file: file.IsDesktopSelected = value; break;
            }
        }
    }

    public void ToggleDesktopSelection(object item) => SetDesktopSelection(
        DesktopItems.Where(IsDesktopItemSelected).Where(candidate => !ReferenceEquals(candidate, item))
            .Concat(IsDesktopItemSelected(item) ? [] : new[] { item }));

    public object[] DesktopSelectionFor(object item) => IsDesktopItemSelected(item)
        ? DesktopItems.Where(IsDesktopItemSelected).ToArray() : [item];

    public AppId? DesktopApplicationId(object item) => item switch
    {
        AppEntryViewModel app => app.Id,
        ShortcutEntryViewModel shortcut when shortcut.Shortcut.Kind == RelaxKonOsShortcutKind.Application => new AppId(shortcut.Shortcut.Target),
        _ => null,
    };
    [RelayCommand]
    private void ClearDesktopSelection() => SelectDesktopItem(null);

    [RelayCommand]
    private void ToggleHostFullScreen() => RequestToggleHostFullScreen?.Invoke();

    private void ApplyVisualEffects()
    {
        TraceTaskbar("vm.effects.changed");
        _windowManager.SetVisualEffects(_settings.ShowWindowShadows, _settings.ShowWindowContentsWhileDragging);
        if (!_settings.ShowTaskbarWindowPreviews)
            OpenTaskbarGroup = null;
    }

    // ── 桌面显示配置相关命令 ──

    /// <summary>打开"配置桌面显示项目"窗口。</summary>
    [RelayCommand]
    private async Task OpenDesktopDisplaySettingsAsync(bool? focusReadyApps)
    {
        if (_sshDesktop.IsConnected) return;
        if (RequestOpenDesktopDisplaySettingsAsync is not null)
            await RequestOpenDesktopDisplaySettingsAsync(focusReadyApps == true);
    }

    internal Func<DesktopDisplaySettingsDto, Task<bool>> CreateDisplaySave(Func<Task<bool>>? verifySetup)
    {
        var endpoint = _sshDesktop.Endpoint;
        var service = _session.ServiceId;
        var login = _session.CurrentSession?.Id;
        var workspace = _session.CurrentWorkspace?.Id;
        var expectedRevision = _settings.PreferencesRevision;
        bool Current() => ReferenceEquals(endpoint, _sshDesktop.Endpoint) &&
            (endpoint is not null || (_session.State == AuthSessionState.Authenticated &&
                service == _session.ServiceId && login == _session.CurrentSession?.Id &&
                workspace == _session.CurrentWorkspace?.Id));

        return async draft =>
        {
            if (verifySetup is not null && !await verifySetup()) return false;
            if (!Current() || _settings.PreferencesRevision != expectedRevision) return false;
            var preferences = _settings.ToPreferences(endpoint is null ? _defaultApps.Snapshot : []);
            var display = preferences.DesktopDisplay!;
            display.ShowBuiltInApps = draft.ShowBuiltInApps;
            display.VisibleAppIds = draft.VisibleAppIds;
            display.OnlyReadyApplications = draft.OnlyReadyApplications;
            display.ShowServerDesktopFiles = draft.ShowServerDesktopFiles;
            display.ShowServerDesktopShortcuts = draft.ShowServerDesktopShortcuts;
            if (verifySetup is not null) display.HasCompletedFirstTimeSetup = true;
            if (endpoint is not null)
                _sshDesktop.SavePreferences(preferences);
            else if (workspace is { } id && _session.EffectiveBaseUrl is { } url && _session.Tokens is { } tokens)
            {
                WorkspacePreferencesDto saved;
                try { saved = await _settingsClient.SaveAsync(url, tokens.AccessToken, id, preferences); }
                catch (Exception) when (!Current()) { return false; }
                if (verifySetup is not null && (saved.DesktopDisplay?.HasCompletedFirstTimeSetup != true || !await verifySetup()))
                    return false;
                if (!Current()) return false;
                if (_settings.PreferencesRevision != expectedRevision && _settings.PreferencesRevision != saved.Revision)
                    return false;
            }
            else return false;
            return Current();
        };
    }

    /// <summary>保存桌面显示配置到服务端（fire-and-forget，忽略瞬时错误）。</summary>
    public async Task SavePreferencesFireAndForgetAsync()
    {
        var saveId = Guid.NewGuid();
        if (_sshDesktop.IsConnected) { TaskbarPreviewDiagnostics.Record("pin.save.ssh", new { saveId, pins = _settings.PinnedAppIds.ToArray() }); _sshDesktop.SavePreferences(); return; }
        if (_session is not { State: AuthSessionState.Authenticated, EffectiveBaseUrl: { } url, Tokens: { } tokens, CurrentWorkspace: { } workspace })
        {
            TaskbarPreviewDiagnostics.Record("pin.save.skipped", new { saveId, reason = "no_authenticated_workspace", authState = _session.State.ToString() });
            return;
        }
        try
        {
            var submitted = _settings.ToPreferences(_defaultApps.Snapshot);
            TaskbarPreviewDiagnostics.Record("pin.save.begin", new { saveId, workspaceId = workspace.Id, submitted.Revision, pins = submitted.DesktopDisplay?.PinnedAppIds.ToArray() });
            var saved = await _settingsClient.SaveAsync(url, tokens.AccessToken, workspace.Id, submitted);
            TaskbarPreviewDiagnostics.Record("pin.save.completed", new { saveId, saved.Revision, saved.PersistedRevision, pins = saved.DesktopDisplay?.PinnedAppIds.ToArray() });
        }
        catch (Exception exception)
        {
            TaskbarPreviewDiagnostics.Record("pin.save.failed", new { saveId, failure = WorkspacePreferencesDiagnostics.Classify(exception).ToString(), exceptionType = exception.GetType().Name, httpStatus = (exception as RelaxKonOsAuthException)?.Status });
            // 保存失败不阻塞用户操作，下次同步时回退
        }
    }

    private void RefreshDesktopItems()
    {
        var desired = DesktopIcons.Cast<object>().Concat(DesktopShortcuts).Concat(DesktopFiles).ToArray();
        ReconcileEntries(DesktopItems, desired);
    }

    private static void ReconcileEntries<T>(ObservableCollection<T> items, T[] desired) where T : class
    {
        var retained = desired.ToHashSet();
        for (var index = items.Count - 1; index >= 0; index--)
            if (!retained.Contains(items[index])) items.RemoveAt(index);
        for (var index = 0; index < desired.Length; index++)
        {
            if (index < items.Count && ReferenceEquals(items[index], desired[index])) continue;
            var current = items.IndexOf(desired[index]);
            if (current < 0) items.Insert(index, desired[index]);
            else items.Move(current, index);
        }
    }

    private string T(string key, string englishFallback) => _localization.Get(key, englishFallback);
}
