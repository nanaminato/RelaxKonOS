using RelaxKonOS.ServerModule.ApplicationDeployments;
using RelaxKonOS.ServerModule.Certificates.Contracts;
using RelaxKonOS.ServerModule.Docker.Contracts;
using RelaxKonOS.ServerModule.Tunnels.Contracts;
using RelaxKonOS.ServerModule.WebServer;
using RelaxKonOS.ServerModule.WebServer.Contracts;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Options;
using RelaxKonOS.ModuleHost.Protocol;
using DesktopDeployment = RelaxKonOS.Deployment;
using RelaxKonOS.ServerModules.Packaging;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Protocol.Git;
using RelaxKonOS.Protocol.ImageMirrors;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Certificate;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Firewall;
using RelaxKonOS.Server.Git;
using RelaxKonOS.Server.ImageMirrors;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Server.WebServer;
using RelaxKonOS.Server.Tailscale;
using RelaxKonOS.ServerModule.Database.Contracts;
using RelaxKonOS.ServerModule.DatabaseObservation;

internal static class ModulePackageHttpChecks
{
    internal static async Task RunAsync(Action<bool, string> check, bool isolated = false, bool preinstalled = false, bool liveDocker = false)
    {
        if (isolated)
        {
            var report = check;
            check = (passed, message) => report(passed, "v2 third-party " + message);
        }
        var root = Path.Combine(AppContext.BaseDirectory, "test-data", "package-http-" + Guid.NewGuid().ToString("N"));
        var publish = Path.Combine(root, "publish");
        var output = Path.Combine(root, "package");
        Directory.CreateDirectory(publish);
        Directory.CreateDirectory(output);
        try
        {
            var assembly = isolated ? "HostFixture.dll" : "FixtureModule.dll";
            var purpose = isolated ? "third-party" : "official";
            File.Copy(Path.Combine(AppContext.BaseDirectory, assembly), Path.Combine(publish, assembly));
            await File.WriteAllTextAsync(Path.Combine(publish, "asset.txt"), "http package asset");
            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var keyPath = Path.Combine(root, "signing-key.pem");
            await File.WriteAllTextAsync(keyPath, key.ExportPkcs8PrivateKeyPem());
            var rid = RelaxKonOS.ServerModules.Packaging.ModulePackagePlatform.CurrentRid;
            var now = DateTimeOffset.UtcNow;
            var releaseId = "fixture-http-1.0.0-" + rid;
            var packageOptions = new ModulePackageBuildOptions(publish, output, "fixture-http",
                "1.0.0", releaseId, "fixture", purpose, rid, assembly,
                isolated ? "HostFixture.FixtureHttpHostEntry" : "FixtureModule.FixtureInstalledModule", "fixture-build", new string('a', 40), "official", 1,
                "https://modules.example/", keyPath, "builder-key", 3600,
                HostApiMinimum: isolated ? "2.0.0" : "1.0.0", HostApiMaximumExclusive: isolated ? "3.0.0" : "2.0.0",
                Runtime: isolated ? "module-host" : "in-process",
                Privileges: isolated ? [ModuleCapabilityFixtures.Service("fixture.service", "restart")] : [],
                Ui: new("Sample Module", "", "", null, "UNLICENSED"));
            var built = await ModulePackageBuilder.BuildAsync(packageOptions, now);
            var incompatible = isolated ? null : await ModulePackageBuilder.BuildAsync(packageOptions with
            {
                Version = "2.0.0", ReleaseId = "fixture-http-2.0.0-" + rid,
            }, now);
            var dependent = isolated ? null : await ModulePackageBuilder.BuildAsync(packageOptions with
            {
                ModuleId = "fixture-dependent",
                ReleaseId = "fixture-dependent-1.0.0-" + rid,
                Dependencies = [new("fixture-http", "1.0.0", "2.0.0")],
                Ui = new("Dependent Module", "", "", null, "UNLICENSED"),
            }, now);
            var databasePublish = Path.Combine(root, "database-publish");
            var databaseEntry = typeof(DatabaseModuleHostEntry);
            var databaseAssembly = Path.GetFileName(databaseEntry.Assembly.Location);
            Directory.CreateDirectory(databasePublish);
            File.Copy(databaseEntry.Assembly.Location, Path.Combine(databasePublish, databaseAssembly));
            var databaseDependencies = Path.ChangeExtension(databaseAssembly, ".deps.json");
            File.Copy(Path.Combine(AppContext.BaseDirectory, databaseDependencies), Path.Combine(databasePublish, databaseDependencies));
            var protocol = typeof(RelaxKonOS.Protocol.Common.HostPlatformKind).Assembly.Location;
            File.Copy(protocol, Path.Combine(databasePublish, Path.GetFileName(protocol)));
            var databaseOptions = packageOptions with
            {
                PublishDirectory = databasePublish,
                ModuleId = RelaxKonOS.Server.Startup.ServerModules.DatabaseId,
                ReleaseId = "fixture-database-" + rid,
                EntryAssembly = databaseAssembly,
                EntryType = databaseEntry.FullName!,
                Runtime = "module-host",
                HostApiMinimum = DatabaseObservationProtocol.HostApiMinimum,
                HostApiMaximumExclusive = "3.0.0",
                Ui = new("Database Observation", "", "", null, "UNLICENSED"),
            };
            var database = isolated ? null : await ModulePackageBuilder.BuildAsync(databaseOptions, now);
            ModulePackageBuildResult? incompleteDatabase = null;
            if (database is not null)
            {
                var incompletePublish = Path.Combine(root, "database-incomplete-publish");
                Directory.CreateDirectory(incompletePublish);
                File.Copy(databaseEntry.Assembly.Location, Path.Combine(incompletePublish, databaseAssembly));
                incompleteDatabase = await ModulePackageBuilder.BuildAsync(databaseOptions with
                {
                    PublishDirectory = incompletePublish,
                    OutputDirectory = Path.Combine(root, "database-incomplete"),
                    Version = "1.0.1",
                    ReleaseId = "fixture-database-incomplete-" + rid,
                }, now);
                var incomplete = database.Manifest with
                {
                    Files = database.Manifest.Files.Where(file => !file.Path.EndsWith("/RelaxKonOS.Protocol.dll", StringComparison.Ordinal)).ToArray(),
                };
                try
                {
                    InstalledModuleInstaller.VerifyExecutionContract(databasePublish, incomplete);
                    check(false, "Databases installation rejects a manifest missing runtime files before committing");
                }
                catch (ModulePackageException error) when (error.ProblemCode == "module-package-database-runtime-files-missing")
                {
                    check(true, "Databases installation rejects a manifest missing runtime files before committing");
                }
                check(ModulePackageVerifier.SupportsHostApi(database.Manifest, "1.0.0")
                    && !ModulePackageVerifier.SupportsHostApi(database.Manifest with { HostApiMinimum = "2.5.0" }, "1.0.0"),
                    "database observation packages require a host API range starting at 2.6.0 or later");
                var obsoleteOutput = Path.Combine(root, "obsolete-database");
                try
                {
                    await ModulePackageBuilder.BuildAsync(databaseOptions with
                    {
                        HostApiMinimum = "2.5.0", OutputDirectory = obsoleteOutput,
                    }, now);
                    check(false, "the builder rejects an obsolete database host API range");
                }
                catch (ModulePackageException error) when (error.ProblemCode == "module-package-host-api-incompatible")
                {
                    check(!Directory.EnumerateFileSystemEntries(obsoleteOutput).Any(),
                        "the builder rejects an obsolete database host API range without writing release artifacts");
                }
            }
            ModulePackageBuildResult[] tailscale = [];
            ModulePackageBuildResult[] firewall = [];
            ModulePackageBuildResult[] git = [];
            ModulePackageBuildResult[] docker = [];
            ModulePackageBuildResult[] deployments = [];
            ModulePackageBuildResult? invalidDeployment = null;
            ModulePackageBuildResult[] webServer = [];
            ModulePackageBuildResult[] certificates = [];
            ModulePackageBuildResult[] proxy = [];
            ModulePackageBuildResult[] tunnels = [];
            ModulePackageBuildResult? incompatibleGit = null;
            if (!isolated)
            {
                var tailscalePublish = Path.Combine(AppContext.BaseDirectory, "Modules", "Tailscale");
                var tailscaleOptions = packageOptions with
                {
                    PublishDirectory = tailscalePublish,
                    OutputDirectory = Path.Combine(root, "tailscale-package"),
                    ModuleId = "relaxkonos.tailscale",
                    ReleaseId = "tailscale-1.0.0-" + rid,
                    EntryAssembly = CollectibleTailscaleExecution.AssemblyFile,
                    EntryType = CollectibleTailscaleExecution.EntryType,
                    Capabilities = [ServerCapabilities.Tailscale],
                    Ui = new("Tailscale", "", "", null, "UNLICENSED"),
                };
                tailscale = [await ModulePackageBuilder.BuildAsync(tailscaleOptions, now),
                    await ModulePackageBuilder.BuildAsync(tailscaleOptions with
                    { Version = "2.0.0", ReleaseId = "tailscale-2.0.0-" + rid }, now)];
                var firewallOptions = tailscaleOptions with
                {
                    PublishDirectory = Path.Combine(AppContext.BaseDirectory, "Modules", "Firewall"),
                    OutputDirectory = Path.Combine(root, "firewall-package"),
                    ModuleId = RelaxKonOS.Server.Startup.ServerModules.FirewallId,
                    ReleaseId = "firewall-1.0.0-" + rid,
                    EntryAssembly = CollectibleFirewallExecution.AssemblyFile,
                    EntryType = CollectibleFirewallExecution.EntryType,
                    Capabilities = [ServerCapabilities.Firewall],
                    Ui = new("Firewall", "", "", null, "UNLICENSED"),
                };
                firewall = [await ModulePackageBuilder.BuildAsync(firewallOptions, now),
                    await ModulePackageBuilder.BuildAsync(firewallOptions with
                    { Version = "2.0.0", ReleaseId = "firewall-2.0.0-" + rid }, now)];
                var gitOptions = tailscaleOptions with
                {
                    PublishDirectory = Path.Combine(AppContext.BaseDirectory, "Modules", "Git"),
                    OutputDirectory = Path.Combine(root, "git-package"),
                    ModuleId = RelaxKonOS.Server.Startup.ServerModules.GitId,
                    ReleaseId = "git-1.0.0-" + rid,
                    EntryAssembly = CollectibleGitExecution.AssemblyFile,
                    EntryType = CollectibleGitExecution.EntryType,
                    Capabilities = [ServerCapabilities.Git],
                    CapabilityContractVersions = new Dictionary<string, string> { [ServerCapabilities.Git] = GitApiRoutes.CapabilityContractVersion },
                    Ui = new("Git", "", "", null, "UNLICENSED"),
                };
                git = [await ModulePackageBuilder.BuildAsync(gitOptions, now),
                    await ModulePackageBuilder.BuildAsync(gitOptions with
                    { Version = "2.0.0", ReleaseId = "git-2.0.0-" + rid }, now)];
                incompatibleGit = await ModulePackageBuilder.BuildAsync(gitOptions with
                { Version = "3.0.0", ReleaseId = "git-3.0.0-" + rid, CapabilityContractVersions = null }, now);
                var dockerOptions = tailscaleOptions with
                {
                    PublishDirectory = Path.Combine(AppContext.BaseDirectory, "Modules", "Docker"),
                    OutputDirectory = Path.Combine(root, "docker-package"),
                    ModuleId = RelaxKonOS.Server.Startup.ServerModules.DockerId,
                    ReleaseId = "docker-1.0.0-" + rid,
                    EntryAssembly = DockerComposeExecution.AssemblyFile,
                    EntryType = DockerComposeExecution.EntryType,
                    Capabilities = [ServerCapabilities.Docker],
                    Ui = new("Docker", "", "", null, "UNLICENSED"),
                };
                docker = [await ModulePackageBuilder.BuildAsync(dockerOptions, now),
                    await ModulePackageBuilder.BuildAsync(dockerOptions with
                    { Version = "2.0.0", ReleaseId = "docker-2.0.0-" + rid }, now)];
                var deploymentOptions = dockerOptions with
                {
                    PublishDirectory = Environment.GetEnvironmentVariable("RK_TEST_SIGNED_DEPLOYMENT_PUBLISH")
                        ?? Path.Combine(AppContext.BaseDirectory, "Modules", "ApplicationDeployments"),
                    OutputDirectory = Path.Combine(root, "application-deployments-package"),
                    ModuleId = RelaxKonOS.Server.Startup.ServerModules.ApplicationDeploymentsId,
                    ReleaseId = "application-deployments-1.0.0-" + rid,
                    EntryAssembly = ApplicationArchiveExecution.AssemblyFile,
                    EntryType = ApplicationArchiveExecution.EntryType,
                    Capabilities = [ServerCapabilities.ApplicationDeployments],
                    Ui = new("Application Deployments", "", "", null, "UNLICENSED"),
                };
                deployments = [await ModulePackageBuilder.BuildAsync(deploymentOptions, now),
                    await ModulePackageBuilder.BuildAsync(deploymentOptions with
                    { Version = "2.0.0", ReleaseId = "application-deployments-2.0.0-" + rid }, now)];
                var invalidPublish = Directory.CreateDirectory(Path.Combine(root, "invalid-deployment-publish")).FullName;
                File.Copy(typeof(ApplicationArchiveExtractor).Assembly.Location,
                    Path.Combine(invalidPublish, ApplicationArchiveExecution.AssemblyFile));
                invalidDeployment = await ModulePackageBuilder.BuildAsync(deploymentOptions with
                {
                    PublishDirectory = invalidPublish,
                    Version = "3.0.0",
                    ReleaseId = "application-deployments-invalid-" + rid,
                }, now);
                var webOptions = dockerOptions with
                {
                    PublishDirectory = Path.Combine(AppContext.BaseDirectory, "Modules", "WebServer"),
                    OutputDirectory = Path.Combine(root, "webserver-package"),
                    ModuleId = RelaxKonOS.Server.Startup.ServerModules.WebServerId,
                    ReleaseId = "webserver-1.0.0-" + rid,
                    EntryAssembly = WebServerExecutionCode.AssemblyFile,
                    EntryType = WebServerExecutionCode.EntryType,
                    Dependencies = [new(RelaxKonOS.Server.Startup.ServerModules.CertificatesId, "0.0.0", "9999.0.0")],
                    Capabilities = [ServerCapabilities.WebServer],
                    Ui = new("Web Server", "", "", null, "UNLICENSED"),
                };
                webServer = [await ModulePackageBuilder.BuildAsync(webOptions, now),
                    await ModulePackageBuilder.BuildAsync(webOptions with
                    { Version = "2.0.0", ReleaseId = "webserver-2.0.0-" + rid }, now)];
                var certificateOptions = dockerOptions with
                {
                    PublishDirectory = Path.Combine(AppContext.BaseDirectory, "Modules", "Certificates"),
                    OutputDirectory = Path.Combine(root, "certificates-package"),
                    ModuleId = RelaxKonOS.Server.Startup.ServerModules.CertificatesId,
                    ReleaseId = "certificates-1.0.0-" + rid,
                    EntryAssembly = AcmeExecution.AssemblyFile,
                    EntryType = AcmeExecution.EntryType,
                    Capabilities = [ServerCapabilities.Certificates],
                    Ui = new("Certificates", "", "", null, "UNLICENSED"),
                };
                certificates = [await ModulePackageBuilder.BuildAsync(certificateOptions, now),
                    await ModulePackageBuilder.BuildAsync(certificateOptions with
                    { Version = "2.0.0", ReleaseId = "certificates-2.0.0-" + rid }, now)];
                var proxyOptions = dockerOptions with
                {
                    PublishDirectory = Path.Combine(AppContext.BaseDirectory, "Modules", "Proxy"),
                    OutputDirectory = Path.Combine(root, "proxy-package"),
                    ModuleId = RelaxKonOS.Server.Startup.ServerModules.ProxyId,
                    ReleaseId = "proxy-1.0.0-" + rid,
                    EntryAssembly = ProxyExecutionLoadContext.AssemblyFile,
                    EntryType = ProxyConnectionExecutionGate.OverviewEntryType,
                    Capabilities = [ServerCapabilities.Proxy, ServerCapabilities.GatewayProxy, ServerCapabilities.ProxyServer],
                    Ui = new("Proxy", "", "", null, "UNLICENSED"),
                };
                proxy = [await ModulePackageBuilder.BuildAsync(proxyOptions, now),
                    await ModulePackageBuilder.BuildAsync(proxyOptions with
                    { Version = "2.0.0", ReleaseId = "proxy-2.0.0-" + rid }, now)];
                var tunnelOptions = dockerOptions with
                {
                    PublishDirectory = Path.Combine(AppContext.BaseDirectory, "Modules", "Tunnels"),
                    OutputDirectory = Path.Combine(root, "tunnel-package"),
                    ModuleId = "relaxkonos.tunnels",
                    ReleaseId = "tunnels-1.0.0-" + rid,
                    EntryAssembly = RelaxKonOS.Server.Tunnels.CollectibleTunnelExecution.AssemblyFile,
                    EntryType = RelaxKonOS.Server.Tunnels.CollectibleTunnelExecution.EntryType,
                    Capabilities = [ServerCapabilities.Tunnels],
                    Ui = new("Tunnels", "", "", null, "UNLICENSED"),
                };
                tunnels = [await ModulePackageBuilder.BuildAsync(tunnelOptions, now),
                    await ModulePackageBuilder.BuildAsync(tunnelOptions with
                    { Version = "2.0.0", ReleaseId = "tunnels-2.0.0-" + rid }, now)];
            }
            var envelope = dependent is null ? await File.ReadAllBytesAsync(built.CatalogPath)
                : (await ModulePackageBuilder.SignCatalogAsync(new ModulePackageCatalog(1, "official", 1, now,
                    now.AddHours(1), [Release(built), Release(dependent), Release(incompatible!), Release(database!), Release(incompleteDatabase!),
                        .. tailscale.Select(Release), .. firewall.Select(Release), .. git.Select(Release),
                        .. docker.Select(Release), .. deployments.Select(Release), .. webServer.Select(Release), .. certificates.Select(Release), .. proxy.Select(Release), .. tunnels.Select(Release), Release(incompatibleGit!)], [], []), "builder-key", keyPath)).Envelope;
            static ModulePackageRelease Release(ModulePackageBuildResult result) => new(result.Manifest,
                result.ManifestSha256, result.ArchiveSha256, result.ArchiveBytes,
                $"https://modules.example/{Path.GetFileName(result.ArchivePath)}");
            var policy = new ModulePackageTrustPolicy(1, "official", 1, true, "fixture", purpose,
                "https://modules.example/", dependent is null ? ["fixture-http"]
                    : ["fixture-http", "fixture-dependent", RelaxKonOS.Server.Startup.ServerModules.DatabaseId, "relaxkonos.tailscale",
                        RelaxKonOS.Server.Startup.ServerModules.FirewallId, RelaxKonOS.Server.Startup.ServerModules.GitId, RelaxKonOS.Server.Startup.ServerModules.DockerId, RelaxKonOS.Server.Startup.ServerModules.ApplicationDeploymentsId, RelaxKonOS.Server.Startup.ServerModules.WebServerId,
                        RelaxKonOS.Server.Startup.ServerModules.CertificatesId, RelaxKonOS.Server.Startup.ServerModules.ProxyId, "relaxkonos.tunnels"],
                new Dictionary<string, string> { ["builder-key"] = built.PublicKeySpkiBase64 }, 3600);
            await File.WriteAllTextAsync(Path.Combine(root, "appsettings.host.json"), JsonSerializer.Serialize(new
            {
                ModuleManagement = new { Authority = "managed" },
                ModulePackages = new { Sources = new Dictionary<string, ModulePackageTrustPolicy> { ["official"] = policy } },
            }, RelaxKonOsJsonOptions.Default));

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                ContentRootPath = root,
                EnvironmentName = Environments.Development,
            });
            builder.Logging.ClearProviders();
            builder.Configuration.AddJsonFile("appsettings.host.json", optional: false, reloadOnChange: false);
            builder.Configuration["ModulePackages:Sources:official:CatalogUri"] = "https://modules.example/stable/catalog.json";
            string serviceId;
            using (var initialization = new ModuleManagementStore(builder.Configuration, root)) serviceId = initialization.ServiceId;
            var configuredSources = ModulePackageStore.Sources(root, builder.Configuration, builder.Environment, now);
            check(configuredSources.CatalogRevision == ModulePackageCatalogStore.InitialRevision
                && configuredSources.Sources is [{ SourceId: "official", Status: "refresh-required", Sequence: 0, CatalogUriConfigured: true }]
                && ModulePackageStore.Search(root, builder.Configuration, builder.Environment, null, null, 0, 25, now).Items.Count == 0,
                "a configured remote source is refreshable before first acceptance and exposes no unsigned releases");
            var context = ModulePackageHostConfiguration.Context(serviceId, builder.Configuration, builder.Environment);
            using (var catalog = new ModulePackageCatalogStore(root, serviceId))
                catalog.Accept(envelope, policy, context, ModulePackageCatalogStore.InitialRevision,
                    "package-http", "accept-package-http", now);

