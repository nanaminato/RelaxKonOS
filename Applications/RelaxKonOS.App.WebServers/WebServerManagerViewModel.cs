using System.Globalization;
using Avalonia.Utilities;
using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Protocol.Workspace;

namespace RelaxKonOS.App.WebServers;

/// <summary>
/// Window-local web server manager state. Discovery probes the host for Nginx (and future
/// providers); integrate/reload are explicitly confirmed, marker-owned operations polled to
/// a terminal state. The server never accepts shell text or elevation credentials over HTTP.
/// </summary>
public sealed partial class WebServerManagerViewModel : ObservableObject, IDisposable
{
    public string InstancesPageTitle => Text("webservers.current.server_management");
    public string CurrentLanguage => _language.CurrentLanguage;
    public bool IsConnected => !_disposed && _windowConnection.IsCurrent;
    public Action? Reopen { get; set; }

    [RelayCommand]
    private void RetryConnection()
    {
        if (!_disposed && !IsConnected) Reopen?.Invoke();
    }

    public async Task SynchronizeCurrentNginxAsync()
    {
        if (!CanRefresh) return;
        try
        {
            var current = await _client.GetCurrentNginxAsync();
            if (!HasReadPermission) return;
            if (SelectedServer?.Id == current.ServerId) return;
            // Invalidating the target clears the old site's facts before resolving the new instance.
            SelectedServer = null;
            await RefreshAsync();
        }
        catch { SelectedServer = null; StatusText = Status("webservers.current.failed"); }
    }

    private readonly IServerWebServers _client;
    private readonly IServerCertificates _certificates;
    private readonly HostPlatformKind? _serverPlatform;
    private readonly IAppPermissionScope _permissions;
    private readonly IWebServerAuthorization _authorization;
    private readonly ISystemLanguage _language;

