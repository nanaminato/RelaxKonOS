extern alias modulehelper;

using RelaxKonOS.ServerModule.Git.Contracts;
using RelaxKonOS.ServerModule.Tunnels.Contracts;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.GatewayProxy;
using RelaxKonOS.Server.GatewayProxy;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Protocol.Tailscale;
using System.IO.Compression;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Protocol.Hubs;
using RelaxKonOS.Client.Services.Installation;
using RelaxKonOS.Client.Localization;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Developer;
using RelaxKonOS.Client.Services.Modules;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.DesktopRestore;
using RelaxKonOS.Client.Apps.Terminal;
using RelaxKonOS.Client.Services.ServerCenter;
using RelaxKonOS.Client.Apps.AppInstaller.ViewModels;
using RelaxKonOS.Client.Apps.ComponentCenter;
using RelaxKonOS.Client.Services.VirtualSystemDrive;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Deployment;
using RelaxKonOS.ManagedRuntimes.Catalog;
using RelaxKonOS.ServerModules.Packaging;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Protocol.Firewall;
using RelaxKonOS.Protocol.Identity;
using RelaxKonOS.Protocol.ServerCenter;
using RelaxKonOS.Protocol.Tunnels;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Installations;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.Proxy.Mihomo;
using RelaxKonOS.Server.Runtimes;
using RelaxKonOS.Server.Secrets;
using RelaxKonOS.Server.Tunnels;
using RelaxKonOS.Server.WebServer;
using RelaxKonOS.Protocol.Workspace;
using RelaxKonOS.Runtime;
using RelaxKonOS.Server.Certificate;
using ApplicationArchiveExecution = RelaxKonOS.Server.ApplicationDeployments.ApplicationArchiveExecution;
using ApplicationDeploymentOptions = RelaxKonOS.Server.ApplicationDeployments.ApplicationDeploymentOptions;
using ApplicationSourceKind = RelaxKonOS.Protocol.ApplicationDeployments.ApplicationSourceKind;
using ApplicationWorkloadKind = RelaxKonOS.Protocol.ApplicationDeployments.ApplicationWorkloadKind;
using ArchiveDeploymentPlan = RelaxKonOS.Server.ApplicationDeployments.DeploymentPlan;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Git;
using RelaxKonOS.Server.Firewall;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.Storage.Sqlite;

internal static partial class JointDeploymentAcceptance
{
    private sealed class CertificateFixturePrivilege : RelaxKonOS.Server.WebServer.IHostPrivilegeService
    {
        public bool IsAdministrator => true;
    }

    private sealed class CertificateFixtureElevation : IHostElevationSessionStore
    {
        public bool IsGranted(System.Security.Claims.ClaimsPrincipal principal, HostElevationCapability capability, string target) =>
            principal.FindFirst("sub")?.Value == ModuleTestAuthentication.Admin
            && capability == HostElevationCapability.CertificateIssue && target == "certificates/issue";

        public DateTimeOffset Grant(System.Security.Claims.ClaimsPrincipal principal, HostElevationCapability capability,
            string target, bool includeDescendants, string authenticationMethod, string? correlationId = null) =>
            throw new NotSupportedException();

        public void Revoke(System.Security.Claims.ClaimsPrincipal principal) => throw new NotSupportedException();
    }

    private sealed class ProxySubscriptionHttpFixture(byte[] body) : IHttpClientFactory, IProxySettingsReader
    {
        internal int RequestCount { get; private set; }

        public Task<ProxySettingsDto> GetAsync(CancellationToken cancellationToken) =>
            Task.FromResult(ProxySettingsReader.Defaults);

        public HttpClient CreateClient(string name) => name == "ProxySubscriptionDirect"
            ? new HttpClient(new ResponseHandler(this))
            : throw new InvalidOperationException("Unexpected subscription transport.");

