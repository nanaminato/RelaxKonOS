extern alias modulehelper;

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
    public static void RunLiveDatabases(string server, string archive, string state, string phase) =>
        RunWithDispatcher(() => RunLiveAsync(new Uri(server), Path.GetFullPath(archive), Path.GetFullPath(state), phase, RelaxKonOS.Server.Startup.ServerModules.DatabaseId));

    public static void RunLiveExternalModule(string server, string archive, string state, string phase, string moduleId,
        bool installCertificates = false) =>
        RunWithDispatcher(() => RunLiveAsync(new Uri(server), Path.GetFullPath(archive), Path.GetFullPath(state), phase, moduleId,
            installCertificates: installCertificates));

    public static void RunLiveGit(string server, string archive, string state, string phase, string repository) =>
        RunWithDispatcher(() => RunLiveAsync(new Uri(server), Path.GetFullPath(archive), Path.GetFullPath(state), phase,
            RelaxKonOS.Server.Startup.ServerModules.GitId, repository));

    private static async Task RunLiveAsync(Uri server, string archive, string state, string phase, string moduleId,
        string? repository = null, bool installCertificates = false)
    {
        var externalLayout = moduleId is RelaxKonOS.Server.Startup.ServerModules.ApplicationDeploymentsId or RelaxKonOS.Server.Startup.ServerModules.GitId or RelaxKonOS.Server.Startup.ServerModules.DockerId
            or RelaxKonOS.Server.Startup.ServerModules.CertificatesId or RelaxKonOS.Server.Startup.ServerModules.WebServerId or RelaxKonOS.Server.Startup.ServerModules.ProxyId or RelaxKonOS.Server.Startup.ServerModules.FirewallId
            or RelaxKonOS.Server.Startup.Modules.TailscaleModule.ModuleId or RelaxKonOS.Server.Startup.Modules.TunnelsModule.ModuleId;
        var appId = moduleId switch
        {
            RelaxKonOS.Server.Startup.ServerModules.WebServerId => "relaxkonos.webservers",
            RelaxKonOS.Server.Startup.ServerModules.SystemPerformanceId => "relaxkonos.taskmanager",
            RelaxKonOS.Server.Startup.ServerModules.ProxyId when Path.GetFileName(archive) == "relaxkonos.proxy-server.roapp" => "relaxkonos.proxy-server",
            _ => moduleId,
        };
        if (server.Scheme != "http" || server.Host != "127.0.0.1" || server.PathAndQuery != "/"
            || server.UserInfo.Length != 0 || server.Fragment.Length != 0 || phase is not ("start" or "enable" or "resume" or "reuse" or "uninstall" or "remove")
            || phase == "remove" && !externalLayout)
            throw new ArgumentException("Expected a loopback Server and a supported acceptance phase.");
        var username = Environment.GetEnvironmentVariable("RK_JOINT_FIXTURE_USER");
        var password = Environment.GetEnvironmentVariable("RK_JOINT_FIXTURE_PASSWORD");
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password))
            throw new InvalidOperationException("Provide the dedicated fixture login.");
        using var loginHttp = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false });
        var auth = new AuthSession(new RelaxKonOsClient(loginHttp), null!, null!);
        var platform = OperatingSystem.IsWindows() ? ClientPlatformKind.Windows : ClientPlatformKind.Linux;
        await auth.LoginAsync(ServerConnectionIdentityRules.Direct(server.AbsoluteUri),
            new(username, password, platform, moduleId + "-joint-acceptance", "0.3.0"), false, false);
        using var moduleHttp = new HttpClient(new AuthenticatedHttpHandler(auth)
        {
            InnerHandler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false },
        });
        using var services = new ServiceCollection().BuildServiceProvider();
        using var trust = new ComponentCatalogSourceStore(Path.Combine(state, "trust"), "live-joint-fixture");
        var windows = new RelaxKonOS.WindowManager.WindowManager();
        var applications = new ApplicationManager(windows, services);
        var drive = new VirtualSystemDrive(Path.Combine(state, "drive"));
        var permissions = DispatchProxy.Create<IAppPermissionManager, PermissionProxy>();
        var factory = new LiveHttpFactory(moduleHttp);
        var devicePreferences = new DesktopDevicePreferences(Path.Combine(state, "terminal-device.json"));
        ExternalAppContextFactory? appContext = null;
        ServiceProvider? fixtureLocalization = null;
        var verifyProxyServerWindow = appId == "relaxkonos.proxy-server" && phase == "resume";
        var publishProxyServer = appId == "relaxkonos.proxy-server" && Environment.GetEnvironmentVariable("RK_TEST_PROXY_SERVER_PUBLISH") == "1";
        var proxyPublicationEvidence = Path.Combine(state, "proxy-tls-evidence.json");
        if (moduleId == RelaxKonOS.Server.Startup.ServerModules.TerminalId || verifyProxyServerWindow)
        {
            windows.Attach(new Avalonia.Controls.Canvas { Width = 1000, Height = 720 });
            devicePreferences.Update(current => current with { TerminalVtEngine = "Native" });
            var settings = new ShellSettings(null!);
            var ssh = new SshDesktopSession(null!, settings);
            var localization = new LocalizationService(settings, ssh);
            var permissionFixture = (PermissionProxy)(object)permissions;
            if (verifyProxyServerWindow)
            {
                permissionFixture.GrantedApp = appId;
                if (!publishProxyServer) permissionFixture.GrantedPermission = AppPermissions.ServerProxyServerRead;
            }
            var proxyServer = verifyProxyServerWindow
                ? new RelaxKonOS.Client.Apps.ProxyServer.RemoteProxyServerClient(moduleHttp, auth) : null;
            fixtureLocalization = new ServiceCollection().AddSingleton(localization).BuildServiceProvider();
            typeof(RelaxKonOS.Client.App).GetProperty(nameof(RelaxKonOS.Client.App.Services))!.SetValue(null, fixtureLocalization);
            appContext = new ExternalAppContextFactory(permissions,
                verifyProxyServerWindow ? new AppPermissionRequestService(applications, permissions, windows, localization) : null!, localization,
                settings, null!, auth, null!, windows, null!, null!, ssh, null!, new SettingsNavigationService(applications),
                null!, null!, applications, new UsageMemoryStore(Path.Combine(state, "usage-memory.json")), null!,
                null!, null!, null!, devicePreferences: devicePreferences,
                createProxyServerClient: proxyServer is null ? null : () => proxyServer);
        }
        using var fixtureLocalizationLifetime = fixtureLocalization;
        var packages = new DeveloperPackageManager(applications, appContext!, windows, permissions, new Diagnostics(), drive,
            Path.GetDirectoryName(archive)!, moduleHttp: factory, moduleSession: auth);
        await packages.LoadInstalledAsync();
        var moduleClient = new ServerModuleManagementClient(moduleHttp, auth);
        if (phase == "remove")
        {
            var inventory = await moduleClient.ReadAsync();
            var stopped = inventory.Single(item => item.Id == moduleId);
            Require(stopped is { Packaging: "independent", InstalledVersion: not null, EffectiveEnabled: false, DesiredEnabled: false },
                "the signed module has stopped before online removal");
            var removal = await moduleClient.PreviewAsync(new(stopped.ServiceId!, ServerModuleAction.Remove, [moduleId],
                [.. inventory.Where(item => item.DesiredEnabled).Select(item => item.Id)], stopped.DesiredRevision!, $"remove-signed-module-{moduleId}"));
            Require(removal.BlockedBy.Count == 0 && !removal.RestartRequired, "removing the stopped package requires no restart");
            Require((await moduleClient.ApplyAsync(removal.PlanId)).State == ServerModuleOperationState.Succeeded,
                "the real server removes the signed execution package online");
            var absent = (await moduleClient.ReadAsync()).Single(item => item.Id == moduleId);
            Require(absent is { Packaging: "independent", InstalledVersion: null, EffectiveEnabled: false, DesiredEnabled: false }
                && absent.AllowedActions?.Single(action => action.Action == ServerModuleAction.Enable) is { Allowed: false },
                "the external module returns to its uninstalled state after removal");
            if (publishProxyServer)
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                var evidence = JsonSerializer.Deserialize<ProxyTlsEvidence>(await File.ReadAllTextAsync(proxyPublicationEvidence, deadline.Token))
                    ?? throw new InvalidOperationException("Expected evidence of a TLS listener published by the installed window.");
                using var healthy = await loginHttp.GetAsync(new Uri(server, "/healthz"), deadline.Token);
                using var removedRoute = await moduleHttp.GetAsync(new Uri(server, RelaxKonOS.Protocol.ProxyServer.ProxyServerRoutes.Configuration), deadline.Token);
                Require(healthy.IsSuccessStatusCode && removedRoute.StatusCode == System.Net.HttpStatusCode.NotFound,
                    "Core stays healthy and withdraws the Proxy Server management route after online removal");
                await VerifyProxyTlsAsync(evidence, deadline.Token);
                Console.WriteLine("PASS: the desktop-published TLS listener retains its exact certificate after online module removal.");
            }
            return;
        }
        if (phase == "uninstall")
        {
            Require(await packages.UninstallAsync(appId) && !applications.IsRegistered(new AppId(appId)),
                $"the desktop uninstalls its own {appId} application");
            if (externalLayout)
            {
                var disable = await PreviewDisableAsync($"disable-after-desktop-uninstall-{moduleId}");
                Require(disable.BlockedBy.Count == 0 && disable.RestartRequired,
                    "uninstalling the desktop app releases the managed disable blocker");
                Require((await moduleClient.ApplyAsync(disable.PlanId)).State == ServerModuleOperationState.AwaitingRestart,
                    "the Core persists the disabled state for the next restart");
            }
            return;
        }
        var installer = new AppPackageInstallerService(packages, null!, trust);
        var deployment = new JointAppDeploymentService(factory, auth, installer, packages,
            applications, new FileDeploymentJournal(Path.Combine(state, "journal")));
        var candidate = await installer.InspectLocalAsync(archive);
        Require(candidate.Manifest.Id == appId, $"the fixture uses the {appId} desktop package");
        if (moduleId == RelaxKonOS.Server.Startup.ServerModules.GitId && phase == "reuse")
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(repository);
            var review = await deployment.PrepareAsync(candidate, [], default);
            Require(review.Plan.PreparedSteps.IsEmpty && review.Plan.OrderedReleases.Any(release =>
                    release.Package.Kind == DeploymentPackageKind.ServerModule && release.Package.Id == moduleId
                    && release.Satisfied && release.Capabilities.GetValueOrDefault(ServerCapabilities.Git) == RelaxKonOS.Protocol.Git.GitApiRoutes.CapabilityContractVersion),
                "Project Editor reuses the running Git module with its declared contract version");
            var installedGit = await deployment.ExecuteAsync(review, default);
            Require(installedGit.Id == moduleId && applications.IsRegistered(new AppId(appId)),
                "the desktop registers Project Editor after checking the live Git module");
            await VerifyGitRepositoryAsync();
            return;
        }

        async Task VerifyGitRepositoryAsync()
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(repository);
            var git = new RelaxKonOS.Client.Apps.Git.RemoteGitClient(loginHttp, auth);
            var tree = (await git.ResolveWorktreeAsync(new(repository))).Worktree ?? throw new IOException("Cannot resolve joint worktree");
            const string remoteName = "fixture-acceptance";
            Require((await git.ListRemotesAsync(tree.WorktreeRef)).Items.SingleOrDefault(remote => remote.Name == remoteName)
                    is { } remote && (remote.PushUrl ?? remote.FetchUrl) == repository + ".git",
                "the fixture push target is the dedicated local bare repository");
            var before = await git.GetGraphAsync(tree.WorktreeRef);
            var beforeStatus = await git.GetStatusAsync(tree.WorktreeRef);
            Require(before is [{ IsHead: true }] && beforeStatus.Staged.Select(item => item.Path).SequenceEqual(["staged.txt"])
                && beforeStatus.Untracked.Select(item => item.Path).SequenceEqual(["draft.txt"]),
                "the fixture starts with one Git commit and the isolated staged and untracked files");
            var commit = await git.CommitAsync(tree.WorktreeRef, new(beforeStatus.Review(["draft.txt"]), "Project Editor fixture commit", ["draft.txt"]));
            Require(commit is { Success: true, Operation: "commit" }, "the desktop Git client commits the selected file");
            var after = await git.GetGraphAsync(tree.WorktreeRef);
            var status = await git.GetStatusAsync(tree.WorktreeRef);
            Require(after is [var head, var parent] && head.IsHead && parent.Sha == before[0].Sha
                && head.Parents.SequenceEqual([parent.Sha])
                && status.Staged.Select(item => item.Path).SequenceEqual(["staged.txt"])
                && status.Untracked.All(item => item.Path != "draft.txt"),
                "the commit advances HEAD and leaves unrelated staged work intact");
            var pushPreview = await git.GetPushPreviewAsync(tree.WorktreeRef, "main", remoteName, "fixture-verified");
            var push = await git.PushAsync(tree.WorktreeRef, new(pushPreview.Revision, SaveCredentials: false, LocalBranch: "main",
                Remote: remoteName, RemoteBranch: "fixture-verified"));
            Require(push is { Success: true, Operation: "push", RequiresCredentials: false },
                "the desktop Git client pushes the selected branch to the isolated bare repository");
        }
        if (moduleId == RelaxKonOS.Server.Startup.ServerModules.TerminalId && phase is "start" or "enable" or "resume")
        {
            await VerifyTerminalCatalogReviewAsync(windows, installer, deployment, candidate, phase);
            Require(applications.IsRegistered(new AppId(appId)) == (phase == "resume"),
                "the catalog review registers Terminal only after the signed module is running");
            if (phase == "resume")
                await VerifyTerminalSessionRecoveryAsync(server, auth,
                    new TerminalDesktopRestoreParticipant(packages, applications, devicePreferences), windows);
            return;
        }
        if (phase == "start")
        {
            if (externalLayout)
            {
                var inventory = await moduleClient.ReadAsync();
                var missing = inventory.Single(module => module.Id == moduleId);
                Require(missing is { Packaging: "independent", InstalledVersion: null, DesiredEnabled: false }
                    && missing.AllowedActions?.Single(action => action.Action == ServerModuleAction.Enable) is { Allowed: false },
                    "the external Core inventory shows an uninstalled module and blocks premature enable");
                var enable = new ServerModulePlanRequest(missing.ServiceId!, ServerModuleAction.Enable, [moduleId],
                    [.. inventory.Where(module => module.DesiredEnabled).Select(module => module.Id), moduleId],
                    missing.DesiredRevision!, $"enable-before-signed-install-{moduleId}");
                var blocked = await moduleClient.PreviewAsync(enable);
                Require(blocked.BlockedBy.Any(blocker => blocker.ModuleId == moduleId && blocker.ProblemCode == "module-package-install-required"),
                    "the real managed enable plan requires the signed execution package");
            }
            var optionalModule = moduleId is RelaxKonOS.Server.Startup.ServerModules.SystemPerformanceId or RelaxKonOS.Server.Startup.ServerModules.TerminalId;
            var optional = optionalModule ? candidate.Manifest.Dependencies?.Optional ?? [] : [];
            if (optionalModule)
                Require(optional is [var requirement] && requirement.Package.Id == moduleId,
                    $"the official {appId} package offers {moduleId} as an optional dependency");
            var review = await deployment.PrepareAsync(candidate, optional, default);
            string[] expected = installCertificates ? [RelaxKonOS.Server.Startup.ServerModules.CertificatesId, moduleId] : [moduleId];
            Require(review.Plan.PreparedSteps.Select(step => step.Package.Id).SequenceEqual(expected),
                "the desktop prepares signed packages in dependency order before installation");
            if (moduleId == RelaxKonOS.Server.Startup.ServerModules.WebServerId && !installCertificates)
                Require(review.Plan.OrderedReleases.Any(release => release.Package.Id == RelaxKonOS.Server.Startup.ServerModules.CertificatesId && release.Satisfied),
                    "Web Server Manager reuses the running Certificates dependency before downloading WebServer");
            await ExpectRestartAsync(deployment, review);
            Require(!applications.IsRegistered(new AppId(appId)),
                $"the desktop waits for the server module before registering {appId}");
            return;
        }
        var resumed = phase == "reuse" ? await deployment.PrepareAsync(candidate, [], default)
            : await deployment.FindPendingAsync(candidate, default)
            ?? throw new InvalidOperationException($"The desktop could not recover its original {moduleId} deployment.");
        if (phase == "enable")
        {
            await ExpectRestartAsync(deployment, resumed);
            Require(!applications.IsRegistered(new AppId(appId)), "the desktop waits for the managed enable to take effect");
            return;
        }
        if (phase == "reuse")
            Require(resumed.Plan.PreparedSteps.IsEmpty
                && resumed.Plan.OrderedReleases.Any(release => release.Package.Kind == DeploymentPackageKind.ServerModule
                    && release.Package.Id == moduleId && release.Satisfied
                    && release.ArtifactIdentity.Split('/').Length == 3),
                $"the desktop reuses the running signed {moduleId} module");
        var installed = await deployment.ExecuteAsync(resumed, default);
        var manifest = applications.GetManifest(new AppId(installed.Id));
        Require(installed.Id == appId && manifest is not null,
            $"the desktop plan registers {appId} after verifying the running module");
        if (verifyProxyServerWindow)
        {
            var id = new AppId(appId);
            Require(applications.Launch(id), "the installed Proxy Server application accepts a launch request");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (true)
            {
                var window = windows.Windows.SingleOrDefault(item => item.Info.OwnerAppId == id);
                if (window?.View.Content is Avalonia.Controls.Control { DataContext: { } model }
                    && model.GetType().GetProperty("Snapshot")?.GetValue(model)
                        is RelaxKonOS.Protocol.ProxyServer.ProxyServerSnapshot snapshot)
                {
                    Require(snapshot.Capabilities.Supported && snapshot.PublishedRevision is null
                        && (publishProxyServer || model.GetType().GetProperty("CanManage")?.GetValue(model) is false),
                        "the installed Proxy Server window reads the signed module's unpublished configuration");
                    var nativeHash = Environment.GetEnvironmentVariable("RK_TEST_PROXY_SERVER_NATIVE_HASH");
                    if (nativeHash is { Length: > 0 })
                        Require(snapshot.Status is { Installed: true, Running: true, Applied: false, RecoveryRequired: false }
                            && string.Equals(snapshot.Status.ConfigurationHash, nativeHash, StringComparison.OrdinalIgnoreCase),
                            "the installed Proxy Server window sees the real running configuration without claiming a desktop publication");
                    else
                        Require(!snapshot.Status.Installed, "the installed Proxy Server window reports the missing runtime");
                    if (publishProxyServer)
                        await PublishProxyServerFromWindowAsync(moduleHttp, auth, model, username, password, proxyPublicationEvidence);
                    windows.ForceClose(window);
                    break;
                }
                await Task.Delay(50, timeout.Token);
            }
        }
        if (moduleId == RelaxKonOS.Server.Startup.ServerModules.GitId)
            await VerifyGitRepositoryAsync();
        if (moduleId is RelaxKonOS.Server.Startup.ServerModules.CertificatesId or RelaxKonOS.Server.Startup.ServerModules.WebServerId)
        {
            var route = moduleId == RelaxKonOS.Server.Startup.ServerModules.CertificatesId
                ? CertificateApiRoutes.Certificates : RelaxKonOS.Protocol.WebServers.WebServerApiRoutes.WebServers;
            using var collection = await moduleHttp.GetAsync(new Uri(server, route));
            collection.EnsureSuccessStatusCode();
            using var payload = JsonDocument.Parse(await collection.Content.ReadAsStringAsync());
            Require(payload.RootElement.ValueKind == JsonValueKind.Array,
                "the authenticated production collection API returns the module's business data");
        }
        if (installCertificates)
        {
            var inventory = await moduleClient.ReadAsync();
            var certificates = inventory.Single(module => module.Id == RelaxKonOS.Server.Startup.ServerModules.CertificatesId);
            Require(certificates is { Packaging: "independent", EffectiveEnabled: true, EffectiveVersion: not null }
                && certificates.RequiredBy.Contains(moduleId),
                "the same plan activates the signed Certificates dependency before WebServer");
        }
        if (moduleId == RelaxKonOS.Server.Startup.ServerModules.SystemPerformanceId)
        {
            using var snapshot = await moduleHttp.GetAsync(new Uri(server, RelaxKonOS.Protocol.SystemMonitor.SystemMonitorApiRoutes.PerformanceSnapshot));
            snapshot.EnsureSuccessStatusCode();
            using var content = JsonDocument.Parse(await snapshot.Content.ReadAsStringAsync());
            Require(content.RootElement.GetProperty("memory").GetProperty("totalBytes").GetInt64() > 0,
                "the running signed module reports native physical memory");
            return;
        }
        if (moduleId == RelaxKonOS.Server.Startup.ServerModules.TerminalId)
        {
            var participant = new TerminalDesktopRestoreParticipant(packages, applications, devicePreferences);
            await VerifyTerminalSessionRecoveryAsync(server, auth, participant, windows);
            return;
        }
        if (externalLayout)
        {
            var disable = await PreviewDisableAsync($"disable-while-desktop-installed-{moduleId}");
            Require(disable.BlockedBy.Any(blocker => blocker.ModuleId == moduleId
                && blocker.ProblemCode == "module-desktop-dependency-blocked"),
                "the installed desktop app blocks disabling its live server module");
            return;
        }
        using var readinessServices = new ServiceCollection().AddSingleton(packages).AddSingleton(applications)
            .AddSingleton<RelaxKonOS.WindowManager.IWindowManager>(windows)
            .AddSingleton<IHttpClientFactory>(new LiveHttpFactory(moduleHttp)).BuildServiceProvider();
        using var readiness = new ApplicationAvailabilityService(auth, readinessServices, null!);
        Require(await readiness.RefreshAsync(manifest!) is { State: ComponentAvailabilityKind.NoPermission, PackageKind: null },
            "launch readiness accepts the signed module and reaches the separate component permission check");

        async Task<ServerModulePlanDto> PreviewDisableAsync(string key)
        {
            var inventory = await moduleClient.ReadAsync();
            var module = inventory.Single(item => item.Id == moduleId);
            return await moduleClient.PreviewAsync(new(module.ServiceId!, ServerModuleAction.Disable, [moduleId],
                [.. inventory.Where(item => item.DesiredEnabled && item.Id != moduleId).Select(item => item.Id)],
                module.DesiredRevision!, key));
        }
    }

    private static async Task PublishProxyServerFromWindowAsync(HttpClient http, IAuthSession auth, object model,
        string username, string password, string evidencePath)
    {
        const string hostname = "desktop-proxy-fixture.example";
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        var ct = timeout.Token;
        using var elevation = await http.PostAsJsonAsync(new Uri(new Uri(auth.EffectiveBaseUrl!), PrivilegedApiRoutes.Elevation),
            new HostElevationRequest(HostElevationCapability.CertificateCreateSelfSigned, "certificates/self-signed", password, username),
            RelaxKonOsJsonOptions.Default, ct);
        Require(elevation.IsSuccessStatusCode, $"the fixture account authorizes self-signed certificate creation: {elevation.StatusCode}");
        using var issue = new HttpRequestMessage(HttpMethod.Post, new Uri(new Uri(auth.EffectiveBaseUrl!), CertificateApiRoutes.SelfSigned))
        {
            Content = JsonContent.Create(new CreateSelfSignedCertificateRequest([hostname], ValidityDays: 1), options: RelaxKonOsJsonOptions.Default),
        };
        issue.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        using var issued = await http.SendAsync(issue, ct);
        issued.EnsureSuccessStatusCode();
        var certificate = (await issued.Content.ReadFromJsonAsync<CertificateOperationDto>(RelaxKonOsJsonOptions.Default, ct))!;
        while (certificate.State is CertificateOperationState.Queued or CertificateOperationState.Running)
        {
            await Task.Delay(100, ct);
            var path = CertificateApiRoutes.Operations.Replace("{operationId}", certificate.OperationId.ToString("D"));
            certificate = (await http.GetFromJsonAsync<CertificateOperationDto>(new Uri(new Uri(auth.EffectiveBaseUrl!), path),
                RelaxKonOsJsonOptions.Default, ct))!;
        }
        Require(certificate is { State: CertificateOperationState.Succeeded, CertificateId: not null },
            $"the production Certificates endpoint creates a TLS fixture: {certificate.ProblemCode}");
        var certificatePath = CertificateApiRoutes.ById.Replace("{id}", certificate.CertificateId!.Value.ToString("D"));
        var expectedCertificate = await http.GetFromJsonAsync<CertificateDto>(new Uri(new Uri(auth.EffectiveBaseUrl!), certificatePath),
            RelaxKonOsJsonOptions.Default, ct);
        Require(expectedCertificate?.FingerprintSha256 is { Length: > 0 }, "the certificate API reports the expected TLS fingerprint");
        var expectedFingerprint = expectedCertificate!.FingerprintSha256!.Replace(":", "", StringComparison.Ordinal);
        using var reservation = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        reservation.Start();
        var port = ((System.Net.IPEndPoint)reservation.LocalEndpoint).Port;
        reservation.Stop();
        var client = new RelaxKonOS.Client.Apps.ProxyServer.RemoteProxyServerClient(http, auth);
        var snapshot = await client.ReadAsync(ct);
        var inbound = new RelaxKonOS.Protocol.ProxyServer.ProxyServerInbound(Guid.NewGuid(), "desktop-loopback",
            RelaxKonOS.Protocol.ProxyServer.ProxyServerProtocol.Trojan, "127.0.0.1", port, hostname, port, hostname, certificate.CertificateId);
        var saved = await client.SaveConfigurationAsync(new(snapshot.Configuration.Revision, [inbound]), Guid.NewGuid().ToString("N"), ct);
        await WaitAsync(saved.OperationId);
        const string principalName = "Desktop loopback fixture";
        await WaitAsync((await client.SavePrincipalAsync(new(null, principalName, null), Guid.NewGuid().ToString("N"), ct)).OperationId);
        var principal = (await client.ReadAsync(ct)).Principals.Single(item => item.DisplayName == principalName);
        await WaitAsync((await client.SaveCredentialAsync(new(null, principal.Id, "Loopback credential", [inbound.Id]),
            Guid.NewGuid().ToString("N"), ct)).OperationId);

        async Task WaitAsync(Guid operationId)
        {
            while (true)
            {
                var operation = await client.OperationAsync(operationId, ct);
                if (operation.State == RelaxKonOS.Protocol.Proxy.ProxyOperationState.Succeeded) return;
                Require(operation.State is RelaxKonOS.Protocol.Proxy.ProxyOperationState.Queued or RelaxKonOS.Protocol.Proxy.ProxyOperationState.Running,
                    $"the proxy draft persists through the production queue: {operation.ProblemCode}");
                await Task.Delay(100, ct);
            }
        }
        var type = model.GetType();
        type.GetProperty("ConfirmAsync")!.SetValue(model, (Func<RelaxKonOS.AppSDK.ApplicationMessage, RelaxKonOS.AppSDK.ApplicationMessage, Task<bool>>)((_, _) => Task.FromResult(true)));
        while (type.GetProperty("CanManage")?.GetValue(model) is not true)
            await Task.Delay(50, ct);
        var command = (System.Windows.Input.ICommand)type.GetProperty("ApplyCommand")!.GetValue(model)!;
        command.Execute(null);
        await ((Task)command.GetType().GetProperty("ExecutionTask")!.GetValue(command)!).WaitAsync(ct);
        var published = await client.ReadAsync(ct);
        Require(published.Status is { Applied: true, Running: true } && published.PublishedRevision == published.Configuration.Revision
            && published.Configuration.Inbounds.Single().Id == inbound.Id,
            "the installed window publishes the prepared TLS draft through the real signed Proxy module and Helper");
        var evidence = new ProxyTlsEvidence(port, hostname, expectedFingerprint);
        await VerifyProxyTlsAsync(evidence, ct);
        Console.WriteLine("PASS: the new desktop-published sing-box inbound serves the expected TLS certificate.");
        await File.WriteAllTextAsync(evidencePath, JsonSerializer.Serialize(evidence), ct);
    }

    private sealed record ProxyTlsEvidence(int Port, string Hostname, string Fingerprint);

    private static async Task VerifyProxyTlsAsync(ProxyTlsEvidence evidence, CancellationToken ct)
    {
        using var tcp = new System.Net.Sockets.TcpClient();
        await tcp.ConnectAsync(System.Net.IPAddress.Loopback, evidence.Port, ct);
        using var tls = new System.Net.Security.SslStream(tcp.GetStream(), false, (_, peer, _, errors) =>
            peer is not null && (errors & System.Net.Security.SslPolicyErrors.RemoteCertificateNameMismatch) == 0
                && string.Equals(peer.GetCertHashString(HashAlgorithmName.SHA256), evidence.Fingerprint,
                    StringComparison.OrdinalIgnoreCase));
        await tls.AuthenticateAsClientAsync(new System.Net.Security.SslClientAuthenticationOptions { TargetHost = evidence.Hostname }, ct);
        if (!tls.IsAuthenticated) throw new InvalidOperationException("The expected Proxy Server TLS listener did not authenticate.");
    }

    private sealed class LiveHttpFactory(HttpClient http) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => http;
    }
}
