using RelaxKonOS.AppSDK;
using System.Collections.ObjectModel;
using System.Globalization;
using RelaxKonOS.Protocol.SystemMonitor;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Protocol.ManagedRuntimes;

namespace RelaxKonOS.App.ProxyManager;

/// <summary>Presentation state for the host-global proxy workspace. Controller details stay on the RelaxKonOS.Server.</summary>
public sealed partial class ProxyManagerViewModel : ObservableObject
{
    private readonly IServerProxy _repository;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Func<string, string, string> _localize;
    private int _refreshingTraffic;
    private bool _updatingOverviewProxySelection;
    private ProxySettingsDto? _persistedSettings;
    [ObservableProperty] private bool _hasManagePermission;
    [ObservableProperty] private bool _hasTunManagePermission;

    public ProxyManagerViewModel(IServerProxy repository, Func<string, string, string> localize, bool canManage, bool canManageTun)
    {
        this._repository = repository;
        this._localize = localize;
        _statusText = Message("proxy.status.loading");
        _connectionStatus = _statusText;
        _hasManagePermission = canManage;
        _hasTunManagePermission = canManageTun;
    }

    public Func<string, string> Labels => Label;

    public void RefreshLanguage()
    {
        foreach (var group in Groups) group.RefreshLanguage();
        OnPropertyChanged(string.Empty);
    }

    private string Label(string key) => _localize(key, key);

