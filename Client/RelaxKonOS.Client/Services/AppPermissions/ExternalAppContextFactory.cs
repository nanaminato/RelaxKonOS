using RelaxKonOS.Client.Services.Developer;
using RelaxKonOS.Client.Apps.ProcessGuardian;
using RelaxKonOS.Protocol.ProcessGuardian;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Platform.Storage;
using RelaxKonOS.Client.Services.WorkspaceSettings;
using RelaxKonOS.Client.Apps.Settings;
using RelaxKonOS.Client.Apps.ComponentCenter;
using RelaxKonOS.Client.Apps.Docker;
using RelaxKonOS.Client.Apps.Registry;
using RelaxKonOS.Client.Services.AppSettings;
using RelaxKonOS.Client.Apps.TaskManager;
using RelaxKonOS.Client.Apps.Explorer;
using RelaxKonOS.Client.Apps.Explorer.Dialogs;
using RelaxKonOS.Client.Apps.Explorer.ViewModels;
using RelaxKonOS.Client.Apps.Explorer.Views;
using RelaxKonOS.Client.Apps.TextEditor;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Protocol.Capabilities;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Core.Primitives;
using RelaxKonOS.WindowManager;
using RelaxKonOS.Runtime;
using RelaxKonOS.Settings.Contracts;
using CoreAppPermissions = RelaxKonOS.Core.Applications.AppPermissions;

namespace RelaxKonOS.Client.Services.AppPermissions;

/// <summary>Creates the capability-only context used by the future package loader.</summary>
public sealed class ExternalAppContextFactory
{
    private readonly IAppPermissionManager _permissions;
    private readonly IAppPermissionRequestService _permissionRequests;
    private readonly ISystemLanguage _systemLanguage;
    private readonly ShellSettings _settings;
    private readonly IWorkspaceSettingsService _settingsClient;
    private readonly IAuthSession _session;
    private readonly DefaultAppRegistry _defaultApps;
    private readonly IWindowManager _windowManager;
    private readonly ITaskManagerClient _systemMonitor;
    private readonly IRemoteEventAlertClient _alerts;
    private readonly IRemoteDockerClient _docker;
    private readonly DockerImageMirrorClient _dockerMirrors;
    private readonly IExplorerClient _files;
    private readonly SshDesktopSession _sshSession;
    private readonly object _sshFilesGate = new();
    private (SshFileSource Source, CancellationToken Lifetime, ExternalSshFileSession Session)? _sshFileCapability;
    private readonly SshExplorerClient _sshFiles;
    private readonly ISettingsNavigation _settingsNavigation;
    private readonly IAppCapabilityClient _capabilities;
    private readonly IAppSettingsClient _appSettings;
    private readonly IAppActivationService _activations;
    private readonly UsageMemoryStore _usageMemory;
    private readonly TextEditorEncodingSettings _textEncoding;
    private readonly IComponentLifecycleClient? _componentLifecycle;
    private readonly IHostElevationBroker? _elevationBroker;
    private readonly IServerRegistry? _registry;
    private readonly IServerCertificates? _certificates;
    private readonly IServerWebServers? _webServers;
    private readonly IServerGit? _git;
    private readonly IServerFileServices? _fileServices;
    private readonly IServerGuardian? _guardian;
    private readonly IServerTunnels? _tunnels;
    private readonly Func<IServerSquid>? _createSquidClient;
    private readonly Func<IServerProxyServer>? _createProxyServerClient;
    private readonly Func<IServerProxy>? _createProxyClient;
    private readonly IServerTailscale? _tailscale;
    private readonly Func<IServerPostgreSql>? _createPostgreSqlClient;
    private readonly Func<IServerMySql>? _createMySqlClient;
    private readonly Func<IInstallationOperations>? _createInstallationClient;
    private readonly ITailscaleOperationReferences? _tailscaleReferences;
    private readonly ITailscaleOperationReferences? _tailscaleLoginReferences;
    private readonly IServerApplicationDeployments? _applicationDeployments;
    private readonly Func<IPortForwardingService>? _portForwarding;
    private readonly ClientPresentationPreferences? _presentationPreferences;
    private readonly IBrowserData? _browserData;
    private readonly ISettingsWindow? _settingsWindow;
    private readonly IComponentCenterWorkspace? _componentCenterWorkspace;
    private readonly IExplorerPackageWorkspace? _explorerWorkspace;
    private readonly IServerCenterPackageWorkspace? _serverCenterWorkspace;
    private readonly DesktopDevicePreferences? _devicePreferences;
    private readonly RelaxKonOS.Client.Apps.Terminal.ITerminalSettingsClient? _terminalSettings;
    private readonly RelaxKonOS.Client.Services.Diagnostics.NetworkDiagnosticsService? _diagnostics;
    private readonly HttpClient _observationHttp = new(new SocketsHttpHandler { AllowAutoRedirect = false });

    public ExternalAppContextFactory(
        IAppPermissionManager permissions,
        IAppPermissionRequestService permissionRequests,
        ISystemLanguage systemLanguage,
        ShellSettings settings,
        IWorkspaceSettingsService settingsClient,
        IAuthSession session,
        DefaultAppRegistry defaultApps,
        IWindowManager windowManager,
        ITaskManagerClient systemMonitor,
        IExplorerClient files,
        SshDesktopSession sshSession,
        SshExplorerClient sshFiles,
        ISettingsNavigation settingsNavigation,
        IAppCapabilityClient capabilities,
        IAppSettingsClient appSettings,
        IAppActivationService activations,
        UsageMemoryStore usageMemory,
        TextEditorEncodingSettings textEncoding,
        IRemoteEventAlertClient alerts,
        IRemoteDockerClient docker,
        DockerImageMirrorClient dockerMirrors,
        IComponentLifecycleClient? componentLifecycle = null,
        IHostElevationBroker? elevationBroker = null,
        IServerRegistry? registry = null,
        ClientPresentationPreferences? presentationPreferences = null,
        IBrowserData? browserData = null,
        RelaxKonOS.Client.Services.Diagnostics.NetworkDiagnosticsService? diagnostics = null,
        DesktopDevicePreferences? devicePreferences = null,
        RelaxKonOS.Client.Apps.Terminal.ITerminalSettingsClient? terminalSettings = null,
        IServerCertificates? certificates = null,
        IServerWebServers? webServers = null,
        IServerGit? git = null,
        IServerFileServices? fileServices = null,
        IServerGuardian? guardian = null,
        Func<IPortForwardingService>? portForwarding = null,
        IServerApplicationDeployments? applicationDeployments = null,
        IServerTunnels? tunnels = null,
        Func<IServerSquid>? createSquidClient = null,
        Func<IServerProxyServer>? createProxyServerClient = null,
        Func<IServerProxy>? createProxyClient = null,
        IServerTailscale? tailscale = null,
        ITailscaleOperationReferences? tailscaleReferences = null, Func<IServerPostgreSql>? createPostgreSqlClient = null,
        Func<IServerMySql>? createMySqlClient = null, Func<IInstallationOperations>? createInstallationClient = null,
        ISettingsWindow? settingsWindow = null, IComponentCenterWorkspace? componentCenterWorkspace = null,
        IExplorerPackageWorkspace? explorerWorkspace = null,
        IServerCenterPackageWorkspace? serverCenterWorkspace = null)
    {
        _permissions = permissions;
        _permissionRequests = permissionRequests;
        _systemLanguage = systemLanguage;
        _settings = settings;
        _settingsClient = settingsClient;
        _session = session;
        _defaultApps = defaultApps;
        _windowManager = windowManager;
        _systemMonitor = systemMonitor;
        _alerts = alerts;
        _docker = docker;
        _dockerMirrors = dockerMirrors;
        _files = files;
        _sshSession = sshSession;
        _sshFiles = sshFiles;
        _settingsNavigation = settingsNavigation;
        _capabilities = capabilities;
        _appSettings = appSettings;
        _activations = activations;
        _usageMemory = usageMemory;
        _textEncoding = textEncoding;
        _componentLifecycle = componentLifecycle;
        _elevationBroker = elevationBroker;
        _registry = registry;
        _certificates = certificates;
        _webServers = webServers;
        _git = git;
        _fileServices = fileServices;
        _guardian = guardian;
        _tunnels = tunnels;
        _createSquidClient = createSquidClient;
        _createProxyServerClient = createProxyServerClient;
        _createProxyClient = createProxyClient;
        _tailscale = tailscale;
        _createPostgreSqlClient = createPostgreSqlClient;
        _createMySqlClient = createMySqlClient;
        _createInstallationClient = createInstallationClient;
        _tailscaleReferences = tailscaleReferences;
        _tailscaleLoginReferences = RelaxKonOS.Client.Apps.Tailscale.TailscaleOperationReferences.CreateLoginStore();
        _applicationDeployments = applicationDeployments;
        _portForwarding = portForwarding;
        _presentationPreferences = presentationPreferences;
        _browserData = browserData;
        _settingsWindow = settingsWindow;
        _componentCenterWorkspace = componentCenterWorkspace;
        _explorerWorkspace = explorerWorkspace;
        _serverCenterWorkspace = serverCenterWorkspace;
        _diagnostics = diagnostics;
        _devicePreferences = devicePreferences;
        _terminalSettings = terminalSettings;
    }

