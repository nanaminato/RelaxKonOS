using System.Windows.Input;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Protocol.Common;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Settings.Contracts;

namespace RelaxKonOS.App.Settings.Views;

internal sealed partial class SystemOverviewEditor : ObservableObject, ISettingsSystemEditor
{
    private readonly ISettingsSessionOverview _connection;
    private readonly ISystemLanguage _language;
    private readonly Func<string, string, string> _localize;
    private IReadOnlyList<ServerModuleDto> _moduleInventory = [];
    private bool _moduleInventoryUnavailable;
    private bool _usageMemoryCleared;
    private bool _disposed;
    private int _connectionRevision;

    public Action? RequestServerModules { get; set; }
    [RelayCommand] private void OpenServerModules() => RequestServerModules?.Invoke();
    public Func<Task>? RequestServerHttpsAsync { get; set; }
    [RelayCommand]
    public Task OpenServerHttpsAsync() => RequestServerHttpsAsync?.Invoke() ?? Task.CompletedTask;

    public Action? ClearUsageMemoryAction { get; set; }
    [RelayCommand]
    private void ClearUsageMemory()
    {
        ClearUsageMemoryAction?.Invoke();
        _usageMemoryCleared = true;
        OnPropertyChanged(nameof(UsageMemoryStatus));
    }

    public SystemOverviewEditor(ISettingsSessionOverview connection, ISystemLanguage language,
        Func<string, string, string> localize, IHostIdentityEditor hostIdentity)
    {
        _connection = connection;
        _language = language;
        _localize = localize;
        HostIdentity = hostIdentity;
        _connection.Changed += OnConnectionChanged;
        _language.LanguageChanged += OnLanguageChanged;
    }

    [ObservableProperty] private IReadOnlyList<ServerModuleRow> _serverModules = [];
    public string ServerModulesStatus => _moduleInventoryUnavailable
        ? T("settings.server_modules.unavailable", "The server did not report its modules.") : "";
    public bool HasServerModulesStatus => _moduleInventoryUnavailable;
    public object? UsageMemoryStatus => _usageMemoryCleared ? T("settings.usage_memory.cleared", "") : null;

    private string T(string key, string fallback) => _localize(key, fallback);

    /// <summary>
    /// Reads the inventory for display. Resolving the catalog's cache first keeps a page visit from
    /// turning into a request when the login already prefetched it; a failed read reports itself
    /// instead of silently showing an empty list, which would read as "this server has no modules".
    /// </summary>
    public async Task RefreshServerModulesAsync()
    {
        if (_disposed || _connection.Snapshot.State != SettingsConnectionState.Connected) return;
        var revision = _connectionRevision;
        var modules = await _connection.ReadServerModulesAsync();
        if (_disposed || revision != _connectionRevision) return;
        _moduleInventory = modules ?? [];
        _moduleInventoryUnavailable = modules is null;
        RefreshModulePresentation();
    }

    private void RefreshModulePresentation()
    {
        ServerModules = BuildRows(_moduleInventory, T);
        OnPropertyChanged(nameof(ServerModulesStatus));
        OnPropertyChanged(nameof(HasServerModulesStatus));
    }

    [RelayCommand]
    private Task RefreshServerModules() => RefreshServerModulesAsync();

    /// <summary>
    /// Turns the protocol inventory into display rows. Kept pure and static so the wording of the
    /// two refusal reasons can be checked without building a window or a live login.
    /// </summary>
    public static IReadOnlyList<ServerModuleRow> BuildRows(IReadOnlyList<ServerModuleDto> modules,
        Func<string, string, string> localize)
    {
        var rows = new List<ServerModuleRow>(modules.Count);
        foreach (var module in modules)
        {
            var notes = new List<string>();
            if (module.RequiredBy.Count > 0)
                notes.Add(string.Format(localize("settings.server_modules.required_by",
                        "Required by {0}; disabling it would stop the next startup."),
                    string.Join(", ", module.RequiredBy)));
            if (module.OrphanedWork.Count > 0)
                notes.Add(string.Format(localize("settings.server_modules.orphaned",
                        "{0} unfinished operation(s): {1}"),
                    module.OrphanedWork.Count, string.Join("; ", module.OrphanedWork)));
            rows.Add(new ServerModuleRow(module.Id, module.EffectiveEnabled,
                module.EffectiveEnabled
                    ? localize("settings.server_modules.enabled", "Enabled")
                    : localize("settings.server_modules.disabled", "Disabled"),
                string.Join(", ", module.Capabilities),
                string.Join(" ", notes)));
        }
        return rows;
    }

