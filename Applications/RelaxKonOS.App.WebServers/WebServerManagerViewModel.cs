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
        OnPropertyChanged(nameof(ShowRetention));
        RetainedTree = null;
        RetainedTrees = [];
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
            if (!HasManagePermission || target != _siteTargetVersion) return;
            TestResultText = result is null
                ? Status("webservers.test.unavailable")
                : result.Valid
                    ? Status("webservers.test.valid")
                    : Status("webservers.test.invalid", ProblemText(result.ProblemCode));
            if (result is not null && !result.Valid) await ShowPrivilegedHelperUnavailableAsyncIfNeeded(result.ProblemCode);
        }
        catch (Exception)
        {
            if (!HasManagePermission || target != _siteTargetVersion) return;
            TestResultText = Status("webservers.test.failed", Text("webservers.error.request_failed"));
        }
        finally
        {
            if (!HasManagePermission && target == _siteTargetVersion) TestResultText = string.Empty;
            IsLoading = false;
        }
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
            OnPropertyChanged(nameof(ShowRetention));
            RetainedTree = null;
            RetainedTrees = [];
            RetentionPlan = "";
            RetentionNotice = "";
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
