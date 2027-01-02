using RelaxKonOS.Client.Services.WorkspaceSettings;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using RelaxKonOS.Client.Apps;
using RelaxKonOS.Client.Apps.Docker;
using RelaxKonOS.Client.Apps.Settings;
using RelaxKonOS.Client.Apps.Terminal;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.AppSettings;
using RelaxKonOS.Client.Services.Developer;
using RelaxKonOS.Client.Services.DesktopRestore;
using RelaxKonOS.Client.Services.Diagnostics;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.Services.WindowLayout;
using RelaxKonOS.Client.Services.VirtualSystemDrive;
using VirtualSystemDriveService = RelaxKonOS.Client.Services.VirtualSystemDrive.VirtualSystemDrive;
using RelaxKonOS.Client.Services.Theming;
using RelaxKonOS.Client.Services.SystemUi;
using RelaxKonOS.Client.ViewModels.Login;
using RelaxKonOS.Client.ViewModels.ServerCenter;
using RelaxKonOS.Client.ViewModels.Shell;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services.Installation;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Runtime;
using RelaxKonOS.Settings.Contracts;
using RelaxKonOS.WindowManager;
using WindowManagerService = RelaxKonOS.WindowManager.WindowManager;
using RelaxKonOS.Shell;

namespace RelaxKonOS.Client.Services;