    public Func<string, string> Labels => key => T(key, key);
    ICommand ISystemPage.ClearUsageMemoryCommand => ClearUsageMemoryCommand;
    ICommand ISystemPage.OpenEnvironmentVariablesCommand => OpenEnvironmentVariablesCommand;
    ICommand ISystemPage.OpenPerformanceOptionsCommand => OpenPerformanceOptionsCommand;
    ICommand ISystemPage.OpenServerHttpsCommand => OpenServerHttpsCommand;
    ICommand ISystemPage.OpenServerModulesCommand => OpenServerModulesCommand;
    ICommand ISystemPage.OpenWorkspaceEnvironmentCommand => OpenWorkspaceEnvironmentCommand;
    ICommand ISystemPage.RefreshServerModulesCommand => RefreshServerModulesCommand;

    private void OnLanguageChanged(object? sender, SystemLanguageChangedEventArgs args)
    {
        RefreshModulePresentation();
        OnPropertyChanged(string.Empty);
    }

    private void OnConnectionChanged(object? sender, EventArgs args) => Dispatcher.UIThread.Post(() =>
    {
        if (_disposed) return;
        _connectionRevision++;
        _moduleInventory = [];
        _moduleInventoryUnavailable = false;
        RefreshModulePresentation();
        OnPropertyChanged(string.Empty);
    });

    public void Dispose()
    {
        _disposed = true;
        _connection.Changed -= OnConnectionChanged;
        _language.LanguageChanged -= OnLanguageChanged;
    }

    public string AppVersion => "RelaxKonOS 0.1";
    public string ServerUrl => _connection.Snapshot.ServerUrl ?? T("settings.value.not_connected", "Not connected");
    public string UserName => _connection.Snapshot.UserName ?? "—";
    public string Platform => _connection.Snapshot.UserPlatform switch
    {
        HostPlatformKind.Windows => T("settings.platform.windows", "Windows"),
        HostPlatformKind.Linux => T("settings.platform.linux", "Linux"),
        _ => "—",
    };
    public string ServerMode => _connection.Snapshot switch
    {
        { ServerMode: RelaxKonOS.Protocol.Common.ServerMode.User, ServerPlatform: HostPlatformKind.Windows }
            => T("settings.server_mode.windows_personal", "Windows personal mode"),
        { ServerMode: RelaxKonOS.Protocol.Common.ServerMode.User } => T("settings.server_mode.user", "Current Linux user mode"),
        { ServerMode: RelaxKonOS.Protocol.Common.ServerMode.System } => T("settings.server_mode.system", "System mode"),
        _ => "—",
    };
    public string ExecutionIdentity => _connection.Snapshot is { HostUserName: { } name, HostUserId: { } id }
        ? $"{name} (uid {id})" : "—";
    public string ListenerScope => _connection.Snapshot.ListenerScope ?? "—";
    public string ConnectionGuidance => _connection.Snapshot switch
    {
        { ServerMode: RelaxKonOS.Protocol.Common.ServerMode.User, ServerPlatform: HostPlatformKind.Windows }
            => T("settings.server_mode.windows_personal_hint", "This installation belongs to the current Windows account. Pair other devices from an owner-device session using a reachable LAN address."),
        { ServerMode: RelaxKonOS.Protocol.Common.ServerMode.User }
            => T("settings.server_mode.user_hint", "This server is limited to the current Linux account and loopback. Connect remotely through SSH local forwarding."),
        _ => "",
    };
    public string WorkspaceName => _connection.Snapshot.WorkspaceName ?? "—";
    public string ConnectionState => _connection.Snapshot.State switch
    {
        SettingsConnectionState.Connected => T("settings.value.connected", "Connected"),
        SettingsConnectionState.Connecting => T("settings.value.connecting", "Connecting…"),
        _ => T("settings.value.not_connected", "Not connected"),
    };

    /// <summary>Provided by the Settings window so system-property actions always open in a child window.</summary>
    public Func<Task>? RequestEnvironmentVariablesAsync { get; set; }
    public Func<Task>? RequestWorkspaceEnvironmentAsync { get; set; }
    [RelayCommand]
    public Task OpenWorkspaceEnvironmentAsync() => RequestWorkspaceEnvironmentAsync?.Invoke() ?? Task.CompletedTask;
    public Func<Task>? RequestPerformanceOptionsAsync { get; set; }

    /// <summary>The remote machine's host name; it is never the client device's own name.</summary>
    public IHostIdentityEditor HostIdentity { get; }


    [RelayCommand]
    public Task OpenEnvironmentVariablesAsync() => RequestEnvironmentVariablesAsync?.Invoke() ?? Task.CompletedTask;

    [RelayCommand]
    private Task OpenPerformanceOptionsAsync() => RequestPerformanceOptionsAsync?.Invoke() ?? Task.CompletedTask;
}