    public IExternalAppContext Create(ApplicationManifest manifest, CancellationToken lifetime = default,
        Action<ManagedWindow>? onWindowCreated = null, string? openedFile = null) =>
        CreateCore(manifest, lifetime, onWindowCreated, openedFile, null, null, null, null);

    internal IExternalAppContext CreateForInstalledPackage(ApplicationManifest manifest, PackageOrigin origin,
        CancellationToken lifetime, Action<ManagedWindow>? onWindowCreated, string? openedFile) =>
        CreateCore(manifest, lifetime, onWindowCreated, openedFile,
            OfficialDesktopPackages.OwnsSettingsWorkspace(manifest.Id.Value, origin) && _settingsWindow is { } workspace
                ? new SettingsPackageWindow(workspace, lifetime)
                : null,
            OfficialDesktopPackages.OwnsComponentCenterWorkspace(manifest.Id.Value, origin) && _componentCenterWorkspace is { } center
                ? new ComponentCenterPackageWorkspace(center, lifetime)
                : null,
            OfficialDesktopPackages.OwnsExplorerWorkspace(manifest.Id.Value, origin) && _explorerWorkspace is { } explorer
                ? new ExplorerPackageWorkspace(explorer, lifetime)
                : null,
            OfficialDesktopPackages.OwnsServerCenterWorkspace(manifest.Id.Value, origin) && _serverCenterWorkspace is { } serverCenter
                ? new ServerCenterPackageWorkspace(serverCenter, lifetime)
                : null);

    private IExternalAppContext CreateCore(ApplicationManifest manifest, CancellationToken lifetime,
        Action<ManagedWindow>? onWindowCreated, string? openedFile, ISettingsWindow? settingsWindow,
        IComponentCenterWorkspace? componentCenterWorkspace, IExplorerPackageWorkspace? explorerWorkspace,
        IServerCenterPackageWorkspace? serverCenterWorkspace)
    {
        var appId = manifest.Id;
        var fileSource = _sshSession.CaptureFileSource();
        var sshEndpoint = fileSource.Endpoint;
        var sshFiles = sshEndpoint is null ? null : _sshFiles.Bind(fileSource, lifetime);
        var sshEditor = sshFiles is not null && appId.Value == "relaxkonos.codeeditor";
        var fileSession = _usageMemory.Capture(_session);
        var connection = new ExternalServerConnection(fileSession);
        var permissions = new ContextPermissions(_permissions, lifetime);
        var docker = new ServerDockerResourcesCapability(appId, permissions, fileSession, _docker, _dockerMirrors, _elevationBroker);
        var tailscale = new ServerTailscaleCapability(appId, permissions, connection, _tailscale, _elevationBroker, lifetime,
            _tailscaleReferences, _tailscaleLoginReferences);
        var databases = new ServerDatabaseCapability(appId, permissions, connection, _createPostgreSqlClient, lifetime, _createMySqlClient, _createInstallationClient, _elevationBroker);
        var serverFiles = new ServerFilesCapability(appId, permissions,
            (path, ct) => (sshFiles as IExplorerClient ?? _files).DownloadAsync(path, ct),
            sshEndpoint is not null, sshEndpoint is not null || _session.CurrentServer?.Platform != RelaxKonOS.Protocol.Common.HostPlatformKind.Windows,
            openedFile, sshEditor ? sshFiles! : _files, fileSession, _windowManager,
            sshEditor, () => !lifetime.IsCancellationRequested && _sshSession.IsFileSourceCurrent(fileSource));
        return new ExternalAppContext(
        appId,
        new AppPermissionScope(appId, _permissionRequests, lifetime),
        new DesktopAppearanceCapability(appId, permissions, _settings, _settingsClient, _session, _defaultApps),
        new ServerMonitorCapability(appId, permissions, connection, _systemMonitor),
        new ServerProcessesCapability(appId, permissions, connection, _systemMonitor, _elevationBroker),
        new ServerRegistryCapability(appId, permissions, connection, _registry),
        new ServerCertificatesCapability(appId, permissions, connection, _certificates),
        new ServerWebServersCapability(appId, permissions, connection, _webServers, _elevationBroker),
        appId.Value == "relaxkonos.webservers"
            ? owner => new NativeWebSitesCapability(appId, permissions, connection, _observationHttp, _elevationBroker, serverFiles, owner) : null,
        new ServerGitCapability(appId, permissions, connection, _git, lifetime),
        new ServerFileServicesCapability(appId, permissions, connection, _fileServices, lifetime),
        appId.Value == "relaxkonos.firewall"
            ? new ServerFirewallObservationCapability(appId, permissions, connection, _observationHttp, _elevationBroker, lifetime) : null,
        new ServerGuardianCapability(appId, permissions, connection, _guardian, lifetime),
        new ServerTunnelsCapability(appId, permissions, connection, _tunnels, lifetime),
        appId.Value == "relaxkonos.tunnels"
            ? new ServerFrpcObservationCapability(appId, permissions, connection, _observationHttp, lifetime) : null,
        new ServerSquidCapability(appId, permissions, connection, _createSquidClient, lifetime),
        appId.Value == "relaxkonos.squid"
            ? new ServerSquidObservationCapability(appId, permissions, connection, _observationHttp, lifetime) : null,
        new ServerProxyServerCapability(appId, permissions, connection, _createProxyServerClient, lifetime),
        new ServerProxyCapability(appId, permissions, connection, _createProxyClient, lifetime),
        tailscale,
        appId.Value == "relaxkonos.tailscale" && _elevationBroker is { } tsElevation
            ? new ServerTailscaleObservationCapability(appId, permissions, connection, _observationHttp, tsElevation, lifetime) : null,
        new ServerApplicationDeploymentsCapability(appId, permissions, connection, _applicationDeployments, lifetime),
        databases,
        databases,
        appId.Value == "relaxkonos.database"
            ? new ServerDatabaseObservationCapability(appId, permissions, connection, _observationHttp, lifetime) : null,
        databases,
        appId.Value == "relaxkonos.processguardian" ? new GuardianHostInteraction(appId, permissions, connection, fileSession, _windowManager, lifetime, _guardian as ProcessGuardianClient) : null,
        appId.Value == "relaxkonos.port-forwarding" && _portForwarding is { } forwarding
            && manifest.Permissions.Contains(CoreAppPermissions.DesktopPortForwardingManage)
            ? new PortForwardingCapability(appId, permissions, forwarding(), lifetime) : null,
        appId.Value == "relaxkonos.file-services" ? new FileServicesAdministratorPrompt(appId, permissions, connection, fileSession, _windowManager) : null,
        appId.Value == "relaxkonos.registry" && _presentationPreferences is not null
            ? new ExternalRegistryAppearance(_presentationPreferences, connection) : null,
        appId.Value == "relaxkonos.browser" && _browserData is not null ? new ExternalBrowserData(_browserData, connection) : null,
        appId.Value == "relaxkonos.browser" ? new BrowserLocalPaths(
            Path.Combine(ClientDataPaths.Root, "browser"),
            Path.Combine(ClientDataPaths.Root, "logs", "browser-diagnostics.log")) : null,
        appId.Value == "relaxkonos.terminal" && sshEndpoint is null && connection.IsCurrent
            ? new ExternalTerminalSessionDiscovery(connection, _diagnostics) : null,
        appId.Value == "relaxkonos.terminal" && (sshEndpoint is null ? _devicePreferences : _sshSession.DevicePreferences) is { } terminalDevice
            ? new ExternalTerminalDevicePreferences(terminalDevice) : null,
        appId.Value == "relaxkonos.terminal" && sshEndpoint is null && connection.IsCurrent
            && _presentationPreferences is not null && _terminalSettings is not null
            ? new ExternalTerminalWorkspacePreferences(connection, _presentationPreferences, _terminalSettings) : null,
        appId.Value == "relaxkonos.terminal"
            ? new ExternalTerminal(connection.IsCurrent ? connection : null, _sshSession, _diagnostics) : null,
        appId.Value == "relaxkonos.ssh-files" && sshEndpoint is not null
            ? GetSshFileCapability(fileSource, lifetime) : null,
        appId.Value == "relaxkonos.ssh-files" && sshEndpoint is not null
            ? new SshTransferPicker(() => fileSession) : null,
        appId.Value == "relaxkonos.ssh-files" && sshEndpoint is not null && _activations is ApplicationManager applications
            ? new SshFileOpener(applications,
                () => !lifetime.IsCancellationRequested && _sshSession.IsFileSourceCurrent(fileSource)) : null,
        new ServerAlertsCapability(appId, permissions, _session, fileSession, _alerts),
        docker,
        docker,
        _session.State == AuthSessionState.Authenticated,
        connection,
        ComponentCatalog.LaunchGate(appId.Value) is null ? null
            : new ExternalComponentDependencies(appId, fileSession, _componentLifecycle, _permissionRequests, _permissions, _activations, _windowManager, lifetime),
        serverFiles,
        appId.Value is "relaxkonos.notepad" or "relaxkonos.codeeditor"
            ? new EditorEncodingPreferences(_textEncoding, fileSession, appId.Value == "relaxkonos.codeeditor") : null,
        new ExternalFileApiAccess(appId, permissions, _session, _capabilities),
        new ExternalMediaService(appId, permissions, connection, _capabilities),
        new ExternalAppSettings(appId, _appSettings),
        _systemLanguage,
        new ExternalAppActivation(appId, _activations),
        _settingsNavigation,
        new ExternalAppWindowService(manifest, _windowManager, lifetime, onWindowCreated), settingsWindow, componentCenterWorkspace, explorerWorkspace, serverCenterWorkspace);
    }