            if (preinstalled)
            {
                var offline = await InstalledModuleInstaller.InstallAsync(root, builder.Configuration,
                    builder.Environment, "official", built.ArchivePath, releaseId, now);
                check(ModuleTrustStore.Read(root, offline) is null, "offline installation does not grant code trust");
            }
            var installedCatalog = InstalledModuleCatalog.Load(root);
            using var management = new ModuleManagementStore(builder.Configuration, root, installedCatalog);
            var modules = preinstalled ? RelaxKonOS.Server.Startup.ServerModules.Create(builder.Configuration, installedCatalog)
                : RelaxKonOS.Server.Startup.ServerModules.CreateManaged(management.DesiredIds);
            builder.Services.AddSingleton(management);
            builder.Services.AddSingleton<ModuleManagementExecutor>();
            builder.Services.AddHostedService(services => services.GetRequiredService<ModuleManagementExecutor>());
            builder.Services.AddSingleton(modules);
            builder.Services.AddSingleton(ServerModuleContext.Create(builder.Configuration, builder.Environment, "memory"));
            builder.Services.AddAuthentication("module-test").AddScheme<AuthenticationSchemeOptions, ModuleTestAuthentication>("module-test", _ => { });
            builder.Services.AddAuthorization(options => options.AddPolicy(ServerModuleManagementEndpoints.ManagePolicy,
                item => item.RequireAuthenticatedUser().RequireAssertion(context =>
                    ServerModuleManagementEndpoints.CanManage(context.User))));