    public Func<string?, string?>? FormatHostProblem { get; set; }
    private readonly IExternalServerConnection _windowConnection;
    private readonly IDisposable _connectionObservation;
    private long _siteTargetVersion;
    private long _siteSelectionVersion;
    private bool _siteEditorOpen;
    private long _siteEditorTargetVersion;
    private string? _siteEditorSiteId;
    private WebServerSiteDto? _siteEditorSnapshot;
    private CancellationTokenSource? _siteSaveCancellation;
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SaveSiteCommand))]
    private string? _unverifiedSiteName;
    [ObservableProperty] private WebServerStatusText _saveNotice;
    public bool HasSaveNotice => !string.IsNullOrWhiteSpace(SaveNotice.Resolve());
    partial void OnSaveNoticeChanged(WebServerStatusText value) => OnPropertyChanged(nameof(HasSaveNotice));
    public bool SiteEditorTargetChanged => _siteEditorOpen && (_siteEditorTargetVersion != _siteTargetVersion
        || SelectedSite?.Id != _siteEditorSiteId || !_windowConnection.IsCurrent);
    public string SiteEditorTargetChangeText => Text(_windowConnection.IsCurrent
        ? "webservers.site.editor_target_changed" : "webservers.site.editor_connection_changed");

    public void BeginSiteEditing()
    {
        UnverifiedSiteName = null;
        SaveNotice = string.Empty;
        _siteEditorOpen = true;
        _siteEditorTargetVersion = _siteTargetVersion;
        _siteEditorSiteId = SelectedSite?.Id;
        _siteEditorSnapshot = SelectedSite;
        OnPropertyChanged(nameof(SiteEditorTargetChanged));
        OnPropertyChanged(nameof(SiteEditorTargetChangeText));
        SaveSiteCommand.NotifyCanExecuteChanged();
    }

    public void EndSiteEditing()
    {
        _siteSaveCancellation?.Cancel();
        _siteEditorOpen = false;
        UnverifiedSiteName = null;
        SaveNotice = string.Empty;
        _siteEditorSnapshot = null;
        OnPropertyChanged(nameof(SiteEditorTargetChanged));
        OnPropertyChanged(nameof(SiteEditorTargetChangeText));
        SaveSiteCommand.NotifyCanExecuteChanged();
    }
    [ObservableProperty] private bool _isOperationLogExpanded;
    [ObservableProperty] private string _operationLog = string.Empty;
    partial void OnOperationTextChanged(WebServerStatusText value)
    {
        var text = value.Resolve();
        if (string.IsNullOrWhiteSpace(text) || text == _lastOperationLogText) return;
        _lastOperationLogText = text;
        OperationLog = string.Join(Environment.NewLine,
            OperationLog.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
                .Append($"[{DateTime.Now:HH:mm:ss}] {text}").TakeLast(200));
    }
    private string _lastOperationLogText = string.Empty;
    private CancellationTokenSource? _operationCts;

    public WebServerManagerViewModel(IServerWebServers client, IServerCertificates certificates, IExternalServerConnection connection, HostPlatformKind? serverPlatform,
        IAppPermissionScope permissions, IWebServerAuthorization authorization, ISystemLanguage language)
    {
        _client = client;
        _language = language;
        _statusText = Status("webservers.status.loading");
        WeakEventHandlerManager.Subscribe<ISystemLanguage, SystemLanguageChangedEventArgs, WebServerManagerViewModel>(
            language, nameof(ISystemLanguage.LanguageChanged), OnLanguageChanged);
        _certificates = certificates;
        _serverPlatform = serverPlatform;
        _permissions = permissions;
        _authorization = authorization;
        _windowConnection = connection;
        SiteCertificateSources =
        [
            new SiteCertificateSourceOption(SiteCertificateSource.Managed, Text("webservers.site.certificate_source.managed")),
            new SiteCertificateSourceOption(SiteCertificateSource.ServerFiles, Text("webservers.site.certificate_source.files")),
        ];
        SelectedSiteCertificateSource = SiteCertificateSources[0];
        _connectionObservation = connection.ObserveInvalidation(OnConnectionInvalidated);
    }

    public ObservableCollection<WebServerDto> Servers { get; } = [];
    public ObservableCollection<WebServerStatusDto> Statuses { get; } = [];
    public ObservableCollection<WebServerSiteDto> Sites { get; } = [];
    public ObservableCollection<CertificateDto> Certificates { get; } = [];
    public ObservableCollection<WebServerSiteBindingEditor> SiteBindings { get; } = [];
    public ObservableCollection<WebServerProxyRouteEditor> SiteRoutes { get; } = [];
    public IReadOnlyList<SiteCertificateSourceOption> SiteCertificateSources { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(EnableAcmeHttp01Command), nameof(ToggleManagedCommand), nameof(RestartCommand), nameof(ReloadCommand), nameof(TestConfigurationCommand), nameof(RefreshStatusCommand), nameof(SaveSiteCommand), nameof(DeleteSiteCommand), nameof(NewSiteCommand), nameof(EditSiteCommand))]
    [NotifyPropertyChangedFor(nameof(IsIntegratedServer), nameof(IsManagedServer), nameof(IsIntegratedOrManagedServer), nameof(IsManagedServerRunning), nameof(HasInstance), nameof(ShowPowerAction), nameof(ManagedLifecycleActionText))]
    [NotifyCanExecuteChangedFor(nameof(RefreshSitesCommand))]
    private WebServerDto? _selectedServer;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(SaveSiteCommand), nameof(DeleteSiteCommand), nameof(EditSiteCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenSiteTimelineCommand))]
    private WebServerSiteDto? _selectedSite;
    [ObservableProperty] private WebServerStatusText _statusText;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasOperationActivity))]
    private WebServerStatusText _operationText = string.Empty;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(HasTestResult))]
    private WebServerStatusText _testResultText = string.Empty;
    public bool HasTestResult => !string.IsNullOrWhiteSpace(TestResultText.Resolve());
    [ObservableProperty] private WebServerStatusText _selectedStatusText = string.Empty;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ToggleManagedCommand), nameof(RestartCommand), nameof(ReloadCommand))]
    [NotifyPropertyChangedFor(nameof(IsManagedServerRunning), nameof(ManagedLifecycleActionText), nameof(ShowPowerAction))]
    private WebServerRuntimeState _selectedRuntimeState = WebServerRuntimeState.Unknown;
    [ObservableProperty] private string _siteName = string.Empty;
    [ObservableProperty] private string _siteBindingsBatch = string.Empty;
    [ObservableProperty] private string _siteRootPath = string.Empty;
    [ObservableProperty] private bool _siteGrantNginxReadAccess;
    [ObservableProperty] private bool _siteSpaFallback = true;
    [ObservableProperty] private bool _siteHttpsEnabled;
    [ObservableProperty] private bool _siteRedirectHttpToHttps = true;
    [ObservableProperty] private bool _siteIpv6Enabled;
    [ObservableProperty] private CertificateDto? _selectedSiteCertificate;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsManagedCertificateSource), nameof(IsServerFileCertificateSource))]
    private SiteCertificateSourceOption? _selectedSiteCertificateSource;
    [ObservableProperty] private string _siteCertificatePath = string.Empty;
    [ObservableProperty] private string _sitePrivateKeyPath = string.Empty;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveSiteCommand), nameof(DeleteSiteCommand), nameof(NewSiteCommand), nameof(EditSiteCommand))]
    [NotifyCanExecuteChangedFor(nameof(RefreshSitesCommand), nameof(RefreshCommand))]
    private bool _isSavingSite;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveSiteCommand), nameof(DeleteSiteCommand), nameof(NewSiteCommand), nameof(EditSiteCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenSiteTimelineCommand), nameof(OpenSiteDirectoryCommand))]
    private bool _siteFactsAvailable;
    [ObservableProperty] private WebServerSiteDto? _failedDirectorySite;
    partial void OnSiteFactsAvailableChanged(bool value)
    {
        if (!value) FailedDirectorySite = null;
    }
    private long _siteReadVersion;
    [ObservableProperty] private WebServerStatusText _siteStatusText = string.Empty;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(RefreshCommand), nameof(EnableAcmeHttp01Command), nameof(ToggleManagedCommand), nameof(RestartCommand), nameof(ReloadCommand), nameof(TestConfigurationCommand), nameof(RefreshStatusCommand), nameof(SaveSiteCommand), nameof(DeleteSiteCommand), nameof(NewSiteCommand), nameof(EditSiteCommand))]
    [NotifyCanExecuteChangedFor(nameof(RefreshSitesCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenSiteTimelineCommand))]
    private bool _isLoading;
    // Every action uses IsOperationRunning in its CanExecute predicate. Keep the command state
    // in sync before and after polling, otherwise controls can retain a stale disabled state.
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(RefreshCommand), nameof(EnableAcmeHttp01Command), nameof(ToggleManagedCommand), nameof(RestartCommand), nameof(ReloadCommand), nameof(TestConfigurationCommand), nameof(RefreshStatusCommand), nameof(SaveSiteCommand), nameof(DeleteSiteCommand), nameof(NewSiteCommand), nameof(EditSiteCommand), nameof(CancelOperationCommand))]
    [NotifyCanExecuteChangedFor(nameof(RefreshSitesCommand))]
    private bool _isOperationRunning;

    private Guid? _currentOperationId;

    /// <summary>Provided by the window to surface unavailable privileged operations prominently.</summary>
    public Func<string?, Task>? ShowPrivilegedHelperUnavailableAsync { get; set; }
    public bool IsWindowsServer => _serverPlatform == HostPlatformKind.Windows;
    public bool IsLinuxServer => _serverPlatform == HostPlatformKind.Linux;
    public bool HasOperationActivity => !string.IsNullOrWhiteSpace(OperationText);
    public bool IsManagedCertificateSource => SelectedSiteCertificateSource?.Value != SiteCertificateSource.ServerFiles;
    public bool IsServerFileCertificateSource => SelectedSiteCertificateSource?.Value == SiteCertificateSource.ServerFiles;
    public bool IsIntegratedServer => SelectedServer?.ManagementMode == WebServerManagementMode.Integrated;
    public bool IsManagedServer => SelectedServer?.ManagementMode == WebServerManagementMode.Managed;
    public bool IsIntegratedOrManagedServer => IsIntegratedServer || IsManagedServer;
    public bool IsManagedServerRunning => IsManagedServer && SelectedRuntimeState == WebServerRuntimeState.Running;
    public string ManagedLifecycleActionText => IsManagedServerRunning
        ? Text("webservers.action.stop")
        : Text("webservers.action.start");
    public bool HasInstance => SelectedServer is not null;
    public bool ShowPowerAction => IsManagedServer && SelectedRuntimeState != WebServerRuntimeState.Unknown;
    private string? _publicationRevision;
    private Guid? _pendingPublication;
    public Func<string, Task<bool>>? ConfirmPublicationAsync { get; set; }
    public Func<string, string, Task<bool>>? ConfirmSiteDeletionAsync { get; set; }
    public Func<string, string, Task<bool>>? ConfirmServiceActionAsync { get; set; }
    private long _statusRequest;
    private bool _disposed;

    /// <summary>Routes a known static-site directory into RemoteExplorer.</summary>
    public Func<string, bool>? TryOpenFileBrowser { get; set; }
    /// <summary>Opens the RemoteExplorer picker for certificate or key files on the server.</summary>
    public Func<bool, Task<string?>>? RequestServerCertificateFileAsync { get; set; }
    /// <summary>Opens the RemoteExplorer folder picker for a static site's server-side root.</summary>
    public Func<Task<string?>>? RequestSiteRootDirectoryAsync { get; set; }
    /// <summary>Provided by the application shell to keep the editor in a modal dialog.</summary>
    public Func<bool, Task>? ShowSiteEditorAsync { get; set; }
    /// <summary>Set only while the site editor dialog is open.</summary>
    public Func<Task>? CloseSiteEditorAsync { get; set; }
    /// <summary>Set while the editor is open so validation errors can appear above the modal form.</summary>
    public Func<string, Task>? ShowSiteSaveErrorAsync { get; set; }

    public async Task StartAsync()
    {
        await RefreshAsync();
        await LoadCertificatesAsync();
    }

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync()
    {
        if (!HasReadPermission)
        {
            Servers.Clear();
            Statuses.Clear();
            SelectedServer = null;
            SelectedRuntimeState = WebServerRuntimeState.Unknown;
            StatusText = Status("webservers.permission.read_required");
            return;
        }

        IsLoading = true;
        try
        {
            var servers = await _client.ListAsync() ?? [];
            var current = await _client.GetCurrentNginxAsync();
            if (!HasReadPermission) return;
            Servers.Clear();
            Statuses.Clear();
            SelectedRuntimeState = WebServerRuntimeState.Unknown;
            SelectedStatusText = string.Empty;
            foreach (var server in servers) Servers.Add(server);
            var selected = Servers.FirstOrDefault(server => server.Id == current?.ServerId);
            if (selected is not null && SelectedServer == selected)
                await Task.WhenAll(RefreshStatusAsync(), LoadSitesAsync());
            else
                SelectedServer = selected;
            StatusText = Status(SelectedServer is null ? "webservers.current.unavailable" : "webservers.current.ready");
        }
        catch (Exception)
        {
            Servers.Clear();
            Statuses.Clear();
            SelectedServer = null;
            SelectedRuntimeState = WebServerRuntimeState.Unknown;
            StatusText = Status("webservers.status.failed", Text("webservers.error.request_failed"));
        }
        finally { IsLoading = false; }
    }

    [RelayCommand(CanExecute = nameof(CanRefreshStatus))]
    private async Task RefreshStatusAsync()
    {
        if (!HasReadPermission) return;
        var server = SelectedServer;
        if (server is null) return;
        var request = ++_statusRequest;
        var target = _siteTargetVersion;
        bool IsCurrent() => HasReadPermission && target == _siteTargetVersion && request == _statusRequest;
        IsLoading = true;
        try
        {
            var status = await _client.GetStatusAsync(server.Id);
            // A selection can change while the host request is in flight. Do not paint the
            // previous instance's process state onto the newly selected instance.
            if (!IsCurrent()) return;
            if (status?.InstanceId != server.Id) status = null;
            SelectedRuntimeState = status?.RuntimeState ?? WebServerRuntimeState.Unknown;
            SelectedStatusText = status is null
                ? Status("webservers.status.unavailable")
                : string.IsNullOrWhiteSpace(status.ProblemCode)
                    ? WebServerStatusText.Literal(RuntimeStateText(status.RuntimeState))
                    : Status("webservers.status.detail", RuntimeStateText(status.RuntimeState), ProblemText(status.ProblemCode));
            if (status is not null) await ShowPrivilegedHelperUnavailableAsyncIfNeeded(status.ProblemCode);
        }
        catch (Exception)
        {
            if (!IsCurrent()) return;
            SelectedRuntimeState = WebServerRuntimeState.Unknown;
            SelectedStatusText = Status("webservers.status.failed", Text("webservers.error.request_failed"));
        }
        finally { if (request == _statusRequest) IsLoading = false; }
    }

    [RelayCommand(CanExecute = nameof(CanTestConfiguration))]
    private async Task TestConfigurationAsync()
    {
        if (!CanTestConfiguration || SelectedServer is not { } server) return;
        var target = _siteTargetVersion;
        IsLoading = true;
        TestResultText = Status("webservers.test.running");
        try
        {
            var result = await _client.TestConfigurationAsync(server.Id);
            if (!HasReadPermission || target != _siteTargetVersion) return;
            TestResultText = result is null
                ? Status("webservers.test.unavailable")
                : result.Valid
                    ? Status("webservers.test.valid")
                    : Status("webservers.test.invalid", ProblemText(result.ProblemCode));
            if (result is not null && !result.Valid) await ShowPrivilegedHelperUnavailableAsyncIfNeeded(result.ProblemCode);
        }
        catch (Exception)
        {
            if (!HasReadPermission || target != _siteTargetVersion) return;
            TestResultText = Status("webservers.test.failed", Text("webservers.error.request_failed"));
        }
        finally { IsLoading = false; }
    }

    [RelayCommand(CanExecute = nameof(CanEnableAcmeHttp01))]
    private Task EnableAcmeHttp01Async() => RunElevatedLifecycleAsync("enable-acme-http01", WebServerLifecycleAction.EnableAcmeHttp01,
        HostElevationCapability.NginxConfigurationWrite);

    [RelayCommand(CanExecute = nameof(CanToggleManaged))]
    private Task ToggleManagedAsync() => IsManagedServerRunning
        ? RunElevatedLifecycleAsync("stop", WebServerLifecycleAction.Stop, HostElevationCapability.NginxLifecycle)
        : RunElevatedLifecycleAsync("start", WebServerLifecycleAction.Start, HostElevationCapability.NginxLifecycle);

    [RelayCommand(CanExecute = nameof(CanRestart))]
    private Task RestartAsync() => RunElevatedLifecycleAsync("restart", WebServerLifecycleAction.Restart, HostElevationCapability.NginxLifecycle);

    [RelayCommand(CanExecute = nameof(CanReload))]
    private Task ReloadAsync() => RunElevatedLifecycleAsync("reload", WebServerLifecycleAction.Reload, HostElevationCapability.NginxLifecycle);

    private sealed class ServiceStateChangedException : Exception;

    private async Task RunElevatedLifecycleAsync(string kind, WebServerLifecycleAction action, HostElevationCapability capability)
    {
        bool Allowed() => action switch
        {
            WebServerLifecycleAction.Start => CanStart,
            WebServerLifecycleAction.Stop => CanStop,
            WebServerLifecycleAction.Restart => CanRestart,
            WebServerLifecycleAction.Reload => CanReload,
            WebServerLifecycleAction.EnableAcmeHttp01 => CanEnableAcmeHttp01,
            _ => false
        };
        if (!Allowed() || SelectedServer is not { } server) return;
        var target = _siteTargetVersion;
        if (action is WebServerLifecycleAction.Stop or WebServerLifecycleAction.Restart)
        {
            if (ConfirmServiceActionAsync is not { } confirm) return;
            IsLoading = true;
            try
            {
                if (!await confirm(Text($"webservers.action.{kind}"),
                    Status($"webservers.confirm.{kind}", server.ExecutablePath).Resolve())) return;
            }
            finally { IsLoading = false; }
        }
        if (!Allowed() || target != _siteTargetVersion) return;
        await RunOperationAsync(kind, ct => _authorization.ExecuteAsync(capability, server.Id, async () =>
        {
            ct.ThrowIfCancellationRequested();
            if (!HasManagePermission || target != _siteTargetVersion) throw new OperationCanceledException();
            var stateChanged = false;
            // The same instance can stop or start while its prompt or elevation is open.
            if (action is WebServerLifecycleAction.Start or WebServerLifecycleAction.Stop
                or WebServerLifecycleAction.Restart or WebServerLifecycleAction.Reload)
            {
                var expected = action == WebServerLifecycleAction.Start
                    ? WebServerRuntimeState.Stopped : WebServerRuntimeState.Running;
                var observed = await _client.GetStatusAsync(server.Id, ct);
                ct.ThrowIfCancellationRequested();
                if (!HasManagePermission || target != _siteTargetVersion) throw new OperationCanceledException();
                stateChanged = observed?.InstanceId != server.Id || observed.RuntimeState != expected;
            }
            var current = await _client.GetCurrentNginxAsync(ct);
            if (!HasManagePermission || target != _siteTargetVersion) throw new OperationCanceledException();
            if (current?.ServerId != server.Id)
            {
                SelectedServer = null;
                StatusText = Status("webservers.current.changed");
                throw new OperationCanceledException();
            }
            ct.ThrowIfCancellationRequested();
            if (stateChanged) throw new ServiceStateChangedException();
            return await _client.ApplyLifecycleAsync(server.Id, action, ct);
        }, ct));
    }

    [RelayCommand(CanExecute = nameof(CanOpenSiteEditor))]
    private async Task NewSiteAsync()
    {
        if (!CanOpenSiteEditor) return;
        ResetSiteEditor();
        var targetVersion = _siteTargetVersion;
        var selectionVersion = _siteSelectionVersion;
        await LoadCertificatesAsync();
        if (!CanOpenSiteEditor || targetVersion != _siteTargetVersion || selectionVersion != _siteSelectionVersion) return;
        SiteStatusText = Status("webservers.site.new_status");
        if (ShowSiteEditorAsync is not null) await ShowSiteEditorAsync(false);
    }

    public IAppActivation? TimelineActivation { get; set; }

    private bool HasCurrentSite => SiteFactsAvailable && SelectedSite is { } site
        && site.ServerId == SelectedServer?.Id && Sites.Contains(site);
    private bool CanOpenSiteTimeline => HasReadPermission && HasCurrentSite && !IsLoading && TimelineActivation is not null;

    [RelayCommand(CanExecute = nameof(CanOpenSiteTimeline))]
    private void OpenSiteTimeline()
    {
        if (CanOpenSiteTimeline && SelectedSite is { } site)
            TimelineActivation?.OpenLogsTimeline(RelaxKonOS.Protocol.Observability.LogsTimelineSource.WebsiteSite, site.Id);
    }

    [RelayCommand(CanExecute = nameof(CanEditSite))]
    private async Task EditSiteAsync()
    {
        if (!CanEditSite) return;
        if (SelectedSite is null) return;
        var targetVersion = _siteTargetVersion;
        var selectionVersion = _siteSelectionVersion;
        await LoadCertificatesAsync();
        if (!CanEditSite || targetVersion != _siteTargetVersion || selectionVersion != _siteSelectionVersion) return;
        if (ShowSiteEditorAsync is not null) await ShowSiteEditorAsync(true);
    }

    [RelayCommand(CanExecute = nameof(CanSaveSite))]
    private async Task SaveSiteAsync()
    {
        if (!CanSaveSite) return;
        using var cancellation = new CancellationTokenSource();
        _siteSaveCancellation = cancellation;
        IsSavingSite = true;
        try { await SaveSiteCoreAsync(cancellation.Token); }
        finally
        {
            _siteSaveCancellation = null;
            IsSavingSite = false;
        }
    }

    private async Task SaveSiteCoreAsync(CancellationToken cancellationToken)
    {
        var server = SelectedServer;
        var site = _siteEditorSnapshot;
        var siteId = site?.Id;
        var targetVersion = _siteTargetVersion;
        bool IsCurrentConnection() => IsConnected && _siteEditorOpen
            && targetVersion == _siteTargetVersion && SelectedServer?.Id == server?.Id;
        bool IsCurrent() => IsCurrentConnection() && SelectedSite?.Id == siteId;
        if (server is null || !HasManagePermission) return;
        var bindings = SiteBindings
            .Select(binding => new WebServerSiteBindingDto(binding.Domain.Trim(), binding.Port))
            .Where(binding => !string.IsNullOrWhiteSpace(binding.Domain))
            .ToArray();
        if (bindings.Any(binding => binding.Port is < 1 or > 65535))
        {
            await ReportSiteSaveErrorAsync(Status("webservers.site.invalid_port"));
            return;
        }
        var routes = SiteRoutes
            .Where(route => !string.IsNullOrWhiteSpace(route.Path) || !string.IsNullOrWhiteSpace(route.Upstream))
            .Select(route => new WebServerProxyRouteDto(route.Path.Trim(), route.Upstream.Trim(), route.DisableBuffering))
            .ToArray();
        if (routes.Any(route => string.IsNullOrWhiteSpace(route.Upstream) || string.IsNullOrWhiteSpace(route.Path))
            || bindings.Length == 0 || string.IsNullOrWhiteSpace(SiteName) || (string.IsNullOrWhiteSpace(SiteRootPath) && routes.Length == 0)
            || (SiteHttpsEnabled && (SelectedSiteCertificateSource?.Value == SiteCertificateSource.Managed
                ? SelectedSiteCertificate is null : string.IsNullOrWhiteSpace(SiteCertificatePath))))
        {
            await ReportSiteSaveErrorAsync(Status("webservers.site.validation_required"));
            return;
        }
        var dispatched = false;
        var submittedName = SiteName.Trim();
        async Task UnverifiedAsync()
        {
            UnverifiedSiteName = submittedName;
            SiteFactsAvailable = false;
            SaveNotice = Status("webservers.site.unverified", submittedName);
            await ReportSiteSaveErrorAsync(SaveNotice);
        }
        try
        {
            var request = new UpsertWebServerSiteRequest(site?.Id, SiteName.Trim(), bindings,
                string.IsNullOrWhiteSpace(SiteRootPath) ? null : SiteRootPath.Trim(), SiteGrantNginxReadAccess, SiteSpaFallback, routes,
                SelectedSiteCertificateSource?.Value == SiteCertificateSource.Managed ? SelectedSiteCertificate?.Id : null, SiteHttpsEnabled, SiteRedirectHttpToHttps, SiteIpv6Enabled,
                SelectedSiteCertificateSource?.Value == SiteCertificateSource.ServerFiles && !string.IsNullOrWhiteSpace(SiteCertificatePath) ? SiteCertificatePath : null,
                SelectedSiteCertificateSource?.Value == SiteCertificateSource.ServerFiles && !string.IsNullOrWhiteSpace(SitePrivateKeyPath) ? SitePrivateKeyPath : null, site?.UpdatedAt);
            var intent = new NginxPublicationIntent(_publicationRevision, request, null, null);
            var review = await _client.PreviewPublicationAsync(server.Id, intent, cancellationToken);
            if (!IsCurrent() || !HasManagePermission || cancellationToken.IsCancellationRequested) return;
            if (!ValidReview(review, intent) || review!.Name != submittedName || review.Withdraw
                || review.GrantReadAccess != request.GrantNginxReadAccess || siteId != null && review.SiteId != siteId)
            {
                await ReportSiteSaveErrorAsync(Status("webservers.site.publication_drift"));
                return;
            }
            var prompt = Status("webservers.site.publication_review", review.Name,
                string.Join(", ", bindings.Select(b => $"{b.Domain}:{b.Port}")), server.ExecutablePath,
                DateTimeOffset.FromUnixTimeSeconds(review.ExpiresAtUnixSeconds).ToLocalTime().ToString("T")).Resolve();
            if (review.GrantReadAccess) prompt += Environment.NewLine + Text("webservers.site.publication_acl");
            if (ConfirmPublicationAsync == null || !await ConfirmPublicationAsync(prompt)
                || !IsCurrent() || !HasManagePermission || !ValidReview(review, intent)) return;
            var saved = await _authorization.ExecuteAsync(HostElevationCapability.NginxConfigurationWrite, server.Id,
                async () =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!IsCurrent() || !HasManagePermission) throw new OperationCanceledException();
                    var current = await _client.GetCurrentNginxAsync(cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!IsCurrent() || !HasManagePermission) throw new OperationCanceledException();
                    if (current?.ServerId != server.Id)
                    {
                        SelectedServer = null;
                        StatusText = Status("webservers.current.changed");
                        throw new OperationCanceledException();
                    }
                    dispatched = true;
                    var result = await CommitReviewedAsync(server.Id, intent, review, cancellationToken);
                    return result is { Withdrawn: false, Record: { } record } && result.SiteId == review.SiteId
                        && record.Id == review.SiteId ? record : null;
                }, cancellationToken);
            if (cancellationToken.IsCancellationRequested || !IsCurrent()) return;
            if (saved is null || saved.ServerId != server.Id || string.IsNullOrWhiteSpace(saved.Id) ||
                (siteId is not null && saved.Id != siteId))
            {
                await UnverifiedAsync();
                return;
            }
            dispatched = false;
            var refreshed = await LoadSitesAsync();
            if (!IsCurrentConnection()) return;
            if (!refreshed)
            {
                var previous = Sites.FirstOrDefault(site => site.Id == saved.Id);
                if (previous is not null) Sites.Remove(previous);
                Sites.Add(saved);
            }
            SelectedSite = Sites.FirstOrDefault(site => site.Id == saved.Id);
            SiteStatusText = Status(refreshed ? "webservers.site.save_succeeded" : "webservers.site.save_refresh_failed");
            if (CloseSiteEditorAsync is not null) await CloseSiteEditorAsync();
        }
        catch (WebServerApiException exception)
        {
            if (!IsCurrent()) return;
            if (dispatched && ((int?)exception.StatusCode >= 500 || exception.StatusCode == System.Net.HttpStatusCode.RequestTimeout))
            {
                await UnverifiedAsync();
                return;
            }
            var message = IsConfigurationElevationRequired(exception)
                ? Text("webservers.problem.site_elevation_required")
                : SiteSaveProblemText(exception.ProblemCode);
            await ReportSiteSaveErrorAsync(WebServerStatusText.Literal(message));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!IsCurrent()) return;
            if (dispatched) await UnverifiedAsync();
            else await ReportSiteSaveErrorAsync(Status("webservers.site.save_failed"));
        }
    }

    [RelayCommand(CanExecute = nameof(CanDeleteSite))]
    private async Task DeleteSiteAsync()
    {
        if (!CanDeleteSite || SelectedServer is not { } server || SelectedSite is not { } site
            || ConfirmSiteDeletionAsync is not { } confirm) return;
        var target = _siteTargetVersion;
        var selection = _siteSelectionVersion;
        bool SameServer() => target == _siteTargetVersion && HasManagePermission;
        bool Current() => SameServer() && selection == _siteSelectionVersion && HasCurrentSite
            && SelectedSite == site && !_siteEditorOpen;
        var dispatched = false;
        IsLoading = true;
        try
        {
            var intent = new NginxPublicationIntent(_publicationRevision, null, site.Id, site.UpdatedAt);
            var review = await _client.PreviewPublicationAsync(server.Id, intent);
            if (!Current()) return;
            if (!ValidReview(review, intent) || !review!.Withdraw || review.SiteId != site.Id || review.Name != site.Name)
            {
                SiteStatusText = Status("webservers.site.publication_drift");
                return;
            }
            if (!await confirm(Text("webservers.site.delete_title"),
                Status("webservers.site.delete_confirm", site.Name, site.DomainsDisplay, server.ExecutablePath).Resolve())
                || !Current()) return;
            var deleted = await _authorization.ExecuteAsync(HostElevationCapability.NginxConfigurationWrite, server.Id, async () =>
            {
                if (!Current()) return false;
                var current = await _client.GetCurrentNginxAsync();
                if (!Current()) return false;
                if (current?.ServerId != server.Id)
                {
                    SelectedServer = null;
                    StatusText = Status("webservers.current.changed");
                    return false;
                }
                dispatched = true;
                var result = await CommitReviewedAsync(server.Id, intent, review, CancellationToken.None);
                if (result is not { Withdrawn: true, Record: null } || result.SiteId != site.Id)
                    throw new IOException("Publication withdrawal unconfirmed.");
                return true;
            });
            if (!deleted || !SameServer()) return;
            SiteFactsAvailable = false;
            if (SelectedSite == site) ResetSiteEditor();
            Sites.Remove(site);
            var refreshed = await LoadSitesAsync();
            if (SameServer()) SiteStatusText = Status(refreshed
                ? "webservers.site.delete_succeeded" : "webservers.site.delete_refresh_failed");
        }
        catch (WebServerApiException exception)
        {
            if (SameServer()) SiteStatusText = IsConfigurationElevationRequired(exception)
                ? Status("webservers.problem.site_elevation_required")
                : WebServerStatusText.Literal(ProblemText(exception.ProblemCode));
        }
        catch (Exception)
        {
            if (!SameServer()) return;
            if (dispatched) SiteFactsAvailable = false;
            SiteStatusText = Status(dispatched ? "webservers.site.delete_unknown" : "webservers.site.delete_failed");
        }
        finally { IsLoading = false; }
    }

    private static bool IsConfigurationElevationRequired(WebServerApiException exception) =>
        exception.StatusCode == System.Net.HttpStatusCode.Forbidden
        && string.Equals(exception.ProblemCode, "webserver.elevation_required", StringComparison.Ordinal);

    private void ResetSiteEditor()
    {
        SelectedSite = null;
        SiteName = string.Empty;
        SiteBindingsBatch = string.Empty;
        SiteBindings.Clear();
        SiteBindings.Add(new WebServerSiteBindingEditor());
        SiteRootPath = string.Empty;
        SiteGrantNginxReadAccess = false;
        SiteSpaFallback = true;
        SiteRoutes.Clear();
        SiteHttpsEnabled = false;
        SiteRedirectHttpToHttps = false;
        SiteIpv6Enabled = false;
        SelectedSiteCertificate = null;
        SelectedSiteCertificateSource = SiteCertificateSources[0];
        SiteCertificatePath = string.Empty;
        SitePrivateKeyPath = string.Empty;
    }

    private bool _cancelRequested;
    private bool _cancelFailed;

    [RelayCommand(CanExecute = nameof(CanCancelOperation))]
    private async Task CancelOperationAsync()
    {
        if (!CanCancelOperation || _currentOperationId is not { } id || _operationCts is null) return;
        var token = _operationCts.Token;
        try
        {
            var result = await _client.CancelOperationAsync(id, token);
            if (!IsConnected || _currentOperationId != id) return;
            _cancelRequested = result?.OperationId == id;
        }
        catch (Exception)
        {
            if (!IsConnected || _currentOperationId != id) return;
            _cancelRequested = false;
        }
        _cancelFailed = !_cancelRequested;
        OperationText = Status(_cancelRequested ? "webservers.operation.cancelling" : "webservers.operation.cancel_failed");
        CancelOperationCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedServerChanged(WebServerDto? value)
    {
        _siteSaveCancellation?.Cancel();
        _siteTargetVersion++;
        OnPropertyChanged(nameof(SiteEditorTargetChanged));
        OnPropertyChanged(nameof(SiteEditorTargetChangeText));
        SiteFactsAvailable = false;
        _siteReadVersion++;
        SelectedStatusText = string.Empty;
        SelectedRuntimeState = WebServerRuntimeState.Unknown;
        TestResultText = string.Empty;
        SelectedSite = null;
        Sites.Clear();
        if (value is not null)
        {
            _ = RefreshStatusAsync();
            _ = LoadSitesAsync();
        }
    }

    partial void OnSelectedSiteChanged(WebServerSiteDto? value)
    {
        FailedDirectorySite = null;
        if (_siteEditorOpen && value?.Id != _siteEditorSiteId)
            _siteSaveCancellation?.Cancel();
        _siteSelectionVersion++;
        OnPropertyChanged(nameof(SiteEditorTargetChanged));
        OnPropertyChanged(nameof(SiteEditorTargetChangeText));
        if (_siteEditorOpen && !IsSavingSite) return;
        if (value is null) return;
        SiteName = value.Name;
        SiteBindingsBatch = string.Empty;
        SiteBindings.Clear();
        foreach (var binding in value.Bindings)
            SiteBindings.Add(new WebServerSiteBindingEditor(binding.Domain, binding.Port));
        SiteRootPath = value.RootPath ?? string.Empty;
        SiteGrantNginxReadAccess = false;
        SiteSpaFallback = value.SpaFallback;
        SiteRoutes.Clear();
        foreach (var route in value.Routes)
            SiteRoutes.Add(new WebServerProxyRouteEditor(route.Path, route.Upstream, route.DisableBuffering));
        SiteHttpsEnabled = value.HttpsEnabled;
        SiteRedirectHttpToHttps = value.RedirectHttpToHttps;
        SiteIpv6Enabled = value.Ipv6Enabled;
        SelectedSiteCertificate = Certificates.FirstOrDefault(certificate => certificate.Id == value.CertificateId);
        SiteCertificatePath = value.CertificatePath ?? string.Empty;
        SitePrivateKeyPath = value.PrivateKeyPath ?? string.Empty;
        SelectedSiteCertificateSource = SiteCertificateSources[value.CertificatePath is null ? 0 : 1];
    }

    partial void OnSelectedSiteCertificateChanged(CertificateDto? value)
    {
        if (value is not null)
            SelectedSiteCertificateSource = SiteCertificateSources[0];
    }

    partial void OnSiteHttpsEnabledChanged(bool value) => SiteRedirectHttpToHttps = value;

    private async Task LoadCertificatesAsync()
    {
        if (!HasReadPermission) return;
        try
        {
            var certificates = await _certificates.ListAsync();
            if (!HasReadPermission) return;
            var selectedId = SelectedSiteCertificate?.Id ?? SelectedSite?.CertificateId;
            Certificates.Clear();
            foreach (var certificate in certificates.Where(certificate => certificate.Status is CertificateStatus.Active or CertificateStatus.Issued)) Certificates.Add(certificate);
            if (selectedId is { } id)
                SelectedSiteCertificate = Certificates.FirstOrDefault(certificate => certificate.Id == id);
        }
        catch { if (HasReadPermission) Certificates.Clear(); }
    }

    [RelayCommand]
    private Task RefreshCertificatesAsync() => LoadCertificatesAsync();

    [RelayCommand]
    private async Task ChooseSiteCertificateFileAsync()
    {
        var path = await (RequestServerCertificateFileAsync?.Invoke(false) ?? Task.FromResult<string?>(null));
        if (string.IsNullOrWhiteSpace(path)) return;
        SiteCertificatePath = path;
        SelectedSiteCertificateSource = SiteCertificateSources[1];
    }

    [RelayCommand]
    private async Task ChooseSitePrivateKeyFileAsync()
    {
        var path = await (RequestServerCertificateFileAsync?.Invoke(true) ?? Task.FromResult<string?>(null));
        if (!string.IsNullOrWhiteSpace(path))
        {
            SitePrivateKeyPath = path;
            SelectedSiteCertificateSource = SiteCertificateSources[1];
        }
    }

    [RelayCommand]
    private async Task ChooseSiteRootDirectoryAsync()
    {
        var path = await (RequestSiteRootDirectoryAsync?.Invoke() ?? Task.FromResult<string?>(null));
        if (!string.IsNullOrWhiteSpace(path))
        {
            SiteRootPath = path;
            SiteGrantNginxReadAccess = true;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRefreshSites))]
    private async Task RefreshSitesAsync()
    {
        if (!CanRefreshSites) return;
        IsLoading = true;
        try
        {
            if (!await LoadSitesAsync())
            {
                if (_pendingPublication is { } pending && _publicationRevision is { Length: 64 } revision
                    && SelectedServer is { } server && HasManagePermission)
                    await ReviewPendingPublicationAsync(server.Id, pending, revision);
                return;
            }
            if (UnverifiedSiteName is not { } name || SiteEditorTargetChanged) return;
            var changed = _siteEditorSnapshot is { } original
                ? Sites.FirstOrDefault(item => item.Id == original.Id)?.UpdatedAt != original.UpdatedAt
                : Sites.Any(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
            if (changed)
                SaveNotice = Status("webservers.site.review_remote", name);
            else
            {
                UnverifiedSiteName = null;
                SaveNotice = Status("webservers.site.retry_save");
            }
        }
        finally { IsLoading = false; }
    }

    private async Task<NginxPublicationResult?> CommitReviewedAsync(string instance, NginxPublicationIntent intent,
        NginxPublicationReview review, CancellationToken ct)
    {
        var id = review.OperationId;
        try
        {
            var result = await _client.CommitPublicationAsync(instance, new(intent, review, true), ct);
            if (result?.OperationId == id) return result;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && (ex is IOException or System.Text.Json.JsonException
            or OperationCanceledException or HttpRequestException { StatusCode: null } ||
            ex is HttpRequestException http && (int?)http.StatusCode >= 500))
        {
            // A lost response can only trigger reads. Never reissue the signed change.
        }
        if (!IsConnected || !HasReadPermission || SelectedServer?.Id != instance) return null;
        try
        {
            var receipt = await _client.GetPublicationReceiptAsync(instance, id, ct);
            if (receipt is not { Outcome: "committed" } || receipt.OperationId != id || receipt.Withdrawn != review.Withdraw) return null;
            var facts = await _client.ListPublicationsAsync(instance, ct);
            if (facts?.Revision == null || facts.PendingOperationId != null) return null;
            var current = facts.Records.SingleOrDefault(r => r.Id == review.SiteId);
            if (review.Withdraw) return current == null && receipt.UpdatedAt == null ? new(id, review.SiteId, null, true) : null;
            return current != null && current.ServerId == instance && current.UpdatedAt == receipt.UpdatedAt
                ? new(id, review.SiteId, current, false) : null;
        }
        catch (HttpRequestException)
        {
            // A failed receipt lookup cannot establish that the original command was refused.
            return null;
        }
    }

    private async Task ReviewPendingPublicationAsync(string instance, Guid id, string revision)
    {
        var version = _siteReadVersion;
        bool Current() => IsConnected && HasManagePermission && SelectedServer?.Id == instance
            && _siteReadVersion == version && _publicationRevision == revision && _pendingPublication == id;
        try
        {
            var proof = await _client.GetPublicationReceiptAsync(instance, id);
            if (!Current() || proof is not { Outcome: "unconfirmed" } || proof.OperationId != id) return;
            var message = Status("webservers.site.accept_facts_prompt", id).Resolve();
            var accepted = _siteEditorOpen
                ? ConfirmPublicationAsync != null && await ConfirmPublicationAsync(message)
                : ConfirmServiceActionAsync != null && await ConfirmServiceActionAsync(Text("webservers.site.accept_facts"), message);
            if (!accepted || !Current()) return;
            var result = await _authorization.ExecuteAsync(HostElevationCapability.NginxConfigurationWrite, instance,
                async () => Current() ? await _client.AcknowledgePublicationAsync(instance, id, new(revision, true)) : null);
            if (Current() && result is { Outcome: "acknowledged" } && result.OperationId == id) await LoadSitesAsync();
        }
        catch (Exception)
        {
            if (Current()) SiteStatusText = Status("webservers.site.publication_pending", id);
        }
    }

    private bool ValidReview(NginxPublicationReview? review, NginxPublicationIntent intent) =>
        SiteFactsAvailable && review is { ReviewId.Length: 64 } && review.OperationId != Guid.Empty && review.ReviewId.All(char.IsAsciiHexDigitLower)
        && review.ExpectedRevision == _publicationRevision && review.ExpectedRevision == intent.ExpectedRevision
        && !string.IsNullOrWhiteSpace(review.SiteId) && review.ExpiresAtUnixSeconds > DateTimeOffset.UtcNow.ToUnixTimeSeconds()
        && review.ExpiresAtUnixSeconds <= DateTimeOffset.UtcNow.AddMinutes(6).ToUnixTimeSeconds();

    private async Task<bool> LoadSitesAsync()
    {
        var server = SelectedServer;
        var version = ++_siteReadVersion;
        _pendingPublication = null;
        SiteFactsAvailable = false;
        if (server is null || !HasReadPermission) return false;
        try
        {
            var publications = await _client.ListPublicationsAsync(server.Id);
            var sites = publications?.Records;
            if (!HasReadPermission || version != _siteReadVersion || SelectedServer?.Id != server.Id) return false;
            if (sites is null || sites.Any(site => site.ServerId != server.Id))
            {
                SiteStatusText = Status("webservers.site.list_failed");
                return false;
            }
            var selectedId = SelectedSite?.Id;
            Sites.Clear();
            foreach (var site in sites) Sites.Add(site);
            if (selectedId is not null) SelectedSite = Sites.FirstOrDefault(site => site.Id == selectedId);
            _publicationRevision = publications?.Revision;
            _pendingPublication = publications?.PendingOperationId;
            if (_pendingPublication is { } pending)
            {
                SiteStatusText = Status("webservers.site.publication_pending", pending);
                return false;
            }
            SiteFactsAvailable = _publicationRevision is { Length: 64 } revision && revision.All(char.IsAsciiHexDigitLower);
            if (!SiteFactsAvailable)
            {
                SiteStatusText = Status("webservers.site.publication_drift");
                return false;
            }
            SiteStatusText = Sites.Count == 0
                ? Status("webservers.site.list_empty")
                : Status("webservers.site.list_ready", Sites.Count);
            return true;
        }
        catch (Exception)
        {
            if (HasReadPermission && version == _siteReadVersion && SelectedServer?.Id == server.Id)
                SiteStatusText = Status("webservers.site.list_failed");
            return false;
        }
    }

    private async Task ReportSiteSaveErrorAsync(WebServerStatusText message)
    {
        SiteStatusText = message;
        if (ShowSiteSaveErrorAsync is not null) await ShowSiteSaveErrorAsync(message.Resolve());
    }

    [RelayCommand]
    private void AddSiteBinding() => SiteBindings.Add(new WebServerSiteBindingEditor());

    [RelayCommand]
    private void RemoveSiteBinding(WebServerSiteBindingEditor? binding)
    {
        if (binding is not null) SiteBindings.Remove(binding);
    }

    [RelayCommand]
    private void AddSiteRoute() => SiteRoutes.Add(new WebServerProxyRouteEditor());

    [RelayCommand]
    private void RemoveSiteRoute(WebServerProxyRouteEditor? route)
    {
        if (route is not null) SiteRoutes.Remove(route);
    }

    /// <summary>Converts pasted <c>domain:port</c> rows into independently editable binding pairs.</summary>
    [RelayCommand]
    private void GenerateSiteBindings()
    {
        var generated = SiteBindingsBatch
            .Split(['\r', '\n', ',', ';', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(ParseSiteBinding)
            .ToArray();
        if (generated.Length == 0) return;
        if (SiteBindings.Count == 1 && string.IsNullOrWhiteSpace(SiteBindings[0].Domain)) SiteBindings.Clear();
        foreach (var binding in generated)
            if (!SiteBindings.Any(item => item.PortText == binding.PortText &&
                string.Equals(item.Domain, binding.Domain, StringComparison.OrdinalIgnoreCase))) SiteBindings.Add(binding);
        SiteBindingsBatch = string.Empty;
    }

    private bool CanOpenSiteDirectory(WebServerSiteDto? site) =>
        HasReadPermission && SiteFactsAvailable && TryOpenFileBrowser is not null &&
        site is { HasRootPath: true } && site.ServerId == SelectedServer?.Id &&
        Sites.Any(current => ReferenceEquals(current, site));

    [RelayCommand(CanExecute = nameof(CanOpenSiteDirectory))]
    private void OpenSiteDirectory(WebServerSiteDto? site)
    {
        if (!CanOpenSiteDirectory(site)) return;
        var opened = TryOpenFileBrowser!(site!.RootPath!);
        FailedDirectorySite = !opened && CanOpenSiteDirectory(site) ? site : null;
    }

    private static WebServerSiteBindingEditor ParseSiteBinding(string value)
    {
        var separator = value.LastIndexOf(':');
        if (separator > 0 && (value.IndexOf(':') == separator || value.StartsWith('[') && value[separator - 1] == ']'))
            return new WebServerSiteBindingEditor(value[..separator].Trim('[', ']')) { PortText = value[(separator + 1)..] };
        return new WebServerSiteBindingEditor(value.Trim('[', ']'));
    }

    private async Task RunOperationAsync(string kindKey, Func<CancellationToken, Task<WebServerOperationDto?>> start)
    {
        if (!HasManagePermission)
        {
            StatusText = Status("webservers.permission.manage_required");
            return;
        }

        _operationCts?.Dispose();
        _operationCts = new CancellationTokenSource();
        var token = _operationCts.Token;
        var target = _siteTargetVersion;
        OperationLog = string.Empty;
        _lastOperationLogText = string.Empty;
        IsOperationRunning = true;
        OperationText = Status("webservers.operation.starting", OperationName(kindKey));
        try
        {
            var operation = await start(token);
            if (!HasReadPermission || target != _siteTargetVersion) return;
            if (operation is null)
            {
                OperationText = Status("webservers.operation.not_found");
                return;
            }
            if (operation.OperationId == Guid.Empty)
            {
                OperationText = Status("webservers.operation.rejected", ProblemText(operation.ProblemCode));
                await ShowPrivilegedHelperUnavailableAsyncIfNeeded(operation.ProblemCode);
                return;
            }
            _currentOperationId = operation.OperationId;
            CancelOperationCommand.NotifyCanExecuteChanged();
            operation = await PollOperationAsync(operation, token);
            if (!HasReadPermission || target != _siteTargetVersion) return;
            switch (operation.State)
            {
                case WebServerOperationState.Succeeded:
                {
                    OperationText = Status("webservers.operation.succeeded", OperationName(kindKey));
                    break;
                }
                case WebServerOperationState.Cancelled:
                    OperationText = Status("webservers.operation.cancelled");
                    break;
                default:
                    OperationText = Status("webservers.operation.failed", OperationName(kindKey), ProblemText(operation.ProblemCode));
                    await ShowPrivilegedHelperUnavailableAsyncIfNeeded(operation.ProblemCode);
                    break;
            }
        }
        catch (ServiceStateChangedException)
        {
            if (HasReadPermission && target == _siteTargetVersion)
                OperationText = Status("webservers.operation.state_changed");
        }
        catch (OperationCanceledException)
        {
            if (IsConnected) OperationText = Status(_currentOperationId.HasValue
                ? "webservers.operation.unverified" : "webservers.operation.cancelled");
        }
        catch (WebServerApiException exception)
        {
            if (!IsConnected) return;
            OperationText = Status("webservers.operation.failed", OperationName(kindKey), ProblemText(exception.ProblemCode));
            await ShowPrivilegedHelperUnavailableAsyncIfNeeded(exception.ProblemCode);
        }
        catch (Exception)
        {
            if (IsConnected) OperationText = _currentOperationId.HasValue
                ? Status("webservers.operation.unverified")
                : Status("webservers.operation.exception", OperationName(kindKey), Text("webservers.error.request_failed"));
        }
        finally
        {
            _currentOperationId = null;
            _cancelRequested = _cancelFailed = false;
            IsOperationRunning = false;
            _operationCts?.Dispose();
            _operationCts = null;
            if (target == _siteTargetVersion && HasReadPermission) await RefreshStatusAsync();
        }
    }

    private async Task<WebServerOperationDto> PollOperationAsync(WebServerOperationDto operation, CancellationToken cancellationToken)
    {
        while (operation.State is WebServerOperationState.Queued or WebServerOperationState.Running)
        {
            if (!_cancelRequested && !_cancelFailed)
                OperationText = Status("webservers.operation.progress", OperationName(operation.Kind), OperationStage(operation.Kind, operation.Stage));
            await Task.Delay(PollInterval, cancellationToken);
            var updated = await _client.GetOperationAsync(operation.OperationId, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (updated is null || updated.OperationId != operation.OperationId || updated.InstanceId != operation.InstanceId)
                throw new InvalidOperationException("Cannot verify the web server operation.");
            operation = updated;
        }
        return operation;
    }

    private bool HasReadPermission => !_disposed && _windowConnection.IsCurrent && _permissions.IsGranted(AppPermissions.ServerWebServersRead);
    private bool HasManagePermission => HasReadPermission && _permissions.IsGranted(AppPermissions.ServerWebServersManage);
    private bool CanRefresh => HasReadPermission && !IsSavingSite && !IsLoading && !IsOperationRunning;
    private bool CanRefreshSites => HasReadPermission && !IsSavingSite && !IsLoading && !IsOperationRunning && SelectedServer is not null;
    // A server from an older deployment can omit the capabilities object. Treat that response as
    // read-only instead of letting command re-evaluation crash while the DataGrid selects it.
    private bool CanRefreshStatus => HasReadPermission && !IsLoading && !IsOperationRunning && SelectedServer?.Capabilities?.CanRead == true;
    private bool CanTestConfiguration => HasReadPermission && !IsLoading && !IsOperationRunning && SelectedServer?.Capabilities?.CanTestConfiguration == true;
    private bool CanEnableAcmeHttp01 => CanManageSites;
    private bool CanStart => IsManagedServer && SelectedRuntimeState == WebServerRuntimeState.Stopped && HasManagePermission && !IsLoading && !IsOperationRunning && SelectedServer?.Capabilities?.CanStart == true;
    private bool CanStop => IsManagedServerRunning && HasManagePermission && !IsLoading && !IsOperationRunning && SelectedServer?.Capabilities?.CanStop == true;
    private bool CanToggleManaged => IsManagedServerRunning ? CanStop : CanStart;
    private bool CanRestart => IsManagedServerRunning && HasManagePermission && !IsLoading && !IsOperationRunning && SelectedServer?.Capabilities?.CanRestart == true;
    private bool CanReload => SelectedRuntimeState == WebServerRuntimeState.Running && HasManagePermission && !IsLoading && !IsOperationRunning && SelectedServer?.Capabilities?.CanReload == true;
    private bool CanManageSites => HasManagePermission && SiteFactsAvailable && !IsSavingSite && !IsLoading && !IsOperationRunning && SelectedServer?.ManagementMode is WebServerManagementMode.Integrated or WebServerManagementMode.Managed;
    private bool CanSaveSite => UnverifiedSiteName is null && CanManageSites && _siteEditorOpen && _siteEditorTargetVersion == _siteTargetVersion && SelectedSite?.Id == _siteEditorSiteId;
    private bool CanOpenSiteEditor => CanManageSites;
    private bool CanEditSite => CanManageSites && HasCurrentSite;
    private bool CanDeleteSite => CanEditSite && !_siteEditorOpen && ConfirmSiteDeletionAsync is not null;
    private bool CanCancelOperation => HasManagePermission && IsOperationRunning && _currentOperationId.HasValue && !_cancelRequested;

    private string OperationName(string kind) => kind switch
    {
        "install" => Text("webservers.operation.kind.install"),
        "integrate" => Text("webservers.operation.kind.integrate"),
        "uninstall" => Text("webservers.operation.kind.uninstall"),
        "start" => Text("webservers.operation.kind.start"),
        "stop" => Text("webservers.operation.kind.stop"),
        "restart" => Text("webservers.operation.kind.restart"),
        "reload" => Text("webservers.operation.kind.reload"),
        "enable-acme-http01" => Text("webservers.operation.kind.enable_acme_http01"),
        _ => Text("webservers.operation.kind.unknown"),
    };

    private string RuntimeStateText(WebServerRuntimeState state) => state switch
    {
        WebServerRuntimeState.Running => Text("webservers.enum.runtime.running"),
        WebServerRuntimeState.Stopped => Text("webservers.enum.runtime.stopped"),
        _ => Text("webservers.enum.runtime.unknown"),
    };

    private string OperationStage(string kind, string stage) => (kind, stage) switch
    {
        (_, "queued") => Text("webservers.operation.stage.queued"),
        (_, "running" or "native-reload-dispatch") => Text("webservers.operation.stage.running"),
        (_, "native-recovery-required") => ProblemText("webserver.native_recovery_required"),
        ("install", "installer_running") => Text("webservers.operation.stage.installer_running"),
        ("install", "installing_package") => Text("webservers.operation.stage.installing_package"),
        ("install", "downloading") => Text("webservers.operation.stage.downloading"),
        ("install", "extracting") => Text("webservers.operation.stage.extracting"),
        ("install", "removing_existing_installation") => Text("webservers.operation.stage.removing_existing_installation"),
        ("install", "verifying_layout") => Text("webservers.operation.stage.verifying_layout"),
        ("install", "validating_configuration") => Text("webservers.operation.stage.validating_configuration"),
        ("install", "finalizing") => Text("webservers.operation.stage.finalizing"),
        _ => Text("webservers.operation.stage.unknown"),
    };

    private string ProblemText(string? problemCode)
    {
        if (FormatHostProblem?.Invoke(problemCode) is { } helperMessage) return helperMessage;
        if (string.IsNullOrWhiteSpace(problemCode) || !problemCode.StartsWith("webserver.", StringComparison.Ordinal))
            return Text("webservers.problem.unknown");
        return Text($"webservers.problem.{problemCode["webserver.".Length..]}", Text("webservers.problem.unknown"));
    }

    private string SiteSaveProblemText(string problemCode) => ProblemText(problemCode);

    private Task ShowPrivilegedHelperUnavailableAsyncIfNeeded(string? problemCode) =>
        FormatHostProblem?.Invoke(problemCode) is not null
            ? ShowPrivilegedHelperUnavailableAsync?.Invoke(problemCode) ?? Task.CompletedTask
            : Task.CompletedTask;

    private string Text(string key, string? fallback = null) => WebServerLocalization.Resolve(_language, key, fallback);

    private WebServerStatusText Status(string key, params object?[] arguments) =>
        new(() => arguments.Length == 0 ? Text(key) : string.Format(CultureInfo.CurrentCulture, Text(key), arguments));

    private void OnLanguageChanged(object? sender, SystemLanguageChangedEventArgs args) => OnPropertyChanged(string.Empty);

    public void Dispose()
    {
        _disposed = true;
        _connectionObservation.Dispose();
        _siteSaveCancellation?.Cancel();
        _operationCts?.Cancel();
    }

    // nginx -t + reload is fast; a tighter poll keeps the UI responsive without spamming the host.
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(750);

    private void OnConnectionInvalidated()
    {
        void Invalidate()
        {
            if (_windowConnection.IsCurrent) return;
            OnPropertyChanged(nameof(IsConnected));
            OperationText = string.Empty;
            OperationLog = string.Empty;
            IsOperationLogExpanded = false;
            CancelOperationCommand.NotifyCanExecuteChanged();
            _siteSaveCancellation?.Cancel();
            _siteReadVersion++;
            SiteFactsAvailable = false;
            SelectedServer = null;
            Servers.Clear();
            Sites.Clear();
            Certificates.Clear();
            ResetSiteEditor();
            UnverifiedSiteName = null;
            SaveNotice = string.Empty;
            SiteStatusText = string.Empty;
            OnPropertyChanged(nameof(SiteEditorTargetChanged));
            OnPropertyChanged(nameof(SiteEditorTargetChangeText));
            try { _operationCts?.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        if (Dispatcher.UIThread.CheckAccess()) Invalidate();
        else Dispatcher.UIThread.Post(Invalidate);
    }
}