    private ISshFileSession GetSshFileCapability(SshFileSource source, CancellationToken lifetime)
    {
        lock (_sshFilesGate)
        {
            // Windows from the same installed package share clipboard and drag-and-drop state.
            if (_sshFileCapability is { } current && current.Source == source
                && ReferenceEquals(current.Source.Endpoint, source.Endpoint) && current.Lifetime == lifetime)
                return current.Session;
            var session = new ExternalSshFileSession(_sshSession, source.Endpoint!,
                () => _sshSession.IsFileSourceCurrent(source), lifetime);
            _sshFileCapability = (source, lifetime, session);
            return session;
        }
    }

    private sealed class SettingsPackageWindow(ISettingsWindow workspace, CancellationToken lifetime) : ISettingsWindow
    {
        public void Open(ISettingsPackagePresentation dialogs, ISettingsNavigationState navigation, Func<ISettingsWorkspace, ManagedWindow> showWorkspace)
        {
            lifetime.ThrowIfCancellationRequested();
            workspace.Open(dialogs, navigation, showWorkspace);
        }

        public void Navigate(string route)
        {
            lifetime.ThrowIfCancellationRequested();
            workspace.Navigate(route);
        }

        public void OpenEnvironment()
        {
            lifetime.ThrowIfCancellationRequested();
            workspace.OpenEnvironment();
        }

        public void OpenApplicationPermissions(string appId)
        {
            lifetime.ThrowIfCancellationRequested();
            workspace.OpenApplicationPermissions(appId);
        }
    }

    private sealed class ComponentCenterPackageWorkspace(IComponentCenterWorkspace workspace, CancellationToken lifetime)
        : IComponentCenterWorkspace
    {
        public void Open(ComponentCenterViewFactories views, Func<string, Control, ManagedWindow> showWorkspace)
        {
            lifetime.ThrowIfCancellationRequested();
            workspace.Open(views, showWorkspace);
        }

        public bool CanNavigate(Uri uri) => !lifetime.IsCancellationRequested && workspace.CanNavigate(uri);

        public void Navigate(Uri uri)
        {
            lifetime.ThrowIfCancellationRequested();
            workspace.Navigate(uri);
        }
    }

    private sealed class ExplorerPackageWorkspace(IExplorerPackageWorkspace workspace, CancellationToken lifetime)
        : IExplorerPackageWorkspace
    {
        public ManagedWindow? Open(string? initialPath, ExplorerPackageViews views,
            Func<string, IExplorerWindowPresentation, ManagedWindow> showWindow)
        {
            lifetime.ThrowIfCancellationRequested();
            return workspace.Open(initialPath, views, showWindow);
        }

        public bool TryNavigate(ManagedWindow window, string path) =>
            !lifetime.IsCancellationRequested && workspace.TryNavigate(window, path);

        public string Localize(string key)
        {
            lifetime.ThrowIfCancellationRequested();
            return workspace.Localize(key);
        }
    }

    private sealed class ServerCenterPackageWorkspace(IServerCenterPackageWorkspace workspace, CancellationToken lifetime)
        : IServerCenterPackageWorkspace
    {
        public void Open(Func<IServerCenterWorkspacePresentation, ManagedWindow> showWindow,
            Func<ServerRollbackReview, ModalDialog<bool>, Func<string, Binding>, Control> createRollbackConfirmation,
            ServerCenterManagementViewFactory createManagementView,
            Func<string, string, Action, Control> createHostAddressesView)
        {
            lifetime.ThrowIfCancellationRequested();
            workspace.Open(showWindow, createRollbackConfirmation, createManagementView, createHostAddressesView);
        }
    }

    private sealed record ExternalAppContext(
        AppId AppId,
        IAppPermissionScope Permissions,
        IDesktopAppearance DesktopAppearance,
        IServerMonitor ServerMonitor,
        IServerProcesses ServerProcesses,
        IServerRegistry Registry,
        IServerCertificates Certificates,
        IServerWebServers WebServers,
        Func<IExternalAppWindowHandle, INativeWebSites>? NativeWebSites,
        IServerGit Git,
        IServerFileServices FileServices,
        IServerFirewallObservation? FirewallObservation,
        IServerGuardian Guardian,
        IServerTunnels Tunnels,
        IServerFrpcObservation? FrpcObservation,
        IServerSquid Squid,
        IServerSquidObservation? SquidObservation,
        IServerProxyServer ProxyServer,
        IServerProxy Proxy,
        IExternalTailscale Tailscale,
        IServerTailscaleObservation? TailscaleObservation,
        IServerApplicationDeployments ApplicationDeployments,
        IServerPostgreSql PostgreSql,
        IServerMySql MySql,
        IServerDatabaseObservation? DatabaseObservation,
        IDatabaseInstallationOperations DatabaseInstallation,
        IGuardianHostInteraction? GuardianHost,
        IPortForwardingService? PortForwarding,
        IFileServicesAdministratorPrompt? FileServicesAdministratorPrompt,
        IRegistryAppearancePreferences? RegistryAppearance,
        IBrowserData? BrowserData,
        BrowserLocalPaths? BrowserLocalPaths,
        ITerminalSessionDiscovery? TerminalSessions,
        ITerminalDevicePreferences? TerminalDevicePreferences,
        ITerminalWorkspacePreferences? TerminalWorkspacePreferences,
        IExternalTerminal? Terminal,
        ISshFileSession? SshFiles,
        ISshTransferPicker? SshTransferPicker,
        ISshFileOpener? SshFileOpener,
        IServerAlerts ServerAlerts,
        IServerDockerResources DockerResources,
        IServerDockerImageMirrors DockerImageMirrors,
        bool HasAuthenticatedServer,
        IExternalServerConnection ServerConnection,
        IExternalAppComponentDependencies? ComponentDependencies,
        IServerFiles ServerFiles,
        IExternalTextEditorPreferences? TextEditorPreferences,
        IExternalFileApiAccess FileApi,
        IExternalMediaService Media,
        IExternalAppSettings SettingsStore,
        ISystemLanguage SystemLanguage,
        IAppActivation Activations,
        ISettingsNavigation Settings,
        IExternalAppWindowService Windows,
        ISettingsWindow? SettingsWindow,
        IComponentCenterWorkspace? ComponentCenterWorkspace,
        IExplorerPackageWorkspace? ExplorerWorkspace,
        IServerCenterPackageWorkspace? ServerCenterWorkspace)
        : IExternalAppContext, ISettingsPackageContext, IComponentCenterPackageContext, IExplorerPackageContext, IServerCenterPackageContext;