/// <summary>Composes the client-side DI container and registers built-in applications.</summary>
public static class Bootstrapper
{
    public static async Task<IServiceProvider> BuildAsync(Application app)
    {
        var services = new ServiceCollection();

        // AppearanceService applies both the palette and the system-style resources to the live
        // Avalonia application instance. Register the startup instance explicitly because it is
        // not created by DI.
        services.AddSingleton<Application>(app);
        var windowManager = new WindowManagerService();
        services.AddSingleton(windowManager);
        services.AddSingleton<IWindowManager>(windowManager);
        // The window overview reads the window manager and owns no window state of its own; the
        // system UI coordinator is the only host object allowed to open it or route its shortcuts.
        services.AddSingleton<WindowOverviewController>();
        services.AddSingleton<IWindowOverviewController>(sp => sp.GetRequiredService<WindowOverviewController>());
        services.AddSingleton<SystemUiCoordinator>();
        services.AddSingleton<LocalLanguageStore>();
        services.AddSingleton<LoginNotificationPreferenceStore>();
        services.AddSingleton<DesktopDevicePreferences>();
        services.AddSingleton<DesktopAccessibilityService>();
        services.AddSingleton<DesktopNotificationService>();
        services.AddSingleton<DesktopWelcomePreferenceStore>();
        services.AddSingleton<UsageMemoryStore>();
        services.AddSingleton<SystemStyleRegistry>();
        services.AddSingleton<ISystemStyleRegistry>(sp => sp.GetRequiredService<SystemStyleRegistry>());
        services.AddSingleton<AppearanceService>();
        services.AddSingleton<ShellSettings>();
        services.AddSingleton<ShellPreferenceStore>();
        services.AddSingleton<ShellCatalog>();
        services.AddSingleton<IShellCatalog>(sp => sp.GetRequiredService<ShellCatalog>());
        services.AddSingleton<DesktopShellOverlayService>();
        services.AddSingleton<ShellRuntime>();
        services.AddSingleton<ActivateDesktopLayout>(sp => sp.GetRequiredService<ShellRuntime>().SelectDesktopStyleAsync);
        services.AddSingleton<LocalizationService>();
        services.AddSingleton<LoginLocalizationService>();
        services.AddSingleton<ISystemLanguage>(sp => sp.GetRequiredService<LocalizationService>());
        services.AddTransient<AcceptLanguageHandler>();
        services.AddSingleton<ApplicationManager>(sp =>
            new ApplicationManager(sp.GetRequiredService<IWindowManager>(), sp));
        services.AddSingleton<IAppActivationService>(sp => sp.GetRequiredService<ApplicationManager>());
        services.AddSingleton<RelaxKonOS.Client.Apps.ComponentCenter.IApplicationAvailabilityUi, RelaxKonOS.Client.Apps.ComponentCenter.ApplicationAvailabilityUi>();
        services.AddSingleton<RelaxKonOS.Client.Apps.ComponentCenter.ApplicationAvailabilityService>();
        services.AddSingleton<RelaxKonOS.Client.Apps.ComponentCenter.IApplicationAvailabilityProvider>(sp => sp.GetRequiredService<RelaxKonOS.Client.Apps.ComponentCenter.ApplicationAvailabilityService>());
        services.AddSingleton<IApplicationLaunchGuard>(sp => sp.GetRequiredService<RelaxKonOS.Client.Apps.ComponentCenter.ApplicationAvailabilityService>());
        services.AddSingleton<VirtualSystemDriveService>();
        services.AddSingleton<IBuiltInApplicationFactoryRegistry, BuiltInApplicationRegistry>();
        services.AddSingleton<BuiltInDescriptorSeeder>();
        services.AddSingleton<ApplicationCatalogScanner>();
        services.AddSingleton<ShortcutStore>();
        services.AddSingleton<IAutomationRunner, AutomationRunner>();
        services.AddSingleton<IAutomationNotificationSink>(sp => sp.GetRequiredService<DesktopNotificationService>());
        services.AddSingleton<ShortcutActivationRouter>();

        // Auth（登录模块）：typed HttpClient + 仅内存认证会话 + 登录视图模型。
        services.AddSingleton(ServerCertificateTrust.Shared);
        services.AddSingleton<Microsoft.Extensions.Http.IHttpMessageHandlerBuilderFilter, ServerCertificateHandlerFilter>();
        services.ConfigureHttpClientDefaults(builder => builder.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler()));
        services.AddHttpClient<IRelaxKonOsClient, RelaxKonOsClient>()
            .AddHttpMessageHandler(sp => new NetworkDiagnosticsHandler(sp.GetRequiredService<NetworkDiagnosticsService>(), "auth"))
            .AddHttpMessageHandler<AcceptLanguageHandler>();
        services.AddHttpClient<ServerEndpointResolver>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddSingleton<PresentationSettingsChanges>();
        services.AddSingleton<ClientPresentationPreferences>();
        services.AddHttpClient<ITerminalSettingsClient, TerminalSettingsClient>()
            .AddHttpMessageHandler(sp => new NetworkDiagnosticsHandler(sp.GetRequiredService<NetworkDiagnosticsService>(), "terminal-settings"))
            .AddHttpMessageHandler<AcceptLanguageHandler>()
            .AddRelaxKonOsAuthentication();
        services.AddSingleton<IRememberedSessionStore, RememberedSessionStore>();
        services.AddSingleton<IOwnerDeviceKeyStore, OwnerDeviceKeyStore>();
        services.AddSingleton<IOwnerDevicePairingEndpointStore, OwnerDevicePairingEndpointStore>();
        services.AddSingleton<OwnerDeviceAuthenticationService>();
        services.AddSingleton<IAuthSession, AuthSession>();
        services.AddHttpClient<AccountSecurityClient>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddTransient<AuthenticatedHttpHandler>();
        // 官方模块清单只读缓存：把「缺少某项能力」翻译成可操作的原因（模块被停用 / 被部署模式限制）。
        // 单例持有缓存，所以用命名客户端 + 工厂，而不是 transient 的 typed client。
        services.AddHttpClient(RelaxKonOS.Client.Services.Modules.ServerModuleCatalog.HttpClientName)
            .AddHttpMessageHandler(sp => new NetworkDiagnosticsHandler(sp.GetRequiredService<NetworkDiagnosticsService>(), "server-modules"))
            .AddHttpMessageHandler<AcceptLanguageHandler>()
            .AddRelaxKonOsAuthentication();
        services.AddSingleton<RelaxKonOS.Client.Services.Modules.IServerModuleCatalog>(sp =>
            new RelaxKonOS.Client.Services.Modules.ServerModuleCatalog(
                sp.GetRequiredService<IHttpClientFactory>().CreateClient(RelaxKonOS.Client.Services.Modules.ServerModuleCatalog.HttpClientName),
                sp.GetRequiredService<IAuthSession>()));
        services.AddSingleton<ApplicationCompatibilityService>();
        services.AddSingleton<IApplicationCompatibilityEvaluator>(sp => sp.GetRequiredService<ApplicationCompatibilityService>());
        services.AddSingleton<IApplicationCompatibilityNotifier>(sp => sp.GetRequiredService<ApplicationCompatibilityService>());
        services.AddSingleton<LoginViewModel>();
        services.AddSingleton<LoginTunnelStore>();

        // 服务器中心：宿主管理资料、主机密钥固定、SSH 凭据与内置 SSH/SFTP 传输。
        // 这些存储都只写本机，且 SSH 凭据使用独立于登录凭据的安全存储槽。
        services.AddSingleton<IHostTargetStore, HostTargetStore>();
        services.AddSingleton<ISshHostKeyTrustStore, SshHostKeyTrustStore>();
        services.AddSingleton<ISshCredentialStore, SshCredentialStore>();
        services.AddSingleton<IServerCenterSshTransportFactory, SshNetServerCenterTransportFactory>();
        services.AddSingleton<IServerCenterConnectionResolver, ServerCenterConnectionResolver>();
        services.AddSingleton<SshDesktopSession>();
        services.AddSingleton<SshExplorerClient>();
        services.AddSingleton<IServerCenterOperationJournal, ServerCenterOperationJournal>();
        services.AddSingleton<IServerCenterReleaseSource, FileServerCenterReleaseSource>();
        services.AddTransient<ServerCenterViewModel>();
        if (OperatingSystem.IsWindows())
        {
            services.AddSingleton<ILocalWindowsDeploymentSessionFactory, LocalWindowsDeploymentSessionFactory>();
            services.AddTransient<LocalWindowsServerInstaller>();
        }