            await using var app = builder.Build();
            app.UseAuthentication(); app.UseAuthorization();
            app.MapGet(ServerApiRoutes.Modules, async (HttpContext http, CancellationToken ct) => Results.Ok(
                (await modules.DescribeAsync(http.RequestServices, http.RequestServices.GetRequiredService<ServerModuleContext>(), ct))
                    .Select(module => ServerModuleManagementEndpoints.ForActor(module, http.User)))).RequireAuthorization();
            app.MapServerModuleManagementEndpoints();
            app.Urls.Add("http://127.0.0.1:0");
            await app.StartAsync();
            using var client = new HttpClient { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
            client.DefaultRequestHeaders.Add("test-user", ModuleTestAuthentication.Admin);
            if (database is not null)
            {
                var databaseOffers = await client.GetFromJsonAsync<ServerModuleStorePageDto>(
                    ServerModuleManagementRoutes.ModuleStoreSearch + "?q=" + RelaxKonOS.Server.Startup.ServerModules.DatabaseId, RelaxKonOsJsonOptions.Default);
                var completeOffer = databaseOffers?.Items.Single(item => item.ReleaseId == database.Manifest.ReleaseId);
                check(database.Manifest.Capabilities.Length == 0 && completeOffer is
                    { ModuleId: RelaxKonOS.Server.Startup.ServerModules.DatabaseId, Capabilities: [ServerCapabilities.Database], RidCompatible: true, BlockedBy: [] },
                    "the accepted official database offer advertises the Core-owned database capability");
                var incompleteOffer = databaseOffers?.Items.Single(item => item.ReleaseId == incompleteDatabase!.Manifest.ReleaseId);
                check(incompleteOffer?.BlockedBy.Any(blocker => blocker.ProblemCode == InstalledModuleInstaller.MissingDatabaseRuntimeFiles) == true,
                    "the store labels the incomplete signed Databases release as blocked");
                var desktopSession = System.Reflection.DispatchProxy.Create<RelaxKonOS.Client.Services.Auth.IAuthSession, JointDeploymentAcceptance.SessionProxy>();
                var desktopIdentity = (JointDeploymentAcceptance.SessionProxy)(object)desktopSession;
                desktopIdentity.Url = client.BaseAddress!.AbsoluteUri;
                desktopIdentity.ConnectionIdentity = serviceId;
                var desktopClient = new RelaxKonOS.Client.Services.Modules.ServerModuleManagementClient(client, desktopSession);
                var snapshot = await new RelaxKonOS.Client.Services.Modules.ModuleDeploymentCatalog(desktopClient).ReadAsync(default);
                check(snapshot.Store.Values.Where(item => item.ModuleId == RelaxKonOS.Server.Startup.ServerModules.DatabaseId)
                        .Select(item => item.ReleaseId).SequenceEqual([database.Manifest.ReleaseId])
                    && snapshot.Releases.All(release => release.Package.Id != RelaxKonOS.Server.Startup.ServerModules.DatabaseId
                        || release.Version != incompleteDatabase!.Manifest.Version),
                    "desktop deployment accepts only the complete Databases release from the live store");
                var databaseKey = new DesktopDeployment.DeploymentPackageKey(DesktopDeployment.DeploymentPackageKind.ServerModule, RelaxKonOS.Server.Startup.ServerModules.DatabaseId);
                var desktopRelease = new DesktopDeployment.DeploymentRelease(new(DesktopDeployment.DeploymentPackageKind.Application, "fixture.database-desktop"),
                    "1.0.0", "fixture-desktop", false,
                    [new(databaseKey, database.Manifest.Version, Capability: ServerCapabilities.Database)],
                    System.Collections.Immutable.ImmutableDictionary<string, string>.Empty);
                var downloadableReleases = snapshot.Releases.Where(release => snapshot.Store.ContainsKey(release.ArtifactIdentity)).ToArray();
                var deployment = DesktopDeployment.DeploymentResolver.Resolve(desktopRelease, downloadableReleases, []);
                check(deployment.Succeeded && deployment.OrderedReleases is [var chosen, _]
                    && chosen.Package == databaseKey && chosen.Version == database.Manifest.Version
                    && chosen.ArtifactIdentity.EndsWith(database.ArchiveSha256, StringComparison.Ordinal),
                    "the deployment resolver chooses the complete older Databases archive and its digest");
                var needsNewer = desktopRelease with { Requires = [new(databaseKey, incompleteDatabase!.Manifest.Version, Capability: ServerCapabilities.Database)] };
                var unavailable = DesktopDeployment.DeploymentResolver.Resolve(needsNewer, downloadableReleases, []);
                check(!unavailable.Succeeded && unavailable.ProblemPackage == databaseKey,
                    "the deployment resolver refuses a minimum version that only the incomplete package can meet");
                try
                {
                    using var download = new PackageDownloadHandler(await File.ReadAllBytesAsync(incompleteDatabase!.ArchivePath));
                    await ModulePackageDownloader.DownloadAsync(root, builder.Configuration, builder.Environment,
                        "official", incompleteDatabase.Manifest.ReleaseId, now, download);
                    check(false, "the downloader refuses the incomplete Databases release");
                }
                catch (ModulePackageException error) when (error.ProblemCode == InstalledModuleInstaller.MissingDatabaseRuntimeFiles)
                {
                    check(true, "the downloader refuses the incomplete Databases release");
                }
                using var incompleteUpload = await client.PostAsync(ServerModuleManagementRoutes.PackageUpload,
                    new ByteArrayContent(await File.ReadAllBytesAsync(incompleteDatabase!.ArchivePath)));
                incompleteUpload.EnsureSuccessStatusCode();
                var staged = (await incompleteUpload.Content.ReadFromJsonAsync<ServerModulePackageUploadDto>(RelaxKonOsJsonOptions.Default))!;
                using var rejectedPlan = await client.PostAsJsonAsync(ServerModuleManagementRoutes.PackagePlans,
                    new ServerModulePackageInstallRequest("official", incompleteDatabase.Manifest.ReleaseId, staged.UploadId), RelaxKonOsJsonOptions.Default);
                check(rejectedPlan.StatusCode == HttpStatusCode.Conflict
                    && (await rejectedPlan.Content.ReadAsStringAsync()).Contains(InstalledModuleInstaller.MissingDatabaseRuntimeFiles, StringComparison.Ordinal),
                    "the HTTP install preview refuses to freeze an incomplete Databases release");
                using var rejectedAutoPlan = await client.PostAsJsonAsync(ServerModuleManagementRoutes.PackageAutoPlan,
                    new ServerModulePackageAutoPlanRequest(staged.UploadId), RelaxKonOsJsonOptions.Default);
                check(rejectedAutoPlan.StatusCode == HttpStatusCode.Conflict
                    && (await rejectedAutoPlan.Content.ReadAsStringAsync()).Contains(InstalledModuleInstaller.MissingDatabaseRuntimeFiles, StringComparison.Ordinal)
                    && !File.Exists(Path.Combine(root, "data", "module-management", "package-plans.json")),
                    "automatic preview reports the signed Databases runtime conflict without persisting a plan");
            }

            foreach (var query in new[] { "fixture-http", "FixtureHttp", " sample module " })
            {
                var store = await client.GetFromJsonAsync<ServerModuleStorePageDto>(
                    ServerModuleManagementRoutes.ModuleStoreSearch + "?q=" + Uri.EscapeDataString(query), RelaxKonOsJsonOptions.Default);
                check(store?.Items.Count == (incompatible is null ? 1 : 2)
                    && store.Items.Any(item => item.SourceId == "official"
                        && item.ModuleId == "fixture-http" && item.ArtifactSha256 == built.ArchiveSha256),
                    $"module store search finds the accepted signed release for '{query}'");
            }
            var sources = await client.GetFromJsonAsync<ServerModuleStoreSourcePageDto>(
                ServerModuleManagementRoutes.ModuleStoreSources, RelaxKonOsJsonOptions.Default);
            check(sources?.Sources.Count == 1 && sources.Sources[0].SourceId == "official"
                && sources.Sources[0].Status == "current" && sources.Sources[0].ReleaseCount == (dependent is null ? 1 : 6 + tailscale.Length + firewall.Length + git.Length + docker.Length + deployments.Length + webServer.Length + certificates.Length + proxy.Length + tunnels.Length),
                "module store source inventory reports the accepted catalog revision");

            using var downloadHandler = new PackageDownloadHandler(await File.ReadAllBytesAsync(built.ArchivePath));
            var downloaded = await ModulePackageDownloader.DownloadAsync(root, builder.Configuration, builder.Environment,
                "official", releaseId, now, downloadHandler);
            check(downloaded.Bytes == built.ArchiveBytes && downloaded.Sha256 == built.ArchiveSha256,
                "module store download writes the exact catalog artifact into staging");
            if (incompatibleGit is not null)
            {
                var gitOffers = await client.GetFromJsonAsync<ServerModuleStorePageDto>(
                    ServerModuleManagementRoutes.ModuleStoreSearch + "?q=" + RelaxKonOS.Server.Startup.ServerModules.GitId, RelaxKonOsJsonOptions.Default);
                check(gitOffers?.Items.Single(item => item.Version == "3.0.0").BlockedBy is
                    [{ ProblemCode: RelaxKonOS.Server.Startup.ServerModules.PackageModuleIdConflict }],
                    "the store blocks a correctly signed Git package without its required capability contract");
                try
                {
                    await ModulePackageDownloader.DownloadAsync(root, builder.Configuration, builder.Environment,
                        "official", incompatibleGit.Manifest.ReleaseId, now, downloadHandler);
                    check(false, "the blocked Git package must not download");
                }
                catch (ModulePackageException error) when (error.ProblemCode == RelaxKonOS.Server.Startup.ServerModules.PackageModuleIdConflict)
                {
                    check(true, "the downloader rejects the same package before using the delivery handler");
                }
                using var conflictingUpload = await client.PostAsync(ServerModuleManagementRoutes.PackageUpload,
                    new ByteArrayContent(await File.ReadAllBytesAsync(incompatibleGit.ArchivePath)));
                conflictingUpload.EnsureSuccessStatusCode();
                var conflictingStage = (await conflictingUpload.Content.ReadFromJsonAsync<ServerModulePackageUploadDto>(RelaxKonOsJsonOptions.Default))!;
                using var conflictingPlan = await client.PostAsJsonAsync(ServerModuleManagementRoutes.PackagePlans,
                    new ServerModulePackageInstallRequest("official", incompatibleGit.Manifest.ReleaseId, conflictingStage.UploadId), RelaxKonOsJsonOptions.Default);
                using var conflictProblem = JsonDocument.Parse(await conflictingPlan.Content.ReadAsStringAsync());
                check(!conflictingPlan.IsSuccessStatusCode && conflictProblem.RootElement.GetProperty("problemCode").GetString() == RelaxKonOS.Server.Startup.ServerModules.PackageModuleIdConflict,
                    "a manual upload cannot bypass the same bundled module replacement check");
            }

            string? dependentApplyRoute = null;
            if (dependent is not null)
            {
                using var dependentUpload = await client.PostAsync(ServerModuleManagementRoutes.PackageUpload,
                    new ByteArrayContent(await File.ReadAllBytesAsync(dependent.ArchivePath)));
                dependentUpload.EnsureSuccessStatusCode();
                var stagedDependent = (await dependentUpload.Content.ReadFromJsonAsync<ServerModulePackageUploadDto>(
                    RelaxKonOsJsonOptions.Default))!;
                using var dependentPreview = await client.PostAsJsonAsync(ServerModuleManagementRoutes.PackagePlans,
                    new ServerModulePackageInstallRequest("official", dependent.Manifest.ReleaseId, stagedDependent.UploadId),
                    RelaxKonOsJsonOptions.Default);
                dependentPreview.EnsureSuccessStatusCode();
                var frozenDependent = (await dependentPreview.Content.ReadFromJsonAsync<ServerModulePackagePlanDto>(
                    RelaxKonOsJsonOptions.Default))!;
                dependentApplyRoute = ServerModuleManagementRoutes.PackagePlanApply.Replace("{planId:guid}", frozenDependent.PlanId.ToString());
                using var premature = await client.PostAsync(dependentApplyRoute, null);
                using var problem = JsonDocument.Parse(await premature.Content.ReadAsStringAsync());
                check(!premature.IsSuccessStatusCode && InstalledModuleStore.Read(root).Count == 0
                    && problem.RootElement.GetProperty("problemCode").GetString() == "module-package-dependency-missing",
                    "a signed dependent package can be frozen before its predecessor, but cannot apply before installation");
            }

            var upload = await client.PostAsync(ServerModuleManagementRoutes.PackageUpload,
                new ByteArrayContent(await File.ReadAllBytesAsync(built.ArchivePath)));
            upload.EnsureSuccessStatusCode();
            var uploaded = (await upload.Content.ReadFromJsonAsync<ServerModulePackageUploadDto>(RelaxKonOsJsonOptions.Default))!;
            check(uploaded.Bytes == built.ArchiveBytes && uploaded.Sha256 == built.ArchiveSha256,
                "HTTP upload stages the exact package bytes and digest");

            var autoResponse = await client.PostAsJsonAsync(ServerModuleManagementRoutes.PackageAutoPlan,
                new ServerModulePackageAutoPlanRequest(uploaded.UploadId), RelaxKonOsJsonOptions.Default);
            autoResponse.EnsureSuccessStatusCode();
            var autoPlan = (await autoResponse.Content.ReadFromJsonAsync<ServerModulePackagePlanDto>(RelaxKonOsJsonOptions.Default))!;
            check(autoPlan.ModuleId == "fixture-http" && autoPlan.Version == "1.0.0" && autoPlan.SourceId == "official"
                && autoPlan.ArtifactSha256 == built.ArchiveSha256,
                "HTTP auto plan resolves an uploaded archive through the accepted catalog without caller source hints");

            var planResponse = await client.PostAsJsonAsync(ServerModuleManagementRoutes.PackagePlans,
                new ServerModulePackageInstallRequest("official", releaseId, uploaded.UploadId), RelaxKonOsJsonOptions.Default);
            planResponse.EnsureSuccessStatusCode();
            var plan = (await planResponse.Content.ReadFromJsonAsync<ServerModulePackagePlanDto>(RelaxKonOsJsonOptions.Default))!;
            check(plan.ModuleId == "fixture-http" && plan.Version == "1.0.0" && plan.ArtifactSha256 == built.ArchiveSha256
                && plan.ManifestSha256 == built.ManifestSha256,
                "HTTP package plan binds the exact module release and archive identity");

            var planStatusRoute = ServerModuleManagementRoutes.PackagePlan.Replace("{planId:guid}", plan.PlanId.ToString());
            var statusBefore = await client.GetFromJsonAsync<ServerModulePackagePlanDto>(planStatusRoute, RelaxKonOsJsonOptions.Default);
            check(statusBefore?.PlanId == plan.PlanId && statusBefore.AppliedOperationId is null,
                "HTTP package plan status reads the original frozen plan without applying it");
            var otherPlanRoute = ServerModuleManagementRoutes.PackagePlan.Replace("{planId:guid}", autoPlan.PlanId.ToString());
            var storedPlans = ModulePackagePlanStore.Read(root).ToArray();
            var otherPlans = storedPlans.Select(item => item.PlanId == autoPlan.PlanId ? item with { Actor = "another-controller" } : item).ToArray();
            await File.WriteAllBytesAsync(ModulePackagePlanStore.PathFor(root),
                JsonSerializer.SerializeToUtf8Bytes(new ModulePackagePlanDocument(3, otherPlans), RelaxKonOsJsonOptions.Default));
            using (var forbidden = await client.GetAsync(otherPlanRoute))
                check(forbidden.StatusCode == System.Net.HttpStatusCode.Forbidden,
                    "HTTP package plan status refuses a different controller actor");
            var expiredPlans = storedPlans.Select(item => item.PlanId == autoPlan.PlanId
                ? item with { CreatedAt = now.AddMinutes(-20), ExpiresAt = now.AddMinutes(-10) } : item).ToArray();
            await File.WriteAllBytesAsync(ModulePackagePlanStore.PathFor(root),
                JsonSerializer.SerializeToUtf8Bytes(new ModulePackagePlanDocument(3, expiredPlans), RelaxKonOsJsonOptions.Default));
            var expiredStatus = await client.GetFromJsonAsync<ServerModulePackagePlanDto>(otherPlanRoute, RelaxKonOsJsonOptions.Default);
            check(expiredStatus?.PlanId == autoPlan.PlanId && expiredStatus.AppliedOperationId is null,
                "HTTP expired package plan remains readable without executing it");
            using (var expiredApply = await client.PostAsync(
                ServerModuleManagementRoutes.PackagePlanApply.Replace("{planId:guid}", autoPlan.PlanId.ToString()), null))
                check(expiredApply.StatusCode == System.Net.HttpStatusCode.Conflict,
                    "HTTP expired unapplied package plan cannot be executed");

            if (isolated)
            {
                check(plan.Runtime == "module-host" && plan.Privileges.Single().Kind == ModuleCapabilityCatalog.ServiceManage
                    && plan.Privileges.Single().Executable
                    && plan.Privileges.Single().Resources.Single().Contains("fixture.service", StringComparison.Ordinal),
                    "install preview exposes runtime and the structured declared capability scope");
                using var direct = await client.PostAsJsonAsync(ServerModuleManagementRoutes.PackageInstall,
                    new ServerModulePackageInstallRequest("official", releaseId, uploaded.UploadId), RelaxKonOsJsonOptions.Default);
                check(direct.StatusCode == System.Net.HttpStatusCode.Conflict
                    && InstalledModuleStore.Read(root).Count == (preinstalled ? 1 : 0),
                    "direct install cannot bypass frozen-plan code trust confirmation");
            }
            var applyResponse = await client.PostAsync(
                ServerModuleManagementRoutes.PackagePlanApply.Replace("{planId:guid}", plan.PlanId.ToString()), null);
            if (!applyResponse.IsSuccessStatusCode)
                throw new InvalidOperationException("Package apply failed: " + (int)applyResponse.StatusCode + " " + await applyResponse.Content.ReadAsStringAsync());
            var applied = (await applyResponse.Content.ReadFromJsonAsync<ServerModulePackageInstallResultDto>(RelaxKonOsJsonOptions.Default))!;
            check(applied.Record.ModuleId == "fixture-http" && applied.Record.Version == "1.0.0",
                "HTTP package plan apply installs the frozen release");

            if (isolated)
            {
                var actual = InstalledModuleStore.Read(root).Single();
                check(actual.Runtime == "module-host" && ModuleTrustStore.Read(root, actual)?.Trusted == true,
                    "confirmed signed third-party installation writes exact code trust without loading code");
            }
            var installed = (await client.GetFromJsonAsync<ServerInstalledModulePageDto>(
                ServerModuleManagementRoutes.InstalledPackages, RelaxKonOsJsonOptions.Default))!;
            var operations = (await client.GetFromJsonAsync<ServerPackageOperationPageDto>(
                ServerModuleManagementRoutes.PackageOperations, RelaxKonOsJsonOptions.Default))!;
            check(installed.Items.Single().Active && installed.Items.Single().Version == "1.0.0"
                && operations.Items.Single().State == ModulePackageOperationState.AwaitingRestart,
                "HTTP install exposes installed and awaiting-restart facts without claiming effective");

            ModulePackageOperationStore.VerifyStartup(root, InstalledModuleStore.Read(root), "package-http-generation",
                DateTimeOffset.UtcNow);
            check(ModulePackageOperationStore.Read(root).Single().State == ModulePackageOperationState.Succeeded,
                "startup verification marks the HTTP install succeeded only after the installed fact matches");
            var verified = (await client.GetFromJsonAsync<ServerPackageOperationPageDto>(
                ServerModuleManagementRoutes.PackageOperations, RelaxKonOsJsonOptions.Default))!;
            check(verified.Items.Single().State == ModulePackageOperationState.Succeeded,
                "startup verification result remains readable through the package operation API");
            var receiptRoute = ServerModuleManagementRoutes.PackageOperation.Replace("{operationId:guid}", applied.OperationId.ToString("D"));
            var receipt = await client.GetFromJsonAsync<ServerPackageOperationDto>(receiptRoute, RelaxKonOsJsonOptions.Default);
            check(receipt == verified.Items.Single(),
                "the exact receipt endpoint returns the same verified result as the operation history");
            using var missingReceipt = await client.GetAsync(ServerModuleManagementRoutes.PackageOperation
                .Replace("{operationId:guid}", Guid.NewGuid().ToString("D")));
            check(missingReceipt.StatusCode == HttpStatusCode.NotFound, "an unknown exact receipt returns HTTP 404");

            var replayResponse = await client.PostAsync(
                ServerModuleManagementRoutes.PackagePlanApply.Replace("{planId:guid}", plan.PlanId.ToString()), null);
            replayResponse.EnsureSuccessStatusCode();
            var replay = (await replayResponse.Content.ReadFromJsonAsync<ServerModulePackageInstallResultDto>(RelaxKonOsJsonOptions.Default))!;
            check(replay.OperationId == applied.OperationId && replay.Record.Version == "1.0.0",
                "HTTP package plan apply is idempotent after the upload has been consumed");
            var statusAfter = await client.GetFromJsonAsync<ServerModulePackagePlanDto>(planStatusRoute, RelaxKonOsJsonOptions.Default);
            check(statusAfter?.AppliedOperationId == applied.OperationId,
                "HTTP package plan status resolves the original receipt after a lost response");
            check(ModulePackagePlanStore.MarkApplied(root, plan.PlanId, applied.OperationId, now.AddHours(3)).AppliedOperationId == applied.OperationId,
                "accepted package completion can persist its receipt after the preview expiry");
            if (dependentApplyRoute is not null)
            {
                using var applyDependent = await client.PostAsync(dependentApplyRoute, null);
                if (!applyDependent.IsSuccessStatusCode)
                    throw new InvalidOperationException("Dependent package apply failed: " + await applyDependent.Content.ReadAsStringAsync());
                var installedDependent = (await applyDependent.Content.ReadFromJsonAsync<ServerModulePackageInstallResultDto>(
                    RelaxKonOsJsonOptions.Default))!;
                check(installedDependent.Record.ModuleId == "fixture-dependent"
                    && installedDependent.Record.Requires.SequenceEqual(["fixture-http"]),
                    "the same frozen dependent plan installs once its signed predecessor has been installed");
            }
            if (incompatible is not null)
            {
                using var updateUpload = await client.PostAsync(ServerModuleManagementRoutes.PackageUpload,
                    new ByteArrayContent(await File.ReadAllBytesAsync(incompatible.ArchivePath)));
                updateUpload.EnsureSuccessStatusCode();
                var uploadedUpdate = (await updateUpload.Content.ReadFromJsonAsync<ServerModulePackageUploadDto>(
                    RelaxKonOsJsonOptions.Default))!;
                using var updatePreview = await client.PostAsJsonAsync(ServerModuleManagementRoutes.PackagePlans,
                    new ServerModulePackageInstallRequest("official", incompatible.Manifest.ReleaseId, uploadedUpdate.UploadId),
                    RelaxKonOsJsonOptions.Default);
                updatePreview.EnsureSuccessStatusCode();
                var update = (await updatePreview.Content.ReadFromJsonAsync<ServerModulePackagePlanDto>(RelaxKonOsJsonOptions.Default))!;
                using var denied = await client.PostAsync(ServerModuleManagementRoutes.PackagePlanApply.Replace("{planId:guid}", update.PlanId.ToString()), null);
                using var problem = JsonDocument.Parse(await denied.Content.ReadAsStringAsync());
                check(!denied.IsSuccessStatusCode
                    && problem.RootElement.GetProperty("problemCode").GetString() == "module-package-dependency-version"
                    && InstalledModuleStore.Read(root).Single(record => record.ModuleId == "fixture-http").Version == "1.0.0",
                    "module upgrade respects the version range of an installed dependent and preserves the active version");
            }
            var retainedPlans = ModulePackagePlanStore.Read(root).Select(item => item with
                { CreatedAt = now.AddHours(-3), ExpiresAt = now.AddHours(-2) }).ToArray();
            await File.WriteAllBytesAsync(ModulePackagePlanStore.PathFor(root),
                JsonSerializer.SerializeToUtf8Bytes(new ModulePackagePlanDocument(3, retainedPlans), RelaxKonOsJsonOptions.Default));
            var expiredApplied = await client.GetFromJsonAsync<ServerModulePackagePlanDto>(planStatusRoute, RelaxKonOsJsonOptions.Default);
            check(expiredApplied?.AppliedOperationId == applied.OperationId,
                "HTTP expired applied plan retains the original operation reference");
            using var uploadAgain = await client.PostAsync(ServerModuleManagementRoutes.PackageUpload,
                new ByteArrayContent(await File.ReadAllBytesAsync(built.ArchivePath)));
            uploadAgain.EnsureSuccessStatusCode();
            var uploadedAgain = (await uploadAgain.Content.ReadFromJsonAsync<ServerModulePackageUploadDto>(RelaxKonOsJsonOptions.Default))!;
            using var createAgain = await client.PostAsJsonAsync(ServerModuleManagementRoutes.PackageAutoPlan,
                new ServerModulePackageAutoPlanRequest(uploadedAgain.UploadId), RelaxKonOsJsonOptions.Default);
            createAgain.EnsureSuccessStatusCode();
            var afterPrune = ModulePackagePlanStore.Read(root);
            check(afterPrune.Any(item => item.PlanId == plan.PlanId && item.AppliedOperationId == applied.OperationId)
                && afterPrune.All(item => item.PlanId != autoPlan.PlanId),
                "new plan creation prunes expired unexecuted plans but retains applied receipt references");
            if (tailscale.Length != 0)
            {
                await VerifyExecutionPackageVersionsAsync<InstalledTailscaleModule>(client, root, tailscale, check);
                await VerifyExecutionPackageVersionsAsync<InstalledFirewallModule>(client, root, firewall, check);
                await VerifyExecutionPackageVersionsAsync<InstalledGitModule>(client, root, git, check);
                await VerifyExecutionPackageVersionsAsync<InstalledDockerModule>(client, root, docker, check);
                await VerifyExecutionPackageVersionsAsync<InstalledApplicationDeploymentsModule>(client, root, deployments, check);
                var originalDeployment = InstalledModuleStore.Read(root)
                    .Single(record => record.ModuleId == RelaxKonOS.Server.Startup.ServerModules.ApplicationDeploymentsId);
                await using (var invalidArchive = File.OpenRead(invalidDeployment!.ArchivePath))
                {
                    try
                    {
                        await InstalledModuleInstaller.InstallVerifiedAsync(root, "official", invalidDeployment.Manifest,
                            invalidDeployment.ManifestSha256, invalidDeployment.ArchiveSha256, invalidArchive, now);
                        throw new InvalidOperationException("The installer accepted a deployment package without a build context entry point.");
                    }
                    catch (ModulePackageException error) when (error.ProblemCode == "module-package-execution-contract")
                    {
                        var selectedDeployment = InstalledModuleStore.Read(root).Single(record => record.ModuleId == RelaxKonOS.Server.Startup.ServerModules.ApplicationDeploymentsId);
                        check(selectedDeployment.Version == originalDeployment.Version && selectedDeployment.ArtifactSha256 == originalDeployment.ArtifactSha256,
                            "rejecting an invalid deployment execution contract preserves the selected signed package");
                    }
                }
                var legacyRoot = Path.Combine(root, "legacy-deployment-host");
                var legacyPath = $"packages/{invalidDeployment.Manifest.ModuleId}/{invalidDeployment.Manifest.Version}";
                var legacyDirectory = Path.Combine(legacyRoot, "data", "module-management", legacyPath);
                System.IO.Compression.ZipFile.ExtractToDirectory(invalidDeployment.ArchivePath, legacyDirectory);
                var legacyRecord = originalDeployment with
                {
                    Version = invalidDeployment.Manifest.Version,
                    ReleaseId = invalidDeployment.Manifest.ReleaseId,
                    PackagePath = legacyPath,
                    ManifestSha256 = invalidDeployment.ManifestSha256,
                    ArtifactSha256 = invalidDeployment.ArchiveSha256,
                };
                InstalledModuleStore.Write(legacyRoot, [legacyRecord]);
                await using (var legacyArchive = File.OpenRead(invalidDeployment.ArchivePath))
                {
                    try
                    {
                        await InstalledModuleInstaller.InstallVerifiedAsync(legacyRoot, "official", invalidDeployment.Manifest,
                            invalidDeployment.ManifestSha256, invalidDeployment.ArchiveSha256, legacyArchive, now);
                        throw new InvalidOperationException("Retry accepted a selected deployment package with an obsolete contract.");
                    }
                    catch (ModulePackageException error) when (error.ProblemCode == "module-package-execution-contract")
                    {
                        check(InstalledModuleStore.Read(legacyRoot).Single().ArtifactSha256 == legacyRecord.ArtifactSha256,
                            "retry revalidates an already selected deployment package without changing its record");
                    }
                }
                InstalledModuleStore.WriteInstallMetadata(legacyDirectory, legacyRecord);
                var restoredDirectory = Path.Combine(legacyRoot, "data", "module-management", originalDeployment.PackagePath);
                System.IO.Compression.ZipFile.ExtractToDirectory(deployments[0].ArchivePath, restoredDirectory);
                InstalledModuleStore.WriteInstallMetadata(restoredDirectory, originalDeployment);
                InstalledModuleStore.Write(legacyRoot, [originalDeployment]);
                try
                {
                    await InstalledModuleInstaller.RollbackAsync(legacyRoot, builder.Configuration,
                        legacyRecord.ModuleId, legacyRecord.Version);
                    throw new InvalidOperationException("Rollback selected a deployment package with an obsolete contract.");
                }
                catch (ModulePackageException error) when (error.ProblemCode == "module-package-execution-contract")
                {
                    check(InstalledModuleStore.Read(legacyRoot).Single().ArtifactSha256 == originalDeployment.ArtifactSha256,
                        "rollback to an incompatible archived deployment package preserves the current selection");
                }
                if (Environment.GetEnvironmentVariable("RK_TEST_SIGNED_DEPLOYMENT_RUNNER") is { Length: > 0 } deploymentRunner)
                    await VerifyLiveInstalledDeploymentAsync(root, deploymentRunner, check);
                var deploymentHost = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root });
                var deploymentModule = InstalledModuleCatalog.Load(root).OfType<InstalledApplicationDeploymentsModule>().Single();
                deploymentModule.ConfigureServices(deploymentHost, ServerModuleContext.Create(deploymentHost.Configuration, deploymentHost.Environment, "memory"));
                await using (var deploymentApp = deploymentHost.Build())
                {
                    var executor = deploymentApp.Services.GetRequiredService<ApplicationArchiveExecution>();
                    var contextRoot = Path.Combine(root, "deleted-application-contexts");
                    var deletedApplication = Guid.NewGuid();
                    var expiredContext = Directory.CreateDirectory(Path.Combine(contextRoot, $"{deletedApplication:N}-{Guid.NewGuid():N}")).FullName;
                    var activeContext = Directory.CreateDirectory(Path.Combine(contextRoot, $"{deletedApplication:N}-{Guid.NewGuid():N}")).FullName;
                    var unrelatedContext = Directory.CreateDirectory(Path.Combine(contextRoot, $"{Guid.NewGuid():N}-{Guid.NewGuid():N}")).FullName;
                    executor.PruneBuildContexts(contextRoot, new HashSet<string>(StringComparer.Ordinal) { activeContext }, deletedApplication);
                    check(!Directory.Exists(expiredContext) && Directory.Exists(activeContext) && Directory.Exists(unrelatedContext),
                        "the rolled-back signed module cleans only inactive contexts for the deleted application");
                    async Task<string> PrepareAsync(string source, string destination, DeploymentPlan plan, ApplicationDeploymentOptions options)
                    {
                        using var archive = new MemoryStream();
                        System.IO.Compression.ZipFile.CreateFromDirectory(source, archive,
                            System.IO.Compression.CompressionLevel.Fastest, includeBaseDirectory: true);
                        archive.Position = 0;
                        return await executor.PrepareBuildContextAsync(archive, destination, plan, ApplicationWorkloadKind.Web, 8080, options, default);
                    }

                    var javaSource = Directory.CreateDirectory(Path.Combine(root, "java-publish")).FullName;
                    var destination = Path.Combine(root, "java-context");
                    await File.WriteAllTextAsync(Path.Combine(javaSource, ".dockerignore"), "*\n");
                    using (var jar = System.IO.Compression.ZipFile.Open(Path.Combine(javaSource, "demo.jar"), System.IO.Compression.ZipArchiveMode.Create))
                    using (var manifest = jar.CreateEntry("META-INF/MANIFEST.MF").Open()) manifest.Write("Main-Class: Demo\n"u8);
                    var options = new ApplicationDeploymentOptions
                    {
                        DotNetSelfContainedBaseImage = "mcr.microsoft.com/dotnet/runtime-deps:9.0",
                        DotNetWebBaseImage = "mcr.microsoft.com/dotnet/aspnet:9.0",
                        DotNetWorkerBaseImage = "mcr.microsoft.com/dotnet/runtime:9.0",
                    };
                    var payloadPlan = new DeploymentPlan(ApplicationSourceKind.JavaJar, "1.0", "fixture:1.0",
                        "eclipse-temurin:21-jre-jammy", null, null, null, [], false);
                    var entryPoint = await PrepareAsync(javaSource, destination, payloadPlan, options);
                    var dockerfile = await File.ReadAllTextAsync(Path.Combine(destination, "Dockerfile"));
                    check(entryPoint == "java -jar /app/app.jar"
                        && dockerfile.StartsWith("FROM eclipse-temurin:21-jre-jammy", StringComparison.Ordinal)
                        && dockerfile.Contains("\"-jar\",\"/app/app.jar\"", StringComparison.Ordinal)
                        && File.Exists(Path.Combine(destination, "app.jar")) && !File.Exists(Path.Combine(destination, "demo.jar"))
                        && !(await File.ReadAllTextAsync(Path.Combine(destination, ".dockerignore"))).Contains('*'),
                        "rolled-back Application Deployments package writes the generated build files");
                    var pythonSource = Directory.CreateDirectory(Path.Combine(root, "python-publish")).FullName;
                    destination = Path.Combine(root, "python-context");
                    await File.WriteAllTextAsync(Path.Combine(pythonSource, "requirements.txt"), "example==1.0.0\n");
                    await File.WriteAllTextAsync(Path.Combine(pythonSource, "demo.py"), "print('hello')\n");
                    payloadPlan = payloadPlan with { SourceKind = ApplicationSourceKind.PythonProject, BaseImage = "python:3.12-slim", ProgramEntry = "demo" };
                    entryPoint = await PrepareAsync(pythonSource, destination, payloadPlan, options);
                    dockerfile = await File.ReadAllTextAsync(Path.Combine(destination, "Dockerfile"));
                    check(entryPoint == "python -m demo"
                        && dockerfile.Contains("RUN pip install --requirement /app/requirements.txt", StringComparison.Ordinal)
                        && dockerfile.Contains("ENTRYPOINT [\"python\",\"-m\",\"demo\"]", StringComparison.Ordinal),
                        "rolled-back Application Deployments package prepares a locked Python payload");
                    var dotnetSource = Directory.CreateDirectory(Path.Combine(root, "dotnet-publish")).FullName;
                    destination = Path.Combine(root, "dotnet-context");
                    await File.WriteAllTextAsync(Path.Combine(dotnetSource, "Demo.dll"), "fixture");
                    await File.WriteAllTextAsync(Path.Combine(dotnetSource, "Demo.runtimeconfig.json"),
                        """{"runtimeOptions":{"tfm":"net10.0","frameworks":[{"name":"Microsoft.AspNetCore.App"}]}}""");
                    payloadPlan = payloadPlan with { SourceKind = ApplicationSourceKind.DotNetPublish, BaseImage = null, RuntimeVersion = "10.0", ProgramEntry = null };
                    entryPoint = await PrepareAsync(dotnetSource, destination, payloadPlan, options);
                    dockerfile = await File.ReadAllTextAsync(Path.Combine(destination, "Dockerfile"));
                    check(entryPoint == "dotnet Demo.dll" && dockerfile.StartsWith("FROM mcr.microsoft.com/dotnet/aspnet:10.0", StringComparison.Ordinal),
                        "rolled-back Application Deployments package selects the .NET publish entry and matching base image");
                }
                await VerifyExecutionPackageVersionsAsync<InstalledCertificateModule>(client, root, certificates, check);
                await VerifyExecutionPackageVersionsAsync<InstalledWebServerModule>(client, root, webServer, check);
                await VerifyExecutionPackageVersionsAsync<InstalledProxyModule>(client, root, proxy, check);
                await VerifyExecutionPackageVersionsAsync<InstalledTunnelsModule>(client, root, tunnels, check);
                var tunnelHost = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root });
                var tunnelModules = RelaxKonOS.Server.Startup.ServerModules.CreateManaged(new HashSet<string> { "relaxkonos.tunnels" }, InstalledModuleCatalog.Load(root));
                tunnelModules.ConfigureServices(tunnelHost, ServerModuleContext.Create(tunnelHost.Configuration, tunnelHost.Environment, "sqlite"));
                await using (var restoredTunnelHost = tunnelHost.Build())
                {
                    var execution = restoredTunnelHost.Services.GetRequiredService<RelaxKonOS.ServerModule.Tunnels.Contracts.ITunnelExecution>();
                    var request = new RelaxKonOS.Protocol.Tunnels.UpsertTunnelDefinitionRequest(Guid.Empty, "name",
                        RelaxKonOS.Protocol.Tunnels.TunnelProtocol.Http, "127.0.0.1", 8080, null, null, true, false, false);
                    check(execution.ValidateDefinition(request) == "tunnel.domain_required",
                        "a fresh Core host validates tunnel definitions through the restored signed execution package");
                }
                var proxyHost = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root });
                var proxyModules = RelaxKonOS.Server.Startup.ServerModules.CreateManaged(new HashSet<string> { RelaxKonOS.Server.Startup.ServerModules.ProxyId }, InstalledModuleCatalog.Load(root));
                proxyModules.ConfigureServices(proxyHost, ServerModuleContext.Create(proxyHost.Configuration, proxyHost.Environment, "memory"));
                await using (var restoredProxyHost = proxyHost.Build())
                    check(!ReferenceEquals(restoredProxyHost.Services.GetRequiredService<ProxyConnectionExecutionGate>(), ProxyConnectionExecutionGate.Shared),
                        "a fresh Core host validates restored Proxy overview, subscription and direct publication executors from the installed package");
                await VerifyRestoredWebServerAsync(root, check);
                var dockerHost = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root });
                dockerHost.Services.Configure<DockerComposeOptions>(options =>
                    options.DataDirectory = Path.Combine(root, "compose-acceptance"));
                var mirrorOwner = Guid.NewGuid();
                var mirrors = new InMemoryImageMirrorRepository();
                var selectedMirror = mirrors.Create(new RelaxKonOS.Server.Domain.ImageMirror
                { UserId = mirrorOwner, Target = ImageMirrorTarget.Docker, Name = "Acceptance", Endpoint = "mirror.example:8443" });
                check(mirrors.Select(mirrorOwner, ImageMirrorTarget.Docker, selectedMirror.Id), "the Docker fixture selects a mirror for its test owner");
                dockerHost.Services.AddSingleton<IImageMirrorRepository>(mirrors);
                dockerHost.Services.AddSingleton<IPrivilegedOperationTransport, DisabledPrivilegedOperationTransport>();
                dockerHost.Services.AddSingleton<DockerStackOperationStore>();
                dockerHost.Services.AddSingleton<RelaxKonOS.Server.EventAlerts.IOperationalEventPublisher, NoOperationalEvents>();
                dockerHost.Services.AddSingleton(System.Reflection.DispatchProxy.Create<IDockerEngineService, GitRepositoryAssemblyChecks.RejectTransport>());
                var dockerModules = RelaxKonOS.Server.Startup.ServerModules.CreateManaged(new HashSet<string> { RelaxKonOS.Server.Startup.ServerModules.DockerId }, InstalledModuleCatalog.Load(root));
                dockerModules.ConfigureServices(dockerHost, ServerModuleContext.Create(dockerHost.Configuration, dockerHost.Environment, "memory"));
                await using (var composeHost = dockerHost.Build())
                await using (var composeScope = composeHost.Services.CreateAsyncScope())
                {
                    var compose = composeScope.ServiceProvider.GetRequiredService<IDockerComposeService>();
                    var definition = new DockerStackDefinitionDto("package-check", "services:\n  web:\n    image: nginx:alpine\n");
                    try
                    {
                        await compose.PreviewAsync(definition with { Name = "Invalid Name" });
                        throw new InvalidOperationException("The restored Docker executor accepted an invalid Compose project name.");
                    }
                    catch (DockerStackException error) when (error.ProblemCode == DockerStackProblem.InvalidName)
                    {
                        check(error.StatusCode == 400, "the restored signed Docker executor validates a Compose preview before launching Docker");
                    }
                    var engine = composeScope.ServiceProvider.GetRequiredService<RelaxKonOS.Server.Docker.DockerEngineControlService>();
                    var restart = await engine.ApplyAsync("restart", false, new(true, true, new string('a', 64)));
                    check(!restart.Success && restart.ProblemCode == DockerEngineProblem.ConfirmationRequired,
                        "the restored signed Docker package refuses an unconfirmed Engine restart");
                    var mirrorResolver = composeScope.ServiceProvider.GetRequiredService<IDockerImageMirrorResolver>();
                    check(mirrorResolver.Resolve(mirrorOwner, "docker.io/nginx:alpine") == "mirror.example:8443/library/nginx:alpine"
                        && mirrorResolver.Resolve(mirrorOwner, "ghcr.io/example/app:tag") == "ghcr.io/example/app:tag"
                        && mirrorResolver.Resolve(Guid.NewGuid(), "nginx:alpine") == "nginx:alpine",
                        "the restored signed Docker package rewrites only the owner's eligible Docker Hub reference");
                    if (liveDocker)
                    {
                        var preview = await compose.PreviewAsync(definition);
                        check(preview.Services.Single().Service == "web", "a fresh Core host parses a Compose preview using the restored signed execution package");
                        await VerifyLiveComposeAsync(compose, composeHost.Services.GetRequiredService<DockerStackOperationCoordinator>(),
                            composeHost.Services.GetRequiredService<DockerStackOperationStore>(), check);
                    }
                }
                if (database is not null)
                {
                    var beforeDatabase = await client.GetFromJsonAsync<ServerModuleHealthPageDto>(
                        ServerModuleManagementRoutes.ModuleHealth, RelaxKonOsJsonOptions.Default);
                    using var databaseUpload = await client.PostAsync(ServerModuleManagementRoutes.PackageUpload,
                        new ByteArrayContent(await File.ReadAllBytesAsync(database.ArchivePath)));
                    databaseUpload.EnsureSuccessStatusCode();
                    var stagedDatabase = (await databaseUpload.Content.ReadFromJsonAsync<ServerModulePackageUploadDto>(RelaxKonOsJsonOptions.Default))!;
                    using var previewDatabase = await client.PostAsJsonAsync(ServerModuleManagementRoutes.PackagePlans,
                        new ServerModulePackageInstallRequest("official", database.Manifest.ReleaseId, stagedDatabase.UploadId), RelaxKonOsJsonOptions.Default);
                    previewDatabase.EnsureSuccessStatusCode();
                    var databasePlan = (await previewDatabase.Content.ReadFromJsonAsync<ServerModulePackagePlanDto>(RelaxKonOsJsonOptions.Default))!;
                    using var install = await client.PostAsync(ServerModuleManagementRoutes.PackagePlanApply
                        .Replace("{planId:guid}", databasePlan.PlanId.ToString()), null);
                    install.EnsureSuccessStatusCode();
                    var databaseInstall = (await install.Content.ReadFromJsonAsync<ServerModulePackageInstallResultDto>(RelaxKonOsJsonOptions.Default))!;
                    var databaseReceipt = await client.GetFromJsonAsync<ServerPackageOperationDto>(ServerModuleManagementRoutes.PackageOperation
                        .Replace("{operationId:guid}", databaseInstall.OperationId.ToString()), RelaxKonOsJsonOptions.Default);
                    var inventory = await app.Services.GetRequiredService<RelaxKonOS.Server.Startup.ServerModules>().DescribeAsync(app.Services,
                        app.Services.GetRequiredService<ServerModuleContext>(), default);
                    check(inventory.Single(module => module.Id == RelaxKonOS.Server.Startup.ServerModules.DatabaseId) is
                        { Packaging: "independent", RestartRequired: true, TrustState: "installed" } pending
                        && pending.ArtifactDigest == database.ArchiveSha256 && pending.InstalledVersion == database.Manifest.Version
                        && pending.EffectiveVersion != pending.InstalledVersion,
                        "a first signed Databases install reports the pending replacement before Core restarts");
                    var databaseHost = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root });
                    var databaseContext = ServerModuleContext.Create(databaseHost.Configuration, databaseHost.Environment, "memory");
                    var isolatedDatabase = InstalledModuleCatalog.Load(root).Single(module => module.Id == RelaxKonOS.Server.Startup.ServerModules.DatabaseId);
                    isolatedDatabase.ConfigureServices(databaseHost, databaseContext);
                    check(databaseHost.Services.Any(service => service.ServiceType == typeof(IPostgreSqlBackupScheduleHost))
                        && databaseHost.Services.All(service => service.ServiceType != typeof(IDatabaseQueries)),
                        "isolated Databases keeps the Core backup port without registering the bundled observation implementation");
                    var afterDatabase = await client.GetFromJsonAsync<ServerModuleHealthPageDto>(
                        ServerModuleManagementRoutes.ModuleHealth, RelaxKonOsJsonOptions.Default);
                    var runningDatabase = afterDatabase?.Modules.Single(module => module.ModuleId == RelaxKonOS.Server.Startup.ServerModules.DatabaseId);
                    check(databaseReceipt is { State: "AwaitingRestart" } && databaseReceipt.ArtifactSha256 == database.ArchiveSha256
                        && runningDatabase is { Status: "host" }
                        && runningDatabase == beforeDatabase?.Modules.Single(module => module.ModuleId == RelaxKonOS.Server.Startup.ServerModules.DatabaseId),
                        "Databases installation retains the original host health until the pending signed operation is adopted");
                }
                using var selectSecond = await client.PostAsJsonAsync(ServerModuleManagementRoutes.PackageRollback,
                    new ServerModulePackageRollbackRequest(RelaxKonOS.Server.Startup.ServerModules.GitId, "2.0.0"), RelaxKonOsJsonOptions.Default);
                selectSecond.EnsureSuccessStatusCode();
                var revocation = await ModulePackageBuilder.SignCatalogAsync(new ModulePackageCatalog(1, "official", 2, now,
                    now.AddHours(1), [Release(git[1])], [firewall[0].Manifest.ReleaseId], [git[0].ArchiveSha256]), "builder-key", keyPath);
                using (var catalogs = new ModulePackageCatalogStore(root, serviceId, takeHostLock: false))
                    catalogs.Accept(revocation.Envelope, policy, context, ModulePackageCatalogStore.Read(root, serviceId).Revision,
                        "package-http", "revoke-git-archive", now);
                using var rejectRollback = await client.PostAsJsonAsync(ServerModuleManagementRoutes.PackageRollback,
                    new ServerModulePackageRollbackRequest(RelaxKonOS.Server.Startup.ServerModules.GitId, "1.0.0"), RelaxKonOsJsonOptions.Default);
                using var revokedProblem = JsonDocument.Parse(await rejectRollback.Content.ReadAsStringAsync());
                check(!rejectRollback.IsSuccessStatusCode
                    && revokedProblem.RootElement.GetProperty("problemCode").GetString() == "module-package-release-revoked"
                    && InstalledModuleCatalog.Load(root).OfType<InstalledGitModule>().Single().InstalledVersion == "2.0.0",
                    "HTTP rollback rejects a revoked archived digest and preserves the current installed target");
                var selected = (await selectSecond.Content.ReadFromJsonAsync<ServerModulePackageInstallResultDto>(RelaxKonOsJsonOptions.Default))!;
                ModulePackageStartupGuard.Begin(root, builder.Configuration, "failed-signed-startup");
                var afterRevocation = InstalledModuleStore.Read(root);
                var guarded = RelaxKonOS.Server.Startup.ServerModules.CreateManaged(new HashSet<string> { RelaxKonOS.Server.Startup.ServerModules.FirewallId, RelaxKonOS.Server.Startup.ServerModules.GitId }, InstalledModuleCatalog.Load(root));
                check(afterRevocation.Single(record => record.ModuleId == RelaxKonOS.Server.Startup.ServerModules.FirewallId).Quarantined
                    && !guarded.IsEnabled(RelaxKonOS.Server.Startup.ServerModules.FirewallId) && guarded.ConfiguredIds.Contains(RelaxKonOS.Server.Startup.ServerModules.FirewallId)
                    && guarded.IsEnabled(RelaxKonOS.Server.Startup.ServerModules.GitId),
                    "startup quarantines the revoked installed release, preserves desired state and leaves an unrelated module enabled");
                ModulePackageStartupGuard.Begin(root, builder.Configuration, "recover-signed-startup");
                check(InstalledModuleStore.Read(root).Single(record => record.ModuleId == RelaxKonOS.Server.Startup.ServerModules.GitId) is
                    { Version: "2.0.0", Quarantined: true }
                    && ModulePackageOperationStore.Read(root).Single(operation => operation.OperationId == selected.OperationId)
                        .ProblemCode == "module-package-operation-startup-rollback-failed-quarantined",
                    "startup recovery quarantines the failed target instead of restoring the revoked prior release");
                ModulePackageStartupGuard.Complete(root);
            }
            await app.StopAsync();
            management.Dispose();
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static async Task VerifyRestoredWebServerAsync(string root, Action<bool, string> check)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root });
        builder.Services.AddSingleton(new CertificateOptions { DirectoryUrl = "invalid-directory" });
        builder.Services.AddSingleton<FileHttp01ChallengeStore>();
        builder.Services.AddSingleton<CertificateMetadataRepository>();
        var installed = InstalledModuleCatalog.Load(root);
        var modules = RelaxKonOS.Server.Startup.ServerModules.CreateManaged(new HashSet<string> { RelaxKonOS.Server.Startup.ServerModules.WebServerId, RelaxKonOS.Server.Startup.ServerModules.CertificatesId }, installed);
        var context = ServerModuleContext.Create(builder.Configuration, builder.Environment, "memory");
        modules.ConfigureServices(builder, context);
        await using var host = builder.Build();
        var execution = host.Services.GetRequiredService<WebServerExecutionCode>();
        check(!ReferenceEquals(execution, WebServerExecutionCode.Shared), "the restored Web Server module registers its installed execution loader");
        var installedAcme = host.Services.GetRequiredService<AcmeExecution>();
        check(!ReferenceEquals(installedAcme, AcmeExecution.Shared),
            "the Web Server dependency starts with its own verified signed Certificates execution package");
        var acme = host.Services.GetRequiredService<IAcmeService>();
        var directory = new Uri("https://fixture.invalid/dir");
        var identity = new AcmeOrderIdentity(directory, new(directory, "/account"), "fixture", new(directory, "/order"));
        check(await acme.ObserveOrderAsync(identity, default) == "unavailable" && installedAcme.CurrentCode is { IsAlive: true },
            "production ACME service activation uses the restored signed package and rejects an invalid CA directory");
        var ports = new WebServerReloadProbe();
        using var lease = execution.Acquire<INginxReloadExecutor>("RelaxKonOS.ServerModule.WebServer.NginxReloadExecutor", ports);
        check(await lease.Executor.ReloadAsync(default) == "" && ports.Confirmed,
            "the restored signed Web Server executor confirms an observed reload through its narrow port");
        ports.Confirmed = false;
        ports.DirectSuccess = false;
        check(await lease.Executor.ReloadAsync(default) == NginxReloadOutcome.RecoveryRequired && !ports.Confirmed,
            "the signed reload executor requests recovery when completion cannot be verified");
        var certificate = InstalledModuleStore.Read(root).Single(record => record.ModuleId == RelaxKonOS.Server.Startup.ServerModules.CertificatesId);
        var guarded = RelaxKonOS.Server.Startup.ServerModules.CreateManaged(new HashSet<string> { RelaxKonOS.Server.Startup.ServerModules.WebServerId, RelaxKonOS.Server.Startup.ServerModules.CertificatesId },
            [.. installed.Where(module => module.Id != certificate.ModuleId), new InstalledCertificateModule(certificate with { Quarantined = true }, root)]);
        var health = await guarded.CheckHealthAsync(root, default);
        check(!guarded.IsEnabled(RelaxKonOS.Server.Startup.ServerModules.CertificatesId) && !guarded.IsEnabled(RelaxKonOS.Server.Startup.ServerModules.WebServerId)
            && !guarded.Capabilities.Contains(ServerCapabilities.Certificates) && !guarded.Capabilities.Contains(ServerCapabilities.WebServer)
            && health.Modules.Single(module => module.ModuleId == RelaxKonOS.Server.Startup.ServerModules.WebServerId).ProblemCode == "module-package-dependency-quarantined",
            "a quarantined Certificates package blocks the dependent Web Server without advertising either capability");
    }

    internal sealed class WebServerReloadProbe(Func<CancellationToken, Task<bool>>? direct = null) : INginxReloadPorts
    {
        public Guid OperationId { get; } = Guid.NewGuid();
        public bool UsesSystemPackage => false;
        public bool Confirmed { get; set; }
        public bool DirectSuccess { get; set; } = true;
        public Task ReportDispatchAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task ReportResponseAsync(bool confirmed)
        {
            Confirmed = confirmed;
            return Task.CompletedTask;
        }
        public Task<PrivilegedOperationResult> RunTrackedAsync(Guid operationId, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The direct reload must not use the system package Helper port.");
        public Task<bool> RunDirectAsync(CancellationToken cancellationToken) => direct?.Invoke(cancellationToken) ?? Task.FromResult(DirectSuccess);
        public string ToReloadProblem(PrivilegedProblemCode problem) => throw new InvalidOperationException();
    }

    internal static async Task VerifyLiveComposeAsync(IDockerComposeService compose, DockerStackOperationCoordinator coordinator,
        DockerStackOperationStore store, Action<bool, string> check)
    {
        var project = "rk-signed-" + Guid.NewGuid().ToString("N");
        const string definition = """
            services:
              probe:
                image: debian:stable-slim
                pull_policy: never
                command: ["sleep", "120"]
            """;
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        const string actor = "signed-package-acceptance";
        var key = Guid.NewGuid().ToString("N");
        var request = new DockerStackDeployRequest(new(project, definition), (await compose.PreviewAsync(new(project, definition), budget.Token)).DefinitionVersion);
        await coordinator.StartAsync(budget.Token);
        try
        {
            var started = await coordinator.DeployAsync(static () => Task.FromResult(true), request, actor, key, budget.Token);
            var applied = await WaitForReceiptAsync(started.OperationId, budget.Token);
            check(applied is { State: DockerStackOperationState.Succeeded, Services: [{ Service: "probe", State: "running" }] },
                "the coordinator records successful deployment and the real running container in the signed package receipt");
            var replay = await coordinator.DeployAsync(static () => Task.FromResult(true), request, actor, key, budget.Token);
            check(replay.OperationId == applied.OperationId && replay.State == applied.State,
                "the same deployment key replays the durable receipt");
            var pendingRemoval = await coordinator.ApplyActionAsync(static () => Task.FromResult(true), project, DockerStackOperationKind.Delete, (await compose.InspectActionAsync(project)).Revision, true, actor,
                Guid.NewGuid().ToString("N"), budget.Token);
            var removed = await WaitForReceiptAsync(pendingRemoval.OperationId, budget.Token);
            check(removed is { State: DockerStackOperationState.Succeeded, Services.Count: 0 },
                "the coordinator records successful deletion with an empty Engine observation");
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            await coordinator.StopAsync(cleanup.Token);
            var result = await compose.ApplyActionAsync(project, DockerStackOperationKind.Delete, (await compose.InspectActionAsync(project, cleanup.Token)).Revision, cleanup.Token);
            var remaining = await compose.ListServicesAsync(project, cleanup.Token);
            check((result.Success || result.ProblemCode == DockerStackProblem.NotFound) && remaining.Count == 0,
                "the live signed-package test removes its isolated project containers");
        }

        async Task<DockerStackOperationDto> WaitForReceiptAsync(Guid id, CancellationToken ct)
        {
            while (true)
            {
                if (store.Get(id)?.Operation is { } receipt && !DockerStackOperationStore.Active(receipt)) return receipt;
                await Task.Delay(50, ct);
            }
        }
    }

    private static async Task VerifyLiveInstalledDeploymentAsync(string root, string runner, Action<bool, string> check)
    {
        var imageId = Environment.GetEnvironmentVariable("RK_TEST_SIGNED_DEPLOYMENT_BUSYBOX_ID")
            ?? throw new InvalidOperationException("Set RK_TEST_SIGNED_DEPLOYMENT_BUSYBOX_ID to the cached BusyBox image ID.");
        var path = Path.GetFullPath(runner);
        var isDll = Path.GetExtension(path).Equals(".dll", StringComparison.OrdinalIgnoreCase);
        var start = new System.Diagnostics.ProcessStartInfo(isDll ? "dotnet" : path) { UseShellExecute = false };
        if (isDll) start.ArgumentList.Add(path);
        start.ArgumentList.Add("--deployment-runtime-live");
        start.ArgumentList.Add(imageId);
        if (Environment.GetEnvironmentVariable("RK_TEST_SIGNED_DEPLOYMENT_DESKTOP") is { Length: > 0 } desktop)
        {
            var package = Environment.GetEnvironmentVariable("RK_TEST_SIGNED_DEPLOYMENT_ROAPP")
                ?? throw new InvalidOperationException("Set RK_TEST_SIGNED_DEPLOYMENT_ROAPP to the official deployment package.");
            start.ArgumentList.Add(Path.GetFullPath(desktop));
            start.ArgumentList.Add(Path.GetFullPath(package));
        }
        start.Environment["RK_TEST_DEPLOYMENTS_BUILD_ARCHIVE"] = "1";
        start.Environment["RK_TEST_DEPLOYMENTS_INSTALLED_ROOT"] = root;
        using var process = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("Could not start deployment acceptance.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        try { await process.WaitForExitAsync(deadline.Token); }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        check(process.ExitCode == 0, "the rolled-back signed Application Deployments module builds and serves a real archive workload");
    }

    private static async Task VerifyExecutionPackageVersionsAsync<TModule>(HttpClient client, string root,
        ModulePackageBuildResult[] packages, Action<bool, string> check) where TModule : IInstalledModuleInfo
    {
        var moduleId = packages[0].Manifest.ModuleId;
        var offers = await client.GetFromJsonAsync<ServerModuleStorePageDto>(ServerModuleManagementRoutes.ModuleStoreSearch
            + "?q=" + moduleId, RelaxKonOsJsonOptions.Default);
        var available = offers?.Items.Where(offer => offer.BlockedBy.Count == 0).ToArray();
        check(available?.Length == packages.Length && available.All(offer => offer.ModuleId == moduleId
            && offer.RidCompatible && offer.Capabilities.SequenceEqual(packages[0].Manifest.Capabilities)),
            $"HTTP advertises both signed {moduleId} versions with their declared capability");
        foreach (var package in packages)
        {
            using var upload = await client.PostAsync(ServerModuleManagementRoutes.PackageUpload,
                new ByteArrayContent(await File.ReadAllBytesAsync(package.ArchivePath)));
            upload.EnsureSuccessStatusCode();
            var staged = (await upload.Content.ReadFromJsonAsync<ServerModulePackageUploadDto>(RelaxKonOsJsonOptions.Default))!;
            using var preview = await client.PostAsJsonAsync(ServerModuleManagementRoutes.PackagePlans,
                new ServerModulePackageInstallRequest("official", package.Manifest.ReleaseId, staged.UploadId), RelaxKonOsJsonOptions.Default);
            preview.EnsureSuccessStatusCode();
            var plan = (await preview.Content.ReadFromJsonAsync<ServerModulePackagePlanDto>(RelaxKonOsJsonOptions.Default))!;
            using var applied = await client.PostAsync(ServerModuleManagementRoutes.PackagePlanApply.Replace("{planId:guid}", plan.PlanId.ToString()), null);
            if (!applied.IsSuccessStatusCode)
                throw new InvalidOperationException($"Applying {moduleId} {package.Manifest.Version} returned {(int)applied.StatusCode}: {await applied.Content.ReadAsStringAsync()}");
            var result = (await applied.Content.ReadFromJsonAsync<ServerModulePackageInstallResultDto>(RelaxKonOsJsonOptions.Default))!;
            var receipt = await ReadReceiptAsync(result.OperationId);
            check(result.Record.ArtifactSha256 == package.ArchiveSha256 && receipt.Version == package.Manifest.Version
                && receipt.Action == (package == packages[0] ? "install" : "update")
                && receipt.State == ModulePackageOperationState.AwaitingRestart,
                $"HTTP accepts the signed {moduleId} {package.Manifest.Version} plan and records a restart-bound receipt");
        }

        using var rollback = await client.PostAsJsonAsync(ServerModuleManagementRoutes.PackageRollback,
            new ServerModulePackageRollbackRequest(packages[0].Manifest.ModuleId, packages[0].Manifest.Version), RelaxKonOsJsonOptions.Default);
        rollback.EnsureSuccessStatusCode();
        var restored = (await rollback.Content.ReadFromJsonAsync<ServerModulePackageInstallResultDto>(RelaxKonOsJsonOptions.Default))!;
        var rollbackReceipt = await ReadReceiptAsync(restored.OperationId);
        check(restored.Record.ArtifactSha256 == packages[0].ArchiveSha256 && rollbackReceipt is
            { Action: "rollback", State: ModulePackageOperationState.AwaitingRestart, PreviousVersion: "2.0.0", Version: "1.0.0" }
            && InstalledModuleCatalog.Load(root).OfType<TModule>().Single().InstalledVersion == "1.0.0",
            $"HTTP rollback selects the original immutable {moduleId} archive for the next Core start");

        async Task<ServerPackageOperationDto> ReadReceiptAsync(Guid operationId) =>
            (await client.GetFromJsonAsync<ServerPackageOperationDto>(ServerModuleManagementRoutes.PackageOperation
                .Replace("{operationId:guid}", operationId.ToString("D")), RelaxKonOsJsonOptions.Default))!;
    }

    private sealed class PackageDownloadHandler(byte[] content) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(content),
            });
    }
}