    private sealed class ExternalComponentDependencies(AppId appId, UsageMemoryScope connection,
        IComponentLifecycleClient? lifecycle, IAppPermissionRequestService permissions, IAppPermissionManager store,
        IAppActivationService activations, IWindowManager windows, CancellationToken lifetime) : IExternalAppComponentDependencies
    {
        public bool OpenManagement(string componentId)
        {
            if (!connection.IsCurrent || connection.Session.ServiceId is not { } host
                || ComponentCatalog.LaunchGate(appId.Value)?.ComponentIds.Contains(componentId) is not true)
                return false;
            return ComponentCenterEntry.OpenManagement(ComponentCenterNavigation.Component(host, appId.Value, componentId),
                uri => activations.Activate(new AppActivationRequest(uri, appId))).IsAccepted;
        }

        public Avalonia.Controls.Control? CreateSettingsView(IExternalAppWindowHandle owner)
        {
            if (!connection.IsCurrent || owner.Window.Info.OwnerAppId != appId || !windows.Windows.Contains(owner.Window))
                return null;

            var model = new ComponentDependencySettingsViewModel(appId.Value, connection.Session, lifecycle,
                new AppPermissionScope(appId, permissions, lifetime),
                () => store.GetRevision(appId, CoreAppPermissions.ServerComponentsRead), componentId => OpenManagement(componentId));
            var view = new ComponentDependencySettingsView { DataContext = model };
            view.AttachedToVisualTree += (_, _) => _ = model.RefreshAsync();
            owner.Closed.Register(model.Dispose);
            return view;
        }
    }