        // Explorer（文件管理器）：typed HttpClient（JWT from IAuthSession）+ 应用注册。
        services.AddHttpClient<RelaxKonOS.Client.Apps.Explorer.IExplorerClient, RelaxKonOS.Client.Apps.Explorer.ExplorerClient>()
            .AddHttpMessageHandler(sp => new NetworkDiagnosticsHandler(sp.GetRequiredService<NetworkDiagnosticsService>(), "explorer"))
            .AddHttpMessageHandler<AcceptLanguageHandler>()
            .AddRelaxKonOsAuthentication();
        services.AddSingleton(sp =>
        {
            var session = sp.GetRequiredService<IAuthSession>();
            var center = new RelaxKonOS.Client.Apps.Explorer.Models.ExplorerOperationCenter(
                sp.GetRequiredService<RelaxKonOS.Client.Apps.Explorer.IExplorerClient>(),
                () => session.State == AuthSessionState.Authenticated && session.CurrentSession is { } login
                    && !string.IsNullOrWhiteSpace(session.ServiceId) && session.CurrentUser?.Id == login.UserId
                    && session.CurrentWorkspace?.Id == login.WorkspaceId && session.CurrentDevice?.Id == login.DeviceId
                    ? $"{session.ServiceId}/{login.UserId}/{login.WorkspaceId}/{login.DeviceId}/{login.Id}" : null);
            session.StateChanged += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(center.SessionChanged);
            return center;
        });
        services.AddSingleton<RelaxKonOS.Client.Apps.Explorer.IRemoteFileClipboard, RelaxKonOS.Client.Apps.Explorer.RemoteFileClipboard>();

