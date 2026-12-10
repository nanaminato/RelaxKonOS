extern alias modulehelper;

using RelaxKonOS.ServerModule.Certificates.Contracts;
using RelaxKonOS.ServerModule.Docker;
using RelaxKonOS.ServerModule.Firewall.Contracts;
using RelaxKonOS.ServerModule.Git.Contracts;
using RelaxKonOS.ServerModule.Proxy;
using RelaxKonOS.ServerModule.Tailscale.Contracts;
using RelaxKonOS.ServerModule.Tunnels.Contracts;
using RelaxKonOS.ServerModule.WebServer;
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
    private static async Task RunSignedExecutionAsync(string archive, string moduleId, string capability,
        string directory, string entryAssembly, string entryType, IReadOnlyDictionary<string, string>? contractVersions,
        Func<TestHost, string, Task> verifyBusiness, IReadOnlyList<ModulePackageDependency>? dependencies = null,
        IReadOnlyList<string>? additionalCapabilities = null)
    {
        var parent = Path.Combine(AppContext.BaseDirectory, "test-data");
        var root = Directory.CreateDirectory(Path.Combine(parent, "signed-execution-joint-" + Guid.NewGuid().ToString("N"))).FullName;
        TestHost? host = null;
        try
        {
            var official = Directory.CreateDirectory(Path.Combine(root, "OfficialApps")).FullName;
            var appArchive = Path.Combine(official, Path.GetFileName(archive));
            const string version = "99.0.0";
            var useTunnelWindow = moduleId == "relaxkonos.tunnels" && OperatingSystem.IsLinux()
                && Environment.GetEnvironmentVariable("RK_TEST_FRP_HOST_ARCHIVE") is { Length: > 0 };
            if (useTunnelWindow)
            {
                File.Copy(archive, appArchive);
                File.Copy(archive + ".sha256", appArchive + ".sha256");
            }
            else
            {
                await RewriteDesktopArchiveAsync(archive, appArchive, manifest =>
                {
                    var required = manifest["dependencies"]?["required"] as JsonArray;
                    var dependency = required?.OfType<JsonObject>().SingleOrDefault(item =>
                        item["package"]?["kind"]?.GetValue<int>() == (int)DeploymentPackageKind.ServerModule
                        && item["package"]?["id"]?.GetValue<string>() == moduleId);
                    if (dependency is null)
                        throw new InvalidDataException($"Desktop archive {Path.GetFileName(archive)} lacks required server module {moduleId}.");
                    dependency["minimumVersion"] = version;
                });
            }
            var serverRoot = Directory.CreateDirectory(Path.Combine(root, "server")).FullName;
            using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var key = Path.Combine(root, "signing.pem");
            await File.WriteAllTextAsync(key, signer.ExportPkcs8PrivateKeyPem());
            var now = DateTimeOffset.UtcNow;
            var rid = ModulePackagePlatform.CurrentRid;
            var executionDirectory = useTunnelWindow
                ? Path.GetFullPath(Environment.GetEnvironmentVariable("RK_TEST_FRP_MODULE_SOURCE")
                    ?? throw new InvalidOperationException("Specify the external Tunnels signing input in RK_TEST_FRP_MODULE_SOURCE."))
                : Path.Combine(AppContext.BaseDirectory, "Modules", directory);
            var package = await ModulePackageBuilder.BuildAsync(new(executionDirectory,
                Path.Combine(root, "module"), moduleId, version, "joint-execution-" + rid, "fixture", "official", rid,
                entryAssembly, entryType, "joint-execution", new string('a', 40), "official", 1,
                "https://modules.example/", key, "fixture-key", 3600, Capabilities: [capability, .. additionalCapabilities ?? []],
                Dependencies: dependencies, CapabilityContractVersions: contractVersions), now);
            ModulePackageBuildResult? incompatible = null;
            if (moduleId is RelaxKonOS.Server.Startup.ServerModules.ProxyId or RelaxKonOS.Server.Startup.ServerModules.FirewallId or RelaxKonOS.Server.Startup.ServerModules.DockerId or RelaxKonOS.Server.Startup.ServerModules.WebServerId
                or RelaxKonOS.Server.Startup.ServerModules.CertificatesId or RelaxKonOS.Server.Startup.ServerModules.GitId or "relaxkonos.tailscale" or "relaxkonos.tunnels")
            {
                var incompatibleSource = Directory.CreateDirectory(Path.Combine(root, "incompatible-execution")).FullName;
                var bytes = await File.ReadAllBytesAsync(Path.Combine(executionDirectory, entryAssembly));
                var name = bytes.AsSpan().IndexOf(moduleId switch
                {
                    RelaxKonOS.Server.Startup.ServerModules.ProxyId => "ProxyQueuedSubscriptionExecutor\0"u8,
                    RelaxKonOS.Server.Startup.ServerModules.FirewallId => "IFirewallExecutionModule\0"u8,
                    RelaxKonOS.Server.Startup.ServerModules.DockerId => "DockerImageMirrorExecution\0"u8,
                    RelaxKonOS.Server.Startup.ServerModules.WebServerId => "NginxReloadExecutor\0"u8,
                    RelaxKonOS.Server.Startup.ServerModules.CertificatesId => "IAcmeRenewalInfoProvider\0"u8,
                    RelaxKonOS.Server.Startup.ServerModules.GitId => "IGitExecutionModule\0"u8,
                    "relaxkonos.tailscale" => "ITailscaleExecution\0"u8,
                    _ => "ITunnelExecution\0"u8,
                });
                if (name < 0) throw new InvalidOperationException("The fixture could not find the incompatible execution type name.");
                bytes[name] = (byte)'X';
                await File.WriteAllBytesAsync(Path.Combine(incompatibleSource, entryAssembly), bytes);
                if (moduleId == RelaxKonOS.Server.Startup.ServerModules.CertificatesId)
                    foreach (var dependency in AcmeExecution.Dependencies)
                        File.Copy(Path.Combine(executionDirectory, dependency + ".dll"),
                            Path.Combine(incompatibleSource, dependency + ".dll"));
                incompatible = await ModulePackageBuilder.BuildAsync(new(incompatibleSource,
                    Path.Combine(root, "incompatible-module"), moduleId, "98.0.0", "incompatible-execution-" + rid,
                    "fixture", "official", rid, entryAssembly, entryType, "joint-execution", new string('a', 40),
                    "official", 1, "https://modules.example/", key, "fixture-key", 3600,
                    Capabilities: [capability, .. additionalCapabilities ?? []], Dependencies: dependencies,
                    CapabilityContractVersions: contractVersions), now);
                await using var invalidArchive = File.OpenRead(incompatible.ArchivePath);
                try
                {
                    await InstalledModuleInstaller.InstallVerifiedAsync(serverRoot, "official", incompatible.Manifest,
                        incompatible.ManifestSha256, incompatible.ArchiveSha256, invalidArchive, now);
                    throw new InvalidOperationException($"The incompatible {moduleId} execution package was accepted.");
                }
                catch (ModulePackageException error) when (error.ProblemCode == "module-package-execution-contract")
                {
                    Require(InstalledModuleStore.Read(serverRoot).Count == 0
                        && !Directory.Exists(Path.Combine(serverRoot, "data", "module-management", "packages", moduleId, "98.0.0")),
                        $"an incompatible signed {moduleId} execution package is rejected before committing a version");
                }
            }
            var policy = new ModulePackageTrustPolicy(1, "official", 1, true, "fixture", "official", "https://modules.example/",
                [moduleId], new Dictionary<string, string> { ["fixture-key"] = package.PublicKeySpkiBase64 }, 3600);
            var config = new ConfigurationBuilder().AddJsonStream(new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new
            {
                ModuleManagement = new { Authority = "managed", DefaultDisabledModules = useTunnelWindow ? new[] { moduleId } : [] },
                ModulePackages = new { Sources = new Dictionary<string, ModulePackageTrustPolicy> { ["official"] = policy } },
            }, RelaxKonOsJsonOptions.Default))).Build();
            string serviceId;
            using (var manager = new ModuleManagementStore(config, serverRoot)) serviceId = manager.ServiceId;
            using (var catalogs = new ModulePackageCatalogStore(serverRoot, serviceId))
                catalogs.Accept(await File.ReadAllBytesAsync(package.CatalogPath), policy,
                    new(serviceId, rid, ModulePackageHostConfiguration.HostApiVersion, false), ModulePackageCatalogStore.InitialRevision,
                    ModuleTestAuthentication.Admin, "joint-execution", now);

            host = await TestHost.StartAsync(serverRoot, config);
            var auth = DispatchProxy.Create<IAuthSession, SessionProxy>();
            var session = (SessionProxy)(object)auth;
            session.Url = host.Url;
            using var factory = new FixtureHttpFactory(await File.ReadAllBytesAsync(package.ArchivePath));
            var settings = new ShellSettings(null!);
            var localization = new LocalizationService(settings, new SshDesktopSession(null!, settings));
            using var services = new ServiceCollection().AddSingleton(localization).BuildServiceProvider();
            typeof(RelaxKonOS.Client.App).GetProperty(nameof(RelaxKonOS.Client.App.Services))!.SetValue(null, services);
            var windows = new RelaxKonOS.WindowManager.WindowManager();
            var apps = new ApplicationManager(windows, services);
            var drive = new VirtualSystemDrive(Path.Combine(root, "desktop"));
            var permissions = DispatchProxy.Create<IAppPermissionManager, PermissionProxy>();
            using var tunnelHttp = useTunnelWindow ? new HttpClient() : null;
            ExternalAppContextFactory? tunnelContext = null;
            if (tunnelHttp is not null)
            {
                tunnelHttp.DefaultRequestHeaders.Add("test-user", ModuleTestAuthentication.Admin);
                ((PermissionProxy)(object)permissions).GrantedApp = "relaxkonos.tunnels";
                var usage = new UsageMemoryStore(Path.Combine(root, "usage-memory.json"));
                var broker = new RelaxKonOS.Client.Services.Privileged.HostElevationBroker(tunnelHttp, auth, windows, usage);
                var tunnelClient = new RelaxKonOS.Client.Apps.Tunnels.RemoteTunnelClient(tunnelHttp, auth, broker);
                windows.Attach(new Avalonia.Controls.Canvas { Width = 1200, Height = 800 });
                tunnelContext = new ExternalAppContextFactory(permissions,
                    new AppPermissionRequestService(apps, permissions, windows, localization), localization,
                    settings, null!, auth, null!, windows, null!, null!, new SshDesktopSession(null!, settings), null!,
                    new SettingsNavigationService(apps), null!, null!, apps, usage, null!, null!, null!, null!,
                    tunnels: tunnelClient, elevationBroker: broker);
            }
            var packages = new DeveloperPackageManager(apps, tunnelContext!, windows, permissions,
                new Diagnostics(), drive, official, moduleHttp: factory, moduleSession: auth);
            await packages.LoadInstalledAsync();
            using var trust = new ComponentCatalogSourceStore(Path.Combine(root, "sources"), "joint-execution");
            var installer = new AppPackageInstallerService(packages, null!, trust);
            var joint = new JointAppDeploymentService(factory, auth, installer, packages, apps, new(Path.Combine(root, "journal")));
            var candidate = await installer.InspectLocalAsync(appArchive);
            if (moduleId == RelaxKonOS.Server.Startup.ServerModules.ProxyId && Environment.GetEnvironmentVariable("RK_TEST_PROXY_SHARED_APPS") == "1")
            {
                var profilePath = Path.Combine(Path.GetDirectoryName(archive)!, "installation-profiles.json");
                var profiles = JsonNode.Parse(await File.ReadAllTextAsync(profilePath))!;
                var developer = profiles["profiles"]!["developer"]!.AsArray();
                developer.Single(entry => (string?)entry!["appId"] == "relaxkonos.git")!["minimumVersion"] = "99.0.0";
                await File.WriteAllTextAsync(packages.OfficialSource.BundledProfilesPath, profiles.ToJsonString());
                const string gitArchive = "relaxkonos.git.roapp";
                File.Copy(Path.Combine(Path.GetDirectoryName(archive)!, gitArchive), Path.Combine(official, gitArchive));
                File.Copy(Path.Combine(Path.GetDirectoryName(archive)!, gitArchive + ".sha256"), Path.Combine(official, gitArchive + ".sha256"));
                var exclusions = developer
                    .Where(entry => (string?)entry!["installPolicy"] == "offline")
                    .Select(entry => "--exclude-bundled-app=" + (string)entry!["appId"]!);
                var provisioner = new BundledApplicationProvisioner(packages, installer, joint, drive);
                await provisioner.RunAsync(["--installation-profile=developer", .. exclusions]);
                using var store = new AppInstallerViewModel(installer) { JointDeployment = joint, ProfileChoices = provisioner };
                await store.RefreshOfficialCommand.ExecuteAsync(null);
                Require(store.SelectedOfficialApp is { SelectedByProfile: true } selected && selected.Id == candidate.Manifest.Id,
                    "the official store selects the Developer-profile Proxy archive for review");
                foreach (var unavailableId in new[] { "relaxkonos.git", "relaxkonos.docker" })
                {
                    store.SelectedOfficialApp = store.OfficialApps.Single(item => item.Id == unavailableId);
                    Require(store.SelectedOfficialApp is { SelectedByProfile: true, ProfileReleaseUnavailable: true }
                        && !store.DownloadOfficialCommand.CanExecute(null),
                        $"the Developer profile retains {unavailableId} but blocks staging an unavailable release");
                    await store.DownloadOfficialCommand.ExecuteAsync(null);
                    Require(store.CurrentPackage is null, $"the store does not stage {unavailableId} without a matching release");
                }
                store.SelectedOfficialApp = store.OfficialApps.Single(item => item.Id == candidate.Manifest.Id);
                await store.DownloadOfficialCommand.ExecuteAsync(null);
                var staged = store.CurrentPackage;
                DeploymentPlan? declined = null;
                store.SelectOptionalAsync = requirements => Task.FromResult<IReadOnlyList<DeploymentRequirement>?>(requirements);
                store.ConfirmDeploymentAsync = plan =>
                {
                    declined = plan;
                    return Task.FromResult(false);
                };
                string? reportedError = null;
                store.ShowMessageAsync = (_, message) =>
                {
                    reportedError = message;
                    return Task.CompletedTask;
                };
                factory.BeforeNextRequest = () => throw new HttpRequestException(HttpRequestError.ConnectionError, "fixture server unreachable");
                await store.InstallCommand.ExecuteAsync(null);
                Require(staged is not null && ReferenceEquals(store.CurrentPackage, staged) && declined is null
                    && reportedError?.Contains(RelaxKonOS.Client.Localization.LocalizedText.Get(
                        "app_installer.deployment.server_unreachable"), StringComparison.Ordinal) == true
                    && ModulePackageOperationStore.Read(serverRoot).Count == 0,
                    "an unreachable server leaves the Developer-profile archive ready to retry without deploying");
                await store.InstallCommand.ExecuteAsync(null);
                Require(declined is { PreparedSteps.Length: 1 }
                    && declined.OrderedReleases.Any(release => release.Package.Kind == DeploymentPackageKind.ServerModule
                        && release.Package.Id == moduleId && release.Version == version && !release.Satisfied)
                    && ModulePackageOperationStore.Read(serverRoot).Count == 0 && !apps.IsRegistered(new AppId(candidate.Manifest.Id)),
                    "declining the Developer-profile plan leaves the signed Proxy module and desktop app uninstalled");
            }
            var review = await joint.PrepareAsync(candidate, [], default);
            Require(review.Plan.PreparedSteps.Length == 1, $"the {moduleId} desktop package selects the independent signed server release");
            if (dependencies is { Count: > 0 })
                Require(dependencies.All(dependency => review.Plan.OrderedReleases.Any(release =>
                    release.Package == new DeploymentPackageKey(DeploymentPackageKind.ServerModule, dependency.ModuleId) && release.Satisfied)),
                    "the signed Web Server plan reuses its effective Certificates dependency");
            if (moduleId == RelaxKonOS.Server.Startup.ServerModules.WebServerId)
            {
                factory.SubstituteAppliedPublisher = true;
                try
                {
                    await joint.ExecuteAsync(review, default);
                    throw new InvalidOperationException("Expected the accepted response with a different publisher to be rejected.");
                }
                catch (InvalidOperationException error) when (error.Message == "deployment-module-receipt-unavailable") { }
                Require((await joint.FindPendingAsync(candidate, default))?.Plan.Id == review.Plan.Id
                    && ModulePackageOperationStore.Read(serverRoot).Count == 1
                    && !apps.IsRegistered(new AppId(candidate.Manifest.Id)),
                    "a mismatched apply response leaves the confirmed plan pending with its original package operation");
            }
            await ExpectRestartAsync(joint, review);
            Require(!apps.IsRegistered(new AppId(candidate.Manifest.Id)), $"the desktop waits for the signed {moduleId} package to become effective");
            var pendingClient = new ServerModuleManagementClient(factory.CreateClient("joint-fixture"), auth);
            var pendingModule = (await pendingClient.ReadAsync()).Single(module => module.Id == moduleId);
            Require(pendingModule is { Packaging: "independent", RestartRequired: true }
                && pendingModule.InstalledVersion == version && pendingModule.EffectiveVersion != version
                && pendingModule.ArtifactDigest == package.ArchiveSha256,
                "inventory distinguishes the committed signed archive from the execution code still running before restart");
            await host.DisposeAsync();
            host = null;
            host = await TestHost.StartAsync(serverRoot, config);
            session.Url = host.Url;
            var resumed = await joint.FindPendingAsync(candidate, default) ?? throw new InvalidOperationException($"{moduleId} joint plan was not recoverable.");
            if (useTunnelWindow)
            {
                await ExpectRestartAsync(joint, resumed);
                Require(!apps.IsRegistered(new AppId(candidate.Manifest.Id)) && ModulePackageOperationStore.Read(serverRoot).Count == 1,
                    "the original Tunnels archive waits for module enable without repeating the package installation");
                await host.DisposeAsync();
                host = null;
                host = await TestHost.StartAsync(serverRoot, config);
                session.Url = host.Url;
                resumed = await joint.FindPendingAsync(candidate, default)
                    ?? throw new InvalidOperationException("The original Tunnels enable operation was not recoverable.");
            }
            var installed = await joint.ExecuteAsync(resumed, default);
            Require(apps.IsRegistered(new AppId(installed.Id)) && InstalledModuleStore.Read(serverRoot).Single() is { Version: version }
                && ModulePackageOperationStore.Read(serverRoot).Count == 1,
                $"after restart the desktop registers {moduleId} against the signed execution package without resubmitting installation");
            if (dependencies is { Count: > 0 })
            {
                var client = new ServerModuleManagementClient(factory.CreateClient("joint-fixture"), auth);
                factory.HideStoreModule = moduleId;
                var snapshot = await new ModuleDeploymentCatalog(client).ReadAsync(default);
                factory.HideStoreModule = null;
                var effective = snapshot.Releases.Single(release => release.Package.Id == moduleId && release.Satisfied);
                Require(snapshot.Store.Values.All(item => item.ModuleId != moduleId)
                    && effective.Requires.Select(requirement => new ModulePackageDependency(requirement.Package.Id,
                    requirement.MinimumVersion!, requirement.MaximumVersionExclusive!)).SequenceEqual(dependencies),
                    "reusing an installed signed module absent from the store preserves its manifest dependency ranges");
                var observed = (await client.ReadAsync()).Single(module => module.Id == moduleId);
                Require(observed.Dependencies.Select(dependency => new ModulePackageDependency(dependency.ModuleId,
                    dependency.MinimumVersion, dependency.MaximumVersionExclusive)).SequenceEqual(dependencies),
                    "module inventory exposes the verified dependency ranges of the running module");
                using var readinessServices = new ServiceCollection().AddSingleton(packages).AddSingleton(apps)
                    .AddSingleton<IHttpClientFactory>(factory).BuildServiceProvider();
                using var readiness = new ApplicationAvailabilityService(auth, readinessServices, null!);
                factory.IncompatibleDependencyModule = moduleId;
                try
                {
                    Require(await readiness.RefreshAsync(apps.GetManifest(new AppId(installed.Id))!) is
                        { CanOpen: false, ComponentId: RelaxKonOS.Server.Startup.ServerModules.CertificatesId },
                        "launch readiness rejects an effective transitive dependency outside the observed version range");
                }
                finally { factory.IncompatibleDependencyModule = null; }
            }
            if (incompatible is not null)
            {
                var active = InstalledModuleStore.Read(serverRoot).Single();
                var prior = active with
                {
                    Version = incompatible.Manifest.Version,
                    ReleaseId = incompatible.Manifest.ReleaseId,
                    PackagePath = $"packages/{moduleId}/{incompatible.Manifest.Version}",
                    ManifestSha256 = incompatible.ManifestSha256,
                    ArtifactSha256 = incompatible.ArchiveSha256,
                };
                var priorRoot = Path.Combine(serverRoot, "data", "module-management", prior.PackagePath);
                ZipFile.ExtractToDirectory(incompatible.ArchivePath, priorRoot);
                InstalledModuleStore.WriteInstallMetadata(priorRoot, prior);
                try
                {
                    InstalledModuleInstaller.Activate(serverRoot, prior);
                    throw new InvalidOperationException($"Activation accepted the incompatible {moduleId} execution package.");
                }
                catch (ModulePackageException error) when (error.ProblemCode == "module-package-execution-contract")
                {
                    Require(InstalledModuleStore.Read(serverRoot).Single().ArtifactSha256 == active.ArtifactSha256,
                        $"direct activation rejects an incompatible {moduleId} execution contract");
                }
                await using (var retryArchive = File.OpenRead(incompatible.ArchivePath))
                {
                    try
                    {
                        await InstalledModuleInstaller.InstallVerifiedAsync(serverRoot, prior.SourceId, incompatible.Manifest,
                            prior.ManifestSha256, prior.ArtifactSha256, retryArchive, now, activate: false);
                        throw new InvalidOperationException($"An incompatible staged {moduleId} package was reused.");
                    }
                    catch (ModulePackageException error) when (error.ProblemCode == "module-package-execution-contract")
                    {
                        Require(Directory.Exists(priorRoot) && InstalledModuleStore.Read(serverRoot).Single().ArtifactSha256 == active.ArtifactSha256,
                            $"a staged reuse rejects incompatible {moduleId} code without changing either immutable version");
                    }
                }
                try
                {
                    await InstalledModuleInstaller.RollbackAsync(serverRoot, config, moduleId, prior.Version);
                    throw new InvalidOperationException($"Rollback accepted the incompatible {moduleId} execution package.");
                }
                catch (ModulePackageException error) when (error.ProblemCode == "module-package-execution-contract")
                {
                    Require(InstalledModuleStore.Read(serverRoot).Single().ArtifactSha256 == active.ArtifactSha256,
                        $"an incompatible historical {moduleId} version cannot displace the active version during rollback");
                }
            }
            if (useTunnelWindow)
                await VerifySignedTunnelsAsync(host, root, (id, start) => UseInstalledTunnelWindowAsync(apps, windows, id, start));
            else
                await verifyBusiness(host, root);
            var verifySharedProxy = moduleId == RelaxKonOS.Server.Startup.ServerModules.ProxyId && Environment.GetEnvironmentVariable("RK_TEST_PROXY_SHARED_APPS") == "1";
            if (verifySharedProxy)
            {
                string[] siblingIds = ["relaxkonos.proxy-server", "relaxkonos.squid"];
                var sourceDirectory = Path.GetDirectoryName(archive)!;
                var keyForProxy = new DeploymentPackageKey(DeploymentPackageKind.ServerModule, moduleId);
                using var readinessServices = new ServiceCollection().AddSingleton(packages).AddSingleton(apps)
                    .AddSingleton<RelaxKonOS.WindowManager.IWindowManager>(windows)
                    .AddSingleton<IHttpClientFactory>(factory).BuildServiceProvider();
                using var readiness = new ApplicationAvailabilityService(auth, readinessServices, null!);
                foreach (var siblingId in siblingIds)
                {
                    var filename = siblingId + ".roapp";
                    var path = Path.Combine(official, filename);
                    File.Copy(Path.Combine(sourceDirectory, filename), path);
                    File.Copy(Path.Combine(sourceDirectory, filename + ".sha256"), path + ".sha256");
                    var sibling = await installer.InspectLocalAsync(path);
                    var siblingReview = await joint.PrepareAsync(sibling, [], default);
                    Require(siblingReview.Plan.PreparedSteps.IsEmpty && siblingReview.Plan.OrderedReleases.Any(
                        release => release.Package == keyForProxy && release.Satisfied && release.Version == version),
                        $"{siblingId} reuses the active signed Proxy version");
                    var siblingInstalled = await joint.ExecuteAsync(siblingReview, default);
                    Require(siblingInstalled.Id == siblingId && apps.IsRegistered(new AppId(siblingId)),
                        $"{siblingId} registers without another module installation");
                    var manifest = apps.GetManifest(new AppId(siblingId))!;
                    var availability = await readiness.RefreshAsync(manifest);
                    Require(availability is { CanOpen: true, PackageKind: DeploymentPackageKind.ServerModule }
                        or { State: ComponentAvailabilityKind.NoPermission, PackageKind: null },
                        $"{siblingId} launch readiness accepts the shared signed Proxy module");
                }
                var dependents = packages.RequiredBy(keyForProxy);
                Require(dependents.ToHashSet(StringComparer.Ordinal).SetEquals([installed.Id, .. siblingIds]),
                    "the three Proxy applications share the same signed server dependency");
                Require(await IsDesktopDependencyProtectedAsync(), "the server blocks a shared Proxy disable while all three apps are installed");
                foreach (var siblingId in siblingIds)
                {
                    Require(await packages.UninstallAsync(siblingId) && !packages.RequiredBy(keyForProxy).Contains(siblingId)
                        && packages.RequiredBy(keyForProxy).Contains(installed.Id),
                        $"uninstalling {siblingId} preserves the remaining Proxy Manager dependency");
                    Require(await IsDesktopDependencyProtectedAsync(), "the server still blocks Proxy disable after a dependent app is removed");
                }
                Require(ModulePackageOperationStore.Read(serverRoot).Count == 1
                    && InstalledModuleStore.Read(serverRoot).Single().ArtifactSha256 == package.ArchiveSha256,
                    "sharing the Proxy module leaves the single installed signed archive intact");
            }
            if (moduleId == "relaxkonos.tunnels")
            {
                var protectionHttp = factory.CreateClient("joint-fixture");
                var management = new ServerModuleManagementClient(protectionHttp, auth);
                var inventory = await management.ReadAsync();
                var desired = inventory.Where(module => module.DesiredEnabled && module.Id != moduleId)
                    .Select(module => module.Id).Order(StringComparer.Ordinal).ToArray();
                var disable = await management.PreviewAsync(new(serviceId, ServerModuleAction.Disable, [moduleId],
                    desired, inventory[0].DesiredRevision!, "protect-signed-tunnels"));
                Require(disable.BlockedBy.Any(blocker => blocker.ModuleId == moduleId
                    && blocker.ProblemCode == "module-desktop-dependency-blocked"),
                    "the server blocks disabling signed Tunnels while Tunnel Manager depends on it");
            }
            Require(await packages.UninstallAsync(installed.Id) && !apps.IsRegistered(new AppId(installed.Id))
                && InstalledModuleStore.Read(serverRoot).Single().ArtifactSha256 == package.ArchiveSha256,
                $"uninstalling the desktop {moduleId} package releases the app without removing the server module");
            if (verifySharedProxy)
                Require(!await IsDesktopDependencyProtectedAsync(), "removing the final Proxy dependent clears the server-side desktop blocker");
            if (dependencies is { Count: > 0 })
            {
                var management = new ServerModuleManagementClient(factory.CreateClient("joint-fixture"), auth);
                var inventory = await management.ReadAsync();
                var desired = inventory.Where(module => module.DesiredEnabled && module.Id != moduleId)
                    .Select(module => module.Id).Order(StringComparer.Ordinal).ToArray();
                var disable = await management.PreviewAsync(new(serviceId, ServerModuleAction.Disable, [moduleId],
                    desired, inventory[0].DesiredRevision!, "disable-signed-for-reactivation"));
                Require(disable.BlockedBy.Count == 0 && (await management.ApplyAsync(disable.PlanId)).State == ServerModuleOperationState.AwaitingRestart,
                    "the signed module can be disabled after the desktop dependency is released");
                await host.DisposeAsync();
                host = await TestHost.StartAsync(serverRoot, config);
                session.Url = host.Url;
                var reactivationCandidate = await installer.InspectLocalAsync(candidate.LocalPath);
                var reactivation = await joint.PrepareAsync(reactivationCandidate, [], default);
                var activate = reactivation.Plan.OrderedReleases.Single(item => item.Package.Id == moduleId);
                var activatedPackage = InstalledModuleStore.Read(serverRoot).Single(item => item.ModuleId == moduleId);
                Require(reactivation.Plan.PreparedSteps.IsEmpty && activate.ActivationOnly
                    && activate.ArtifactIdentity == $"{activatedPackage.SourceId}/{activatedPackage.ReleaseId}/{activatedPackage.ArtifactSha256}"
                    && activate.Requires.Select(requirement => new ModulePackageDependency(requirement.Package.Id,
                        requirement.MinimumVersion!, requirement.MaximumVersionExclusive!)).SequenceEqual(dependencies),
                    "reactivating the disabled signed module preserves installed dependency ranges without downloading an archive");
                factory.ChangeSecondCatalogRevision();
                try
                {
                    await joint.ExecuteAsync(reactivation, default);
                    throw new InvalidOperationException("Expected a catalog change after checkpoint creation to require review.");
                }
                catch (DeploymentPlanReviewRequiredException error) when (error.Message == "deployment-snapshot-changed") { }
                var afterChange = new ServerModuleManagementClient(factory.CreateClient("joint-fixture"), auth);
                Require(await joint.FindPendingAsync(reactivationCandidate, default) is null
                    && !(await afterChange.ReadAsync()).Single(module => module.Id == moduleId).DesiredEnabled,
                    "a catalog change during signed reactivation persists the review requirement without enabling the module");
                reactivation = await joint.PrepareAsync(reactivationCandidate, [], default);
                factory.AlterEnablePreview = true;
                try
                {
                    await joint.ExecuteAsync(reactivation, default);
                    throw new InvalidOperationException("Expected a changed enable preview to require review.");
                }
                catch (DeploymentPlanReviewRequiredException error) when (error.Message == "deployment-module-plan-changed") { }
                Require(await joint.FindPendingAsync(reactivationCandidate, default) is null
                    && !(await afterChange.ReadAsync()).Single(module => module.Id == moduleId).DesiredEnabled,
                    "an enable preview that would remove another module requires review and is not applied");
                reactivation = await joint.PrepareAsync(reactivationCandidate, [], default);
                factory.SubstituteActivationDigestAfterSnapshot(moduleId);
                try
                {
                    await joint.ExecuteAsync(reactivation, default);
                    throw new InvalidOperationException("Expected the replacement artifact to require review before enabling.");
                }
                catch (DeploymentPlanReviewRequiredException error) when (error.Message == "deployment-module-not-effective") { }
                finally { factory.SubstituteActivationDigestAfterSnapshot(null); }
                Require(AppInstallerViewModel.DeploymentProblem(new DeploymentPlanReviewRequiredException("deployment-module-not-effective"))
                        == LocalizedText.Get("app_installer.deployment.review_again")
                    && AppInstallerViewModel.DeploymentProblem(new InvalidOperationException("deployment-module-not-effective"))
                        == LocalizedText.Get("app_installer.deployment.activation_pending")
                    && AppInstallerViewModel.DeploymentProblem(new InvalidOperationException("deployment-module-receipt-unavailable"))
                        == LocalizedText.Get("app_installer.deployment.receipt_unavailable"),
                    "installation guidance distinguishes review, activation wait, and retrying an uncertain receipt");
                Require(await joint.FindPendingAsync(reactivationCandidate, default) is null
                    && !(await afterChange.ReadAsync()).Single(module => module.Id == moduleId).DesiredEnabled,
                    "changing the installed archive after checkpoint creation requires review before enable");
                reactivation = await joint.PrepareAsync(reactivationCandidate, [], default);
                factory.SubstituteActivationReleaseAfterSnapshot(moduleId);
                try
                {
                    await joint.ExecuteAsync(reactivation, default);
                    throw new InvalidOperationException("Expected the changed release ID to require review before enabling.");
                }
                catch (DeploymentPlanReviewRequiredException error) when (error.Message == "deployment-module-not-effective") { }
                finally { factory.SubstituteActivationReleaseAfterSnapshot(null); }
                Require(await joint.FindPendingAsync(reactivationCandidate, default) is null
                    && !(await afterChange.ReadAsync()).Single(module => module.Id == moduleId).DesiredEnabled,
                    "changing only the installed release ID after checkpoint creation requires review before enable");
                reactivation = await joint.PrepareAsync(reactivationCandidate, [], default);
                factory.SubstituteEnabledReceipt = true;
                var appliesBefore = factory.SubmittedEnableApplies;
                try
                {
                    await joint.ExecuteAsync(reactivation, default);
                    throw new InvalidOperationException("Expected a mismatched enabled-module receipt to be rejected.");
                }
                catch (InvalidOperationException error) when (error.Message == "deployment-module-receipt-unavailable") { }
                await ExpectRestartAsync(joint, reactivation);
                Require(factory.SubmittedEnableApplies == appliesBefore + 1,
                    "an inconsistent enable receipt preserves the checkpoint and retry reconciles without resubmitting");
                await host.DisposeAsync();
                host = await TestHost.StartAsync(serverRoot, config);
                session.Url = host.Url;
                await joint.ExecuteAsync(reactivation, default);
                Require(apps.IsRegistered(new AppId(installed.Id)) && ModulePackageOperationStore.Read(serverRoot).Count == 1,
                    "the signed module reactivation resumes after restart without another package operation");
            }

            async Task<bool> IsDesktopDependencyProtectedAsync()
            {
                var management = new ServerModuleManagementClient(factory.CreateClient("joint-fixture"), auth);
                var inventory = await management.ReadAsync();
                var target = inventory.Single(module => module.Id == moduleId);
                var desired = inventory.Where(module => module.DesiredEnabled && module.Id != moduleId)
                    .Select(module => module.Id).Order(StringComparer.Ordinal).ToArray();
                var plan = await management.PreviewAsync(new(serviceId, ServerModuleAction.Disable, [moduleId],
                    desired, target.DesiredRevision!, Guid.NewGuid().ToString("N")));
                return plan.BlockedBy.Any(blocker => blocker.ModuleId == moduleId
                    && blocker.ProblemCode == "module-desktop-dependency-blocked");
            }
            if (moduleId == "relaxkonos.tunnels")
            {
                using var managementHttp = factory.CreateClient("joint-fixture");
                var management = new ServerModuleManagementClient(managementHttp, auth);
                var inventory = await management.ReadAsync();
                var target = inventory.Single(module => module.Id == moduleId);
                var desired = inventory.Where(module => module.DesiredEnabled && module.Id != moduleId)
                    .Select(module => module.Id).Order(StringComparer.Ordinal).ToArray();
                var disable = await management.PreviewAsync(new(serviceId, ServerModuleAction.Disable, [moduleId],
                    desired, target.DesiredRevision!, "disable-signed-tunnels"));
                Require(disable.BlockedBy.Count == 0, "uninstalling Tunnel Manager releases the server-side module dependency");
                var receipt = await management.ApplyAsync(disable.PlanId);
                Require(receipt.State == ServerModuleOperationState.AwaitingRestart, "signed Tunnels disable waits for restart");
                await host.DisposeAsync();
                host = null;
                host = await TestHost.StartAsync(serverRoot, config);
                session.Url = host.Url;
                var restartedManagement = new ServerModuleManagementClient(managementHttp, auth);
                var restartedInventory = await restartedManagement.ReadAsync();
                var restartedTarget = restartedInventory.Single(module => module.Id == moduleId);
                var completed = await restartedManagement.OperationAsync(receipt.OperationId);
                using var client = new HttpClient { BaseAddress = new Uri(host.Url) };
                client.DefaultRequestHeaders.Add("test-user", ModuleTestAuthentication.Admin);
                using var routes = await client.GetAsync(TunnelApiRoutes.Profiles);
                Require(!restartedTarget.EffectiveEnabled && completed.State == ServerModuleOperationState.Succeeded
                    && routes.StatusCode == System.Net.HttpStatusCode.NotFound
                    && await client.GetStringAsync("/fixture-core") == "ready"
                    && InstalledModuleStore.Read(serverRoot).Single().ArtifactSha256 == package.ArchiveSha256,
                    "disabling signed Tunnels withdraws its routes and leaves Core and the installed package available");

                var enable = await restartedManagement.PreviewAsync(new(serviceId, ServerModuleAction.Enable, [moduleId],
                    [.. desired, moduleId], restartedTarget.DesiredRevision!, "reenable-signed-tunnels"));
                Require(enable.BlockedBy.Count == 0, "the existing signed Tunnels version can be enabled again");
                var enableReceipt = await restartedManagement.ApplyAsync(enable.PlanId);
                Require(enableReceipt.State == ServerModuleOperationState.AwaitingRestart, "Tunnels re-enable waits for restart");
                await host.DisposeAsync();
                host = null;
                host = await TestHost.StartAsync(serverRoot, config);
                session.Url = host.Url;
                var enabledManagement = new ServerModuleManagementClient(managementHttp, auth);
                var enabledInventory = await enabledManagement.ReadAsync();
                var enabledReceipt = await enabledManagement.OperationAsync(enableReceipt.OperationId);
                using var restoredClient = new HttpClient { BaseAddress = new Uri(host.Url) };
                restoredClient.DefaultRequestHeaders.Add("test-user", ModuleTestAuthentication.Admin);
                var restoredProfiles = await restoredClient.GetFromJsonAsync<TunnelServerProfileDto[]>(TunnelApiRoutes.Profiles, RelaxKonOsJsonOptions.Default);
                Require(enabledInventory.Single(module => module.Id == moduleId).EffectiveEnabled
                    && enabledReceipt.State == ServerModuleOperationState.Succeeded
                    && restoredProfiles?.Any(profile => profile.Name == "edge") == true
                    && ModulePackageOperationStore.Read(serverRoot).Count == 1,
                    "re-enabling signed Tunnels restores its persisted profiles without reinstalling the package");
            }
        }
        finally
        {
            if (host is not null) await host.DisposeAsync();
            if (Path.GetDirectoryName(root) == parent)
            {
                // Windows can retain loaded application assemblies until this process exits.
                try { Directory.Delete(root, recursive: true); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                { Console.WriteLine($"Fixture cleanup deferred until process exit: {root}"); }
            }
        }
    }
}
