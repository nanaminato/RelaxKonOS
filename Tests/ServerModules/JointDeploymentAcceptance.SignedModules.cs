extern alias modulehelper;

using RelaxKonOS.ServerModule.Certificates.Contracts;
using RelaxKonOS.ServerModule.Docker.Contracts;
using RelaxKonOS.ServerModule.Proxy.Contracts;
using RelaxKonOS.ServerModule.WebServer;
using RelaxKonOS.ServerModule.WebServer.Contracts;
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
    public static void RunSignedGit(string archive) => RunWithDispatcher(() => RunSignedExecutionAsync(Path.GetFullPath(archive),
        RelaxKonOS.Server.Startup.ServerModules.GitId, ServerCapabilities.Git, "Git", CollectibleGitExecution.AssemblyFile, CollectibleGitExecution.EntryType,
        new Dictionary<string, string> { [ServerCapabilities.Git] = GitApiRoutes.CapabilityContractVersion }, VerifySignedGitAsync));

    public static void RunSignedTunnels(string archive) => RunWithDispatcher(() => RunSignedExecutionAsync(Path.GetFullPath(archive),
        "relaxkonos.tunnels", ServerCapabilities.Tunnels, "Tunnels", RelaxKonOS.Server.Tunnels.CollectibleTunnelExecution.AssemblyFile,
        RelaxKonOS.Server.Tunnels.CollectibleTunnelExecution.EntryType, null, (host, root) => VerifySignedTunnelsAsync(host, root)));

    public static void RunSignedTailscale(string archive) => RunWithDispatcher(() => RunSignedExecutionAsync(Path.GetFullPath(archive),
        "relaxkonos.tailscale", ServerCapabilities.Tailscale, "Tailscale", RelaxKonOS.Server.Tailscale.CollectibleTailscaleExecution.AssemblyFile,
        RelaxKonOS.Server.Tailscale.CollectibleTailscaleExecution.EntryType, null, VerifySignedTailscaleAsync));

    private static async Task VerifySignedTailscaleAsync(TestHost host, string _)
    {
        using var client = new HttpClient { BaseAddress = new Uri(host.Url) };
        var fixture = host.Services.GetRequiredService<IPrivilegedOperationTransport>() as TailscaleReadHelper;
        using var anonymous = await client.GetAsync(TailscaleEndpoints.Control);
        Require(anonymous.StatusCode == System.Net.HttpStatusCode.Unauthorized && (fixture is null || fixture.ReadCount == 0),
            "anonymous Tailscale control reads are rejected before reaching Helper");
        client.DefaultRequestHeaders.Add("test-user", ModuleTestAuthentication.Observer);
        var snapshot = await client.GetFromJsonAsync<TailscaleControlSnapshot>(TailscaleEndpoints.Control, RelaxKonOsJsonOptions.Default);
        Require(fixture is null ? snapshot is { Revision.Length: 64 } : snapshot == TailscaleReadHelper.Snapshot && fixture.ReadCount == 1,
            "the HTTP control route reads through the joint-installed Tailscale executor and production Helper adapter");
        client.DefaultRequestHeaders.Remove("test-user");
        client.DefaultRequestHeaders.Add("test-user", ModuleTestAuthentication.Admin);
        using var denied = await client.PostAsJsonAsync(TailscaleEndpoints.Operations,
            new TailscalePrepareRequest(Guid.NewGuid(), snapshot!.Revision, TailscaleAction.Disconnect), RelaxKonOsJsonOptions.Default);
        using var problem = JsonDocument.Parse(await denied.Content.ReadAsStringAsync());
        Require(denied.StatusCode == System.Net.HttpStatusCode.Forbidden
            && problem.RootElement.GetProperty("code").GetString() == "tailscale.elevation_required"
            && (fixture is null || fixture.ReadCount == 1),
            "the installed signed Tailscale executor rejects a controller without host-network elevation");
    }

    public static void RunSignedCertificates(string archive) => RunWithDispatcher(() => RunSignedExecutionAsync(Path.GetFullPath(archive),
        RelaxKonOS.Server.Startup.ServerModules.CertificatesId, ServerCapabilities.Certificates, "Certificates", AcmeExecution.AssemblyFile,
        AcmeExecution.EntryType, null, VerifySignedCertificatesAsync));

    private static async Task VerifySignedCertificatesAsync(TestHost _, string root)
    {
        var serverRoot = Path.Combine(root, "server");
        var fixture = Environment.GetEnvironmentVariable("RK_TEST_ACME_FIXTURE");
        var options = new CertificateOptions
        {
            DirectoryUrl = fixture is null ? "invalid-directory" : "https://localhost:14000/dir",
            StorageRoot = Path.Combine(serverRoot, "certificates"),
            ChallengeRoot = Path.Combine(serverRoot, "challenges"),
        };
        (WebApplicationBuilder Builder, RelaxKonOS.Server.Startup.ServerModules Modules) ConfigureHost()
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = serverRoot });
            builder.Configuration["Storage:Provider"] = "memory";
            builder.Services.AddSingleton(options);
            builder.Services.AddSingleton<FileHttp01ChallengeStore>();
            builder.Services.AddSingleton<CertificateMetadataRepository>();
            var modules = RelaxKonOS.Server.Startup.ServerModules.CreateManaged(new HashSet<string> { RelaxKonOS.Server.Startup.ServerModules.CertificatesId }, InstalledModuleCatalog.Load(serverRoot));
            modules.ConfigureServices(builder, ServerModuleContext.Create(builder.Configuration, builder.Environment, "memory"));
            if (fixture is not null)
            {
                builder.Services.AddSingleton(_ => new DirectHttp01ChallengeStore("http://+:5002/.well-known/acme-challenge/"));
                builder.Services.AddSingleton<ICertificateStore, FileCertificateStore>();
                builder.Services.AddSingleton<HostOperationJournal>();
                builder.Services.AddSingleton<KestrelCertificateRegistry>();
                builder.Services.AddSingleton<CertificateDeploymentRepository>();
                builder.Services.AddSingleton<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(
                    new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider());
                builder.Services.AddSingleton<RelaxKonOS.Server.WebServer.IHostPrivilegeService, CertificateFixturePrivilege>();
                builder.Services.AddSingleton<IHostElevationSessionStore, CertificateFixtureElevation>();
                builder.Services.AddSingleton<IServerModeResolver>(new ServerModeResolver(builder.Configuration,
                    RelaxKonOS.Server.UserExecution.UserExecutionBackend.Helper));
                builder.Services.AddAuthentication("module-test")
                    .AddScheme<AuthenticationSchemeOptions, ModuleTestAuthentication>("module-test", _ => { });
                builder.Services.AddAuthorization();
                builder.Services.ConfigureHttpJsonOptions(json => json.SerializerOptions.Converters.Add(
                    new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));
            }
            return (builder, modules);
        }
        var (builder, modules) = ConfigureHost();
        await using var host = builder.Build();
        var execution = host.Services.GetRequiredService<AcmeExecution>();
        if (fixture is not null)
        {
            host.UseAuthentication();
            host.UseAuthorization();
            modules.MapEndpoints(host, ServerModuleContext.Create(builder.Configuration, builder.Environment, "memory"));
            host.Urls.Add("http://127.0.0.1:0");
            await host.StartAsync();
            CertificateOperationDto completed;
            try
            {
                using var client = new HttpClient { BaseAddress = new Uri(host.Urls.Single()) };
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                const string domain = "localhost";
                client.DefaultRequestHeaders.Add("Idempotency-Key", "signed-acme-issuance");
                var request = new RequestCertificateRequest([domain], CertificateChallengeType.DirectHttp01,
                    "acceptance@example.test", true, PublicReachabilityConfirmed: true);
                client.DefaultRequestHeaders.Add("test-user", ModuleTestAuthentication.Observer);
                using var forbidden = await client.PostAsJsonAsync(CertificateApiRoutes.Request, request, RelaxKonOsJsonOptions.Default, timeout.Token);
                Require(forbidden.StatusCode == System.Net.HttpStatusCode.Forbidden, "signed certificate issuance requires its elevation grant");
                client.DefaultRequestHeaders.Remove("test-user");
                client.DefaultRequestHeaders.Add("test-user", ModuleTestAuthentication.Admin);
                using var started = await client.PostAsJsonAsync(CertificateApiRoutes.Request, request, RelaxKonOsJsonOptions.Default, timeout.Token);
                started.EnsureSuccessStatusCode();
                var receipt = (await started.Content.ReadFromJsonAsync<CertificateOperationDto>(RelaxKonOsJsonOptions.Default, timeout.Token))!;
                var status = CertificateApiRoutes.Operations.Replace("{operationId}", receipt.OperationId.ToString("D"));
                completed = receipt;
                while (completed.State is CertificateOperationState.Queued or CertificateOperationState.Running)
                {
                    await Task.Delay(100, timeout.Token);
                    completed = (await client.GetFromJsonAsync<CertificateOperationDto>(status, RelaxKonOsJsonOptions.Default, timeout.Token))!;
                }
                Require(completed.State == CertificateOperationState.Succeeded && !ReferenceEquals(execution, AcmeExecution.Shared),
                    $"the certificate management route completes real signed ACME issuance: {completed.ProblemCode}");
                using var replay = await client.PostAsJsonAsync(CertificateApiRoutes.Request, request, RelaxKonOsJsonOptions.Default, timeout.Token);
                replay.EnsureSuccessStatusCode();
                var replayed = await replay.Content.ReadFromJsonAsync<CertificateOperationDto>(RelaxKonOsJsonOptions.Default, timeout.Token);
                Require(replayed is { State: CertificateOperationState.Succeeded }
                    && replayed.OperationId == completed.OperationId && replayed.CertificateId == completed.CertificateId,
                    "replaying the signed ACME request returns the same successful operation and certificate");
                var reopened = new FileCertificateStore(builder.Environment, options,
                    new CertificateMetadataRepository(builder.Environment, builder.Configuration));
                var paths = await reopened.GetNginxPathsAsync(completed.CertificateId ?? throw new InvalidOperationException("Missing certificate ID."), timeout.Token)
                    ?? throw new InvalidOperationException("The issued certificate has no persisted deployment chain.");
                var bundle = new X509Certificate2Collection();
                bundle.ImportFromPemFile(paths.FullChainPath);
                try
                {
                    using var rootCertificate = X509Certificate2.CreateFromPem(await File.ReadAllTextAsync(Path.Combine(fixture, "issuance-root.pem"), timeout.Token));
                    using var chain = new X509Chain();
                    chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                    chain.ChainPolicy.CustomTrustStore.Add(rootCertificate);
                    chain.ChainPolicy.ExtraStore.AddRange(bundle);
                    chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                    chain.ChainPolicy.DisableCertificateDownloads = true;
                    Require(bundle.Count >= 2 && bundle[0].MatchesHostname(domain) && chain.Build(bundle[0]),
                        "the reopened certificate store exposes a deployment chain that validates against the isolated Pebble root");
                }
                finally { foreach (var certificate in bundle) certificate.Dispose(); }
            }
            finally { await host.StopAsync(); }

            var (restartBuilder, restartModules) = ConfigureHost();
            await using var restarted = restartBuilder.Build();
            restarted.UseAuthentication();
            restarted.UseAuthorization();
            restartModules.MapEndpoints(restarted, ServerModuleContext.Create(restartBuilder.Configuration, restartBuilder.Environment, "memory"));
            restarted.Urls.Add("http://127.0.0.1:0");
            await restarted.StartAsync();
            try
            {
                using var client = new HttpClient { BaseAddress = new Uri(restarted.Urls.Single()) };
                client.DefaultRequestHeaders.Add("test-user", ModuleTestAuthentication.Admin);
                client.DefaultRequestHeaders.Add("Idempotency-Key", "signed-acme-issuance");
                var status = CertificateApiRoutes.Operations.Replace("{operationId}", completed.OperationId.ToString("D"));
                var recovered = await client.GetFromJsonAsync<CertificateOperationDto>(status, RelaxKonOsJsonOptions.Default);
                var request = new RequestCertificateRequest(["localhost"], CertificateChallengeType.DirectHttp01,
                    "acceptance@example.test", true, PublicReachabilityConfirmed: true);
                using var replay = await client.PostAsJsonAsync(CertificateApiRoutes.Request, request, RelaxKonOsJsonOptions.Default);
                replay.EnsureSuccessStatusCode();
                var replayed = await replay.Content.ReadFromJsonAsync<CertificateOperationDto>(RelaxKonOsJsonOptions.Default);
                Require(recovered is { State: CertificateOperationState.Succeeded }
                    && recovered.OperationId == completed.OperationId && recovered.CertificateId == completed.CertificateId
                    && replayed == recovered,
                    "after restart the production certificate API recovers and replays the original issuance receipt");
                var certificatePath = CertificateApiRoutes.ById.Replace("{id}", completed.CertificateId!.Value.ToString("D"));
                var certificate = await client.GetFromJsonAsync<CertificateDto>(certificatePath, RelaxKonOsJsonOptions.Default);
                var inventory = await client.GetFromJsonAsync<CertificateDto[]>(CertificateApiRoutes.Certificates, RelaxKonOsJsonOptions.Default);
                Require(certificate is { PrimaryDomain: "localhost", Status: CertificateStatus.Active, Thumbprint.Length: > 0 }
                    && certificate.Id == completed.CertificateId
                    && inventory is [var listed] && listed.Id == certificate.Id && listed.Thumbprint == certificate.Thumbprint,
                    "after restart certificate detail and inventory expose the same persisted ACME certificate");
            }
            finally { await restarted.StopAsync(); }

            return;
        }
        var acme = host.Services.GetRequiredService<IAcmeService>();
        var directory = new Uri("https://fixture.invalid/dir");
        var identity = new AcmeOrderIdentity(directory, new(directory, "/account"), "fixture", new(directory, "/order"));
        Require(!ReferenceEquals(execution, AcmeExecution.Shared)
            && await acme.ObserveOrderAsync(identity, default) == "unavailable" && execution.CurrentCode is { IsAlive: true },
            "the joint-installed signed Certificates package runs the production ACME observation executor");
    }

    public static void RunSignedDocker(string archive) => RunWithDispatcher(() => RunSignedExecutionAsync(Path.GetFullPath(archive),
        RelaxKonOS.Server.Startup.ServerModules.DockerId, ServerCapabilities.Docker, "Docker", DockerComposeExecution.AssemblyFile,
        DockerComposeExecution.EntryType, null, VerifySignedDockerAsync));

    public static void RunSignedApplicationDeployments(string archive) => RunWithDispatcher(() => RunSignedExecutionAsync(Path.GetFullPath(archive),
        RelaxKonOS.Server.Startup.ServerModules.ApplicationDeploymentsId, ServerCapabilities.ApplicationDeployments, "ApplicationDeployments",
        ApplicationArchiveExecution.AssemblyFile, ApplicationArchiveExecution.EntryType, null, VerifySignedApplicationDeploymentsAsync));

    private static async Task VerifySignedApplicationDeploymentsAsync(TestHost _, string root)
    {
        var serverRoot = Path.Combine(root, "server");
        var installed = InstalledModuleCatalog.Load(serverRoot).OfType<InstalledApplicationDeploymentsModule>().Single();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = serverRoot });
        installed.ConfigureServices(builder, ServerModuleContext.Create(builder.Configuration, builder.Environment, "memory"));
        await using var host = builder.Build();
        using var archive = new MemoryStream();
        using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var entry = zip.CreateEntry("publish/demo.py").Open()) entry.Write("print('joint deployment')\n"u8);
            using (var entry = zip.CreateEntry("publish/requirements.txt").Open()) entry.Write("example==1.0.0\n"u8);
        }
        archive.Position = 0;
        var context = Path.Combine(root, "deployment-build-context");
        var execution = host.Services.GetRequiredService<ApplicationArchiveExecution>();
        var plan = new ArchiveDeploymentPlan(ApplicationSourceKind.PythonProject, "1.0", "fixture:1.0",
            "python:3.12-slim", null, "3.12", "demo", [], false);
        var entryPoint = await execution.PrepareBuildContextAsync(archive, context, plan, ApplicationWorkloadKind.Web,
            8080, new ApplicationDeploymentOptions { MaximumArchiveEntries = 4, MaximumExpandedBytes = 1024, MaximumPathDepth = 4 }, default);
        Require(await File.ReadAllTextAsync(Path.Combine(context, "demo.py")) == "print('joint deployment')\n"
            && entryPoint == "python -m demo" && (await File.ReadAllTextAsync(Path.Combine(context, "Dockerfile")))
            .Contains("ENTRYPOINT [\"python\",\"-m\",\"demo\"]", StringComparison.Ordinal),
            "the joint-installed signed module extracts the wrapped archive and prepares the Python build context in one execution");
    }

    private static async Task VerifySignedDockerAsync(TestHost _, string root)
    {
        var serverRoot = Path.Combine(root, "server");
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = serverRoot });
        builder.Services.Configure<DockerComposeOptions>(options =>
            options.DataDirectory = Path.Combine(root, "compose-acceptance"));
        builder.Services.AddSingleton<IImageMirrorRepository, InMemoryImageMirrorRepository>();
        builder.Services.AddSingleton<IPrivilegedOperationTransport, DisabledPrivilegedOperationTransport>();
        builder.Services.AddSingleton<DockerStackOperationStore>();
        builder.Services.AddSingleton<RelaxKonOS.Server.EventAlerts.IOperationalEventPublisher, NoOperationalEvents>();
        builder.Services.AddSingleton(DispatchProxy.Create<IDockerEngineService, GitRepositoryAssemblyChecks.RejectTransport>());
        var modules = RelaxKonOS.Server.Startup.ServerModules.CreateManaged(new HashSet<string> { RelaxKonOS.Server.Startup.ServerModules.DockerId }, InstalledModuleCatalog.Load(serverRoot));
        modules.ConfigureServices(builder, ServerModuleContext.Create(builder.Configuration, builder.Environment, "memory"));
        await using var host = builder.Build();
        await using var scope = host.Services.CreateAsyncScope();
        var compose = scope.ServiceProvider.GetRequiredService<IDockerComposeService>();
        var preview = await compose.PreviewAsync(new("joint-docker", "services:\n  web:\n    image: nginx:alpine\n"));
        Require(preview.Services.Single().Service == "web",
            "the joint-installed Docker execution package parses a Compose preview without contacting Docker Engine");
        if (Environment.GetEnvironmentVariable("RK_TEST_DOCKER_ENGINE") == "1")
            await ModulePackageHttpChecks.VerifyLiveComposeAsync(compose,
                host.Services.GetRequiredService<DockerStackOperationCoordinator>(),
                host.Services.GetRequiredService<DockerStackOperationStore>(), Require);
    }

    public static void RunSignedWebServer(string archive) => RunWithDispatcher(() => RunSignedExecutionAsync(Path.GetFullPath(archive),
        RelaxKonOS.Server.Startup.ServerModules.WebServerId, ServerCapabilities.WebServer, "WebServer", WebServerExecutionCode.AssemblyFile,
        WebServerExecutionCode.EntryType, null, VerifySignedWebServerAsync,
        [new(RelaxKonOS.Server.Startup.ServerModules.CertificatesId, "0.0.0", "9999.0.0")]));

    private static async Task VerifySignedWebServerAsync(TestHost _, string root)
    {
        var serverRoot = Path.Combine(root, "server");
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = serverRoot });
        var modules = RelaxKonOS.Server.Startup.ServerModules.CreateManaged(new HashSet<string> { RelaxKonOS.Server.Startup.ServerModules.WebServerId, RelaxKonOS.Server.Startup.ServerModules.CertificatesId },
            InstalledModuleCatalog.Load(serverRoot));
        modules.ConfigureServices(builder, ServerModuleContext.Create(builder.Configuration, builder.Environment, "memory"));
        await using var host = builder.Build();
        var execution = host.Services.GetRequiredService<WebServerExecutionCode>();
        var probe = new ModulePackageHttpChecks.WebServerReloadProbe();
        using var lease = execution.Acquire<INginxReloadExecutor>("RelaxKonOS.ServerModule.WebServer.NginxReloadExecutor", probe);
        Require(!ReferenceEquals(execution, WebServerExecutionCode.Shared)
            && ReferenceEquals(host.Services.GetRequiredService<AcmeExecution>(), AcmeExecution.Shared)
            && await lease.Executor.ReloadAsync(default) == "" && probe.Confirmed,
            "the joint-installed signed Web Server executor uses its reload port and reuses bundled Certificates");
        if (Environment.GetEnvironmentVariable("RK_TEST_NGINX") is { Length: > 0 } executable)
            await VerifyLiveNginxReloadAsync(execution, Path.GetFullPath(executable), Directory.CreateDirectory(Path.Combine(root, "nginx")).FullName);
    }

    private static async Task VerifyLiveNginxReloadAsync(WebServerExecutionCode execution, string executable, string root)
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        var config = Path.Combine(root, "nginx.conf");
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = budget.Token;
        await WriteConfigAsync("before");
        using var nginx = Start("-g", "daemon off;");
        try
        {
            using var client = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
            await WaitForResponseAsync("before");
            await WriteConfigAsync("after");
            var ports = new ModulePackageHttpChecks.WebServerReloadProbe(RunReloadAsync);
            using var lease = execution.Acquire<INginxReloadExecutor>("RelaxKonOS.ServerModule.WebServer.NginxReloadExecutor", ports);
            Require(await lease.Executor.ReloadAsync(ct) == "" && ports.Confirmed, "the signed executor confirms a real Nginx reload");
            await WaitForResponseAsync("after");
            Require(!nginx.HasExited, "the original loopback Nginx master serves the new response after reload");

            await File.WriteAllTextAsync(config, "invalid_directive_for_acceptance;", ct);
            var failedPorts = new ModulePackageHttpChecks.WebServerReloadProbe(RunReloadAsync);
            using var failedLease = execution.Acquire<INginxReloadExecutor>("RelaxKonOS.ServerModule.WebServer.NginxReloadExecutor", failedPorts);
            Require(await failedLease.Executor.ReloadAsync(ct) == NginxReloadOutcome.RecoveryRequired && !failedPorts.Confirmed,
                "the installed signed executor requires recovery when real Nginx rejects a candidate");
            Require(await client.GetStringAsync("/", ct) == "after" && !nginx.HasExited,
                "rejected configuration leaves the existing Nginx master serving the last valid response");

            await WriteConfigAsync("recovered");
            var recoveryPorts = new ModulePackageHttpChecks.WebServerReloadProbe(RunReloadAsync);
            using var recoveryLease = execution.Acquire<INginxReloadExecutor>("RelaxKonOS.ServerModule.WebServer.NginxReloadExecutor", recoveryPorts);
            Require(await recoveryLease.Executor.ReloadAsync(ct) == "" && recoveryPorts.Confirmed,
                "the installed signed executor confirms a corrected Nginx configuration after rejection");
            await WaitForResponseAsync("recovered");
            Require(!nginx.HasExited, "the same Nginx master serves the corrected configuration");

            async Task<bool> RunReloadAsync(CancellationToken token)
            {
                using var reload = Start("-s", "reload");
                await reload.WaitForExitAsync(token);
                return reload.ExitCode == 0;
            }

            async Task WaitForResponseAsync(string expected)
            {
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    if (nginx.HasExited) throw new InvalidOperationException($"Nginx exited with code {nginx.ExitCode}.");
                    try { if (await client.GetStringAsync("/", ct) == expected) return; }
                    catch (HttpRequestException) { }
                    await Task.Delay(100, ct);
                }
            }
        }
        finally
        {
            if (!nginx.HasExited) nginx.Kill(entireProcessTree: true);
            await nginx.WaitForExitAsync();
        }

        Task WriteConfigAsync(string response) => File.WriteAllTextAsync(config,
            $"pid nginx.pid; error_log error.log; events {{}} http {{ access_log off; client_body_temp_path client; proxy_temp_path proxy; fastcgi_temp_path fastcgi; uwsgi_temp_path uwsgi; scgi_temp_path scgi; server {{ listen 127.0.0.1:{port}; return 200 '{response}'; }} }}", ct);

        System.Diagnostics.Process Start(params string[] arguments)
        {
            var start = new System.Diagnostics.ProcessStartInfo(executable) { UseShellExecute = false };
            foreach (var argument in new[] { "-p", root + Path.DirectorySeparatorChar, "-c", config }.Concat(arguments))
                start.ArgumentList.Add(argument);
            return System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("Nginx did not start.");
        }
    }

    public static void RunSignedFirewall(string archive) => RunWithDispatcher(() => RunSignedExecutionAsync(Path.GetFullPath(archive),
        RelaxKonOS.Server.Startup.ServerModules.FirewallId, ServerCapabilities.Firewall, "Firewall", CollectibleFirewallExecution.AssemblyFile,
        CollectibleFirewallExecution.EntryType, null, VerifySignedFirewallAsync));

    private static async Task VerifySignedFirewallAsync(TestHost host, string _)
    {
        const string route = "/api/v1.0/firewall/status";
        using var client = new HttpClient { BaseAddress = new Uri(host.Url) };
        var fixture = host.Services.GetRequiredService<IPrivilegedOperationTransport>() as FirewallResidencyChecks.FirewallTransport;
        var callsBeforeRead = fixture?.Calls;
        using var anonymous = await client.GetAsync(route);
        Require(anonymous.StatusCode == System.Net.HttpStatusCode.Unauthorized && (fixture is null || fixture.Calls == callsBeforeRead),
            $"anonymous firewall reads cannot reach the Helper transport ({anonymous.StatusCode}, calls {callsBeforeRead} to {fixture?.Calls})");
        client.DefaultRequestHeaders.Add("test-user", ModuleTestAuthentication.Admin);
        var status = await client.GetFromJsonAsync<FirewallStatusDto>(route, RelaxKonOsJsonOptions.Default);
        Require(status is { IsAvailable: true } && (fixture is null || status.IsEnabled && fixture.Calls == callsBeforeRead + 1),
            "the joint-installed signed Firewall module returns status through the production route and Helper adapter");
        var callsAfterRead = fixture?.Calls;
        using var denied = await client.PutAsJsonAsync("/api/v1.0/firewall/enabled",
            new UpdateFirewallEnabledRequest(!status!.IsEnabled), RelaxKonOsJsonOptions.Default);
        denied.EnsureSuccessStatusCode();
        var result = await denied.Content.ReadFromJsonAsync<FirewallOperationResult>(RelaxKonOsJsonOptions.Default);
        Require(result is { Success: false, ProblemCode: "firewall.elevation_required" }
            && (fixture is null || fixture.Calls == callsAfterRead),
            "the signed Firewall route declines a change without host firewall elevation");
    }

    public static void RunSignedProxy(string archive) => RunWithDispatcher(() => RunSignedExecutionAsync(Path.GetFullPath(archive),
        RelaxKonOS.Server.Startup.ServerModules.ProxyId, ServerCapabilities.Proxy, "Proxy", ProxyExecutionLoadContext.AssemblyFile,
        ProxyConnectionExecutionGate.OverviewEntryType, null, VerifySignedProxyAsync,
        additionalCapabilities: [ServerCapabilities.GatewayProxy, ServerCapabilities.ProxyServer]));

    private static async Task VerifySignedProxyAsync(TestHost _, string root)
    {
        var serverRoot = Path.Combine(root, "server");
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = serverRoot });
        var helper = new SquidPublicationHelper();
        builder.Services.AddSingleton<IPrivilegedOperationTransport>(helper);
        builder.Services.AddSingleton<IProxyPlatformPaths>(new SquidPublicationPaths(Path.Combine(root, "squid")));
        var modules = RelaxKonOS.Server.Startup.ServerModules.CreateManaged(new HashSet<string> { RelaxKonOS.Server.Startup.ServerModules.ProxyId }, InstalledModuleCatalog.Load(serverRoot));
        modules.ConfigureServices(builder, ServerModuleContext.Create(builder.Configuration, builder.Environment, "memory"));
        await using var host = builder.Build();
        var execution = host.Services.GetRequiredService<ProxyConnectionExecutionGate>();
        await using var squidScope = host.Services.CreateAsyncScope();
        var squid = squidScope.ServiceProvider.GetRequiredService<SquidGatewayService>();
        var store = squidScope.ServiceProvider.GetRequiredService<SquidConfigurationStore>();
        var configuration = new SquidConfiguration();
        var renderedConfiguration = SquidConfigurationRenderer.Preview(configuration).Configuration!;
        using var lateFatal = new MemoryStream(Encoding.UTF8.GetBytes(new string('x', 10238) + "FATAL: missing resource"));
        using var lateFatalReader = new StreamReader(lateFatal);
        Require(await modulehelper::RelaxKonOS.PrivilegedHelper.SquidOperations.ReadBoundedAsync(lateFatalReader)
            is { Fatal: true, Text.Length: 8192 }, "the Helper detects Squid fatal diagnostics beyond its output limit");
        if (Environment.GetEnvironmentVariable("RK_TEST_SQUID") is { Length: > 0 } squidExecutable)
        {
            var configPath = Path.Combine(root, "squid-native.conf");
            var localPaths = "";
            if (Environment.GetEnvironmentVariable("RK_TEST_SQUID_ROOT") is { Length: > 0 } squidRoot)
            {
                var extracted = Path.GetFullPath(squidRoot);
                if (extracted.Any(char.IsWhiteSpace)) throw new InvalidOperationException("The extracted Squid path cannot contain whitespace.");
                localPaths = $"\nmime_table {extracted}/usr/share/squid/mime.conf\n"
                    + $"unlinkd_program {extracted}/usr/lib/squid/unlinkd\n"
                    + $"icon_directory {extracted}/usr/share/squid/icons\n";
            }
            await File.WriteAllTextAsync(configPath, renderedConfiguration + localPaths);
            var command = new System.Diagnostics.ProcessStartInfo(Path.GetFullPath(squidExecutable))
            {
                RedirectStandardError = true,
                UseShellExecute = false,
                ArgumentList = { "-k", "parse", "-f", configPath },
            };
            using var process = System.Diagnostics.Process.Start(command)
                ?? throw new InvalidOperationException("Could not start the Squid parser.");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try
            {
                var diagnostics = process.StandardError.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                var output = await diagnostics;
                using var diagnosticStream = new MemoryStream(Encoding.UTF8.GetBytes(output));
                using var diagnosticReader = new StreamReader(diagnosticStream);
                var diagnosticsResult = await modulehelper::RelaxKonOS.PrivilegedHelper.SquidOperations.ReadBoundedAsync(diagnosticReader);
                if (process.ExitCode != 0 || diagnosticsResult.Fatal)
                    throw new InvalidOperationException("Squid rejected the rendered publication candidate: " + output);
                Console.WriteLine("PASS: the real Squid parser accepts the rendered publication candidate");
            }
            finally
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
        }
        var configurationDigest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(renderedConfiguration)));
        var operationId = Guid.NewGuid();
        var receipt = new SquidPublicationReceipt(operationId, configurationDigest, configurationDigest, true);
        helper.Receipt = receipt with { ObservedHash = new string('a', 64) };
        Require(!ReferenceEquals(squid.ReceiptExecution, SquidGatewayService.BundledReceiptExecution)
            && await squid.ApplyAsync(operationId, new(configuration), _ => Task.CompletedTask, default) == "squid.recovery.required"
            && await store.ReadAsync(default) is { DesiredRevision: 1, PublishedRevision: null, LastProblemCode: "squid.publication.unconfirmed" },
            "the signed Squid executor leaves an inconsistent publication unconfirmed");
        helper.Receipt = receipt with { OperationId = Guid.NewGuid() };
        Require(await squid.RecoverPublicationAsync(operationId, default) is null,
            "the signed Squid executor rejects a recovery receipt for another operation");
        helper.Receipt = receipt;
        Require(await squid.RecoverPublicationAsync(operationId, default) == receipt
            && await store.ReadAsync(default) is { DesiredRevision: 1, PublishedRevision: 1, LastProblemCode: null } confirmed
            && confirmed.PublishedConfigurationHash == configurationDigest,
            "the signed Squid executor confirms the persisted revision only with the original receipt");
        var rollbackId = Guid.NewGuid();
        helper.Receipt = receipt with { OperationId = rollbackId, Applied = false };
        Require(await squid.ApplyAsync(rollbackId, new(configuration), _ => Task.CompletedTask, default) == SquidGatewayService.RolledBack
            && await store.ReadAsync(default) is { DesiredRevision: 2, PublishedRevision: 1, LastProblemCode: SquidGatewayService.RolledBack },
            "a verified rollback keeps the last published Squid revision");
        helper.LifecycleReceipt = new(operationId, SquidServiceAction.Start);
        Require(!await squid.RecoverLifecycleAsync(operationId, SquidServiceAction.Reload)
            && await squid.RecoverLifecycleAsync(operationId, SquidServiceAction.Start),
            "the signed Squid verifier confirms only the original lifecycle action");
        helper.AccountReceipt = new(operationId, "original-request", null);
        Require(await squid.RecoverAccountAsync(operationId, "another-request") is null
            && await squid.RecoverAccountAsync(operationId, "original-request") == helper.AccountReceipt,
            "the signed Squid verifier confirms only the original account request");
        using var overview = execution.AcquireOverview();
        var reads = new ProxyOverviewReads(_ => Task.CompletedTask, _ => Task.FromResult(false), _ => Task.FromResult<bool?>(true),
            _ => throw new InvalidOperationException("Runtime observation must take precedence."), _ => Task.FromResult(true), _ => Task.FromResult(3));
        Require(!ReferenceEquals(execution, ProxyConnectionExecutionGate.Shared)
            && await overview.ReadAsync(reads, default) is { TunEnabled: true, ActiveConnections: 3 },
            "the joint-installed signed Proxy package computes an overview from host observations");

        var installed = InstalledModuleStore.Read(serverRoot).Single(record => record.ModuleId == RelaxKonOS.Server.Startup.ServerModules.ProxyId);
        var manifest = InstalledModuleStore.VerifyPackage(serverRoot, installed);
        var packageRoot = InstalledModuleStore.ResolvePackageRoot(serverRoot, installed.PackagePath);
        var subscriptions = new ProxyExecutionCodeGate("joint-subscription", () => Path.Combine(packageRoot, manifest.EntryAssembly));
        using (var missingCode = subscriptions.Acquire())
        {
            const string missingEntry = "RelaxKonOS.Server.Proxy.MissingAcceptanceEntry";
            try
            {
                missingCode.Create<IProxySubscriptionNormalizer>(missingEntry);
                throw new InvalidOperationException("A missing signed execution entry was accepted.");
            }
            catch (InvalidDataException error)
            {
                Require(error.Message == $"Proxy execution entry '{missingEntry}' could not be loaded." && error.InnerException is null,
                    "a signed Proxy entry load failure identifies the entry without retaining its execution context");
            }
            try
            {
                missingCode.RequireConstructor<IProxyQueuedSubscriptionExecutor>(ProxySubscriptionOperations.EntryType, typeof(string));
                throw new InvalidOperationException("An incompatible signed subscription executor constructor was accepted.");
            }
            catch (InvalidDataException error)
            {
                Require(error.Message.Contains("does not provide the required constructor", StringComparison.Ordinal),
                    "the installed Proxy entry gate rejects an incompatible queued subscription constructor");
            }
        }
        const string yaml = "proxies: []\nrules: [MATCH,DIRECT]\n";
        var encoded = System.Text.Encoding.UTF8.GetBytes(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(yaml)));
        var normalized = await subscriptions.ReadAsync(new MemoryStream(encoded), default);
        var invalid = await subscriptions.ReadAsync(new MemoryStream([0xff]), default);
        Require(normalized.Content == yaml && normalized.Bytes == encoded.Length && invalid.Content is null,
            "the joint-installed signed Proxy parser decodes an authorized subscription body and rejects malformed UTF-8");
        var subscriptionHttp = new ProxySubscriptionHttpFixture(encoded);
        var downloader = new ProxySubscriptionDownloader(subscriptionHttp, subscriptionHttp) { Execution = subscriptions };
        try
        {
            await downloader.DownloadAsync("https://127.0.0.1/subscription", ProxySubscriptionDownloadRoute.Direct, default);
            throw new InvalidOperationException("The downloader accepted a loopback subscription source.");
        }
        catch (ProxySubscriptionException error) when (error.ProblemCode == ProxyProblemCodes.SubscriptionInvalid)
        {
            Require(subscriptionHttp.RequestCount == 0, "the subscription downloader rejects loopback before sending HTTP");
        }
        var downloaded = await downloader.DownloadAsync("https://1.1.1.1/subscription", ProxySubscriptionDownloadRoute.Direct, default);
        Require(downloaded.Content == yaml && subscriptionHttp.RequestCount == 1,
            "the production downloader normalizes a permitted response through the installed signed Proxy parser");
        if (Environment.GetEnvironmentVariable("RK_TEST_MIHOMO_CONTROLLER") is { Length: > 0 } endpoint)
        {
            var expectedConnections = int.Parse(Environment.GetEnvironmentVariable("RK_TEST_MIHOMO_CONNECTIONS") ?? "0",
                System.Globalization.CultureInfo.InvariantCulture);
            var secrets = new DataProtectionProxyControllerSecretStore(builder.Environment,
                new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider());
            using var controller = new MihomoControllerClient(new HttpClient(new SocketsHttpHandler { UseProxy = false }),
                secrets, new MihomoControllerOptions { Endpoint = new Uri(endpoint) }) { ConnectionExecution = execution };
            var observed = await overview.ReadAsync(new ProxyOverviewReads(_ => Task.CompletedTask, _ => Task.FromResult(false),
                _ => Task.FromResult<bool?>(null),
                async ct =>
                {
                    var reachable = await controller.IsReachableAsync(ct);
                    Require(reachable is { Succeeded: true, Value: true }, "the production Mihomo adapter reaches the real loopback controller");
                    return reachable.Value;
                },
                async ct =>
                {
                    var tun = await controller.GetTunEnabledAsync(ct);
                    Require(tun is { Succeeded: true, Value: false }, "the production Mihomo adapter reads the disabled TUN state");
                    return tun.Value;
                },
                async ct =>
                {
                    var count = await controller.GetConnectionCountAsync(ct);
                    Require(count.Succeeded && count.Value == expectedConnections, "the signed connection reader counts the real Mihomo connections");
                    return count.Value;
                }), default);
            Require(!observed.TunEnabled && observed.ActiveConnections == expectedConnections,
                "the joint-installed signed Proxy executor reports the real Mihomo overview");
            if (Environment.GetEnvironmentVariable("RK_TEST_MIHOMO_CONFIG") is { Length: > 0 } config)
                await VerifySignedMihomoPublicationAsync(controller, Path.GetFullPath(config), Path.Combine(packageRoot, manifest.EntryAssembly));
        }
    }

    private static async Task VerifySignedMihomoPublicationAsync(MihomoControllerClient controller, string path, string entryAssembly)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = timeout.Token;
        var original = await File.ReadAllTextAsync(path, ct);
        const string initialSetting = "log-level: info";
        Require(original.Split('\n').Contains(initialSetting), "the isolated Mihomo fixture starts with the expected configuration");
        await File.WriteAllTextAsync(path, original.Replace(initialSetting, "log-level: warning", StringComparison.Ordinal), ct);
        try
        {
            using var execution = MihomoDirectPublicationCode.Acquire(new ProxyExecutionCodeGate("joint-publication", () => entryAssembly));
            var confirmed = false;
            var result = await execution.PublishProfileAsync(new(
                () => controller.ReloadAsync(ct),
                async () => await controller.GetListenerStateAsync(ct) is { Succeeded: true, Value.LogLevel: "warning" },
                () => true,
                Restore,
                () => throw new InvalidOperationException("The fixture always has a previous configuration."),
                Restore,
                () => Task.FromResult(confirmed = true),
                () => Task.CompletedTask,
                _ => { }));
            Require(result is null && confirmed, "the installed signed publication executor reloads real Mihomo and confirms the observed change");

            var lastValid = await File.ReadAllTextAsync(path, ct);
            await File.WriteAllTextAsync(path, lastValid.Replace("log-level: warning", "log-level: debug", StringComparison.Ordinal), ct);
            var observations = new List<string>();
            var completedCompensation = false;
            string? reportedCompensation = null;
            var failed = await execution.PublishProfileAsync(new(
                () => controller.ReloadAsync(ct),
                async () =>
                {
                    var state = await controller.GetListenerStateAsync(ct);
                    if (!state.Succeeded || state.Value is not { } listener) return false;
                    observations.Add(listener.LogLevel);
                    return listener.LogLevel == "warning";
                },
                () => true,
                () => throw new InvalidOperationException("The loopback reload must return a known result."),
                () => throw new InvalidOperationException("The fixture always has a previous configuration."),
                () => File.WriteAllText(path, lastValid),
                () => throw new InvalidOperationException("The failed candidate must not be confirmed."),
                () => { completedCompensation = true; return Task.CompletedTask; },
                problem => reportedCompensation = problem));
            Require(failed == ProxyProblemCodes.ConfigApplyFailed && reportedCompensation == failed
                && completedCompensation && observations is ["debug", "warning"],
                "the signed executor compensates after a failed health check and observes the previous real Mihomo configuration");
        }
        finally
        {
            Restore();
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            Require(await controller.ReloadAsync(cleanup.Token) is null
                && await controller.GetListenerStateAsync(cleanup.Token) is { Succeeded: true, Value.LogLevel: "info" },
                "the temporary Mihomo instance returns to its original configuration");
        }

        void Restore() => File.WriteAllText(path, original);
    }
}