        // 大文件上传数据面：独立 HttpClient，不经 AuthenticatedHttpHandler（它会为 401 重放而整包缓冲正文）。
        // 整请求超时关闭（一个分片在慢链路上合法地耗时数分钟），停滞由编排器的分片看门狗负责；
        // 401 原样返回给编排器：分块协议靠重新读取偏移续传，不需要正文副本。
        services.AddTransient<RelaxKonOS.Client.Services.Auth.UploadAuthenticationHandler>();
        services.AddHttpClient<RelaxKonOS.Client.Apps.Explorer.Uploads.IExplorerUploadChannel,
                RelaxKonOS.Client.Apps.Explorer.Uploads.ExplorerUploadChannel>(http => http.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(sp => new ServerCertificateUploadHandler(sp.GetRequiredService<ServerCertificateTrust>()))
            .AddHttpMessageHandler<RelaxKonOS.Client.Services.Auth.UploadAuthenticationHandler>()
            .AddHttpMessageHandler<AcceptLanguageHandler>();
        services.AddSingleton<RelaxKonOS.Client.Apps.Explorer.Uploads.UploadResumeJournal>();
        services.AddSingleton<RelaxKonOS.Client.Apps.Explorer.Uploads.ILargeFileUploader>(sp =>
        {
            var session = sp.GetRequiredService<IAuthSession>();
            return new RelaxKonOS.Client.Apps.Explorer.Uploads.LargeFileUploader(
                sp.GetRequiredService<RelaxKonOS.Client.Apps.Explorer.Uploads.IExplorerUploadChannel>(),
                sp.GetRequiredService<RelaxKonOS.Client.Apps.Explorer.Uploads.UploadResumeJournal>(),
                // Reuse the journal across logins, but never let an old controller abandon the new one's upload.
                () => session.State == AuthSessionState.Authenticated && session.CurrentSession is { } login
                    && session.AssignedRole == RelaxKonOS.Protocol.Workspace.DeviceRole.Controller
                    && session.ServiceId is { } server && session.CurrentUser?.Id == login.UserId
                    && session.CurrentWorkspace?.Id == login.WorkspaceId && session.CurrentDevice?.Id == login.DeviceId
                    ? new($"{server}/{login.UserId}/{login.WorkspaceId}/{login.DeviceId}", login) : null);
        });

        // Browser（浏览器）：typed HttpClient（JWT from IAuthSession）+ 应用注册。
        // NativeWebView 用平台原生引擎（Win=WebView2/macOS=WKWebView/Linux=WebKitGTK），网页内容走客户端网络；
        // Server 仅持久化书签与历史记录（按用户隔离）。
        services.AddHttpClient<RelaxKonOS.AppSDK.IBrowserData, RelaxKonOS.Client.Apps.Browser.BrowserClient>()
            .AddHttpMessageHandler(sp => new NetworkDiagnosticsHandler(sp.GetRequiredService<NetworkDiagnosticsService>(), "browser"))
            .AddHttpMessageHandler<AcceptLanguageHandler>()
            .AddRelaxKonOsAuthentication();

        // TaskManager（任务管理器）：typed HttpClient（JWT from IAuthSession，与 Browser/Explorer 同模式）。
        // 拉取服务端采集的宿主 OS 资源占用（CPU/内存/磁盘/网络/GPU）与进程列表；结束进程权限不足提示需在宿主 OS 提权。
        services.AddHttpClient<RelaxKonOS.Client.Apps.TaskManager.ITaskManagerClient, RelaxKonOS.Client.Apps.TaskManager.TaskManagerClient>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .AddHttpMessageHandler(sp => new NetworkDiagnosticsHandler(sp.GetRequiredService<NetworkDiagnosticsService>(), "task-manager"))
            .AddHttpMessageHandler<AcceptLanguageHandler>()
            .AddRelaxKonOsAuthentication();
        services.AddHttpClient<RelaxKonOS.Client.Apps.Docker.IRemoteDockerClient, RelaxKonOS.Client.Apps.Docker.RemoteDockerClient>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .AddHttpMessageHandler(sp => new NetworkDiagnosticsHandler(sp.GetRequiredService<NetworkDiagnosticsService>(), "docker"))
            .AddHttpMessageHandler<AcceptLanguageHandler>()
            .AddRelaxKonOsAuthentication();
        services.AddHttpClient<RelaxKonOS.AppSDK.IServerGuardian, RelaxKonOS.Client.Apps.ProcessGuardian.ProcessGuardianClient>()
            .AddHttpMessageHandler(sp => new NetworkDiagnosticsHandler(sp.GetRequiredService<NetworkDiagnosticsService>(), "process-guardian"))
            .AddHttpMessageHandler<AcceptLanguageHandler>()
            .AddRelaxKonOsAuthentication();
        // Certificates（证书管理器）与 WebServers（Web 服务器管理器）：typed HttpClient（JWT from IAuthSession，与 Firewall 同模式）。
        // 长时操作通过 Idempotency-Key + 操作轮询跟踪；私钥/ACME 账户与 shell 文本均不通过 HTTP 暴露。
        services.AddHttpClient<RelaxKonOS.AppSDK.IServerCertificates, RelaxKonOS.Client.Apps.Certificates.RemoteCertificateClient>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .AddHttpMessageHandler(sp => new NetworkDiagnosticsHandler(sp.GetRequiredService<NetworkDiagnosticsService>(), "certificates"))
            .AddHttpMessageHandler<AcceptLanguageHandler>();
        services.AddTransient<RelaxKonOS.AppSDK.IServerWebServers>(sp => sp.GetRequiredService<RelaxKonOS.Client.Apps.WebServers.IHostWebServers>());
        services.AddHttpClient<RelaxKonOS.Client.Apps.WebServers.IHostWebServers, RelaxKonOS.Client.Apps.WebServers.RemoteWebServerClient>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .AddHttpMessageHandler(sp => new NetworkDiagnosticsHandler(sp.GetRequiredService<NetworkDiagnosticsService>(), "webservers"))
            .AddHttpMessageHandler<AcceptLanguageHandler>()
            .AddRelaxKonOsAuthentication();
        // 组件中心对该组件只读观测：Nginx 的安装仍由 Web 服务器管理器拥有，
        // 且 Linux（发行版包 + 系统服务）与 Windows（受管归档 + 自有服务）来源不同。
        services.AddTransient<RelaxKonOS.Client.Apps.ComponentCenter.IComponentHostObserver,
            RelaxKonOS.Client.Apps.ComponentCenter.WebServerComponentObserver>();
        services.AddTransient<RelaxKonOS.Client.Apps.ComponentCenter.IComponentHostObserver,
            RelaxKonOS.Client.Apps.ComponentCenter.DockerComponentObserver>();
        services.AddTransient<RelaxKonOS.Client.Apps.ComponentCenter.IComponentHostObserver,
            RelaxKonOS.Client.Apps.ComponentCenter.SquidComponentObserver>();
        services.AddTransient<RelaxKonOS.Client.Apps.ComponentCenter.IComponentHostObserver,
            RelaxKonOS.Client.Apps.ComponentCenter.TunnelComponentObserver>();
        services.AddHttpClient<RelaxKonOS.Client.Services.Privileged.IHostElevationBroker, RelaxKonOS.Client.Services.Privileged.HostElevationBroker>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .AddHttpMessageHandler(sp => new NetworkDiagnosticsHandler(sp.GetRequiredService<NetworkDiagnosticsService>(), "host-elevation"))
            .AddHttpMessageHandler<AcceptLanguageHandler>();
        services.AddHttpClient<RelaxKonOS.Client.Services.Installation.InstallationClient>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .AddHttpMessageHandler<AcceptLanguageHandler>().AddRelaxKonOsAuthentication();
        // Package downloads deliberately use the desktop host's network path rather than the
        // authenticated Server API client. The downloaded bytes are then uploaded to the server's
        // short-lived installation staging area.
        services.AddHttpClient("InstallationHostDownload", http => http.Timeout = TimeSpan.FromMinutes(15))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddHttpClient<RelaxKonOS.AppSDK.IServerFileServices, RelaxKonOS.Client.Apps.FileServices.RemoteFileServicesClient>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .AddHttpMessageHandler(sp => new NetworkDiagnosticsHandler(sp.GetRequiredService<NetworkDiagnosticsService>(), "file-services"))
            .AddHttpMessageHandler<AcceptLanguageHandler>()
            .AddRelaxKonOsAuthentication();
        services.AddHttpClient<RelaxKonOS.AppSDK.IServerTunnels, RelaxKonOS.Client.Apps.Tunnels.RemoteTunnelClient>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .AddHttpMessageHandler(sp => new NetworkDiagnosticsHandler(sp.GetRequiredService<NetworkDiagnosticsService>(), "tunnels"))
            .AddHttpMessageHandler<AcceptLanguageHandler>()
            .AddRelaxKonOsAuthentication();
        services.AddSingleton<Func<RelaxKonOS.AppSDK.IServerProxy>>(provider => () => provider.GetRequiredService<RelaxKonOS.AppSDK.IServerProxy>());
        services.AddHttpClient<RelaxKonOS.AppSDK.IServerProxy, RelaxKonOS.Client.Apps.Proxy.RemoteProxyRepository>()
            .AddHttpMessageHandler(sp => new NetworkDiagnosticsHandler(sp.GetRequiredService<NetworkDiagnosticsService>(), "proxy"))
            .AddHttpMessageHandler<AcceptLanguageHandler>()
            .AddRelaxKonOsAuthentication();
        services.AddHttpClient<RelaxKonOS.AppSDK.IServerGit, RelaxKonOS.Client.Apps.Git.RemoteGitClient>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .AddHttpMessageHandler(sp => new NetworkDiagnosticsHandler(sp.GetRequiredService<NetworkDiagnosticsService>(), "git"))
            .AddHttpMessageHandler<AcceptLanguageHandler>()
            .AddRelaxKonOsAuthentication();

        // ApplicationDeployments（容器化应用部署）：typed HttpClient（JWT from IAuthSession，与 Certificates 同模式）。
        // 有幂等键的变更可按原键重试，归档上传和未带键的变更只发送一次。
        services.AddHttpClient<RelaxKonOS.AppSDK.IServerApplicationDeployments, RelaxKonOS.Client.Apps.ApplicationDeployments.RemoteApplicationDeploymentClient>(http => http.Timeout = Timeout.InfiniteTimeSpan)
            .AddHttpMessageHandler(sp => new NetworkDiagnosticsHandler(sp.GetRequiredService<NetworkDiagnosticsService>(), "application-deployments"))
            .AddHttpMessageHandler<AcceptLanguageHandler>()
            .AddRelaxKonOsAuthentication();

        // Settings（设置中心）：typed HttpClient（JWT from IAuthSession，与 Browser/Explorer 同模式）。
        // 偏好持久化到服务端 Workspace（/workspaces/{id}/preferences），多设备共享。
        // Host writes must not pass through an authentication handler that can replay requests.
        services.AddHttpClient<HostSettings.IHostTimeService, HostSettings.HostTimeService>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .AddHttpMessageHandler<AcceptLanguageHandler>();
        services.AddHttpClient<HostSettings.IHostNetworkService, HostSettings.HostNetworkService>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .AddHttpMessageHandler<AcceptLanguageHandler>();
        services.AddHttpClient<HostSettings.IHostEnvironmentService, HostSettings.HostEnvironmentService>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .AddHttpMessageHandler<AcceptLanguageHandler>();
        services.AddHttpClient<IWorkspaceEnvironmentClient, WorkspaceEnvironmentClient>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .AddHttpMessageHandler<AcceptLanguageHandler>();
        services.AddHttpClient<HostSettings.IHostIdentityService, HostSettings.HostIdentityService>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .AddHttpMessageHandler<AcceptLanguageHandler>();
        services.AddHttpClient<IWorkspaceSettingsService, WorkspaceSettingsService>()
            .AddHttpMessageHandler(sp => new NetworkDiagnosticsHandler(sp.GetRequiredService<NetworkDiagnosticsService>(), "settings"))
            .AddHttpMessageHandler<AcceptLanguageHandler>()
            .AddRelaxKonOsAuthentication();
        services.AddHttpClient<DockerImageMirrorClient>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .AddHttpMessageHandler(sp => new NetworkDiagnosticsHandler(sp.GetRequiredService<NetworkDiagnosticsService>(), "image-mirrors"))
            .AddHttpMessageHandler<AcceptLanguageHandler>()
            .AddRelaxKonOsAuthentication();
        services.AddHttpClient<IWallpaperClient, WorkspaceWallpaperClient>()
            .AddHttpMessageHandler(sp => new NetworkDiagnosticsHandler(sp.GetRequiredService<NetworkDiagnosticsService>(), "wallpaper"))
            .AddHttpMessageHandler<AcceptLanguageHandler>()
            .AddRelaxKonOsAuthentication();
        services.AddHttpClient<IWindowLayoutClient, WindowLayoutClient>()
            .AddHttpMessageHandler(sp => new NetworkDiagnosticsHandler(sp.GetRequiredService<NetworkDiagnosticsService>(), "window-layout"))
            .AddHttpMessageHandler<AcceptLanguageHandler>()
            .AddRelaxKonOsAuthentication();
        services.AddSingleton<WindowLayoutStore>();
        services.AddSingleton<DefaultAppRegistry>();
        services.AddSingleton<IUriSchemeDefaultResolver>(sp => sp.GetRequiredService<DefaultAppRegistry>());
        services.AddSingleton<IUriSchemeRoutingUi, UriSchemeRoutingUi>();
        services.AddSingleton<IAppActivationDiagnostics, UriSchemeRoutingDiagnostics>();
        services.AddSingleton<WallpaperService>();
        services.AddSingleton<TextEditorEncodingSettings>();
        services.AddSingleton<ITextFileSniffer, TextFileSniffer>();
        services.AddSingleton<IAppPermissionManager, JsonAppPermissionManager>();
        services.AddSingleton<IAppPermissionRequestService, AppPermissionRequestService>();
        services.AddSingleton<IAppDataManager, AppDataManager>();
        services.AddSingleton<DeveloperModeService>();
        // The session must be resolved only when diagnostics are used. Resolving it while an
        // auth HttpClient handler is constructed would recursively construct that same client.
        services.AddSingleton<NetworkDiagnosticsService>(sp => new NetworkDiagnosticsService(
            sp.GetRequiredService<DeveloperModeService>(),
            () => sp.GetRequiredService<IAuthSession>()));
        services.AddSingleton<NetworkInspectorWindowService>();
        services.AddHttpClient<IAppCapabilityClient, AppCapabilityClient>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .AddHttpMessageHandler(sp => new NetworkDiagnosticsHandler(sp.GetRequiredService<NetworkDiagnosticsService>(), "capabilities"))
            .AddHttpMessageHandler<AcceptLanguageHandler>()
            .AddRelaxKonOsAuthentication();
        services.AddHttpClient<IAppSettingsClient, AppSettingsClient>()
            .AddHttpMessageHandler(sp => new NetworkDiagnosticsHandler(sp.GetRequiredService<NetworkDiagnosticsService>(), "app-settings"))
            .AddHttpMessageHandler<AcceptLanguageHandler>()
            .AddRelaxKonOsAuthentication();
        services.AddHttpClient<RelaxKonOS.AppSDK.IServerRegistry, RelaxKonOS.Client.Apps.Registry.RegistryClient>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .AddHttpMessageHandler(sp => new NetworkDiagnosticsHandler(sp.GetRequiredService<NetworkDiagnosticsService>(), "registry"))
            .AddHttpMessageHandler<AcceptLanguageHandler>()
            .AddRelaxKonOsAuthentication();
        services.AddHttpClient<RelaxKonOS.Client.Services.AppPermissions.IRemoteEventAlertClient, RelaxKonOS.Client.Services.AppPermissions.RemoteEventAlertClient>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .AddHttpMessageHandler(sp => new NetworkDiagnosticsHandler(sp.GetRequiredService<NetworkDiagnosticsService>(), "event-alerts"))
            .AddHttpMessageHandler<AcceptLanguageHandler>()
            .AddRelaxKonOsAuthentication();
        services.AddSingleton<ISettingsNavigation, SettingsNavigationService>();
        services.AddSingleton<ExternalAppContextFactory>();
        services.AddSingleton<Func<IServerPostgreSql>>(provider => () => provider.GetRequiredService<IServerPostgreSql>());
        services.AddSingleton<Func<IServerMySql>>(provider => () => provider.GetRequiredService<IServerMySql>());
        services.AddSingleton<Func<IInstallationOperations>>(provider => () => provider.GetRequiredService<Installation.InstallationClient>());
        services.AddSingleton<DeveloperPackageManager>();
        services.AddSingleton(_ => new RelaxKonOS.ManagedRuntimes.Catalog.ComponentCatalogSourceStore(Path.Combine(ClientDataPaths.Root, "component-catalog-sources"), "desktop-user"));
        services.AddSingleton<AppPackageInstallerService>();
        services.AddSingleton<BundledApplicationProvisioner>();
        services.AddSingleton(_ => new RelaxKonOS.Deployment.FileDeploymentJournal(Path.Combine(ClientDataPaths.Root, "joint-deployment")));
        services.AddSingleton<JointAppDeploymentService>();
        services.AddSingleton<DeveloperBridgeService>();
        // Port forwarding owns local ssh processes and a device-local, non-secret settings file.
        // It is intentionally not part of Workspace preference synchronization.
        services.AddSingleton(new RelaxKonOS.Client.Apps.PortForwarding.PortForwardingSettingsStore(Path.Combine(ClientDataPaths.Root, "port-forwarding.json")));
        services.AddSingleton<RelaxKonOS.Client.Apps.PortForwarding.PortForwardingHost>();
        services.AddSingleton<Func<RelaxKonOS.AppSDK.IPortForwardingService>>(sp =>
            sp.GetRequiredService<RelaxKonOS.Client.Apps.PortForwarding.PortForwardingHost>().Bind);
        // PreferencesSync 监听登录态，登录后把服务端偏好应用到 ShellSettings + DefaultAppRegistry。
        services.AddSingleton<PreferencesSync>();
        services.AddSingleton<WorkspacePreferencesEditor>();

        // Built-in applications.
        services.AddSingleton<ISettingsWindow, SettingsWindow>();
        services.AddSingleton<RelaxKonOS.AppSDK.IServerCenterPackageWorkspace, RelaxKonOS.Client.Apps.ServerCenter.ServerCenterHostWorkspace>();
        services.AddSingleton<IDesktopRestoreParticipant, TerminalDesktopRestoreParticipant>();
        services.AddHttpClient<IServerPostgreSql, Databases.PostgreSqlClient>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false }).RemoveAllLoggers();
        services.AddHttpClient<IServerMySql, Databases.MySqlClient>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false }).RemoveAllLoggers();
        services.AddSingleton<RelaxKonOS.AppSDK.IExplorerPackageWorkspace, RelaxKonOS.Client.Apps.Explorer.ExplorerPackageHostWorkspace>();
        services.AddSingleton<RelaxKonOS.AppSDK.IComponentCenterWorkspace, RelaxKonOS.Client.Apps.ComponentCenter.ComponentCenterHostWorkspace>();
        services.AddSingleton(new RelaxKonOS.Client.Apps.ComponentCenter.ComponentDraftStore(Path.Combine(ClientDataPaths.Root, "component-drafts")));
        services.AddSingleton(new RelaxKonOS.Client.Apps.ComponentCenter.ComponentTaskReferenceStore(Path.Combine(ClientDataPaths.Root, "component-tasks")));
        services.AddSingleton(new RelaxKonOS.Client.Services.Modules.ServerModuleReferenceStore(Path.Combine(ClientDataPaths.Root, "module-operations")));
        services.AddSingleton<Func<RelaxKonOS.AppSDK.IServerProxyServer>>(provider => () => provider.GetRequiredService<RelaxKonOS.AppSDK.IServerProxyServer>());
        services.AddHttpClient<RelaxKonOS.AppSDK.IServerProxyServer, RelaxKonOS.Client.Apps.ProxyServer.RemoteProxyServerClient>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .RemoveAllLoggers();
        services.AddHttpClient<RelaxKonOS.Client.Apps.ComponentCenter.ITaskPlanPreviewClient, RelaxKonOS.Client.Apps.ComponentCenter.TaskPlanPreviewClient>()
            .RemoveAllLoggers();
        services.AddHttpClient<RelaxKonOS.Client.Apps.ComponentCenter.ITaskExecutionClient, RelaxKonOS.Client.Apps.ComponentCenter.TaskExecutionClient>()
            .RemoveAllLoggers();
        services.AddHttpClient<RelaxKonOS.Client.Apps.ComponentCenter.IComponentLifecycleClient, RelaxKonOS.Client.Apps.ComponentCenter.ComponentLifecycleClient>()
            .RemoveAllLoggers();
        services.AddHttpClient<RelaxKonOS.Client.Apps.ProxyServer.IRuntimeCatalogClient, RelaxKonOS.Client.Apps.ProxyServer.SingBoxRuntimeCatalogClient>()
            .RemoveAllLoggers();
        services.AddHttpClient<RelaxKonOS.Client.Apps.ProxyServer.IMihomoRuntimeCatalogClient, RelaxKonOS.Client.Apps.ProxyServer.MihomoRuntimeCatalogClient>()
            .RemoveAllLoggers();
        services.AddSingleton<Func<RelaxKonOS.AppSDK.IServerSquid>>(provider => () => provider.GetRequiredService<RelaxKonOS.AppSDK.IServerSquid>());
        services.AddHttpClient<RelaxKonOS.AppSDK.IServerSquid, RelaxKonOS.Client.Apps.Squid.RemoteSquidClient>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .AddHttpMessageHandler<AcceptLanguageHandler>();
        services.AddHttpClient<RelaxKonOS.Client.Apps.Tailscale.RemoteTailscaleClient>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false })
            .AddRelaxKonOsAuthentication();
        services.AddTransient<RelaxKonOS.AppSDK.IServerTailscale>(services => services.GetRequiredService<RelaxKonOS.Client.Apps.Tailscale.RemoteTailscaleClient>());
        services.AddSingleton<RelaxKonOS.AppSDK.ITailscaleOperationReferences, RelaxKonOS.Client.Apps.Tailscale.TailscaleOperationReferences>();
        services.AddSingleton<RelaxKonOS.Client.Apps.AppInstaller.AppInstallerApp>();

        services.AddSingleton<DesktopShellViewModel>(sp =>
        {
            var wm = sp.GetRequiredService<WindowManagerService>();
            var apps = sp.GetRequiredService<ApplicationManager>();
            var settings = sp.GetRequiredService<ShellSettings>();
            var localization = sp.GetRequiredService<LocalizationService>();
            var session = sp.GetRequiredService<IAuthSession>();
            Action shutdown = () =>
            {
                if (app.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                    desktop.Shutdown();
            };
            return new DesktopShellViewModel(
                wm, apps, settings, localization, session,
                sp.GetRequiredService<SshDesktopSession>(), shutdown,
                sp.GetRequiredService<DesktopRestoreOrchestrator>(),
                sp.GetRequiredService<RelaxKonOS.Client.Apps.Explorer.IExplorerClient>(),
                sp.GetRequiredService<RelaxKonOS.Client.Apps.Explorer.IRemoteFileClipboard>(),
                sp.GetRequiredService<DefaultAppRegistry>(),
                sp.GetRequiredService<IWorkspaceSettingsService>(),
                sp.GetRequiredService<IAppActivationDiagnostics>(),
                sp.GetRequiredService<ITextFileSniffer>(),
                sp.GetRequiredService<PreferencesSync>(),
                sp.GetRequiredService<DesktopWelcomePreferenceStore>(),
                sp.GetRequiredService<ShortcutStore>(),
                sp.GetRequiredService<ShortcutActivationRouter>(),
                sp.GetRequiredService<HostSettings.IHostTimeService>(),
                sp.GetRequiredService<RelaxKonOS.Client.Apps.ComponentCenter.IApplicationAvailabilityProvider>());
        });

        services.AddSingleton<DesktopRestoreOrchestrator>();

        var provider = services.BuildServiceProvider();
        provider.GetRequiredService<DesktopAccessibilityService>();

        // Create both language services before their respective windows and package contexts.
        // The login service is intentionally independent from the workspace language service.
        provider.GetRequiredService<LocalizationService>();
        provider.GetRequiredService<LoginLocalizationService>();

        windowManager.LayoutStore = provider.GetRequiredService<WindowLayoutStore>();

        // Discovery repairs the observable descriptor mirror, compares every file with the
        // compiled registry, then registers only Host-selected factories through ApplicationManager.
        var manager = provider.GetRequiredService<ApplicationManager>();
        await provider.GetRequiredService<ApplicationCatalogScanner>()
            .ScanAndRegisterBuiltInsAsync(manager);

        // Development packages follow the same runtime registry as built-in applications.
        await provider.GetRequiredService<DeveloperPackageManager>().LoadInstalledAsync();
        var desktop = app.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
        await provider.GetRequiredService<BundledApplicationProvisioner>()
            .RunAsync(desktop?.Args, chooseProfile: desktop is null ? null : (profiles, archives) =>
                new Views.Login.InstallationProfileWindow(profiles, archives, provider.GetRequiredService<LoginLocalizationService>())
                    .ShowSelectionAsync());
        provider.GetRequiredService<DeveloperBridgeService>();

        // Build the desktop / start menu entries.
        provider.GetRequiredService<DesktopShellViewModel>().PopulateDesktop();

        // Eagerly start preferences sync so it catches the login StateChanged event and
        // applies server-side preferences to the shell as soon as the workspace connects.
        provider.GetRequiredService<PreferencesSync>();

        return provider;
    }
}