    private sealed class ServerAlertsCapability(AppId appId, IAppPermissionManager permissions,
        IAuthSession session, UsageMemoryScope connection, IRemoteEventAlertClient alerts) : IServerAlerts
    {
        private readonly WorkspaceRequest.Window _window = new(session);

        private bool Granted(string permission, long revision) =>
            permissions.IsGranted(appId, permission) && permissions.GetRevision(appId, permission) == revision;

        private Task<T> ReadBoundAsync<T>(string permission, Func<Task<T>> read)
        {
            var revision = permissions.GetRevision(appId, permission);
            return WorkspaceRequest.WithAccessCheckAsync(() =>
            {
                if (!Granted(permission, revision)) throw new UnauthorizedAccessException();
                if (!IsConnected()) throw new InvalidOperationException("The alert connection changed.");
            }, read);
        }

        public async Task WatchAsync(Action invalidate, CancellationToken cancellationToken)
        {
            const string permission = CoreAppPermissions.ServerEventAlertsRead;
            var revision = permissions.GetRevision(appId, permission);
            bool Current() => IsConnected() && Granted(permission, revision);
            if (!Current()) { invalidate(); return; }
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var watch = alerts.WatchAsync(Current, invalidate, lifetime.Token);
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            try
            {
                // Revocation must clear an idle window even while negotiation or reconnect is blocked.
                while (!watch.IsCompleted && Current())
                {
                    var tick = timer.WaitForNextTickAsync().AsTask();
                    if (await Task.WhenAny(watch, tick) == watch) break;
                }
                if (!cancellationToken.IsCancellationRequested && !Current()) invalidate();
            }
            finally
            {
                lifetime.Cancel();
                try { await watch; }
                catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
            }
        }

        public async Task<LogsTimelineResult> QueryTimelineAsync(RelaxKonOS.Protocol.Observability.LogsTimelineQuery query,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!permissions.IsGranted(appId, CoreAppPermissions.ServerLogsTimelineRead))
                return new LogsTimelineResult(AppCapabilityResult.PermissionDenied);
            if (!IsConnected()) return new LogsTimelineResult(AppCapabilityResult.Unavailable);
            try
            {
                var page = await ReadBoundAsync(CoreAppPermissions.ServerLogsTimelineRead, () => alerts.QueryTimelineAsync(connection, query, cancellationToken));
                if (!IsConnected()) return new LogsTimelineResult(AppCapabilityResult.Unavailable);
                return permissions.IsGranted(appId, CoreAppPermissions.ServerLogsTimelineRead)
                    ? new LogsTimelineResult(AppCapabilityResult.Succeeded, page) : new LogsTimelineResult(AppCapabilityResult.PermissionDenied);
            }
            catch (UnauthorizedAccessException) { return new LogsTimelineResult(AppCapabilityResult.PermissionDenied); }
            catch (HttpRequestException error) when (error.StatusCode == System.Net.HttpStatusCode.BadRequest)
            {
                return new LogsTimelineResult(AppCapabilityResult.Unavailable, InvalidQuery: true);
            }
            catch (HttpRequestException error) when (error.StatusCode == System.Net.HttpStatusCode.Forbidden)
            {
                return new LogsTimelineResult(AppCapabilityResult.PermissionDenied);
            }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested
                && error is HttpRequestException or InvalidOperationException or System.Text.Json.JsonException or OperationCanceledException)
            {
                return new LogsTimelineResult(AppCapabilityResult.Unavailable);
            }
        }

        public async Task<ServerAlertsResult> ReadAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!permissions.IsGranted(appId, CoreAppPermissions.ServerEventAlertsRead))
                return new ServerAlertsResult(AppCapabilityResult.PermissionDenied);
            if (!IsConnected())
                return new ServerAlertsResult(AppCapabilityResult.Unavailable);

            try
            {
                var page = await ReadBoundAsync(CoreAppPermissions.ServerEventAlertsRead, () => alerts.ListAlertsAsync(connection, cancellationToken));
                if (!IsConnected())
                    return new ServerAlertsResult(AppCapabilityResult.Unavailable);
                if (!permissions.IsGranted(appId, CoreAppPermissions.ServerEventAlertsRead))
                    return new ServerAlertsResult(AppCapabilityResult.PermissionDenied);
                if (page is not { Summary: { } summary, Items: not null })
                    return new ServerAlertsResult(AppCapabilityResult.Unavailable);
                return new ServerAlertsResult(AppCapabilityResult.Succeeded,
                    new ServerAlertsSnapshot(summary.OpenCount, summary.AcknowledgedCount, summary.UnacknowledgedCriticalCount,
                        page.Items.Select(alert => new ServerAlert(alert.AlertId, alert.Severity.ToString(), alert.Type, alert.ProblemCode,
                            alert.Status.ToString(), alert.OccurrenceCount, alert.LastOccurredAt)).ToArray()));
            }
            catch (UnauthorizedAccessException) { return new ServerAlertsResult(AppCapabilityResult.PermissionDenied); }
            catch (HttpRequestException error) when (error.StatusCode == System.Net.HttpStatusCode.Forbidden)
            { return new ServerAlertsResult(AppCapabilityResult.PermissionDenied); }
            catch (Exception error) when (!cancellationToken.IsCancellationRequested
                && error is HttpRequestException or InvalidOperationException or System.Text.Json.JsonException or OperationCanceledException)
            {
                return new ServerAlertsResult(AppCapabilityResult.Unavailable);
            }
        }

        private bool IsConnected() => connection.IsCurrent && _window.Current(false);
    }

    private sealed class EditorEncodingPreferences(TextEditorEncodingSettings settings, UsageMemoryScope session, bool codeEditor) : IExternalTextEditorPreferences
    {
        public string DefaultEncoding => session.IsCurrent
            ? (codeEditor ? settings.CodeEditorDefaultEncoding : settings.NotepadDefaultEncoding) : "UTF-8";
        public Task SetDefaultEncodingAsync(string encoding) => session.IsCurrent
            ? (codeEditor ? settings.SetCodeEditorDefaultEncodingAsync(encoding) : settings.SetNotepadDefaultEncodingAsync(encoding))
            : Task.CompletedTask;

        public Task<EncodingChoice?> PickEncodingAsync(IExternalAppWindowHandle owner, string currentEncoding) =>
            owner.ShowDialogAsync<EncodingChoice>(LocalizedText.Get("common.file_encoding"),
                dialog => new EncodingDialogView
                {
                    DataContext = new EncodingDialogViewModel(currentEncoding, choice =>
                    {
                        if (choice is not null && session.IsCurrent) dialog.Close(choice);
                        else dialog.Cancel();
                    }),
                }, new Size(440, 400));
    }

    private sealed class ExternalAppActivation(AppId appId, IAppActivationService activations) : IAppActivation
    {
        public AppActivationResult Activate(Uri uri, bool userInitiated = true, string? correlationId = null) =>
            activations.Activate(new AppActivationRequest(uri, appId, userInitiated, correlationId));
    }

    private sealed class ExternalAppWindowService(ApplicationManifest manifest, IWindowManager windowManager,
        CancellationToken lifetime, Action<ManagedWindow>? onWindowCreated) : IExternalAppWindowService
    {
        public IExternalAppWindowHandle ShowWindow(
            string title,
            Avalonia.Controls.Control content,
            Rect? bounds = null,
            string? iconGlyph = null,
            bool canResize = true,
            bool canMinimize = true,
            bool canMaximize = true)
        {
            lifetime.ThrowIfCancellationRequested();
            var window = windowManager.Create(new WindowCreateOptions(
                OwnerAppId: manifest.Id,
                Title: title,
                Content: content,
                Bounds: bounds,
                IconGlyph: iconGlyph ?? manifest.IconGlyph,
                CanResize: canResize,
                CanMinimize: canMinimize,
                CanMaximize: canMaximize,
                InitialPlacement: WindowInitialPlacement.CenteredCascade,
                IconPath: manifest.EffectiveIconPath));
            onWindowCreated?.Invoke(window);
            return new ExternalAppWindowHandle(window, windowManager);
        }
    }

    private sealed class ExternalAppWindowHandle : IExternalAppWindowHandle
    {
        private readonly IWindowManager _windowManager;
        private readonly EventHandler<ManagedWindow> _closedHandler;
        private readonly CancellationTokenSource _closed = new();

        public ExternalAppWindowHandle(ManagedWindow window, IWindowManager windowManager)
        {
            Window = window;
            _windowManager = windowManager;
            _closedHandler = (_, closedWindow) =>
            {
                if (!ReferenceEquals(closedWindow, Window)) return;
                _windowManager.WindowClosed -= _closedHandler;
                _closed.Cancel();
                _closed.Dispose();
            };
            _windowManager.WindowClosed += _closedHandler;
        }

        public ManagedWindow Window { get; }
        public CancellationToken Closed => _closed.Token;
        public bool IsFullScreen => Window.IsFullScreen;

        public void EnterFullScreen() => _windowManager.EnterFullScreen(Window);

        public void ExitFullScreen() => _windowManager.ExitFullScreen(Window);

        public Task<TResult?> ShowDialogAsync<TResult>(string title, Func<ModalDialog<TResult>, Avalonia.Controls.Control> content, Size preferredSize)
        {
            if (!_windowManager.Windows.Contains(Window)) return Task.FromResult<TResult?>(default);
            return _windowManager.ShowDialogAsync(Window, title, content, preferredSize);
        }

        public Task<bool> ConfirmAsync(string title, string message, string confirmLabel) =>
            ShowDialogAsync<bool>(title, dialog => CreateConfirmation(dialog, message, confirmLabel), new Size(460, 320));

        public Task<TResult?> ShowOwnedDialogAsync<TResult>(ManagedWindow owner, string title,
            Func<ModalDialog<TResult>, Avalonia.Controls.Control> content, Size preferredSize)
        {
            if (!_windowManager.Windows.Contains(Window) || !_windowManager.Windows.Contains(owner)
                || owner.Info.OwnerAppId != Window.Info.OwnerAppId || !ReferenceEquals(owner, Window) && !owner.IsModalDialog)
                return Task.FromResult<TResult?>(default);
            return _windowManager.ShowDialogAsync(owner, title, content, preferredSize);
        }

        public Task<bool> ConfirmNestedAsync<T>(ModalDialog<T> owner, string title, string message, string confirmLabel)
        {
            if (owner.Window is not { } modal || modal.Info.OwnerAppId != Window.Info.OwnerAppId
                || !_windowManager.Windows.Contains(modal) || !_windowManager.Windows.Contains(Window))
                return Task.FromResult(false);
            return owner.ShowDialogAsync<bool>(title, dialog => CreateConfirmation(dialog, message, confirmLabel), new Size(460, 320));
        }

        private static ConfirmDialogView CreateConfirmation(ModalDialog<bool> dialog, string message, string confirmLabel) =>
            new() { DataContext = new ConfirmDialogViewModel(message, dialog.Close, confirmLabel) };
    }

    private sealed class GuardianHostInteraction(AppId appId, IAppPermissionManager permissions,
        ExternalServerConnection connection, UsageMemoryScope memory, IWindowManager windows, CancellationToken lifetime,
        ProcessGuardianClient? transport) : IGuardianHostInteraction
    {
        public string? CurrentUsername => HasReadAccess() ? connection.Session.CurrentUser?.Username : null;

        public async Task<string?> PickWorkloadPathAsync(IExternalAppWindowHandle owner, string title, GuardianWorkloadPathKind kind)
        {
            if (!CanManage(owner) || TopLevel.GetTopLevel(owner.Window.View)?.StorageProvider is not { } storage)
                return null;

            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime, owner.Closed);
            using var observation = connection.ObserveInvalidation(cancellation.Cancel);
            if (cancellation.IsCancellationRequested) return null;
            string? path = kind switch
            {
                GuardianWorkloadPathKind.Executable => (await UsageFilePicker.OpenFilePickerAsync(storage,
                    new FilePickerOpenOptions { Title = title, AllowMultiple = false }, memory, "ProcessGuardian.executable"))
                    .FirstOrDefault()?.TryGetLocalPath(),
                GuardianWorkloadPathKind.WorkingDirectory => (await UsageFilePicker.OpenFolderPickerAsync(storage,
                    new FolderPickerOpenOptions { Title = title, AllowMultiple = false }, memory, "ProcessGuardian.working-directory"))
                    .FirstOrDefault()?.TryGetLocalPath(),
                _ => throw new ArgumentOutOfRangeException(nameof(kind)),
            };
            return !cancellation.IsCancellationRequested && CanManage(owner) ? path : null;
        }

        public async Task<GuardianAgentResponse?> SaveWithAdministratorApprovalAsync(IExternalAppWindowHandle owner, ProcessDefinitionDto definition)
        {
            if (transport is null || !CanManage(owner)) return null;
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime, owner.Closed);
            using var observation = connection.ObserveInvalidation(cancellation.Cancel);
            if (cancellation.IsCancellationRequested) return null;
            definition = definition with { Arguments = definition.Arguments.ToArray() };
            string Label(string key) => LocalizedText.Get(key);
            ModalDialog<RunAsAdministratorApproval?>? prompt = null;
            var pending = windows.ShowSystemDialogAsync<RunAsAdministratorApproval?>(Label("guardian.admin_approval.title"),
                dialog =>
                {
                    prompt = dialog;
                    return GuardianAdministratorDialog.Create(dialog, Label, definition);
                }, new Size(540, 320));
            using var dismiss = cancellation.Token.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(() => prompt?.Cancel()));
            var approval = await pending;
            if (approval is null || cancellation.IsCancellationRequested || !CanManage(owner)) return null;
            var result = await transport.SubmitDefinitionAsync(new UpsertGuardianWorkloadRequest(definition, approval), cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (!CanManage(owner)) throw new UnauthorizedAccessException();
            return result;
        }

        private bool CanManage(IExternalAppWindowHandle owner) =>
            owner is ExternalAppWindowHandle && owner.Window.Info.OwnerAppId == appId
            && windows.Windows.Contains(owner.Window) && !owner.Closed.IsCancellationRequested
            && HasReadAccess() && connection.IsController && permissions.IsGranted(appId, CoreAppPermissions.ServerGuardianManage);

        private bool HasReadAccess() => !lifetime.IsCancellationRequested && connection.IsCurrent
            && permissions.IsGranted(appId, CoreAppPermissions.ServerGuardianRead);
    }

    private sealed class FileServicesAdministratorPrompt(AppId appId, IAppPermissionManager permissions,
        ExternalServerConnection connection, UsageMemoryScope memory, IWindowManager windows) : IFileServicesAdministratorPrompt
    {
        public async Task<HostAdministratorCredentials?> RequestAsync(IExternalAppWindowHandle owner, string? errorMessage)
        {
            if (owner is not ExternalAppWindowHandle || !HasAccess()) return null;
            ModalDialog<HostAdministratorCredentials?>? prompt = null;
            var result = windows.ShowSystemDialogAsync<HostAdministratorCredentials?>(
                LocalizedText.Get("file_services.host_password"),
                dialog =>
                {
                    prompt = dialog;
                    return new RelaxKonOS.Client.Apps.FileServices.Views.HostAdministratorCredentialsDialogView(dialog,
                        LocalizedText.Get("file_services.host_password_message"), errorMessage, memory.Administrator ?? string.Empty);
                },
                new Size(460, 320));
            void Dismiss() => Avalonia.Threading.Dispatcher.UIThread.Post(() => prompt?.Cancel());
            using var closed = owner.Closed.Register(Dismiss);
            using var changed = connection.ObserveInvalidation(Dismiss);
            if (!HasAccess()) Dismiss();
            var credentials = await result;
            return HasAccess() ? credentials : null;

            bool HasAccess() => owner.Window.Info.OwnerAppId == appId && windows.Windows.Contains(owner.Window)
                && connection.IsCurrent && permissions.IsGranted(appId, CoreAppPermissions.ServerFileServicesRead)
                && permissions.IsGranted(appId, CoreAppPermissions.ServerFileServicesManage);
        }
    }

    internal sealed class ExternalFileApiAccess(
        AppId appId,
        IAppPermissionManager permissions,
        IAuthSession session,
        IAppCapabilityClient capabilities) : IExternalFileApiAccess
    {
        private readonly WorkspaceRequest.Window _window = new(session);

        public async Task<FileApiAccessResult> GetAccessAsync(CancellationToken cancellationToken = default)
        {
            var scopes = new List<string>();
            var grants = new Dictionary<string, long>();
            bool Include(string permission)
            {
                var revision = permissions.GetRevision(appId, permission);
                if (!permissions.IsGranted(appId, permission)) return false;
                grants.Add(permission, revision);
                return true;
            }
            void Check()
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!_window.Current(scopes.Contains(FileCapabilityScopes.Write))) throw new InvalidOperationException("The file login changed.");
                foreach (var (permission, revision) in grants)
                    if (!permissions.IsGranted(appId, permission) || permissions.GetRevision(appId, permission) != revision)
                        throw new UnauthorizedAccessException();
            }
            if (Include(CoreAppPermissions.ServerFilesRead))
            {
                scopes.Add(FileCapabilityScopes.List);
                scopes.Add(FileCapabilityScopes.Read);
            }
            if (_window.Current(true) && Include(CoreAppPermissions.ServerFilesWrite))
            {
                scopes.Add(FileCapabilityScopes.Write);
                scopes.Add(FileCapabilityScopes.Manage);
            }
            if (scopes.Count == 0)
                return new FileApiAccessResult(AppCapabilityResult.PermissionDenied, null, null, null);
            if (!_window.Current(false))
                return new FileApiAccessResult(AppCapabilityResult.Unavailable, null, null, null);

            try
            {
                var token = await WorkspaceRequest.WithAccessCheckAsync(Check, () =>
                    capabilities.IssueFileTokenAsync(appId.Value, scopes, cancellationToken));
                if (string.IsNullOrWhiteSpace(token.AccessToken) || token.ExpiresAt <= DateTimeOffset.UtcNow)
                    return new FileApiAccessResult(AppCapabilityResult.Unavailable, null, null, null);
                return new FileApiAccessResult(AppCapabilityResult.Succeeded,
                    new Uri(_window.Origin!, UriKind.Absolute), token.AccessToken, token.ExpiresAt);
            }
            catch (UnauthorizedAccessException)
            {
                return new FileApiAccessResult(AppCapabilityResult.PermissionDenied, null, null, null);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                return new FileApiAccessResult(AppCapabilityResult.Unavailable, null, null, null);
            }
        }
    }

    internal sealed class ExternalMediaService(
        AppId appId,
        IAppPermissionManager permissions,
        ExternalServerConnection connection,
        IAppCapabilityClient capabilities) : IExternalMediaService
    {
        public async Task<ExternalMediaLeaseResult> OpenPlaybackAsync(string path, CancellationToken cancellationToken = default)
        {
            var revision = permissions.GetRevision(appId, CoreAppPermissions.ServerFilesRead);
            bool Granted() => permissions.IsGranted(appId, CoreAppPermissions.ServerFilesRead) &&
                permissions.GetRevision(appId, CoreAppPermissions.ServerFilesRead) == revision;
            if (!Granted())
                return new ExternalMediaLeaseResult(AppCapabilityResult.PermissionDenied, null);
            if (string.IsNullOrWhiteSpace(path))
                return new ExternalMediaLeaseResult(AppCapabilityResult.InvalidArgument, null);
            if (!connection.IsCurrent || connection.Session.EffectiveBaseUrl is not { } baseUrl)
                return new ExternalMediaLeaseResult(AppCapabilityResult.Unavailable, null);

            try
            {
                var created = await capabilities.CreateMediaLeaseAsync(appId.Value, path, cancellationToken);
                if (!connection.IsCurrent)
                    return new ExternalMediaLeaseResult(AppCapabilityResult.Unavailable, null);
                if (cancellationToken.IsCancellationRequested || !Granted())
                {
                    try { await capabilities.RevokeMediaLeaseAsync(created.LeaseId, CancellationToken.None); }
                    catch { /* A lost revocation must never publish the URL. */ }
                    cancellationToken.ThrowIfCancellationRequested();
                    return new ExternalMediaLeaseResult(AppCapabilityResult.PermissionDenied, null);
                }
                var playbackUri = new Uri(new Uri(baseUrl, UriKind.Absolute),
                    AppCapabilityRoutes.MediaStream(created.LeaseId).TrimStart('/'));
                return new ExternalMediaLeaseResult(AppCapabilityResult.Succeeded,
                    new HostMediaLease(playbackUri, created, capabilities, connection, Granted));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (HttpRequestException exception)
            {
                var detail = exception.StatusCode switch
                {
                    System.Net.HttpStatusCode.NotFound => "The file no longer exists on the server.",
                    System.Net.HttpStatusCode.Forbidden => "The server denied access to the file.",
                    System.Net.HttpStatusCode.Unauthorized => "Your RelaxKonOS session has expired.",
                    System.Net.HttpStatusCode.BadRequest => exception.Message,
                    { } statusCode => $"The server rejected the playback lease request (HTTP {(int)statusCode}).",
                    _ => "The server could not create a playback lease.",
                };
                return new ExternalMediaLeaseResult(AppCapabilityResult.Unavailable, null, detail);
            }
            catch (Exception)
            {
                return new ExternalMediaLeaseResult(AppCapabilityResult.Unavailable, null,
                    "The RelaxKonOS server could not be reached.");
            }
        }
    }

    private sealed class HostMediaLease : IExternalMediaLease
    {
        private readonly IAppCapabilityClient _capabilities;
        private readonly IExternalServerConnection _connection;
        private readonly Func<bool> _canRenew;
        private readonly CancellationTokenSource _shutdown = new();
        private readonly Task _renewal;
        private readonly object _gate = new();
        private readonly string _leaseId;
        private DateTimeOffset _expiresAt;
        private bool _disposed;

        public HostMediaLease(Uri playbackUri, MediaLeaseDto created, IAppCapabilityClient capabilities, IExternalServerConnection connection, Func<bool> canRenew)
        {
            PlaybackUri = playbackUri;
            _leaseId = created.LeaseId;
            _expiresAt = created.ExpiresAt;
            _capabilities = capabilities;
            _connection = connection;
            _canRenew = canRenew;
            _renewal = RenewUntilDisposedAsync();
        }

        public Uri PlaybackUri { get; }
        public DateTimeOffset ExpiresAt
        {
            get { lock (_gate) return _expiresAt; }
        }

        public async ValueTask DisposeAsync()
        {
            lock (_gate)
            {
                if (_disposed)
                    return;
                _disposed = true;
            }

            await _shutdown.CancelAsync();
            try { await _renewal; }
            catch (OperationCanceledException) { }
            try { if (_connection.IsCurrent) await _capabilities.RevokeMediaLeaseAsync(_leaseId); }
            catch { /* The short server-side expiry is the fallback revocation path. */ }
            _shutdown.Dispose();
        }

        private async Task RenewUntilDisposedAsync()
        {
            try
            {
                while (true)
                {
                    await Task.Delay(TimeSpan.FromSeconds(45), _shutdown.Token);
                    if (!_connection.IsCurrent) return;
                    if (!_canRenew())
                    {
                        try { await _capabilities.RevokeMediaLeaseAsync(_leaseId, _shutdown.Token); }
                        catch { /* The short lease expiry remains the fallback. */ }
                        return;
                    }
                    try
                    {
                        var renewed = await _capabilities.RenewMediaLeaseAsync(_leaseId, _shutdown.Token);
                        if (!_connection.IsCurrent || _shutdown.IsCancellationRequested) return;
                        if (!_canRenew() || renewed.LeaseId != _leaseId)
                        {
                            try { await _capabilities.RevokeMediaLeaseAsync(_leaseId, _shutdown.Token); }
                            catch { /* Never adopt an invalid or unauthorized renewal. */ }
                            return;
                        }
                        lock (_gate)
                            _expiresAt = renewed.ExpiresAt;
                    }
                    catch when (!_shutdown.IsCancellationRequested && ExpiresAt > DateTimeOffset.UtcNow)
                    {
                        // A short network interruption should not immediately end an otherwise active player.
                        await Task.Delay(TimeSpan.FromSeconds(10), _shutdown.Token);
                    }
                }
            }
            catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
            {
                // The owner has disposed the media lease.
            }
            catch
            {
                // Renewal failed after the lease expired or the host session became unavailable.
            }
        }
    }

    internal sealed class ContextPermissions(IAppPermissionManager store, CancellationToken lifetime) : IAppPermissionManager
    {
        public long GetRevision(AppId id, string permission) => lifetime.IsCancellationRequested ? -1 : store.GetRevision(id, permission);
        public AppPermissionStatus GetUserDecision(AppId id, string permission) =>
            lifetime.IsCancellationRequested ? AppPermissionStatus.Denied : store.GetUserDecision(id, permission);
        public AppPermissionStatus GetStatus(AppId id, string permission) =>
            lifetime.IsCancellationRequested ? AppPermissionStatus.Denied : store.GetStatus(id, permission);
        public bool IsGranted(AppId id, string permission) => !lifetime.IsCancellationRequested && store.IsGranted(id, permission);
        public void SetStatus(AppId id, string permission, AppPermissionStatus status) => throw new NotSupportedException();
        public void SetGranted(AppId id, string permission, bool granted) => throw new NotSupportedException();
        public void Clear(AppId id) => throw new NotSupportedException();
    }

    private sealed class AppPermissionScope(
        AppId appId,
        IAppPermissionRequestService requests, CancellationToken lifetime) : IAppPermissionScope
    {
        public AppPermissionStatus GetStatus(string permissionId) =>
            lifetime.IsCancellationRequested ? AppPermissionStatus.Denied : requests.GetStatus(appId, permissionId);
        public bool IsGranted(string permissionId) => GetStatus(permissionId) == AppPermissionStatus.Granted;

        public async Task<AppPermissionStatus> RequestAsync(string permissionId, CancellationToken cancellationToken = default)
        {
            if (lifetime.IsCancellationRequested) return AppPermissionStatus.Denied;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime, cancellationToken);
            var result = await requests.RequestAsync(appId, permissionId, linked.Token);
            return lifetime.IsCancellationRequested ? AppPermissionStatus.Denied : result;
        }

        public Task OpenSettingsAsync() => requests.OpenSettingsAsync(appId);
    }

    private sealed class DesktopAppearanceCapability(
        AppId appId,
        IAppPermissionManager permissions,
        ShellSettings settings,
        IWorkspaceSettingsService settingsClient,
        IAuthSession session,
        DefaultAppRegistry defaultApps) : IDesktopAppearance
    {
        public async Task<AppCapabilityResult> SetWallpaperAsync(string wallpaperKey, CancellationToken cancellationToken = default)
        {
            if (!permissions.IsGranted(appId, CoreAppPermissions.DesktopWallpaperWrite))
                return AppCapabilityResult.PermissionDenied;

            if (!settings.TrySetWallpaperKey(wallpaperKey))
                return AppCapabilityResult.InvalidArgument;

            if (session is not { State: AuthSessionState.Authenticated, EffectiveBaseUrl: { } url, Tokens: { } tokens, CurrentWorkspace: { } workspace })
                return AppCapabilityResult.Succeeded;

            try
            {
                await settingsClient.SaveAsync(url, tokens.AccessToken, workspace.Id,
                    settings.ToPreferences(defaultApps.Snapshot), cancellationToken);
                return AppCapabilityResult.Succeeded;
            }
            catch
            {
                return AppCapabilityResult.Unavailable;
            }
        }
    }

    private sealed class ServerFilesCapability(
        AppId appId,
        IAppPermissionManager permissions,
        Func<string, CancellationToken, Task<(Stream Stream, string FileName)?>> downloadFile,
        bool isSshSession,
        bool isPathCaseSensitive,
        string? openedFile,
        IExplorerClient files,
        UsageMemoryScope session,
        IWindowManager windows,
        bool sshEditor,
        Func<bool> sourceCurrent) : IServerFiles
    {
        public bool IsSshSession => isSshSession;
        public bool IsPathCaseSensitive => isPathCaseSensitive;
        private bool HasSource => sourceCurrent() && (isSshSession ||
            session.Session.State == AuthSessionState.Authenticated && session.IsCurrent);
        private bool HasWorkspace => HasSource && (!isSshSession || sshEditor);

        public async Task<ServerFileReadResult> OpenReadAsync(string path, CancellationToken cancellationToken = default)
        {
            if (!sourceCurrent()) return new ServerFileReadResult(AppCapabilityResult.Unavailable, null, null);
            if (!permissions.IsGranted(appId, CoreAppPermissions.ServerFilesRead))
                return new ServerFileReadResult(AppCapabilityResult.PermissionDenied, null, null);
            // SSH file access is limited to the selection handed off by the host file browser.
            if (string.IsNullOrWhiteSpace(path) || (isSshSession && !string.Equals(path, openedFile, StringComparison.Ordinal)))
                return new ServerFileReadResult(AppCapabilityResult.InvalidArgument, null, null);
            if (!HasSource)
                return new ServerFileReadResult(AppCapabilityResult.Unavailable, null, null);

            try
            {
                var result = await downloadFile(path, cancellationToken);
                var granted = permissions.IsGranted(appId, CoreAppPermissions.ServerFilesRead);
                if (!HasSource || !granted || cancellationToken.IsCancellationRequested)
                {
                    result?.Stream.Dispose();
                    cancellationToken.ThrowIfCancellationRequested();
                    return new ServerFileReadResult(!HasSource || granted ? AppCapabilityResult.Unavailable
                        : AppCapabilityResult.PermissionDenied, null, null);
                }
                return result is { } download
                    ? new ServerFileReadResult(AppCapabilityResult.Succeeded, download.Stream, download.FileName)
                    : new ServerFileReadResult(AppCapabilityResult.InvalidArgument, null, null);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                return new ServerFileReadResult(AppCapabilityResult.Unavailable, null, null);
            }
        }

        public async Task<ServerFileContentResult> ReadAsync(string path, CancellationToken cancellationToken = default)
        {
            if (!sourceCurrent()) return new ServerFileContentResult(AppCapabilityResult.Unavailable);
            if (!permissions.IsGranted(appId, CoreAppPermissions.ServerFilesRead))
                return new ServerFileContentResult(AppCapabilityResult.PermissionDenied);
            if (string.IsNullOrWhiteSpace(path)) return new ServerFileContentResult(AppCapabilityResult.InvalidArgument);
            if (!HasWorkspace) return new ServerFileContentResult(AppCapabilityResult.Unavailable);
            var bytes = await files.ReadFileAsync(path, cancellationToken);
            if (!HasWorkspace) return new ServerFileContentResult(AppCapabilityResult.Unavailable);
            if (!permissions.IsGranted(appId, CoreAppPermissions.ServerFilesRead))
                return new ServerFileContentResult(AppCapabilityResult.PermissionDenied);
            return new ServerFileContentResult(AppCapabilityResult.Succeeded, bytes, bytes is null ? null : GitTextFileWrite.Version(bytes));
        }

        public async Task<ServerDirectoryResult> ListDirectoryAsync(string path, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!sourceCurrent()) return new ServerDirectoryResult(AppCapabilityResult.Unavailable);
            if (!permissions.IsGranted(appId, CoreAppPermissions.ServerFilesRead))
                return new ServerDirectoryResult(AppCapabilityResult.PermissionDenied);
            if (string.IsNullOrWhiteSpace(path)) return new ServerDirectoryResult(AppCapabilityResult.InvalidArgument);
            if (!HasWorkspace) return new ServerDirectoryResult(AppCapabilityResult.Unavailable);

            var directory = await files.GetDirectoryAsync(path, cancellationToken);
            if (!HasWorkspace) return new ServerDirectoryResult(AppCapabilityResult.Unavailable);
            if (!permissions.IsGranted(appId, CoreAppPermissions.ServerFilesRead))
                return new ServerDirectoryResult(AppCapabilityResult.PermissionDenied);

            return new ServerDirectoryResult(AppCapabilityResult.Succeeded, new ServerDirectory(directory.Path, directory.Name,
                directory.Directories.Select(entry => new ServerDirectoryEntry(entry.Path, entry.Name, IsDirectory: true))
                    .Concat(directory.Files.Select(entry => new ServerDirectoryEntry(entry.Path, entry.Name, IsDirectory: false)))
                    .ToArray()));
        }

        public async Task<ServerFileEntryResult> GetEntryAsync(string path, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!sourceCurrent()) return new ServerFileEntryResult(AppCapabilityResult.Unavailable);
            if (!permissions.IsGranted(appId, CoreAppPermissions.ServerFilesRead))
                return new ServerFileEntryResult(AppCapabilityResult.PermissionDenied);
            if (string.IsNullOrWhiteSpace(path)) return new ServerFileEntryResult(AppCapabilityResult.InvalidArgument);
            if (!HasWorkspace) return new ServerFileEntryResult(AppCapabilityResult.Unavailable);

            var entry = await files.GetInfoAsync(path, cancellationToken);
            if (!HasWorkspace) return new ServerFileEntryResult(AppCapabilityResult.Unavailable);
            if (!permissions.IsGranted(appId, CoreAppPermissions.ServerFilesRead))
                return new ServerFileEntryResult(AppCapabilityResult.PermissionDenied);

            return new ServerFileEntryResult(AppCapabilityResult.Succeeded, entry is null ? null : new ServerDirectoryEntry(
                entry.Path, entry.Name, entry.Type == RelaxKonOS.Protocol.Files.FileSystemEntryType.Directory));
        }

        public async Task<AppCapabilityResult> WriteAsync(string path, byte[] content, CancellationToken cancellationToken = default)
        {
            var status = CheckWriteAccess(path, cancellationToken);
            if (status != AppCapabilityResult.Succeeded) return status;
            await files.WriteFileAsync(path, content, cancellationToken);
            return CheckWriteAccess(path, cancellationToken);
        }

        public async Task<AppCapabilityResult> CreateDirectoryAsync(string path, CancellationToken cancellationToken)
        {
            var status = CheckWriteAccess(path, cancellationToken);
            if (status != AppCapabilityResult.Succeeded) return status;
            await files.CreateDirectoryAsync(path, cancellationToken);
            return CheckWriteAccess(path, cancellationToken);
        }

        public EditorWriteCapabilities GetEditorWriteCapabilities(string path)
        {
            var status = CheckWriteAccess(path, default);
            if (status == AppCapabilityResult.Succeeded && isSshSession && sshEditor && files is SshExplorerClient)
                return new(true, false, null, Array.MaxLength, status);
            if (status == AppCapabilityResult.Succeeded && (isSshSession || files is not IEditorFileWriter))
                status = AppCapabilityResult.Unavailable;
            return status == AppCapabilityResult.Succeeded
                ? new(true, true, null, RelaxKonOS.Protocol.Files.ConditionalFileWrite.MaximumBytes, status)
                : new(false, false, null, null, status);
        }

        public async Task<ServerFileWriteResult> WriteConditionalAsync(string path, byte[] content, string? expectedVersion,
            CancellationToken cancellationToken)
        {
            var status = CheckWriteAccess(path, cancellationToken);
            if (status != AppCapabilityResult.Succeeded) return new ServerFileWriteResult(status);
            var capability = GetEditorWriteCapabilities(path);
            if (capability.Status != AppCapabilityResult.Succeeded) return new(capability.Status);
            if (!(expectedVersion is null ? capability.CanCreateExclusive : capability.CanReplaceIfMatch))
                return new(AppCapabilityResult.Unavailable);
            if (capability.MaximumWriteBytes is not { } limit || content.LongLength > limit)
                return new(AppCapabilityResult.InvalidArgument);
            try
            {
                var version = isSshSession && files is SshExplorerClient ssh && expectedVersion is null
                    ? await ssh.CreateEditorFileAsync(path, content, cancellationToken)
                    : await ((IEditorFileWriter)files).WriteEditorFileAsync(path, content, expectedVersion, cancellationToken);
                status = CheckWriteAccess(path, cancellationToken);
                return new ServerFileWriteResult(status, status == AppCapabilityResult.Succeeded ? version : null);
            }
            catch (RelaxKonOsAuthException error) when (error.Status == 409
                && error.Type == "https://relaxkonos.app/problems/text-file-changed")
            {
                status = CheckWriteAccess(path, cancellationToken);
                return new ServerFileWriteResult(status == AppCapabilityResult.Succeeded ? AppCapabilityResult.Conflict : status);
            }
        }

        public async Task<ServerFileRenameResult> RenameAsync(string path, string newName, CancellationToken cancellationToken)
        {
            var status = CheckWriteAccess(path, cancellationToken);
            if (status != AppCapabilityResult.Succeeded) return new ServerFileRenameResult(status);
            if (string.IsNullOrWhiteSpace(newName) || newName is "." or ".." || newName.IndexOfAny(['/', '\\', '\0', ':']) >= 0)
                return new ServerFileRenameResult(AppCapabilityResult.InvalidArgument);
            var renamed = await files.RenameAsync(path, newName, cancellationToken);
            status = CheckWriteAccess(path, cancellationToken);
            return new ServerFileRenameResult(status, status == AppCapabilityResult.Succeeded ? renamed.Path : null);
        }

        public async Task<AppCapabilityResult> DeleteAsync(string path, CancellationToken cancellationToken)
        {
            var status = CheckWriteAccess(path, cancellationToken);
            if (status != AppCapabilityResult.Succeeded) return status;
            await files.DeleteAsync(path, cancellationToken);
            return CheckWriteAccess(path, cancellationToken);
        }

        private AppCapabilityResult CheckWriteAccess(string path, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!sourceCurrent()) return AppCapabilityResult.Unavailable;
            if (!permissions.IsGranted(appId, CoreAppPermissions.ServerFilesWrite))
                return AppCapabilityResult.PermissionDenied;
            if (string.IsNullOrWhiteSpace(path)) return AppCapabilityResult.InvalidArgument;
            return HasWorkspace ? AppCapabilityResult.Succeeded : AppCapabilityResult.Unavailable;
        }

        public async Task<ServerFilePickResult> PickAsync(IExternalAppWindowHandle owner, ServerFilePickerOptions options,
            ManagedWindow? dialogOwner = null)
        {
            var save = options.Mode == ServerFilePickerMode.SaveFile;
            bool HasGrants() => permissions.IsGranted(appId, CoreAppPermissions.ServerFilesRead)
                && (!save || permissions.IsGranted(appId, CoreAppPermissions.ServerFilesWrite));

            if (!sourceCurrent()) return new ServerFilePickResult(AppCapabilityResult.Unavailable);
            if (!HasGrants()) return new ServerFilePickResult(AppCapabilityResult.PermissionDenied);
            if (!HasWorkspace) return new ServerFilePickResult(AppCapabilityResult.Unavailable);
            if (owner is not ExternalAppWindowHandle handle || handle.Window.Info.OwnerAppId != appId || !windows.Windows.Contains(handle.Window))
                return new ServerFilePickResult(AppCapabilityResult.InvalidArgument);
            if (dialogOwner is not null && (!dialogOwner.IsModalDialog || dialogOwner.Info.OwnerAppId != appId
                || !windows.Windows.Contains(dialogOwner)))
                return new ServerFilePickResult(AppCapabilityResult.InvalidArgument);

            var mode = options.Mode switch
            {
                ServerFilePickerMode.OpenFile => ExplorerPickerMode.OpenFile,
                ServerFilePickerMode.SelectFolder => ExplorerPickerMode.SelectFolder,
                ServerFilePickerMode.SaveFile => ExplorerPickerMode.SaveFile,
                _ => (ExplorerPickerMode?)null,
            };
            if (mode is null || !save && options.SuggestedFileName is not null)
                return new ServerFilePickResult(AppCapabilityResult.InvalidArgument);
            var path = await handle.ShowOwnedDialogAsync<string>(dialogOwner ?? handle.Window, options.Title, dialog =>
            {
                var picker = new ExplorerViewModel(files, new ExplorerPickerOptions(mode.Value,
                    Filters: options.Filters?.Select(filter => new ExplorerFileFilter(filter.Label, filter.Patterns,
                        filter.IncludeExtensionlessFiles)).ToArray(),
                    DefaultFileName: options.SuggestedFileName), paths => dialog.Close(paths[0]),
                    usageMemory: session, memoryPurpose: appId.Value)
                {
                    CancelAction = dialog.Cancel,
                };
                _ = picker.LoadRootAsync();
                return ServerFilePickerView.ForDialog(picker, dialog.Result);
            }, new Size(760, 520));

            if (!sourceCurrent()) return new ServerFilePickResult(AppCapabilityResult.Unavailable);
            if (!HasGrants()) return new ServerFilePickResult(AppCapabilityResult.PermissionDenied);
            return HasWorkspace ? new ServerFilePickResult(AppCapabilityResult.Succeeded, path) : new ServerFilePickResult(AppCapabilityResult.Unavailable);
        }
    }
}