        private sealed class ResponseHandler(ProxySubscriptionHttpFixture owner) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (request.RequestUri != new Uri("https://1.1.1.1/subscription"))
                    throw new InvalidOperationException("Unexpected subscription destination.");
                owner.RequestCount++;
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(owner.responseBody) });
            }
        }

        private readonly byte[] responseBody = body;
    }

    private sealed class SquidPublicationHelper : IPrivilegedOperationTransport
    {
        public SquidPublicationReceipt? Receipt { get; set; }
        public SquidLifecycleReceipt? LifecycleReceipt { get; set; }
        public SquidAccountReceipt? AccountReceipt { get; set; }

        public Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request, CancellationToken cancellationToken = default)
        {
            if (request.Operation == PrivilegedOperationKind.SquidLifecycleReceipt)
                return Task.FromResult(new PrivilegedOperationResult(true,
                    OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(LifecycleReceipt))));
            if (request.Operation == PrivilegedOperationKind.SquidAccountReceipt)
                return Task.FromResult(new PrivilegedOperationResult(true,
                    OutputBase64: Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(AccountReceipt))));
            if (request.Operation != PrivilegedOperationKind.SquidConfigurationReceipt)
                throw new InvalidOperationException($"Unexpected Squid fixture request: {request.Operation}");
            return Task.FromResult(new PrivilegedOperationResult(true, SquidPublicationReceipt: Receipt));
        }
    }

    private sealed class SquidPublicationPaths(string stateDirectory) : IProxyPlatformPaths
    {
        public string GetStateDirectory() => stateDirectory;
        public string GetEngineVersionsDirectory(string engineId) => throw new NotSupportedException();
        public string GetEngineDataDirectory(string engineId) => throw new NotSupportedException();
        public string GetProtectedConfigurationDirectory() => throw new NotSupportedException();
        public string GetSanitizedLogDirectory() => throw new NotSupportedException();
    }

    internal static void AddNativeObservationFixture(IServiceCollection services)
    {
        var accounts = new RelaxKonOS.Server.Storage.InMemoryUserRepository();
        var sessions = new RelaxKonOS.Server.Storage.InMemorySessionRepository();
        foreach (var user in new[] { ModuleTestAuthentication.Admin, ModuleTestAuthentication.Observer })
        {
            accounts.Add(new() { Id = Guid.Parse(user), SecurityVersion = 1 });
            sessions.Add(new() { Id = ModuleTestAuthentication.Login(user), UserId = Guid.Parse(user),
                WorkspaceId = ModuleTestAuthentication.Workspace, DeviceId = ModuleTestAuthentication.Device,
                Status = RelaxKonOS.Protocol.Workspace.SessionStatus.Active, AuthenticationMethod = "system" });
        }
        services.AddSingleton<RelaxKonOS.Server.Storage.ISessionRepository>(sessions);
        services.AddSingleton<RelaxKonOS.Server.Storage.IUserRepository>(accounts);
        services.AddSingleton<RelaxKonOS.Server.Identity.SessionValidityService>();
        services.AddSingleton<RelaxKonOS.Server.UserExecution.IUserExecutionContextResolver, NoNativeUserExecution>();
        services.AddScoped<RelaxKonOS.Server.Observations.ObservationScopeFactory>();
    }

    private sealed class NoNativeUserExecution : RelaxKonOS.Server.UserExecution.IUserExecutionContextResolver
    {
        public RelaxKonOS.Server.UserExecution.UserExecutionContext Resolve(System.Security.Claims.ClaimsPrincipal user) => throw new NotSupportedException();
    }

    private sealed class TailscaleReadHelper : IPrivilegedOperationTransport
    {
        private static readonly TailscaleNodeSample Node = new(TailscaleNodeState.Connected, TailscaleServiceState.Running, new string('C', 64),
            new("observed", "1.0", "Running", new("id", "device", "dns", [], true, false), [], TailnetName: "local",
                Account: new("login", "name")), true, false);
        internal int ReadCount { get; private set; }

        public Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (request.Operation != PrivilegedOperationKind.TailscaleObserveNode || request.OperationId is not Guid id || id == Guid.Empty)
                throw new InvalidOperationException("Unexpected Tailscale Helper operation.");
            ReadCount++;
            return Task.FromResult(new PrivilegedOperationResult(true, TailscaleNode: Node));
        }
    }

    private sealed class TestHost(WebApplication app, ModuleManagementStore store) : IAsyncDisposable
    {
        public string Url => app.Urls.Single();
        public IServiceProvider Services => app.Services;

        public static async Task<TestHost> StartAsync(string root, IConfiguration config)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                ContentRootPath = root, EnvironmentName = Environments.Development, Args = [],
            });
            builder.Logging.ClearProviders();
            RelaxKonOS.Server.ApplicationDeployments.ApplicationDeploymentRegistration.AddApplicationDeploymentState(builder.Services);
            builder.Services.AddBackupRecoveryState();
            builder.Services.AddSingleton(DispatchProxy.Create<IDockerEngineService, GitRepositoryAssemblyChecks.RejectTransport>());
            builder.Services.AddSingleton(DispatchProxy.Create<IOutboundProxyHttpClientFactory, GitRepositoryAssemblyChecks.RejectTransport>());
            builder.Configuration.AddConfiguration(config);
            var installed = InstalledModuleCatalog.Load(root);
            var store = new ModuleManagementStore(builder.Configuration, root, installed);
            var modules = RelaxKonOS.Server.Startup.ServerModules.CreateManaged(store.DesiredIds, installed);
            var online = installed.Where(module => modules.IsEnabled(module.Id)).ToArray();
            var hasTunnels = online.Any(module => module.Id == "relaxkonos.tunnels");
            var frpHelperSocket = hasTunnels && OperatingSystem.IsLinux()
                ? Environment.GetEnvironmentVariable("RK_TEST_FRP_HELPER_SOCKET") : null;
            if (frpHelperSocket is { Length: > 0 }
                && Environment.GetEnvironmentVariable("RK_TEST_FRP_HOST_DATA") is { Length: > 0 } frpData)
            {
                var data = new DirectoryInfo(Path.Combine(root, "data"));
                if (!data.Exists)
                    Directory.CreateSymbolicLink(data.FullName, Path.GetFullPath(frpData));
            }
            var context = ServerModuleContext.Create(builder.Configuration, builder.Environment, hasTunnels ? "sqlite" : "memory");
            if (hasTunnels)
            {
                builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(
                    new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));
                builder.Services.AddSingleton<IServerModeResolver>(new ServerModeResolver(builder.Configuration,
                    RelaxKonOS.Server.UserExecution.UserExecutionBackend.Helper));
                builder.Services.AddSingleton<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(
                    Microsoft.AspNetCore.DataProtection.DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(root, "tunnel-keys"))));
                builder.Services.AddDbContext<RelaxKonOsDbContext>(options =>
                    options.UseSqlite($"Data Source={Path.Combine(root, "tunnels-test.sqlite")};Pooling=False"));
                builder.Services.AddScoped<ISecretStore, DataProtectionSecretStore>();
                builder.Services.AddScoped<ITunnelAudit, TunnelAudit>();
                builder.Services.AddScoped<ITunnelService, TunnelService>();
                builder.Services.AddSingleton<ManagedRuntimeOperations>();
                builder.Services.AddSingleton<Func<RelaxKonOS.ServerModule.Tunnels.Contracts.ITunnelExecution>>(services =>
                    () => services.GetRequiredService<RelaxKonOS.ServerModule.Tunnels.Contracts.ITunnelExecution>());
                builder.Services.AddSingleton<ITunnelProvider, FrpTunnelProvider>();
                builder.Services.AddHostedService(services => (FrpTunnelProvider)services.GetRequiredService<ITunnelProvider>());
                builder.Services.AddSingleton(DispatchProxy.Create<IManagedFrpsService, GitRepositoryAssemblyChecks.RejectTransport>());
                builder.Services.AddSingleton<IRuntimeManager, FrpRuntimeManager>();
                builder.Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(new FrpRuntimeOptions()));
                builder.Services.AddSingleton(DispatchProxy.Create<RelaxKonOS.ManagedRuntimes.IPinnedArchiveTransfer, GitRepositoryAssemblyChecks.RejectTransport>());
                builder.Services.AddSingleton(DispatchProxy.Create<RelaxKonOS.Server.ManagedRuntimes.IRuntimeDownloadProxyProvider, GitRepositoryAssemblyChecks.RejectTransport>());
                builder.Services.AddSingleton(DispatchProxy.Create<IHostElevationSessionStore, GitRepositoryAssemblyChecks.RejectTransport>());
            }
            if (online.Any(module => module.Id == RelaxKonOS.Server.Startup.ServerModules.GitId))
            {
                builder.Services.AddSingleton(DispatchProxy.Create<RelaxKonOS.Server.Files.IFileService, GitRepositoryAssemblyChecks.RejectTransport>());
                RelaxKonOS.Server.Startup.ServerModules.CreateManaged(new HashSet<string> { RelaxKonOS.Server.Startup.ServerModules.GitId }, installed).ConfigureServices(builder, context);
                builder.Services.AddSingleton<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(
                    new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider());
                builder.Services.AddDbContextFactory<RelaxKonOsDbContext>(options =>
                    options.UseSqlite($"Data Source={Path.Combine(root, "git-test.sqlite")};Pooling=False"));
                builder.Services.AddSingleton(DispatchProxy.Create<IGitRepositoryHost, GitEngineProbeHost>());
            }
            var hasTailscale = online.Any(module => module.Id == "relaxkonos.tailscale");
            var hasFirewall = online.Any(module => module.Id == RelaxKonOS.Server.Startup.ServerModules.FirewallId);
            if (hasTailscale || hasFirewall) AddNativeObservationFixture(builder.Services);
            if (hasTailscale)
            {
                builder.Services.AddSingleton<IServerModeResolver>(new ServerModeResolver(builder.Configuration,
                    RelaxKonOS.Server.UserExecution.UserExecutionBackend.Helper));
                builder.Services.AddSingleton<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(
                    new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider());
                RelaxKonOS.Server.Startup.ServerModules.CreateManaged(new HashSet<string> { "relaxkonos.tailscale" }, installed).ConfigureServices(builder, context);
                if (!hasTunnels)
                    builder.Services.AddSingleton<IHostElevationSessionStore, NoElevation>();
            }
            if (hasFirewall)
            {
                builder.Services.AddSingleton<IServerModeResolver>(new ServerModeResolver(builder.Configuration,
                    RelaxKonOS.Server.UserExecution.UserExecutionBackend.Helper));
                builder.Services.AddSingleton<IHostElevationSessionStore, NoElevation>();
                RelaxKonOS.Server.Startup.ServerModules.CreateManaged(new HashSet<string> { RelaxKonOS.Server.Startup.ServerModules.FirewallId }, installed).ConfigureServices(builder, context);
            }
            foreach (var module in online.Where(module => module.Id is not (RelaxKonOS.Server.Startup.ServerModules.FirewallId or RelaxKonOS.Server.Startup.ServerModules.GitId or "relaxkonos.tailscale" or RelaxKonOS.Server.Startup.ServerModules.CertificatesId or RelaxKonOS.Server.Startup.ServerModules.DockerId or RelaxKonOS.Server.Startup.ServerModules.WebServerId or RelaxKonOS.Server.Startup.ServerModules.ProxyId or RelaxKonOS.Server.Startup.ServerModules.ApplicationDeploymentsId)))
                module.ConfigureServices(builder, context);
            builder.Services.Configure<RelaxKonOS.Server.Docker.DockerComposeOptions>(options =>
                options.DataDirectory = Path.Combine(root, "docker-compose"));
            builder.Services.AddSingleton<RelaxKonOS.Server.Docker.DockerStackOperationStore>();
            var helperConfigPath = hasTailscale ? Environment.GetEnvironmentVariable("RK_TEST_TAILSCALE_HOST_CONFIG")
                : hasFirewall ? Environment.GetEnvironmentVariable("RK_TEST_FIREWALL_HOST_CONFIG") : null;
            if (frpHelperSocket is { Length: > 0 })
            {
                builder.Services.AddSingleton(new PrivilegedHelperOptions { SocketPath = Path.GetFullPath(frpHelperSocket) });
                builder.Services.AddSingleton<IPrivilegedOperationTransport, UnixSocketPrivilegedOperationTransport>();
            }
            else if (helperConfigPath is { Length: > 0 })
            {
                if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The installed Helper probe requires Windows.");
                using var installedConfig = (ConfigurationRoot)new ConfigurationBuilder().AddJsonFile(Path.GetFullPath(helperConfigPath), optional: false).Build();
                var helperSection = installedConfig.GetRequiredSection("PrivilegedHelper");
                builder.Services.AddSingleton(new PrivilegedHelperOptions
                {
                    PipeName = helperSection["PipeName"] ?? string.Empty,
                    SharedSecret = helperSection["SharedSecret"] ?? string.Empty,
                });
                builder.Services.AddSingleton<IPrivilegedOperationTransport, WindowsNamedPipePrivilegedOperationTransport>();
            }
            else if (hasTailscale)
                builder.Services.AddSingleton<IPrivilegedOperationTransport, TailscaleReadHelper>();
            else if (hasFirewall)
                builder.Services.AddSingleton<IPrivilegedOperationTransport, FirewallResidencyChecks.FirewallTransport>();
            else
                builder.Services.AddSingleton<IPrivilegedOperationTransport, IdleDatabaseHelper>();
            builder.Services.AddSingleton(store);
            builder.Services.AddSingleton(modules);
            builder.Services.AddSingleton(context);
            builder.Services.AddSingleton<ModuleManagementExecutor>();
            builder.Services.AddHostedService(services => services.GetRequiredService<ModuleManagementExecutor>());
            builder.Services.AddAuthentication("module-test").AddScheme<AuthenticationSchemeOptions, ModuleTestAuthentication>("module-test", _ => { });
            builder.Services.AddAuthorization(options =>
            {
                options.AddPolicy(ServerModuleManagementEndpoints.ManagePolicy,
                    policy => policy.RequireAuthenticatedUser().RequireAssertion(user => ServerModuleManagementEndpoints.CanManage(user.User)));
                AuthenticationServiceRegistration.AddWorkspacePolicies(options, (_, _) => true);
            });
            WebApplication? app = null;
            try
            {
                app = builder.Build();
                if (online.Any(module => module.Id == RelaxKonOS.Server.Startup.ServerModules.GitId))
                {
                    await using var database = await app.Services.GetRequiredService<IDbContextFactory<RelaxKonOsDbContext>>().CreateDbContextAsync();
                    await database.Database.EnsureCreatedAsync();
                }
                if (hasTunnels)
                {
                    await using var scope = app.Services.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<RelaxKonOsDbContext>().Database.EnsureCreatedAsync();
                }
                app.UseAuthentication();
                app.UseAuthorization();
                app.MapGet(ServerApiRoutes.Modules, async (HttpContext http, CancellationToken ct) => Results.Ok(
                    (await modules.DescribeAsync(http.RequestServices, context, ct))
                        .Select(module => ServerModuleManagementEndpoints.ForActor(module, http.User)))).RequireAuthorization();
                app.MapGet("/fixture-core", () => "ready");
                app.MapServerModuleManagementEndpoints();
                foreach (var module in online.Where(module => module.Id is not (RelaxKonOS.Server.Startup.ServerModules.CertificatesId or RelaxKonOS.Server.Startup.ServerModules.DockerId or RelaxKonOS.Server.Startup.ServerModules.WebServerId or RelaxKonOS.Server.Startup.ServerModules.ProxyId or RelaxKonOS.Server.Startup.ServerModules.ApplicationDeploymentsId))) module.MapEndpoints(app, context);
                app.Urls.Add("http://127.0.0.1:0");
                await app.StartAsync();
                store.VerifyStartup(modules.EnabledIds);
                ModulePackageOperationStore.VerifyStartup(root, InstalledModuleStore.Read(root),
                    store.ProcessGeneration, DateTimeOffset.UtcNow);
                return new(app, store);
            }
            catch
            {
                try { if (app is not null) await app.DisposeAsync(); }
                finally { store.Dispose(); }
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            await app.StopAsync();
            await app.DisposeAsync();
            store.Dispose();
        }
    }

    public class GitEngineProbeHost : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) => targetMethod?.Name switch
        {
            nameof(IGitRepositoryHost.RequireCurrentAsync) => Task.CompletedTask,
            "get_UsesHelper" => false,
            "get_CurrentUserId" or "get_ConsoleScope" => null,
            "IsPathWithin" when args is [string root, string candidate] => RelaxKonOS.Server.PathSafety.IsWithin(root, candidate),
            _ => throw new NotSupportedException("Only local Git worktree operations are supported."),
        };
    }

    private sealed class FixtureHttpFactory(byte[] signedArchive) : IHttpClientFactory, IDisposable
    {
        private readonly ArchiveUploadHandler handler = new(signedArchive);
        private HttpClient? http;
        public IReadOnlyList<string> EnablePreviewKeys => handler.EnablePreviewKeys;
        public int SubmittedEnableApplies => handler.SubmittedEnableApplies;
        public int Requests => handler.Requests;
        public bool SubstituteReceiptRelease { get => handler.SubstituteReceiptRelease; set => handler.SubstituteReceiptRelease = value; }
        public bool SubstituteHealthVersion { get => handler.SubstituteHealthVersion; set => handler.SubstituteHealthVersion = value; }
        public bool SubstituteBlockedHealth { get => handler.SubstituteBlockedHealth; set => handler.SubstituteBlockedHealth = value; }
        public Func<bool>? BlockHealthWhen { set => handler.BlockHealthWhen = value; }
        public bool HideEffectiveVersion { get => handler.HideEffectiveVersion; set => handler.HideEffectiveVersion = value; }
        public bool SubstituteInventoryDigest { get => handler.SubstituteInventoryDigest; set => handler.SubstituteInventoryDigest = value; }
        public bool SubstituteFailedPackage { get => handler.SubstituteFailedPackage; set => handler.SubstituteFailedPackage = value; }
        public string? SubstituteServerIdentity { set => handler.SubstituteServerIdentity = value; }
        public bool SubstituteInstalledDigest { get => handler.SubstituteInstalledDigest; set => handler.SubstituteInstalledDigest = value; }
        public bool SubstituteInstalledManifest { set => handler.SubstituteInstalledManifest = value; }
        public void SubstituteActivationReleaseAfterSnapshot(string? module)
        {
            handler.ActivationReleaseModule = module;
            handler.ActivationInstalledReads = 0;
        }
        public string? SubstituteInventorySource { set => handler.SubstituteInventorySource = value; }
        public string? FaultedModule { get => handler.FaultedModule; set => handler.FaultedModule = value; }
        public bool SubstituteCapabilities { get => handler.SubstituteCapabilities; set => handler.SubstituteCapabilities = value; }
        public string ObservedCapabilityVersion { set => handler.ObservedCapabilityVersion = value; }
        public Action? BeforeNextClient { get; set; }
        public Func<Task>? BeforeNextRequest { set => handler.BeforeNextRequest = value; }
        public Task HoldNextEnableApply()
        {
            handler.EnableEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return handler.EnableEntered.Task;
        }
        public void DropNextEnableResponse() => handler.DropEnableResponse = true;
        public void ChangeSecondCatalogRevision() => handler.CatalogReadsUntilChange = 2;
        public bool AlterEnablePreview { set => handler.AlterEnablePreview = value; }
        public bool SubstituteEnabledReceipt { set => handler.SubstituteEnabledReceipt = value; }
        public Guid? SubstitutePlanManifest { set => handler.SubstitutePlanManifest = value; }
        public void SubstituteActivationDigestAfterSnapshot(string? moduleId)
        {
            handler.ActivationDigestModule = moduleId;
            handler.ActivationInventoryReads = 0;
        }
        public bool DropDependencyReply { set => handler.DropDependencyReply = value; }
        public bool ExpirePackageApply { set => handler.ExpirePackageApply = value; }
        public bool DropPackageApplyReply { set => handler.DropPackageApplyReply = value; }
        public bool SubstituteAppliedPublisher { set => handler.SubstituteAppliedPublisher = value; }
        public string? HideStoreModule { set => handler.HideStoreModule = value; }
        public string? IncompatibleDependencyModule { set => handler.IncompatibleDependencyModule = value; }
        public bool BlockDependencyRelease { set => handler.BlockDependencyRelease = value; }
        public HttpClient CreateClient(string name)
        {
            var before = BeforeNextClient;
            BeforeNextClient = null;
            before?.Invoke();
            return http ??= new(handler);
        }
        public void Dispose() => http?.Dispose();
    }

    // Use the real server staging endpoint in place of the external HTTPS artifact host.
    private sealed class ArchiveUploadHandler(byte[] signedArchive) : DelegatingHandler(new HttpClientHandler { UseProxy = false })
    {
        public List<string> EnablePreviewKeys { get; } = [];
        public TaskCompletionSource? EnableEntered { get; set; }
        public bool DropEnableResponse { get; set; }
        public int CatalogReadsUntilChange { get; set; }
        public bool AlterEnablePreview { get; set; }
        public bool SubstituteEnabledReceipt { get; set; }
        public Guid? SubstitutePlanManifest { get; set; }
        public string? ActivationDigestModule { get; set; }
        public int ActivationInventoryReads { get; set; }
        public bool DropDependencyReply { get; set; }
        public bool ExpirePackageApply { get; set; }
        public bool DropPackageApplyReply { get; set; }
        public bool SubstituteAppliedPublisher { get; set; }
        public string? HideStoreModule { get; set; }
        public string? IncompatibleDependencyModule { get; set; }
        public bool BlockDependencyRelease { get; set; }
        public bool SubstituteReceiptRelease { get; set; }
        public bool SubstituteHealthVersion { get; set; }
        public bool SubstituteBlockedHealth { get; set; }
        public Func<bool>? BlockHealthWhen { get; set; }
        public bool HideEffectiveVersion { get; set; }
        public bool SubstituteInventoryDigest { get; set; }
        public bool SubstituteFailedPackage { get; set; }
        public string? SubstituteServerIdentity { get; set; }
        public bool SubstituteInstalledDigest { get; set; }
        public bool SubstituteInstalledManifest { get; set; }
        public string? ActivationReleaseModule { get; set; }
        public int ActivationInstalledReads { get; set; }
        public string? SubstituteInventorySource { get; set; }
        public int SubmittedEnableApplies { get; private set; }
        public int Requests { get; private set; }
        public string? FaultedModule { get; set; }
        public bool SubstituteCapabilities { get; set; }
        public string ObservedCapabilityVersion { get; set; } = "2";
        public Func<Task>? BeforeNextRequest { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            var before = BeforeNextRequest;
            BeforeNextRequest = null;
            if (before is not null) await before();
            request.Headers.Add("test-user", ModuleTestAuthentication.Admin);
            var path = request.RequestUri?.AbsolutePath;
            if (SubstitutePlanManifest is { } planId && request.Method == HttpMethod.Get
                && path == ServerModuleManagementRoutes.PackagePlan.Replace("{planId:guid}", planId.ToString()))
            {
                using var response = await base.SendAsync(request, cancellationToken);
                response.EnsureSuccessStatusCode();
                var plan = (await response.Content.ReadFromJsonAsync<ServerModulePackagePlanDto>(RelaxKonOsJsonOptions.Default, cancellationToken))!;
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(plan with { ManifestSha256 = new string('0', 64) }, options: RelaxKonOsJsonOptions.Default),
                };
            }
            if (CatalogReadsUntilChange > 0 && request.Method == HttpMethod.Get
                && path == ServerModuleManagementRoutes.ModuleStoreSources && --CatalogReadsUntilChange == 0)
            {
                using var response = await base.SendAsync(request, cancellationToken);
                response.EnsureSuccessStatusCode();
                var page = (await response.Content.ReadFromJsonAsync<ServerModuleStoreSourcePageDto>(RelaxKonOsJsonOptions.Default, cancellationToken))!;
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(page with { CatalogRevision = new string('0', 32) }, options: RelaxKonOsJsonOptions.Default),
                };
            }
            if (HideStoreModule is { } hiddenModule && request.Method == HttpMethod.Get && path == ServerModuleManagementRoutes.ModuleStoreSearch)
            {
                using var response = await base.SendAsync(request, cancellationToken);
                response.EnsureSuccessStatusCode();
                var page = (await response.Content.ReadFromJsonAsync<ServerModuleStorePageDto>(RelaxKonOsJsonOptions.Default, cancellationToken))!;
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(page with { Items = page.Items.Where(item => item.ModuleId != hiddenModule).ToArray() },
                        options: RelaxKonOsJsonOptions.Default),
                };
            }
            if (request.Method == HttpMethod.Post
                && path is not null && path.StartsWith(ServerModuleManagementRoutes.PackagePlans + "/", StringComparison.Ordinal)
                && path.EndsWith("/apply", StringComparison.Ordinal))
            {
                if (ExpirePackageApply)
                {
                    ExpirePackageApply = false;
                    return new HttpResponseMessage(System.Net.HttpStatusCode.Conflict)
                    {
                        Content = JsonContent.Create(new { problemCode = "module-package-plan-expired" }),
                    };
                }
                if (DropPackageApplyReply)
                {
                    DropPackageApplyReply = false;
                    using var response = await base.SendAsync(request, cancellationToken);
                    response.EnsureSuccessStatusCode();
                    throw new HttpRequestException("fixture-package-apply-response-lost");
                }
                if (SubstituteAppliedPublisher)
                {
                    SubstituteAppliedPublisher = false;
                    using var response = await base.SendAsync(request, cancellationToken);
                    response.EnsureSuccessStatusCode();
                    var result = (await response.Content.ReadFromJsonAsync<ServerModulePackageInstallResultDto>(
                        RelaxKonOsJsonOptions.Default, cancellationToken))!;
                    return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                    {
                        Content = JsonContent.Create(result with { Record = result.Record with { PublisherId = "other-publisher" } },
                            options: RelaxKonOsJsonOptions.Default),
                    };
                }
            }
            if (path?.StartsWith(ServerModuleManagementRoutes.DesktopDependencies + "/", StringComparison.Ordinal) == true)
            {
                if (request.Method == HttpMethod.Delete && BlockDependencyRelease)
                    throw new HttpRequestException("fixture-dependency-release-unreachable");
                if (request.Method == HttpMethod.Put && DropDependencyReply)
                {
                    DropDependencyReply = false;
                    using var applied = await base.SendAsync(request, cancellationToken);
                    applied.EnsureSuccessStatusCode();
                    throw new HttpRequestException("fixture-dependency-reply-lost");
                }
            }
            var installedRead = request.Method == HttpMethod.Get && path == ServerModuleManagementRoutes.InstalledPackages;
            var alterActivationRelease = installedRead && ActivationReleaseModule is not null && ++ActivationInstalledReads > 1;
            if (installedRead && (SubstituteInstalledDigest || SubstituteInstalledManifest || alterActivationRelease))
            {
                using var response = await base.SendAsync(request, cancellationToken);
                response.EnsureSuccessStatusCode();
                var page = (await response.Content.ReadFromJsonAsync<ServerInstalledModulePageDto>(
                    RelaxKonOsJsonOptions.Default, cancellationToken))!;
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(page with
                    {
                        Items = page.Items.Select(item => alterActivationRelease && item.ModuleId == ActivationReleaseModule
                            ? item with { ReleaseId = "replacement-release" }
                            : item.ModuleId == ModuleId
                            ? item with
                            {
                                ArtifactSha256 = SubstituteInstalledDigest ? new string('0', 64) : item.ArtifactSha256,
                                ManifestSha256 = SubstituteInstalledManifest ? new string('0', 64) : item.ManifestSha256,
                            } : item).ToArray(),
                    }, options: RelaxKonOsJsonOptions.Default),
                };
            }
            var blockedHealth = request.Method == HttpMethod.Get && path == ServerModuleManagementRoutes.ModuleHealth
                && (SubstituteBlockedHealth || BlockHealthWhen?.Invoke() == true);
            if ((SubstituteHealthVersion || blockedHealth)
                && request.Method == HttpMethod.Get && path == ServerModuleManagementRoutes.ModuleHealth)
            {
                using var response = await base.SendAsync(request, cancellationToken);
                response.EnsureSuccessStatusCode();
                var report = (await response.Content.ReadFromJsonAsync<ServerModuleHealthPageDto>(
                    RelaxKonOsJsonOptions.Default, cancellationToken))!;
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(report with
                    {
                        Healthy = report.Healthy && !blockedHealth,
                        Modules = report.Modules.Select(item => item.ModuleId != ModuleId ? item
                            : blockedHealth ? item with
                            {
                                Status = "blocked", ProblemCode = "module-host-code-trust-required", Version = null,
                            }
                            : item with { Version = "9.0.0" }).ToArray(),
                    }, options: RelaxKonOsJsonOptions.Default),
                };
            }
            if ((SubstituteReceiptRelease || SubstituteFailedPackage) && request.Method == HttpMethod.Get
                && path?.StartsWith(ServerModuleManagementRoutes.PackageOperations + "/", StringComparison.Ordinal) == true)
            {
                using var response = await base.SendAsync(request, cancellationToken);
                response.EnsureSuccessStatusCode();
                var receipt = await response.Content.ReadFromJsonAsync<ServerPackageOperationDto>(
                    RelaxKonOsJsonOptions.Default, cancellationToken);
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(SubstituteFailedPackage
                        ? receipt! with { State = "Failed", ProblemCode = "fixture-package-failure" }
                        : receipt! with { ReleaseId = "other-release" }, options: RelaxKonOsJsonOptions.Default),
                };
            }
            var alterActivationDigest = request.Method == HttpMethod.Get && path == ServerApiRoutes.Modules
                && ActivationDigestModule is not null && ++ActivationInventoryReads > 1;
            if (request.Method == HttpMethod.Get && path == ServerApiRoutes.Modules
                && (FaultedModule is not null || HideEffectiveVersion || SubstituteCapabilities || SubstituteInventoryDigest
                    || SubstituteServerIdentity is not null || IncompatibleDependencyModule is not null || alterActivationDigest
                    || SubstituteInventorySource is not null))
            {
                using var response = await base.SendAsync(request, cancellationToken);
                response.EnsureSuccessStatusCode();
                var modules = await response.Content.ReadFromJsonAsync<ServerModuleDto[]>(RelaxKonOsJsonOptions.Default, cancellationToken);
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(modules!.Select(module => SubstituteServerIdentity is { } identity
                        ? module with { ServiceId = identity }
                        : module.Id == FaultedModule
                        ? module with { Residency = new("faulted", false, "KeepLoaded", 0, 0, null, null, null, "fixture", null) }
                        : HideEffectiveVersion && module.Id == ModuleId ? module with { EffectiveVersion = null }
                        : SubstituteInventorySource is { } source && module.Id == ModuleId ? module with { SourceId = source }
                        : SubstituteCapabilities && module.Id == ModuleId ? module with { Capabilities = ["fixture.changed"], CapabilityContractVersions =
                            new Dictionary<string, string> { ["fixture.changed"] = ObservedCapabilityVersion } }
                        : SubstituteInventoryDigest && module.Id == ModuleId ? module with { ArtifactDigest = new string('0', 64) }
                        : alterActivationDigest && module.Id == ActivationDigestModule ? module with { ArtifactDigest = new string('0', 64) }
                        : module.Id == IncompatibleDependencyModule ? module with { Dependencies = [.. module.Dependencies.Select(dependency =>
                            dependency with { MinimumVersion = "9999.0.0", MaximumVersionExclusive = "10000.0.0" })] }
                        : module).ToArray(), options: RelaxKonOsJsonOptions.Default),
                };
            }
            if (request.Method == HttpMethod.Post && path == ServerModuleManagementRoutes.Plans)
            {
                var plan = await request.Content!.ReadFromJsonAsync<ServerModulePlanRequest>(
                    RelaxKonOsJsonOptions.Default, cancellationToken);
                if (plan?.Action == ServerModuleAction.Enable) EnablePreviewKeys.Add(plan.IdempotencyKey);
                if (AlterEnablePreview && plan?.Action == ServerModuleAction.Enable)
                {
                    AlterEnablePreview = false;
                    using var response = await base.SendAsync(request, cancellationToken);
                    response.EnsureSuccessStatusCode();
                    var preview = (await response.Content.ReadFromJsonAsync<ServerModulePlanDto>(RelaxKonOsJsonOptions.Default, cancellationToken))!;
                    return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                    {
                        Content = JsonContent.Create(preview with { Removed = [RelaxKonOS.Server.Startup.ServerModules.CertificatesId] }, options: RelaxKonOsJsonOptions.Default),
                    };
                }
            }
            if (request.Method == HttpMethod.Post
                && path?.StartsWith(ServerModuleManagementRoutes.Plans + "/", StringComparison.Ordinal) == true
                && path.EndsWith("/apply", StringComparison.Ordinal))
            {
                if (EnableEntered is { } entered)
                {
                    EnableEntered = null;
                    entered.SetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }
                var drop = DropEnableResponse;
                DropEnableResponse = false;
                SubmittedEnableApplies++;
                var applied = await base.SendAsync(request, cancellationToken);
                if (SubstituteEnabledReceipt)
                {
                    SubstituteEnabledReceipt = false;
                    using (applied)
                    {
                        applied.EnsureSuccessStatusCode();
                        var receipt = (await applied.Content.ReadFromJsonAsync<ServerModuleOperationDto>(
                            RelaxKonOsJsonOptions.Default, cancellationToken))!;
                        return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                        {
                            Content = JsonContent.Create(receipt with { EnabledModuleIds = [] }, options: RelaxKonOsJsonOptions.Default),
                        };
                    }
                }
                if (!drop) return applied;
                using (applied) applied.EnsureSuccessStatusCode();
                throw new HttpRequestException("fixture-enable-apply-interrupted");
            }
            if (request.RequestUri?.AbsolutePath != ServerModuleManagementRoutes.ModuleStoreDownload)
                return await base.SendAsync(request, cancellationToken);
            using var upload = new HttpRequestMessage(HttpMethod.Post, new Uri(request.RequestUri, ServerModuleManagementRoutes.PackageUpload));
            upload.Headers.Add("test-user", ModuleTestAuthentication.Admin);
            upload.Content = new ByteArrayContent(signedArchive);
            return await base.SendAsync(upload, cancellationToken);
        }
    }

    public class SessionProxy : DispatchProxy
    {
        public Guid AccountId { get; set; } = Guid.Parse(ModuleTestAuthentication.Admin);
        private SessionDto login = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), default, default,
            SessionStatus.Active, Guid.Parse(ModuleTestAuthentication.Admin), "test", default);
        private string url = "";
        public bool Online { get; set; } = true;
        public bool KeepDisconnectedIdentity { get; set; }
        public string ConnectionIdentity { get; set; } = "local-joint-test";
        public string Url
        {
            get => url;
            set
            {
                url = value;
                login = login with { Id = Guid.NewGuid() };
            }
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            "get_State" => Online ? AuthSessionState.Authenticated : AuthSessionState.Unauthenticated,
            "get_ServiceId" => Online || KeepDisconnectedIdentity ? ConnectionIdentity : null,
            "get_EffectiveBaseUrl" => Url,
            "get_CurrentSession" => Online || KeepDisconnectedIdentity ? login : null,
            "get_CurrentUser" => Online || KeepDisconnectedIdentity
                ? new UserDto(AccountId, "controller", HostPlatformKind.Windows, "fixture", default, null) : null,
            "get_CurrentServer" or "get_CurrentWorkspace" or "get_CurrentDevice" or "get_ExecutionEligibility" or "get_Tokens" => null,
            "get_AssignedRole" => RelaxKonOS.Protocol.Workspace.DeviceRole.Controller,
            "add_StateChanged" or "remove_StateChanged" => null,
            _ => throw new NotSupportedException(method?.Name),
        };
    }

    public class PermissionProxy : DispatchProxy
    {
        public string? GrantedApp { get; set; }
        public string? GrantedPermission { get; set; }

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            "Clear" => null,
            "GetRevision" => 0L,
            "GetStatus" when args?[0] is AppId id && id.Value == GrantedApp => GrantedPermission is null || Equals(args[1], GrantedPermission)
                ? RelaxKonOS.AppSDK.AppPermissionStatus.Granted : RelaxKonOS.AppSDK.AppPermissionStatus.Denied,
            "IsGranted" when args?[0] is AppId id && id.Value == GrantedApp => GrantedPermission is null || Equals(args[1], GrantedPermission),
            _ => throw new NotSupportedException(method?.Name),
        };
    }

    private sealed class Diagnostics : RelaxKonOS.AppSDK.IAppActivationDiagnostics
    {
        public void Record(string message) => Console.WriteLine(message);
    }
}