    private string Format(string key, params object?[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, Label(key), arguments);

    private ApplicationMessage Message(string key, params object?[] arguments) =>
        new(() => arguments.Length == 0 ? Label(key) : Format(key, arguments));

    public ObservableCollection<ProxyProfileDto> Profiles { get; } = [];
    public ObservableCollection<ProxySubscriptionDto> Subscriptions { get; } = [];
    public ObservableCollection<ProxyGroupItem> Groups { get; } = [];
    public ObservableCollection<ProxyConnectionDto> Connections { get; } = [];
    public ObservableCollection<ProxyLogEntryDto> Logs { get; } = [];
    public ObservableCollection<string> SystemProxyHostOptions { get; } = ["127.0.0.1"];

    [ObservableProperty] private ApplicationMessage _statusText;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private ProxyOverviewDto? _overview;
    [ObservableProperty] private ProxyRuntimeDto? _runtime;
    [ObservableProperty] private ProxyDnsStatusDto? _dnsStatus;
    [ObservableProperty] private ProxyTrafficDto? _traffic;
    [ObservableProperty] private ProxySettingsDto? _settings;
    [ObservableProperty] private RuntimeResourceSnapshot? _runtimeResources;
    [ObservableProperty] private ProxyProfileDto? _selectedProfile;
    [ObservableProperty] private ProxyGroupItem? _selectedGroup;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelectedConnection))]
    private ProxyConnectionDto? _selectedConnection;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(CloseConnectionCommand))]
    private bool _isRefreshingConnections;
    [ObservableProperty] private bool _autoRefreshConnections = true;
    private bool _closingConnection;
    public bool HasSelectedConnection => SelectedConnection is not null;
    [ObservableProperty] private ApplicationMessage _connectionStatus;
    [ObservableProperty] private string _profileName = string.Empty;
    [ObservableProperty] private string _selectedProxy = string.Empty;
    [ObservableProperty] private ProxyRoutingMode _routingMode = ProxyRoutingMode.Rule;
    [ObservableProperty] private ProxyNodeSortMode _proxyNodeSortMode = ProxyNodeSortMode.Default;
    [ObservableProperty] private bool _isLatencyTestTargetVisible;
    [ObservableProperty] private bool _isLatencyTesting;
    [ObservableProperty] private string _latencyTestTarget = "https://www.gstatic.com/generate_204";
    [ObservableProperty] private string _subscriptionLink = string.Empty;
    [ObservableProperty] private string _runtimeSubscriptionText = string.Empty;
    [ObservableProperty] private ProxyNodeItem? _selectedOverviewProxyNode;
    [ObservableProperty] private bool _isTunSettingsSelected;

    public Func<Task<bool>>? RequestSystemProxySubscriptionDownloadAsync { get; set; }
    /// <summary>Asks whether a saved listener-port change should restart Mihomo immediately.</summary>
    public Func<Task<bool>>? RequestPortChangeRestartAsync { get; set; }
    public Func<Task>? ShowRuntimeSubscriptionWindowAsync { get; set; }
    /// <summary>Provided by the window to surface unavailable privileged operations prominently.</summary>
    public Func<string?, Task>? ShowPrivilegedHelperUnavailableAsync { get; set; }
    /// <summary>Opens the settings dialog for one concrete network mode; the two modes never share an ambiguous entry point.</summary>
    public Func<bool, Task>? OpenNetworkSettingsDialogAsync { get; set; }
    /// <summary>Owned by the workspace so overview cards can navigate without reaching into view code.</summary>
    public Action<string>? NavigateRequested { get; set; }


    /// <summary>Updates the capability snapshot only after the owning application has completed its permission prompt.</summary>
    public void SetPermissions(bool canManage, bool canManageTun)
    {
        HasManagePermission = canManage;
        HasTunManagePermission = canManageTun;
        if (!canManage) OrphanedSubscriptions.Clear();
        NotifyCommands();
    }

    public bool CanEditSettings => CanManage && _persistedSettings is not null;
    private bool CanSaveSettings => CanEditSettings && Settings != _persistedSettings;

    // The network dialog and the settings page edit separate parts of one server record.
    private ProxySettingsDto? NetworkDraft => _persistedSettings is { } saved && Settings is { } current
        ? IsTunSettingsSelected ? saved with { Tun = current.Tun }
            : saved with { SystemProxyEnabled = current.SystemProxyEnabled, SystemProxy = current.SystemProxy }
        : null;

    internal bool HasNetworkChanges => NetworkDraft != _persistedSettings;

    internal void DiscardNetworkChanges()
    {
        if (_persistedSettings is not { } saved || Settings is not { } current) return;
        Settings = IsTunSettingsSelected ? current with { Tun = saved.Tun }
            : current with { SystemProxyEnabled = saved.SystemProxyEnabled, SystemProxy = saved.SystemProxy };
    }

    private void RefreshSettings(ProxySettingsDto fresh)
    {
        var baseline = _persistedSettings;
        fresh = fresh with { Tun = fresh.Tun ?? ProxyTunSettingsDto.Default, SystemProxy = fresh.SystemProxy ?? ProxySystemProxyOptionsDto.Default };
        _persistedSettings = fresh;
        Settings = baseline is null || Settings is not { } draft ? fresh : fresh with
        {
            SystemProxyEnabled = draft.SystemProxyEnabled != baseline.SystemProxyEnabled ? draft.SystemProxyEnabled : fresh.SystemProxyEnabled,
            AllowLan = draft.AllowLan != baseline.AllowLan ? draft.AllowLan : fresh.AllowLan,
            DnsEnabled = draft.DnsEnabled != baseline.DnsEnabled ? draft.DnsEnabled : fresh.DnsEnabled,
            Ipv6Enabled = draft.Ipv6Enabled != baseline.Ipv6Enabled ? draft.Ipv6Enabled : fresh.Ipv6Enabled,
            UnifiedDelay = draft.UnifiedDelay != baseline.UnifiedDelay ? draft.UnifiedDelay : fresh.UnifiedDelay,
            LogLevel = draft.LogLevel != baseline.LogLevel ? draft.LogLevel : fresh.LogLevel,
            MixedPort = draft.MixedPort != baseline.MixedPort ? draft.MixedPort : fresh.MixedPort,
            AllowInsecureSubscriptionSources = draft.AllowInsecureSubscriptionSources != baseline.AllowInsecureSubscriptionSources ? draft.AllowInsecureSubscriptionSources : fresh.AllowInsecureSubscriptionSources,
            SystemProxyHost = draft.SystemProxyHost != baseline.SystemProxyHost ? draft.SystemProxyHost : fresh.SystemProxyHost,
            Tun = draft.Tun != baseline.Tun ? draft.Tun : fresh.Tun,
            SystemProxy = draft.SystemProxy != baseline.SystemProxy ? draft.SystemProxy : fresh.SystemProxy,
        };
    }

    public int RunningConnectionCount => Connections.Count;
    public string RuntimeVersion => Runtime?.Version ?? "—";
    public string RuntimeState => Runtime is null ? "—" : LocalizeEnum("proxy.runtime_state", Runtime.State);
    public bool ProxyIsRunning => Runtime?.State == ProxyRuntimeState.Running;
    public bool ProxyCanToggle => Runtime?.State is ProxyRuntimeState.Stopped or ProxyRuntimeState.Running;
    public string ProxyActionText => Label(ProxyIsRunning ? "proxy.stop" : "proxy.start");
    public string ProxyStateLabel => Runtime?.State switch
    {
        ProxyRuntimeState.Running => Label("proxy.runtime_running"),
        ProxyRuntimeState.Stopped => Label("proxy.runtime_stopped"),
        _ => Label("proxy.runtime_unavailable"),
    };
    public bool RuntimeIsInstalled => Runtime is { Mode: ProxyRuntimeMode.Managed, IntegrityVerified: true };
    public bool RuntimeIsNotInstalled => !RuntimeIsInstalled;
    public string RuntimeInstalledVersion => Runtime?.Version ?? "—";
    public string RuntimeAvailableVersion => Format("proxy.runtime.available_version", RuntimeInstalledVersion);
    public string HealthState => Overview is null ? "—" : LocalizeEnum("proxy.health_state", Overview.Health.State);
    public string TunState => Overview is null ? "—" : LocalizeEnum("proxy.tun_state", Overview.Health.TunState);
    public string DnsState => DnsStatus is { Enabled: true }
        ? (DnsStatus.HijackEnabled ? Label("proxy.dns.hijack_enabled") : Label("proxy.dns.enabled"))
        : Label("proxy.dns.disabled");
    public string ActiveProfileName => Overview?.ActiveProfile?.Name ?? Label("proxy.none");
    public ProxySubscriptionDto? ActiveSubscription => Subscriptions.FirstOrDefault(subscription => subscription.IsActive);
    public string ActiveSubscriptionName => ActiveSubscription?.Name ?? Label("proxy.none");
    public string ActiveSubscriptionUpdatedAt => ActiveSubscription?.LastUpdatedAt is { } updated
        ? updated.LocalDateTime.ToString("yyyy-MM-dd HH:mm")
        : "—";
    public string SavedPort => _persistedSettings?.MixedPort.ToString() ?? "—";
    public string SystemProxyEndpoint => _persistedSettings is { SystemProxyEnabled: true } saved
        ? $"http://{saved.SystemProxyHost}:{saved.MixedPort}" : "—";
    public string ServerOperatingSystem => Overview?.OperatingSystem ?? "—";
    public string RuntimeServiceMode => Runtime?.Mode switch
    {
        ProxyRuntimeMode.Managed => Label("proxy.system_info.managed_service"),
        ProxyRuntimeMode.External => Label("proxy.system_info.external_runtime"),
        _ => "—",
    };
    public string ConfigurationUpdatedAt => Overview?.ActiveProfile?.UpdatedAt is { } updated
        ? updated.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss")
        : "—";
    public string ClientVersion => GetType().Assembly.GetName().Version?.ToString() ?? "—";
    /// <summary>The Server orders groups from proxy-groups in the active YAML, making the first one the overview entry point.</summary>
    public ProxyGroupItem? CurrentProxyGroupItem => Groups.FirstOrDefault();
    public string CurrentProxyGroupName => CurrentProxyGroupItem?.Name ?? Label("proxy.none");
    public string CurrentProxyNodeName => CurrentProxyGroupItem?.Selected ?? "—";
    public IEnumerable<ProxyNodeItem> OverviewProxyNodes => CurrentProxyGroupItem?.Nodes ?? [];
    public string SystemProxyState => Label(SystemProxyEnabled ? "proxy.overview.enabled" : "proxy.overview.disabled");
    public string TunOverviewState => TunState;
    public string UploadRate => FormatTraffic(Traffic?.UploadBytesPerSecond, "/s");
    public string DownloadRate => FormatTraffic(Traffic?.DownloadBytesPerSecond, "/s");
    public string UploadTotal => FormatTraffic(Traffic?.UploadTotalBytes);
    public string DownloadTotal => FormatTraffic(Traffic?.DownloadTotalBytes);
    public string MemoryUsage => FormatTraffic(Traffic?.MemoryBytes);
    public bool IsTunAvailable => Overview?.PlatformCapabilities.SupportsTun == true;
    public bool IsTunEnabled => Overview?.Health.TunState == ProxyTunState.Enabled;
    public bool IsSystemProxyAvailable => Overview?.PlatformCapabilities.SystemProxy.Supported == true;
    public bool IsSystemProxyPacAvailable => Overview?.PlatformCapabilities.SystemProxy.SupportsPac == true;
    public bool IsSystemProxyOptionsEditable => IsSystemProxyAvailable && CanManage;
    public string SystemProxyScopeHint => Label(!IsSystemProxyAvailable ? "proxy.system_proxy_unavailable"
        : Overview?.PlatformCapabilities.SystemProxy.LoginEnvironment == true
            ? Overview.PlatformCapabilities.SystemProxy.DesktopSession ? "proxy.system_proxy_linux_desktop_scope" : "proxy.system_proxy_linux_scope"
            : "proxy.system_proxy_windows_scope");
    public string SystemProxyBypassHint => Label(Overview?.PlatformCapabilities.SystemProxy.LoginEnvironment == true
        ? "proxy.system_proxy_linux_bypass" : "proxy.system_proxy_windows_bypass");
    public bool IsSystemProxySettingsSelected => !IsTunSettingsSelected;
    public string NetworkSettingsDialogTitle => Label(IsTunSettingsSelected
        ? "proxy.tun_managed_settings"
        : "proxy.system_proxy_settings");
    private ProxyTunSettingsDto TunSettings => Settings?.Tun ?? ProxyTunSettingsDto.Default;
    public IReadOnlyList<string> TunStacks { get; } = ["system", "gvisor", "mixed"];
    public string TunStack { get => TunSettings.Stack; set => SetTunSettings(TunSettings with { Stack = value }); }
    public string TunDeviceName { get => TunSettings.DeviceName; set => SetTunSettings(TunSettings with { DeviceName = value }); }
    public bool TunAutoRoute { get => TunSettings.AutoRoute; set => SetTunSettings(TunSettings with { AutoRoute = value }); }
    public bool TunStrictRoute { get => TunSettings.StrictRoute; set => SetTunSettings(TunSettings with { StrictRoute = value }); }
    public bool TunAutoDetectInterface { get => TunSettings.AutoDetectInterface; set => SetTunSettings(TunSettings with { AutoDetectInterface = value }); }
    public string TunDnsHijack { get => TunSettings.DnsHijack; set => SetTunSettings(TunSettings with { DnsHijack = value }); }
    public int TunMtu { get => TunSettings.Mtu; set => SetTunSettings(TunSettings with { Mtu = value }); }
    public string SystemProxyModeHint => Label(!IsSystemProxyAvailable ? "proxy.system_proxy_unavailable" : SystemProxyEnabled
        ? "proxy.system_proxy_mode_hint_enabled"
        : "proxy.system_proxy_mode_hint_disabled");
    public string TunModeHint => Label("proxy.tun_mode_hint");
    public bool IsRecoveryRequired => Overview?.Recovery.RecoveryRequired == true;
    public bool HasControllerAuthenticationFailure => Overview?.Health.ProblemCode == ProxyProblemCodes.ControllerAuthenticationFailed;
    public string ControllerAuthenticationTitle => Label("proxy.controller_authentication.title");
    public string ControllerAuthenticationHint => Label("proxy.controller_authentication.hint");
    public bool SystemProxyEnabled { get => Settings?.SystemProxyEnabled == true; set => SetSettings(systemProxyEnabled: value); }
    public string SystemProxyHost { get => Settings?.SystemProxyHost ?? "127.0.0.1"; set => SetSettings(systemProxyHost: value); }
    private ProxySystemProxyOptionsDto SystemProxyOptions => Settings?.SystemProxy ?? ProxySystemProxyOptionsDto.Default;
    public bool SystemProxyUsePac { get => SystemProxyOptions.UsePac; set => SetSystemProxyOptions(SystemProxyOptions with { UsePac = value }); }
    public bool SystemProxyGuardEnabled { get => SystemProxyOptions.GuardEnabled; set => SetSystemProxyOptions(SystemProxyOptions with { GuardEnabled = value }); }
    public int SystemProxyGuardIntervalSeconds { get => SystemProxyOptions.GuardIntervalSeconds; set => SetSystemProxyOptions(SystemProxyOptions with { GuardIntervalSeconds = value }); }
    public bool SystemProxyUseDefaultBypass { get => SystemProxyOptions.UseDefaultBypass; set => SetSystemProxyOptions(SystemProxyOptions with { UseDefaultBypass = value }); }
    public string SystemProxyBypassList { get => SystemProxyOptions.BypassList; set => SetSystemProxyOptions(SystemProxyOptions with { BypassList = value ?? string.Empty }); }
    public bool AllowLan { get => Settings?.AllowLan == true; set => SetSettings(allowLan: value); }
    public bool DnsEnabled { get => Settings?.DnsEnabled != false; set => SetSettings(dnsEnabled: value); }
    public bool Ipv6Enabled { get => Settings?.Ipv6Enabled != false; set => SetSettings(ipv6Enabled: value); }
    public bool UnifiedDelay { get => Settings?.UnifiedDelay == true; set => SetSettings(unifiedDelay: value); }
    public string LogLevel { get => Settings?.LogLevel ?? "warning"; set => SetSettings(logLevel: value); }
    public int MixedPort { get => Settings?.MixedPort ?? 7890; set => SetSettings(mixedPort: value); }
    public bool AllowInsecureSubscriptionSources { get => Settings?.AllowInsecureSubscriptionSources == true; set => SetSettings(allowInsecureSubscriptionSources: value); }
    public bool IsRuleRouting => RoutingMode == ProxyRoutingMode.Rule;
    public bool IsGlobalRouting => RoutingMode == ProxyRoutingMode.Global;
    public bool IsDirectRouting => RoutingMode == ProxyRoutingMode.Direct;
    public string ProxyNodeSortLabel => Label(ProxyNodeSortMode switch
    {
        ProxyNodeSortMode.Name => "proxy.latency_sort_name",
        ProxyNodeSortMode.Delay => "proxy.latency_sort_delay",
        _ => "proxy.latency_sort_default",
    });
    public string ResourceState => Label(RuntimeResources is null ? "proxy.geodata.unknown"
        : RuntimeResources.ProblemCode == "runtime.installation_absent" ? "proxy.runtime_state.not_installed"
        : RuntimeResources.ProblemCode is not null ? "proxy.geodata.unknown"
        : RuntimeResources.Files.All(file => file.State == RuntimeResourceState.Verified) ? "proxy.geodata.configured" : "proxy.geodata.not_configured");
    public string ResourceDetails => RuntimeResources?.ProblemCode ?? string.Join("\n", RuntimeResources?.Files.Select(file =>
        file.Name + " · " + Label("proxy.geodata." + file.State.ToString().ToLowerInvariant())
        + (file.Length is { } size ? " · " + size + " B" : "") + (file.ProblemCode is { } problem ? " · " + problem : "")) ?? []);
    public IReadOnlyList<string> LogLevels { get; } = ["silent", "error", "warning", "info", "debug"];

    public void InvalidateSession()
    {
        if (_lifetime.IsCancellationRequested) return;
        _lifetime.Cancel();
        LoadLogsCommand.NotifyCanExecuteChanged();
        SetPermissions(false, false);
        RuntimeSubscriptionText = "";
        SubscriptionLink = "";
        SelectedProfile = null;
        SelectedConnection = null;
        SelectedGroup = null;
        SelectedOverviewProxyNode = null;
        SelectedProxy = "";
        Profiles.Clear();
        Subscriptions.Clear();
        OrphanedSubscriptions.Clear();
        Groups.Clear();
        Connections.Clear();
        Logs.Clear();
        SelectedLog = null;
        LogFilter = string.Empty;
        RefreshLogRows();
        Overview = null;
        Runtime = null;
        DnsStatus = null;
        Traffic = null;
        _persistedSettings = null;
        Settings = null;
        RuntimeResources = null;
        Replace(SystemProxyHostOptions, ["127.0.0.1"]);
        StatusText = Message("proxy.problem.session_changed");
        ConnectionStatus = StatusText;
    }

    public async Task StartAsync() => await RefreshAsync();

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync()
    {
        IsBusy = true;
        try
        {
            var overviewTask = _repository.GetOverviewAsync(_lifetime.Token);
            var profilesTask = _repository.ListProfilesAsync(_lifetime.Token);
            var subscriptionsTask = _repository.ListSubscriptionsAsync(_lifetime.Token);
            var settingsTask = _repository.GetSettingsAsync(_lifetime.Token);
            RuntimeResources = null;
            var resourcesTask = LoadOptionalAsync(() => _repository.GetResourcesAsync(_lifetime.Token), value => RuntimeResources = value);
            await Task.WhenAll(overviewTask, profilesTask, subscriptionsTask, settingsTask, resourcesTask);
            _lifetime.Token.ThrowIfCancellationRequested();

            Overview = await overviewTask;
            Runtime = Overview.Runtime;
            Replace(Profiles, await profilesTask);
            Replace(Subscriptions, await subscriptionsTask);
            OrphanedSubscriptions.Clear();
            RefreshSettings(await settingsTask);
            // A stopped/not-yet-installed runtime cannot answer controller requests. The shell
            // must still show its install and profile pages rather than fail the entire refresh.
            await Task.WhenAll(
                LoadOptionalAsync(() => _repository.ListGroupsAsync(_lifetime.Token), ReplaceGroups),
                LoadOptionalAsync(() => _repository.GetControllerConfigurationAsync(_lifetime.Token), value =>
                {
                    if (string.IsNullOrEmpty(value.Routing.ProblemCode)) RoutingMode = value.Routing.Mode;
                    DnsStatus = value.Dns;
                }),
                RefreshConnectionsAsync(),
                LoadLogsAsync());
            await LoadSystemProxyHostOptionsAsync();
            _lifetime.Token.ThrowIfCancellationRequested();
            StatusText = Overview.Recovery.RecoveryRequired
                ? Message("proxy.status.recovery_required")
                : HasControllerAuthenticationFailure
                    ? Message("proxy.status.controller_authentication_failed")
                    : Message("proxy.status.ready", RuntimeState, HealthState);
            RaiseSummaryProperties();
        }
        catch (Exception exception) { SetFailureStatus(exception); }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    public async Task RefreshConnectionsAsync()
    {
        if (_lifetime.IsCancellationRequested || IsRefreshingConnections || _closingConnection) return;
        IsRefreshingConnections = true;
        try
        {
            var connections = await _repository.ListConnectionsAsync(_lifetime.Token);
            if (_lifetime.IsCancellationRequested) return;
            ApplyConnections(connections);
        }
        catch (Exception exception) when (exception is ProxyRequestException or HttpRequestException or OperationCanceledException
            or InvalidOperationException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Connections.Clear(); SelectedConnection = null;
            OnPropertyChanged(nameof(RunningConnectionCount));
            if (_lifetime.IsCancellationRequested) return;
            ConnectionStatus = Message("proxy.status.failed", (object?)FormatProblemCode(
                exception is ProxyRequestException request ? request.ProblemCode
                    : exception is OperationCanceledException ? ProxyProblemCodes.ControllerTimeout : ProxyProblemCodes.ControllerUnavailable));
        }
        finally { IsRefreshingConnections = false; }
    }

    /// <summary>Small live overview refresh; it deliberately avoids reloading profiles or logs.</summary>
    public async Task RefreshTrafficAsync(CancellationToken cancellationToken)
    {
        if (_lifetime.IsCancellationRequested || cancellationToken.IsCancellationRequested
            || Interlocked.Exchange(ref _refreshingTraffic, 1) != 0) return;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        try
        {
            var value = await _repository.GetTrafficAsync(linked.Token);
            if (!linked.IsCancellationRequested)
                Traffic = string.IsNullOrEmpty(value.ProblemCode) ? value : null;
        }
        catch (Exception error) when (error is ProxyRequestException or HttpRequestException or OperationCanceledException) { }
        finally { Volatile.Write(ref _refreshingTraffic, 0); }
    }

    [RelayCommand(CanExecute = nameof(CanStartProxy))] private Task StartProxyAsync() => LifecycleAsync(ProxyLifecycleAction.Start);
    [RelayCommand(CanExecute = nameof(CanStopProxy))] private Task StopProxyAsync() => LifecycleAsync(ProxyLifecycleAction.Stop);
    [RelayCommand(CanExecute = nameof(CanRestartProxy))] private Task RestartProxyAsync() => LifecycleAsync(ProxyLifecycleAction.Restart);
    [RelayCommand(CanExecute = nameof(CanToggleProxy))]
    private Task ToggleProxyAsync() => LifecycleAsync(ProxyIsRunning ? ProxyLifecycleAction.Stop : ProxyLifecycleAction.Start);
    /// <summary>Returns addresses that the host can use for its system proxy settings.</summary>
    public Func<CancellationToken, Task<IReadOnlyList<NetworkAddressDto>>>? ReadNetworkAddressesAsync { get; init; }
    public Func<string?, string?>? FormatPrivilegedHelperProblem { get; init; }
    [RelayCommand(CanExecute = nameof(CanEnableTun))]
    private Task EnableTunAsync() => (SelectedProfile ?? Overview?.ActiveProfile) is { } profile
        ? QueueAsync(() => _repository.EnableTunAsync(profile.Id, _lifetime.Token))
        : Task.CompletedTask;
    [RelayCommand(CanExecute = nameof(CanTun))] private Task DisableTunAsync() => QueueAsync(() => _repository.DisableTunAsync(_lifetime.Token));
    [RelayCommand(CanExecute = nameof(CanTun))] private Task EmergencyDisableAsync() => QueueAsync(() => _repository.EmergencyDisableTunAsync(_lifetime.Token));
    [RelayCommand(CanExecute = nameof(CanToggleTun))]
    private Task ToggleTunAsync() => IsTunEnabled ? DisableTunAsync() : EnableTunAsync();
    [RelayCommand(CanExecute = nameof(CanSaveSettings))]
    private async Task SaveSettingsAsync() => await TrySaveSettingsAsync(Settings);

    internal Task<bool> SaveNetworkSettingsAsync() => TrySaveSettingsAsync(NetworkDraft);

    private async Task<bool> TrySaveSettingsAsync(ProxySettingsDto? draft)
    {
        if (!CanEditSettings || draft is null || draft == _persistedSettings || _lifetime.IsCancellationRequested) return false;
        var requiresRestart = _persistedSettings?.MixedPort != draft.MixedPort;
        var applied = false;
        try
        {
            IsBusy = true;
            var options = draft.SystemProxy ?? ProxySystemProxyOptionsDto.Default;
            var proxyOptions = options with { UsePac = options.UsePac && IsSystemProxyPacAvailable };
            await _repository.UpdateSettingsAsync(new UpdateProxySettingsRequest(draft.SystemProxyEnabled, draft.AllowLan,
                draft.DnsEnabled, draft.Ipv6Enabled, draft.UnifiedDelay, draft.LogLevel, draft.MixedPort,
                draft.AllowInsecureSubscriptionSources, draft.SystemProxyHost, draft.Tun ?? ProxyTunSettingsDto.Default,
                proxyOptions), _lifetime.Token);
            if (_lifetime.IsCancellationRequested) return false;
            applied = true;
            _persistedSettings = draft;
            if (requiresRestart)
            {
                if (RequestPortChangeRestartAsync is not null && await RequestPortChangeRestartAsync())
                    await LifecycleAsync(ProxyLifecycleAction.Restart);
                else
                    StatusText = Message("proxy.status.port_restart_pending");
            }
            else
            {
                StatusText = Message("proxy.status.settings_saved");
                await RefreshAsync();
            }
        }
        catch (Exception exception) { SetFailureStatus(exception); }
        finally { IsBusy = false; }
        // A subsequent refresh or restart failure must not submit an accepted write twice.
        return applied && !_lifetime.IsCancellationRequested;
    }

    [RelayCommand(CanExecute = nameof(CanPrepareResources))]
    private async Task PrepareResourcesAsync()
    {
        try
        {
            IsBusy = true;
            await _repository.PrepareResourcesAsync(_lifetime.Token);
            RuntimeResources = await _repository.GetResourcesAsync(_lifetime.Token);
            StatusText = Message("proxy.status.geodata_configured");
        }
        catch (Exception exception) { RuntimeResources = null; SetFailureStatus(exception); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanCreateProfile))]
    private async Task CreateProfileAsync()
    {
        var name = ProfileName.Trim();
        try
        {
            IsBusy = true;
            var profile = await _repository.CreateProfileAsync(name, Overview?.EngineId ?? "mihomo", _lifetime.Token);
            Profiles.Add(profile);
            ProfileName = string.Empty;
            StatusText = Message("proxy.status.profile_created", profile.Name);
        }
        catch (Exception exception) { SetFailureStatus(exception); }
        finally { IsBusy = false; }
    }

    public bool ShowEmptySubscriptions => Overview is not null && Subscriptions.Count == 0 && !IsBusy;
    private bool CanUpdateSubscriptions => CanManage && Subscriptions.Count > 0;

    [RelayCommand(CanExecute = nameof(CanUpdateSubscriptions))]
    private Task UpdateAllSubscriptionsAsync() => QueueAsync(() => _repository.RefreshAllSubscriptionsAsync(_lifetime.Token));

    [RelayCommand(CanExecute = nameof(CanViewRuntimeSubscription))]
    private async Task ViewRuntimeSubscriptionsAsync()
    {
        var active = ActiveSubscription;
        if (active is null) { StatusText = Message("proxy.status.subscription_none"); return; }
        try
        {
            IsBusy = true;
            var content = await _repository.GetSubscriptionContentAsync(active.Id, _lifetime.Token);
            if (_lifetime.IsCancellationRequested) return;
            RuntimeSubscriptionText = content.Content;
            StatusText = Message("proxy.status.runtime_subscriptions_shown");
            if (ShowRuntimeSubscriptionWindowAsync is not null) await ShowRuntimeSubscriptionWindowAsync();
        }
        catch (Exception exception) { SetFailureStatus(exception); }
        finally { RuntimeSubscriptionText = ""; IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanActivateSubscription))]
    private async Task ActivateSubscriptionAsync(ProxySubscriptionDto? subscription)
    {
        if (subscription is null || !CanActivateSubscription(subscription)) return;
        await QueueAsync(() => _repository.ActivateSubscriptionAsync(subscription.Id, _lifetime.Token));
    }

    [RelayCommand(CanExecute = nameof(CanImportSubscription))]
    private async Task ImportSubscriptionAsync()
    {
        if (!CanImportSubscription) return;
        var draft = SubscriptionLink;
        try
        {
            IsBusy = true;
            var downloadRoute = ProxySubscriptionDownloadRoute.Direct;
            var options = await _repository.GetSubscriptionDownloadOptionsAsync(_lifetime.Token);
            if (_lifetime.IsCancellationRequested) return;
            if (options.SystemProxyAvailable && RequestSystemProxySubscriptionDownloadAsync is not null &&
                await RequestSystemProxySubscriptionDownloadAsync())
                downloadRoute = ProxySubscriptionDownloadRoute.SystemProxy;
            if (_lifetime.IsCancellationRequested) return;
            var subscription = await _repository.ImportSubscriptionAsync(new ImportProxySubscriptionRequest(draft.Trim(), DownloadRoute: downloadRoute), _lifetime.Token);
            if (_lifetime.IsCancellationRequested) return;
            var index = Subscriptions.ToList().FindIndex(item => item.Id == subscription.Id);
            if (index >= 0) Subscriptions[index] = subscription;
            else Subscriptions.Add(subscription);
            if (SubscriptionLink == draft) SubscriptionLink = string.Empty;
            RaiseSummaryProperties();
            StatusText = Message("proxy.status.subscription_imported");
        }
        catch (Exception exception) { SetFailureStatus(exception); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManageProfile))]
    private async Task ActivateProfileAsync()
    {
        var profile = SelectedProfile!;
        try
        {
            IsBusy = true;
            var activated = await _repository.ActivateProfileAsync(profile.Id, _lifetime.Token);
            Overview = Overview is null ? null : Overview with { ActiveProfile = activated };
            for (var index = 0; index < Profiles.Count; index++) Profiles[index] = Profiles[index] with { IsActive = Profiles[index].Id == activated.Id };
            SelectedProfile = activated;
            StatusText = Message("proxy.status.profile_activated", activated.Name);
            RaiseSummaryProperties();
        }
        catch (Exception exception) { SetFailureStatus(exception); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanManageProfile))]
    private async Task DeleteProfileAsync()
    {
        var profile = SelectedProfile!;
        try
        {
            IsBusy = true;
            await _repository.DeleteProfileAsync(profile.Id, _lifetime.Token);
            Profiles.Remove(profile);
            SelectedProfile = null;
            StatusText = Message("proxy.status.profile_deleted", profile.Name);
        }
        catch (Exception exception) { SetFailureStatus(exception); }
        finally { IsBusy = false; }
    }

    [RelayCommand(CanExecute = nameof(CanSelectGroup))]
    private async Task ApplyGroupSelectionAsync()
    {
        if (!CanSelectGroup || SelectedGroup is not { } group || !Groups.Contains(group)) return;
        var target = SelectedProxy;
        if (target == group.Selected || !group.Nodes.Any(node => node.Name == target)) return;
        try
        {
            IsBusy = true;
            await _repository.SelectGroupAsync(group.Name, target, _lifetime.Token);
            if (_lifetime.IsCancellationRequested || !Groups.Contains(group)) return;
            group.SetSelected(target);
            StatusText = Message("proxy.status.node_selected", target);
        }
        catch (Exception exception) { SetFailureStatus(exception); }
        finally
        {
            if (!_lifetime.IsCancellationRequested)
            {
                if (SelectedGroup == group) SelectedProxy = group.Selected ?? string.Empty;
                SyncOverviewSelection();
            }
            IsBusy = false;
        }
    }

    private void SyncOverviewSelection()
    {
        _updatingOverviewProxySelection = true;
        try { SelectedOverviewProxyNode = CurrentProxyGroupItem?.Nodes.FirstOrDefault(node => node.IsSelected); }
        finally { _updatingOverviewProxySelection = false; }
        OnPropertyChanged(nameof(CurrentProxyNodeName));
    }

    [RelayCommand]
    private void ToggleProxyGroup(ProxyGroupItem? group)
    {
        if (group is not null) group.IsExpanded = !group.IsExpanded;
    }

    [RelayCommand(CanExecute = nameof(CanSelectProxyNode))]
    private async Task SelectProxyNodeAsync(ProxyNodeItem? node)
    {
        if (node is null || !CanSelectProxyNode(node)) return;
        var group = Groups.FirstOrDefault(candidate => candidate.Nodes.Contains(node));
        if (group is null) return;
        SelectedGroup = group;
        SelectedProxy = node.Name;
        await ApplyGroupSelectionAsync();
    }

    [RelayCommand(CanExecute = nameof(CanManage))]
    private async Task SetRoutingModeAsync(ProxyRoutingMode mode)
    {
        if (!CanManage || !Enum.IsDefined(mode) || RoutingMode == mode) return;
        try
        {
            IsBusy = true;
            await _repository.SetRoutingModeAsync(mode, _lifetime.Token);
            if (_lifetime.IsCancellationRequested) return;
            RoutingMode = mode;
            StatusText = Message("proxy.status.routing_updated");
        }
        catch (Exception exception) { SetFailureStatus(exception); }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    private void CycleProxyNodeSort()
    {
        ProxyNodeSortMode = ProxyNodeSortMode switch
        {
            ProxyNodeSortMode.Default => ProxyNodeSortMode.Name,
            ProxyNodeSortMode.Name => ProxyNodeSortMode.Delay,
            _ => ProxyNodeSortMode.Default,
        };
        foreach (var group in Groups) group.SortNodes(ProxyNodeSortMode);
    }

    [RelayCommand]
    private void ToggleLatencyTestTarget() => IsLatencyTestTargetVisible = !IsLatencyTestTargetVisible;

    [RelayCommand]
    private void Navigate(string? section)
    {
        if (!string.IsNullOrWhiteSpace(section)) NavigateRequested?.Invoke(section);
    }

    /// <summary>The overview switch is deliberately immediate, unlike the editable form which has an explicit Save button.</summary>
    [RelayCommand(CanExecute = nameof(CanManageSystemProxy))]
    private async Task ToggleSystemProxyAsync()
    {
        if (!CanManageSystemProxy || _persistedSettings is not { } saved) return;
        var before = SystemProxyEnabled;
        SystemProxyEnabled = !SystemProxyEnabled;
        var submitted = saved with { SystemProxyEnabled = SystemProxyEnabled };
        if (!await TrySaveSettingsAsync(submitted) && !_lifetime.IsCancellationRequested)
            SystemProxyEnabled = before;
    }

    [RelayCommand(CanExecute = nameof(CanManageSystemProxy))]
    private Task ShowSystemProxySettingsDialogAsync() => OpenNetworkSettingsDialogAsync?.Invoke(false) ?? Task.CompletedTask;

    [RelayCommand]
    private Task ShowTunSettingsDialogAsync() => OpenNetworkSettingsDialogAsync?.Invoke(true) ?? Task.CompletedTask;

    [RelayCommand]
    private void SelectNetworkSettingsPage(bool isTun) => IsTunSettingsSelected = isTun;

    public void SelectNetworkSettingsPageForDialog(bool isTun) => IsTunSettingsSelected = isTun;

    [RelayCommand(CanExecute = nameof(CanTestGroupSelectedProxyLatency))]
    private async Task TestGroupSelectedProxyLatencyAsync(ProxyGroupItem? group)
    {
        var node = group?.Nodes.FirstOrDefault(candidate => candidate.IsSelected);
        if (node is null) return;
        await TestLatencyAsync([node]);
    }

    [RelayCommand(CanExecute = nameof(CanTestGroupProxyLatencies))]
    private Task TestGroupProxyLatenciesAsync(ProxyGroupItem? group) => group is null
        ? Task.CompletedTask
        : TestLatencyAsync(group.Nodes.ToArray());

    private static bool SameConnection(ProxyConnectionDto row, ProxyConnectionDto selected) =>
        row.Id == selected.Id && row.StartedAt == selected.StartedAt && row.Network == selected.Network &&
        row.Source == selected.Source && row.Destination == selected.Destination;

    private void ApplyConnections(IReadOnlyList<ProxyConnectionDto> rows)
    {
        if (!Connections.SequenceEqual(rows))
        {
            var selection = SelectedConnection;
            Replace(Connections, rows);
            SelectedConnection = selection is null ? null : Connections.FirstOrDefault(row => SameConnection(row, selection));
            OnPropertyChanged(nameof(RunningConnectionCount));
        }
        ConnectionStatus = Connections.Count == 0 ? Message("proxy.connections_empty")
            : Message("proxy.connections_count", Connections.Count);
    }

    [RelayCommand(CanExecute = nameof(CanManageConnection))]
    private async Task CloseConnectionAsync()
    {
        if (!CanManageConnection || SelectedConnection is not { } connection) return;
        try
        {
            _closingConnection = true;
            IsBusy = true;
            // A paused snapshot may outlive the original connection.
            var current = await _repository.ListConnectionsAsync(_lifetime.Token);
            if (_lifetime.IsCancellationRequested || !HasManagePermission) return;
            if (SelectedConnection is not { } selected || !SameConnection(selected, connection) ||
                !current.Any(row => SameConnection(row, connection)))
            {
                ApplyConnections(current);
                StatusText = Message("proxy.connection_changed");
                return;
            }
            await _repository.CloseConnectionAsync(connection.Id, _lifetime.Token);
            if (_lifetime.IsCancellationRequested) return;
            ApplyConnections(current.Where(row => !SameConnection(row, connection)).ToArray());
            StatusText = Message("proxy.status.connection_closed");
        }
        catch (Exception exception) { SetFailureStatus(exception); }
        finally { _closingConnection = false; IsBusy = false; }
    }

    private async Task LifecycleAsync(ProxyLifecycleAction action) => await QueueAsync(() => _repository.LifecycleAsync(action, _lifetime.Token));
    private async Task QueueAsync(Func<Task<ProxyOperationAcceptedDto>> operation)
    {
        try
        {
            IsBusy = true;
            var accepted = await operation();
            StatusText = Message("proxy.status.operation_queued");
            await TrackOperationAsync(accepted.OperationId);
        }
        catch (Exception exception) { SetFailureStatus(exception); }
        finally { IsBusy = false; }
    }

    private async Task TrackOperationAsync(Guid operationId)
    {
        while (true)
        {
            var operation = await _repository.GetOperationAsync(operationId, _lifetime.Token);
            if (operation is null) { StatusText = Message("proxy.status.operation_unavailable"); return; }
            StatusText = FormatOperation(operation);
            if (operation.State is ProxyOperationState.Succeeded or ProxyOperationState.Failed or ProxyOperationState.Cancelled or ProxyOperationState.Interrupted)
            {
                if (operation.State is ProxyOperationState.Failed or ProxyOperationState.Interrupted)
                    _ = ShowPrivilegedHelperUnavailableAsyncIfNeeded(operation.ProblemCode);
                if (operation.State == ProxyOperationState.Succeeded) await RefreshAsync();
                else
                {
                    // A ToggleSwitch immediately updates its visual state when clicked even
                    // with a one-way binding. Re-read the authoritative Server snapshot for
                    // failed operations so every surface is forced back to the real state.
                    await RefreshAsync();
                    StatusText = FormatOperation(operation);
                }
                return;
            }
            await Task.Delay(TimeSpan.FromSeconds(1), _lifetime.Token);
        }
    }

    private bool CanRefresh => !_lifetime.IsCancellationRequested && !IsBusy;
    private bool CanManageSystemProxy => CanManage && Settings is not null && (IsSystemProxyAvailable || SystemProxyEnabled);
    private bool CanManage => HasManagePermission && !IsBusy;
    private bool CanStartProxy => CanManage && Runtime?.State == ProxyRuntimeState.Stopped;
    private bool CanStopProxy => CanManage && Runtime?.State == ProxyRuntimeState.Running;
    private bool CanRestartProxy => CanManage && Runtime?.State is ProxyRuntimeState.Stopped or ProxyRuntimeState.Running;
    private bool CanToggleProxy => CanManage && ProxyCanToggle;
    private bool CanPrepareResources => CanManage && RuntimeResources is { RevisionId: not null, ProblemCode: null };
    private bool CanTun => HasTunManagePermission && !IsBusy && IsTunAvailable;
    private bool CanEnableTun => CanTun && (SelectedProfile ?? Overview?.ActiveProfile) is not null;
    private bool CanToggleTun => CanTun && Overview?.Health.TunState is ProxyTunState.Disabled or ProxyTunState.Enabled
        && (IsTunEnabled || (SelectedProfile ?? Overview?.ActiveProfile) is not null);
    private bool CanCreateProfile => CanManage && !IsBusy && !string.IsNullOrWhiteSpace(ProfileName);
    private bool CanManageProfile => CanManage && SelectedProfile is not null;
    private bool CanViewRuntimeSubscription => !IsBusy && ActiveSubscription is not null;
    private bool CanActivateSubscription(ProxySubscriptionDto? subscription) => CanManage && subscription is { IsActive: false, LastUpdatedAt: not null } && Subscriptions.Contains(subscription);
    private bool CanImportSubscription => CanManage && RuntimeIsInstalled && !string.IsNullOrWhiteSpace(SubscriptionLink);
    private bool CanSelectGroup => CanManage && !IsBusy && SelectedGroup is not null && !string.IsNullOrWhiteSpace(SelectedProxy);
    private bool CanSelectProxyNode(ProxyNodeItem? node) => CanManage && !IsBusy && node is { IsSelected: false };
    private bool CanTestGroupSelectedProxyLatency(ProxyGroupItem? group) => CanManage && !IsLatencyTesting && group?.Selected is not null && IsValidLatencyTestTarget;
    private bool CanTestGroupProxyLatencies(ProxyGroupItem? group) => CanManage && !IsLatencyTesting && group?.Nodes.Count > 0 && IsValidLatencyTestTarget;
    private bool CanManageConnection => CanManage && !IsRefreshingConnections && SelectedConnection is not null;
    private bool IsValidLatencyTestTarget => Uri.TryCreate(LatencyTestTarget, UriKind.Absolute, out var target)
        && (target.Scheme == Uri.UriSchemeHttp || target.Scheme == Uri.UriSchemeHttps) && !target.IsLoopback;

    private void SetSettings(bool? systemProxyEnabled = null, bool? allowLan = null, bool? dnsEnabled = null, bool? ipv6Enabled = null,
        bool? unifiedDelay = null, string? logLevel = null, int? mixedPort = null, bool? allowInsecureSubscriptionSources = null,
        string? systemProxyHost = null, ProxyTunSettingsDto? tun = null, ProxySystemProxyOptionsDto? systemProxy = null)
    {
        if (Settings is not { } current || _lifetime.IsCancellationRequested) return;
        Settings = current with
        {
            SystemProxyEnabled = systemProxyEnabled ?? current.SystemProxyEnabled,
            AllowLan = allowLan ?? current.AllowLan,
            DnsEnabled = dnsEnabled ?? current.DnsEnabled,
            Ipv6Enabled = ipv6Enabled ?? current.Ipv6Enabled,
            UnifiedDelay = unifiedDelay ?? current.UnifiedDelay,
            LogLevel = logLevel ?? current.LogLevel,
            MixedPort = mixedPort ?? current.MixedPort,
            AllowInsecureSubscriptionSources = allowInsecureSubscriptionSources ?? current.AllowInsecureSubscriptionSources,
            SystemProxyHost = string.IsNullOrWhiteSpace(systemProxyHost) ? current.SystemProxyHost : systemProxyHost.Trim(),
            Tun = tun ?? current.Tun,
            SystemProxy = systemProxy ?? current.SystemProxy,
        };
    }

    private void SetTunSettings(ProxyTunSettingsDto tun) => SetSettings(tun: tun);
    private void SetSystemProxyOptions(ProxySystemProxyOptionsDto options) => SetSettings(systemProxy: options);

    partial void OnIsBusyChanged(bool value) => NotifyCommands();
    partial void OnIsLatencyTestingChanged(bool value)
    {
        TestGroupSelectedProxyLatencyCommand.NotifyCanExecuteChanged();
        TestGroupProxyLatenciesCommand.NotifyCanExecuteChanged();
    }
    partial void OnHasManagePermissionChanged(bool value) => NotifyCommands();
    partial void OnHasTunManagePermissionChanged(bool value) => NotifyCommands();
    partial void OnSelectedProfileChanged(ProxyProfileDto? value) { EnableTunCommand.NotifyCanExecuteChanged(); ActivateProfileCommand.NotifyCanExecuteChanged(); DeleteProfileCommand.NotifyCanExecuteChanged(); }
    partial void OnSubscriptionLinkChanged(string value) => ImportSubscriptionCommand.NotifyCanExecuteChanged();
    partial void OnRuntimeChanged(ProxyRuntimeDto? value)
    {
        OnPropertyChanged(nameof(ProxyIsRunning)); OnPropertyChanged(nameof(ProxyCanToggle));
        OnPropertyChanged(nameof(ProxyActionText)); OnPropertyChanged(nameof(ProxyStateLabel));
        OnPropertyChanged(nameof(RuntimeIsInstalled)); OnPropertyChanged(nameof(RuntimeIsNotInstalled));
        OnPropertyChanged(nameof(RuntimeInstalledVersion)); OnPropertyChanged(nameof(RuntimeAvailableVersion));
        OnPropertyChanged(nameof(RuntimeServiceMode));
        StartProxyCommand.NotifyCanExecuteChanged(); StopProxyCommand.NotifyCanExecuteChanged(); RestartProxyCommand.NotifyCanExecuteChanged();
        ToggleProxyCommand.NotifyCanExecuteChanged();
    }
    partial void OnRuntimeResourcesChanged(RuntimeResourceSnapshot? value)
    {
        OnPropertyChanged(nameof(ResourceDetails));
        OnPropertyChanged(nameof(ResourceState));
        PrepareResourcesCommand.NotifyCanExecuteChanged();
    }
    partial void OnSettingsChanged(ProxySettingsDto? value)
    {
        OnPropertyChanged(nameof(SystemProxyEnabled)); OnPropertyChanged(nameof(AllowLan)); OnPropertyChanged(nameof(DnsEnabled));
        OnPropertyChanged(nameof(Ipv6Enabled)); OnPropertyChanged(nameof(UnifiedDelay)); OnPropertyChanged(nameof(LogLevel)); OnPropertyChanged(nameof(MixedPort));
        OnPropertyChanged(nameof(AllowInsecureSubscriptionSources));
        OnPropertyChanged(nameof(SystemProxyHost));
        OnPropertyChanged(nameof(SystemProxyUsePac)); OnPropertyChanged(nameof(SystemProxyGuardEnabled));
        OnPropertyChanged(nameof(SystemProxyGuardIntervalSeconds)); OnPropertyChanged(nameof(SystemProxyUseDefaultBypass));
        OnPropertyChanged(nameof(SystemProxyBypassList));
        OnPropertyChanged(nameof(SystemProxyState));
        OnPropertyChanged(nameof(SystemProxyEndpoint));
        OnPropertyChanged(nameof(SystemProxyModeHint));
        OnPropertyChanged(nameof(TunStack)); OnPropertyChanged(nameof(TunDeviceName)); OnPropertyChanged(nameof(TunAutoRoute));
        OnPropertyChanged(nameof(TunStrictRoute)); OnPropertyChanged(nameof(TunAutoDetectInterface)); OnPropertyChanged(nameof(TunDnsHijack)); OnPropertyChanged(nameof(TunMtu));
        SaveSettingsCommand.NotifyCanExecuteChanged();
        ToggleSystemProxyCommand.NotifyCanExecuteChanged(); ShowSystemProxySettingsDialogCommand.NotifyCanExecuteChanged();
    }
    partial void OnIsTunSettingsSelectedChanged(bool value)
    {
        OnPropertyChanged(nameof(IsSystemProxySettingsSelected));
        OnPropertyChanged(nameof(NetworkSettingsDialogTitle));
    }
    partial void OnTrafficChanged(ProxyTrafficDto? value)
    {
        OnPropertyChanged(nameof(UploadRate)); OnPropertyChanged(nameof(DownloadRate));
        OnPropertyChanged(nameof(UploadTotal)); OnPropertyChanged(nameof(DownloadTotal)); OnPropertyChanged(nameof(MemoryUsage));
    }
    partial void OnSelectedGroupChanged(ProxyGroupItem? value) { SelectedProxy = value?.Selected ?? string.Empty; ApplyGroupSelectionCommand.NotifyCanExecuteChanged(); }
    partial void OnSelectedProxyChanged(string value) => ApplyGroupSelectionCommand.NotifyCanExecuteChanged();
    partial void OnRoutingModeChanged(ProxyRoutingMode value)
    {
        OnPropertyChanged(nameof(IsRuleRouting));
        OnPropertyChanged(nameof(IsGlobalRouting));
        OnPropertyChanged(nameof(IsDirectRouting));
    }
    partial void OnProxyNodeSortModeChanged(ProxyNodeSortMode value) => OnPropertyChanged(nameof(ProxyNodeSortLabel));
    partial void OnLatencyTestTargetChanged(string value)
    {
        TestGroupSelectedProxyLatencyCommand.NotifyCanExecuteChanged();
        TestGroupProxyLatenciesCommand.NotifyCanExecuteChanged();
    }
    partial void OnSelectedConnectionChanged(ProxyConnectionDto? value) => CloseConnectionCommand.NotifyCanExecuteChanged();
    partial void OnProfileNameChanged(string value) => CreateProfileCommand.NotifyCanExecuteChanged();
    partial void OnSelectedOverviewProxyNodeChanged(ProxyNodeItem? value)
    {
        if (_updatingOverviewProxySelection || value is not { IsSelected: false }) return;
        if (!CanSelectProxyNode(value) || CurrentProxyGroupItem?.Nodes.Contains(value) != true)
        {
            SyncOverviewSelection();
            return;
        }
        _ = SelectProxyNodeAsync(value);
    }

    private void NotifyCommands()
    {
        RefreshCommand.NotifyCanExecuteChanged(); StartProxyCommand.NotifyCanExecuteChanged(); StopProxyCommand.NotifyCanExecuteChanged(); RestartProxyCommand.NotifyCanExecuteChanged(); ToggleProxyCommand.NotifyCanExecuteChanged();
        PrepareResourcesCommand.NotifyCanExecuteChanged();
        EnableTunCommand.NotifyCanExecuteChanged(); DisableTunCommand.NotifyCanExecuteChanged(); EmergencyDisableCommand.NotifyCanExecuteChanged(); ToggleTunCommand.NotifyCanExecuteChanged();
        ToggleSystemProxyCommand.NotifyCanExecuteChanged();
        ShowSystemProxySettingsDialogCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(IsSystemProxyAvailable)); OnPropertyChanged(nameof(IsSystemProxyPacAvailable));
        OnPropertyChanged(nameof(IsSystemProxyOptionsEditable)); OnPropertyChanged(nameof(SystemProxyScopeHint)); OnPropertyChanged(nameof(SystemProxyBypassHint));
        CreateProfileCommand.NotifyCanExecuteChanged(); ActivateProfileCommand.NotifyCanExecuteChanged(); DeleteProfileCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(SavedPort));
        OnPropertyChanged(nameof(SystemProxyEndpoint));
        OnPropertyChanged(nameof(CanEditSettings));
        OnPropertyChanged(nameof(ShowEmptySubscriptions));
        BackupSubscriptionCommand.NotifyCanExecuteChanged();
        RestoreSubscriptionCommand.NotifyCanExecuteChanged();
        CheckOrphansCommand.NotifyCanExecuteChanged();
        RemoveSubscriptionCommand.NotifyCanExecuteChanged();
        RemoveOrphanCommand.NotifyCanExecuteChanged();
        UpdateAllSubscriptionsCommand.NotifyCanExecuteChanged();
        ImportSubscriptionCommand.NotifyCanExecuteChanged(); ViewRuntimeSubscriptionsCommand.NotifyCanExecuteChanged(); ActivateSubscriptionCommand.NotifyCanExecuteChanged();
        ApplyGroupSelectionCommand.NotifyCanExecuteChanged(); SelectProxyNodeCommand.NotifyCanExecuteChanged(); SetRoutingModeCommand.NotifyCanExecuteChanged();
        TestGroupSelectedProxyLatencyCommand.NotifyCanExecuteChanged(); TestGroupProxyLatenciesCommand.NotifyCanExecuteChanged(); CloseConnectionCommand.NotifyCanExecuteChanged(); SaveSettingsCommand.NotifyCanExecuteChanged();
    }
    private void RaiseSummaryProperties()
    {
        OnPropertyChanged(nameof(RuntimeVersion)); OnPropertyChanged(nameof(RuntimeState)); OnPropertyChanged(nameof(RuntimeInstalledVersion)); OnPropertyChanged(nameof(RuntimeAvailableVersion));
        OnPropertyChanged(nameof(HealthState)); OnPropertyChanged(nameof(TunState));
        OnPropertyChanged(nameof(DnsState)); OnPropertyChanged(nameof(ActiveProfileName)); OnPropertyChanged(nameof(IsTunAvailable)); OnPropertyChanged(nameof(IsRecoveryRequired)); OnPropertyChanged(nameof(RunningConnectionCount));
        OnPropertyChanged(nameof(HasControllerAuthenticationFailure)); OnPropertyChanged(nameof(ControllerAuthenticationTitle)); OnPropertyChanged(nameof(ControllerAuthenticationHint));
        OnPropertyChanged(nameof(ActiveSubscription)); OnPropertyChanged(nameof(ActiveSubscriptionName)); OnPropertyChanged(nameof(ActiveSubscriptionUpdatedAt));
        OnPropertyChanged(nameof(CurrentProxyGroupItem)); OnPropertyChanged(nameof(CurrentProxyGroupName)); OnPropertyChanged(nameof(CurrentProxyNodeName));
        OnPropertyChanged(nameof(OverviewProxyNodes));
        OnPropertyChanged(nameof(SystemProxyState)); OnPropertyChanged(nameof(TunOverviewState));
        OnPropertyChanged(nameof(IsTunEnabled)); OnPropertyChanged(nameof(SystemProxyModeHint)); OnPropertyChanged(nameof(TunModeHint));
        OnPropertyChanged(nameof(ServerOperatingSystem));
        OnPropertyChanged(nameof(ConfigurationUpdatedAt)); OnPropertyChanged(nameof(ClientVersion));
        EnableTunCommand.NotifyCanExecuteChanged(); DisableTunCommand.NotifyCanExecuteChanged(); EmergencyDisableCommand.NotifyCanExecuteChanged(); ToggleTunCommand.NotifyCanExecuteChanged();
    }
    private async Task LoadOptionalAsync<T>(Func<Task<T>> load, Action<T> apply)
    {
        try
        {
            var value = await load();
            if (!_lifetime.IsCancellationRequested) apply(value);
        }
        // Controller-specific pages simply remain empty until a runtime is healthy.
        catch (ProxyRequestException) { }
        catch (HttpRequestException) { }
    }
    [ObservableProperty] private string _logFilter = string.Empty;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasSelectedLog))]
    private ProxyLogEntryDto? _selectedLog;
    [ObservableProperty] private IReadOnlyList<ProxyLogEntryDto> _visibleLogs = [];
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(LogStatus))]
    [NotifyCanExecuteChangedFor(nameof(LoadLogsCommand))]
    private bool _isLoadingLogs;
    private bool _logReadFailed;

    public bool HasSelectedLog => SelectedLog is not null;
    public ApplicationMessage LogStatus =>
        _lifetime.IsCancellationRequested ? Message("proxy.problem.session_changed") :
        IsLoadingLogs ? Message("proxy.logs_loading") :
        _logReadFailed ? Message("proxy.logs_failed") :
        Logs.Count == 0 ? Message("proxy.logs_empty") :
        VisibleLogs.Count == 0 ? Message("proxy.logs_no_match") :
        Message("proxy.logs_count", VisibleLogs.Count, Logs.Count);

    partial void OnLogFilterChanged(string value) => RefreshLogRows();

    private void RefreshLogRows()
    {
        var selected = SelectedLog;
        var filter = LogFilter.Trim();
        var rows = Logs.Where(entry => entry.Message.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
            entry.Level.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (!VisibleLogs.SequenceEqual(rows))
        {
            VisibleLogs = rows;
            SelectedLog = selected is null ? null : rows.FirstOrDefault(entry => entry == selected);
        }
        OnPropertyChanged(nameof(LogStatus));
    }

    private bool CanLoadLogs => !_lifetime.IsCancellationRequested && !IsLoadingLogs;

    [RelayCommand(CanExecute = nameof(CanLoadLogs))]
    private async Task LoadLogsAsync()
    {
        if (!CanLoadLogs) return;
        IsLoadingLogs = true;
        try
        {
            var entries = await _repository.ListLogsAsync(cancellationToken: _lifetime.Token);
            if (_lifetime.IsCancellationRequested) return;
            _logReadFailed = false;
            Replace(Logs, entries);
            RefreshLogRows();
        }
        catch (Exception exception) when (exception is ProxyRequestException or HttpRequestException or OperationCanceledException
            or InvalidOperationException or UnauthorizedAccessException or System.Text.Json.JsonException or IOException)
        {
            if (_lifetime.IsCancellationRequested) return;
            _logReadFailed = true;
            Logs.Clear();
            RefreshLogRows();
        }
        finally { IsLoadingLogs = false; }
    }

    public async Task LoadSystemProxyHostOptionsAsync()
    {
        if (_lifetime.IsCancellationRequested || ReadNetworkAddressesAsync is not { } read) return;
        try
        {
            var addresses = await read(_lifetime.Token);
            if (_lifetime.IsCancellationRequested) return;
            var values = new[] { "127.0.0.1" }
                .Concat(addresses.Where(address => string.Equals(address.Family, "IPv4", StringComparison.OrdinalIgnoreCase)).Select(address => address.Address))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            SystemProxyHostOptions.Clear();
            foreach (var value in values) SystemProxyHostOptions.Add(value);
            if (!SystemProxyHostOptions.Contains(SystemProxyHost, StringComparer.Ordinal)) SystemProxyHostOptions.Add(SystemProxyHost);
        }
        catch (Exception) { }
    }
    private ApplicationMessage FormatOperation(ProxyOperationDto operation)
    {
        switch (operation.State)
        {
            case ProxyOperationState.Succeeded:
                return Message(operation.Kind switch
                {
                    "runtime.install" or "runtime.install_from_file" => "proxy.operation.completed.runtime_install",
                    "runtime.rollback" => "proxy.operation.completed.runtime_rollback",
                    "runtime.uninstall" => "proxy.operation.completed.runtime_uninstall",
                    "lifecycle.start" => "proxy.operation.completed.lifecycle_start",
                    "lifecycle.stop" => "proxy.operation.completed.lifecycle_stop",
                    "lifecycle.restart" => "proxy.operation.completed.lifecycle_restart",
                    "tun.enable" => "proxy.operation.completed.tun_enable",
                    "tun.disable" or "tun.emergency-disable" => "proxy.operation.completed.tun_disable",
                    "subscription.refresh" or "subscription.refresh_all" => "proxy.operation.completed.subscription_refresh",
                    "subscription.activate" => "proxy.operation.completed.subscription_activate",
                    _ => "proxy.operation.completed.generic",
                });
            case ProxyOperationState.Failed or ProxyOperationState.Interrupted:
                return Message("proxy.status.failed", (object?)FormatProblemCode(operation.ProblemCode));
            case ProxyOperationState.Cancelled:
                return Message("proxy.operation.cancelled");
        }

        var key = "proxy.operation." + operation.Stage;
        var stage = Label(key);
        return stage == key ? Message("proxy.operation.running") : ApplicationMessage.Literal(stage);
    }
    private void SetFailureStatus(Exception exception)
    {
        if (_lifetime.IsCancellationRequested) return;
        var problemCode = exception is ProxyRequestException request ? request.ProblemCode : exception.Message;
        StatusText = Message("proxy.status.failed", (object?)FormatProblemCode(problemCode));
        _ = ShowPrivilegedHelperUnavailableAsyncIfNeeded(problemCode);
    }
    private string FormatProblemCode(string? problemCode)
    {
        if (FormatPrivilegedHelperProblem?.Invoke(problemCode) is { } helperMessage) return helperMessage;
        if (string.IsNullOrWhiteSpace(problemCode)) return Label("proxy.problem.unknown");
        var key = "proxy.problem." + problemCode.Replace("proxy.", string.Empty, StringComparison.Ordinal).Replace('.', '_');
        var localized = Label(key);
        return localized == key ? problemCode : localized;
    }
    private Task ShowPrivilegedHelperUnavailableAsyncIfNeeded(string? problemCode) =>
        FormatPrivilegedHelperProblem?.Invoke(problemCode) is not null
            ? ShowPrivilegedHelperUnavailableAsync?.Invoke(problemCode) ?? Task.CompletedTask
            : Task.CompletedTask;
    private string LocalizeEnum(string prefix, Enum value)
    {
        var name = value.ToString();
        var suffix = string.Concat(name.Select((character, index) => index > 0 && char.IsUpper(character)
            ? "_" + character.ToString().ToLowerInvariant()
            : character.ToString().ToLowerInvariant()));
        var key = prefix + "." + suffix;
        var localized = Label(key);
        return localized == key ? name : localized;
    }
    private void ReplaceGroups(IReadOnlyList<ProxyGroupDto> groups)
    {
        var expansion = Groups.ToDictionary(group => group.Name, group => group.IsExpanded, StringComparer.Ordinal);
        var selectedGroupName = SelectedGroup?.Name;
        var selectedProxyName = SelectedProxy;
        Groups.Clear();
        SelectedGroup = null;
        SelectedProxy = string.Empty;
        var visibleGroups = groups.Where(group => !string.Equals(group.Name, "GLOBAL", StringComparison.OrdinalIgnoreCase)).ToArray();
        foreach (var group in visibleGroups)
        {
            // Expansion is a view-only preference for the current session. New groups must
            // never open automatically, so a refreshed proxy page stays compact by default.
            var isExpanded = expansion.TryGetValue(group.Name, out var expanded) && expanded;
            var item = new ProxyGroupItem(group.Name, group.Type, group.Selected, group.Proxies, isExpanded, Label);
            item.SortNodes(ProxyNodeSortMode);
            Groups.Add(item);
        }
        if (selectedGroupName is not null && Groups.FirstOrDefault(group => string.Equals(group.Name, selectedGroupName, StringComparison.Ordinal)) is { } selectedGroup)
        {
            SelectedGroup = selectedGroup;
            SelectedProxy = selectedGroup.Nodes.Any(node => string.Equals(node.Name, selectedProxyName, StringComparison.Ordinal))
                ? selectedProxyName
                : selectedGroup.Selected ?? string.Empty;
        }
        SyncOverviewSelection();
        TestGroupSelectedProxyLatencyCommand.NotifyCanExecuteChanged();
        TestGroupProxyLatenciesCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CurrentProxyGroupItem));
        OnPropertyChanged(nameof(CurrentProxyGroupName));
        OnPropertyChanged(nameof(CurrentProxyNodeName));
        OnPropertyChanged(nameof(OverviewProxyNodes));
    }

    private async Task TestLatencyAsync(IReadOnlyList<ProxyNodeItem> nodes)
    {
        if (nodes.Count == 0 || IsLatencyTesting) return;
        try
        {
            IsLatencyTesting = true;
            foreach (var node in nodes) node.IsTesting = true;
            using var concurrency = new SemaphoreSlim(Math.Min(6, nodes.Count));
            await Task.WhenAll(nodes.Select(node => TestNodeLatencyAsync(node, LatencyTestTarget, concurrency)));
            foreach (var group in Groups) group.SortNodes(ProxyNodeSortMode);
            StatusText = Message("proxy.status.latency_tested");
        }
        finally { IsLatencyTesting = false; }
    }

    private async Task TestNodeLatencyAsync(ProxyNodeItem node, string target, SemaphoreSlim concurrency)
    {
        await concurrency.WaitAsync();
        try
        {
            var delay = await _repository.TestProxyDelayAsync(node.GroupName, node.Name, new TestProxyDelayRequest(target), _lifetime.Token);
            node.SetDelay(delay.DelayMilliseconds, delay.TimedOut);
        }
        catch { node.SetDelay(null, true); }
        finally
        {
            concurrency.Release();
            node.IsTesting = false;
        }
    }

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> values) { target.Clear(); foreach (var value in values) target.Add(value); }
    private static string FormatTraffic(long? bytes, string suffix = "")
    {
        if (bytes is null) return "—";
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = Math.Max(0, bytes.Value);
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        var digits = unit == 0 ? "0" : value >= 100 ? "0" : "0.0";
        return value.ToString(digits, System.Globalization.CultureInfo.CurrentCulture) + " " + units[unit] + suffix;
    }
}
