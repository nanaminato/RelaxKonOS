using Microsoft.AspNetCore.SignalR;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using RelaxKonOS.Protocol.BackupRecovery;
using RelaxKonOS.Server.Storage;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Startup;

internal static class DeploymentRuntimeLiveChecks
{
    private sealed class SubscriptionProbe : IHubFilter
    {
        public Guid? Subscribed { get; private set; }

        public async ValueTask<object?> InvokeMethodAsync(HubInvocationContext context,
            Func<HubInvocationContext, ValueTask<object?>> next)
        {
            var result = await next(context);
            if (result is RelaxKonOS.Protocol.Hubs.DeploymentLiveLogSnapshot snapshot)
                Subscribed = snapshot.OperationId;
            return result;
        }
    }

    internal static void AttachScope(WebApplication host, Guid workspace, Guid user)
    {
        var device = Guid.NewGuid();
        var session = Guid.NewGuid();
        var otherSession = Guid.NewGuid();
        var otherWorkspace = Guid.NewGuid();
        foreach (var (id, owner) in new[] { (session, workspace), (otherSession, otherWorkspace) })
            host.Services.GetRequiredService<ISessionRepository>().Add(new() { Id = id, UserId = user,
                WorkspaceId = owner, DeviceId = device, AuthenticationMethod = "system", Status = SessionStatus.Active });
        host.Use(async (context, next) =>
        {
            if (context.User.Identity is System.Security.Claims.ClaimsIdentity { IsAuthenticated: true } principal &&
                !context.Request.Headers.ContainsKey("X-Log-Read") && !context.Request.Headers.ContainsKey("X-No-Scope"))
            {
                var other = context.Request.Headers.ContainsKey("X-Other-Workspace");
                if (principal.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier) is { } placeholder)
                    principal.RemoveClaim(placeholder);
                principal.AddClaims([new("sub", user.ToString()), new("amr", "system"), new("security_version", "1"),
                    new("auth_time", "1"), new("sid", (other ? otherSession : session).ToString()), new("device_id", device.ToString()),
                    new("workspace_id", (other ? otherWorkspace : workspace).ToString())]);
            }
            await next();
        });
    }

    internal static async Task VerifyVolumeAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = deadline.Token;
        var engine = new DockerCliEngineService(new(), new DisabledDockerProxyResolver(), NullLogger<DockerCliEngineService>.Instance);
        var selected = await engine.SelectedLocalEndpointAsync(ct);
        Require(selected != null && !LocalDockerInventoryReader.Supports("npipe:////./pipe/unknown") &&
            !LocalDockerInventoryReader.Supports("tcp://localhost:2375"), "Local Docker context required.");
        using var reader = LocalDockerInventoryReader.Open(selected!);
        var id = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var name = ApplicationDeploymentValidation.VolumeName(id, "probe");
        var labels = ApplicationDeploymentValidation.Labels(id, "volume-review", Guid.NewGuid(), 1, operation,
            ApplicationDeploymentValidation.RoleVolume);
        var existing = await engine.ListVolumesAsync(ct);
        Require(existing.All(v => v.Name != name), "Probe name already exists.");
        Require((await engine.CreateVolumeAsync(new ManagedVolumeCreateRequest(name, labels), ct)).Success,
            "Probe volume creation failed.");
        Console.WriteLine($"Created empty probe {name} on {selected}.");
        try
        {
            var rows = await reader.CapturePurgeAsync(id, ["probe"], ct);
            Require(rows is [{ } row] && row.Name == name, "Missing probe binding.");
            try
            {
                await reader.PurgeAsync(id, [rows[0] with { Identity = new string('a', 64) }], ct);
                throw new InvalidOperationException("Mismatched volume was deleted.");
            }
            catch (DockerReadException error) when (error.ProblemCode == "docker.invalid_inventory") { }
            Require((await engine.GetVolumeAsync(name, ct))?.UsedBy.Count == 0, "Probe changed after rejection.");
            await reader.PurgeAsync(id, rows, ct);
            Require((await engine.ListVolumesAsync(ct)).All(v => v.Name != name), "Verified probe still exists.");
            Console.WriteLine("PASS native volume identity mismatch refused, one non-forced removal and independent CLI readback.");
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var token = cleanup.Token;
            if (await engine.SelectedLocalEndpointAsync(token) == selected &&
                (await engine.ListVolumesAsync(token)).Any(v => v.Name == name))
            {
                var probe = await engine.GetVolumeAsync(name, token);
                Require(probe is { Driver: "local", UsedBy.Count: 0 } && probe.Name == name &&
                    probe.Labels.Count == labels.Length && labels.All(label =>
                    {
                        var pair = label.Split('=', 2);
                        return probe.Labels.GetValueOrDefault(pair[0]) == pair[1];
                    }), "Cannot confirm ownership of probe for cleanup.");
                Require((await engine.DeleteVolumeAsync(name, true, token)).Success, "Probe cleanup failed.");
                Console.WriteLine("Removed the owned empty probe during failure cleanup.");
            }
        }
    }

    internal static async Task VerifyCliWritesAsync(string phase, string name)
    {
        var root = Environment.GetEnvironmentVariable("MB03_ROOT");
        if (!OperatingSystem.IsLinux() || root is null || !File.Exists(Path.Combine(root, "private-engine"))
            || Environment.GetEnvironmentVariable("DOCKER_HOST") != "unix://" + root + "/docker.sock"
            || !Regex.IsMatch(name, @"\Arkcli[a-f0-9]{32}\z")) throw new ArgumentException();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = deadline.Token;
        var builds = Path.Combine(root, "deployment-build");
        var engine = new DockerCliEngineService(new()
        {
            ExecutablePath = Path.Combine(root, "bin", "deployment cli"),
            DeploymentBuildRoot = builds
        }, new DisabledDockerProxyResolver(), NullLogger<DockerCliEngineService>.Instance);
        var receipt = Path.Combine(root, "deployment-id");
        if (phase == "remove")
        {
            var id = await File.ReadAllTextAsync(receipt, ct);
            TestAssert.Assert((await engine.ApplyContainerActionAsync(id, "delete", new(Confirmed: true), ct)).Success,
                "Container removal failed");
            TestAssert.Assert((await engine.DeleteVolumeAsync(name, true, ct)).Success, "Volume removal failed");
            Console.WriteLine("PASS deployment CLI removed stopped container by exact ID, then unreferenced volume");
            return;
        }
        if (phase != "stop" || File.Exists(receipt)) throw new ArgumentException();
        var build = new DeploymentImageBuild(builds, Guid.NewGuid(), Guid.NewGuid(), name + ":built");
        Directory.CreateDirectory(build.ContextDirectory);
        await File.WriteAllTextAsync(Path.Combine(build.ContextDirectory, "Dockerfile"), "FROM scratch\nCOPY marker /marker\n", ct);
        await File.WriteAllTextAsync(Path.Combine(build.ContextDirectory, "marker"), name, ct);
        var volume = new ManagedVolumeCreateRequest(name, []);
        var create = new RelaxKonOS.Protocol.Docker.DockerContainerCreateRequest(name, "mb03-managed:live",
            ["-c", "trap 'echo stopping; sleep 4; exit 0' TERM; echo ready; while true; do sleep 0.1; done"],
            Environment: ["""RK_PROBE=probe "中文" $HOME $(id) & *"""], Mounts: [name + ":/state"], Network: "none");
        using (LocalEngineWrites.TryBuild() ?? throw new Exception("Build lease unavailable"))
        {
            const string busy = "docker.engine_busy";
            TestAssert.Assert((await engine.GetStatusAsync(ct)).IsAvailable
                && (await engine.CreateVolumeAsync(volume, ct)).ProblemCode == busy
                && (await engine.BuildDeploymentImageAsync(build, ct)).ProblemCode == busy
                && (await engine.PullImageAsync(new("localhost:59999/probe:live"), cancellationToken: ct)).ProblemCode == busy
                && (await engine.CreateContainerAsync(create, ct)).ProblemCode == busy
                && (await engine.ApplyContainerActionAsync(name, "start", new(), ct)).ProblemCode == busy
                && (await engine.UpdateContainerAsync(name, new(name + "-next"), ct)).ProblemCode == busy
                && (await engine.DeleteVolumeAsync(name, true, ct)).ProblemCode == busy,
                "Deployment admission did not distinguish reads from the seven write paths");
        }
        Console.WriteLine("PASS deployment CLI status available during Git ownership, seven mutation paths refused");
        var lines = 0;
        var built = await engine.BuildDeploymentImageAsync(build, ct, _ => Interlocked.Increment(ref lines));
        TestAssert.Assert(built.Success && lines > 0, "Deployment build with live output failed");
        TestAssert.Assert((await engine.CreateVolumeAsync(volume, ct)).Success, "Volume creation failed");
        var created = await engine.CreateContainerAsync(create, ct);
        TestAssert.Assert(created.Success, "Invalid create receipt");
        var cid = created.ContainerId!;
        await File.WriteAllTextAsync(receipt, cid, ct);
        TestAssert.Assert((await engine.UpdateContainerAsync(cid, new(name + "-next"), ct)).Success, "Rename failed");
        TestAssert.Assert((await engine.ApplyContainerActionAsync(cid, "start", new(), ct)).Success, "Start failed");
        while (!(await engine.GetContainerLogsAsync(cid, 20, ct))!.Lines.Any(line => line.EndsWith("ready", StringComparison.Ordinal)))
            await Task.Delay(100, ct);
        Console.WriteLine("PASS deployment CLI local image build, volume, container ID, rename, start and readback");
        await engine.ApplyContainerActionAsync(cid, "stop", new(), ct);
        throw new InvalidOperationException("Expected interruption while stopping the container");
    }

    public static async Task RunAsync(string imageId, string? desktopRunner = null, string? package = null, DeploymentDeviceReview? device = null, string? mountedMode = null, bool retainVolume = false, bool compensation = false)
    {
        if (!Regex.IsMatch(imageId, @"\Asha256:[0-9a-f]{64}\z"))
            throw new ArgumentException("Expected the immutable ID of a locally cached BusyBox image.", nameof(imageId));

        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = deadline.Token;
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false });
        var engine = new DockerCliEngineService(new(), new DisabledDockerProxyResolver(), NullLogger<DockerCliEngineService>.Instance);
        var runtime = new ApplicationDeploymentRuntime(engine, new(), new HealthClientFactory(http), NullLogger<ApplicationDeploymentRuntime>.Instance);
        var platform = await runtime.PreflightEngineAsync(ct);
        var portProbe = new TcpListener(IPAddress.Loopback, 0);
        portProbe.Start();
        var port = ((IPEndPoint)portProbe.LocalEndpoint).Port;
        portProbe.Stop();
        var applicationId = Guid.NewGuid();
        var name = ApplicationDeploymentValidation.ContainerName(applicationId);
        var marker = applicationId.ToString("N");
        var now = DateTimeOffset.UtcNow;
        var application = new ApplicationRecord(applicationId, name, "deployment-runtime-live", ApplicationSourceKind.Image,
            ApplicationWorkloadKind.Web, ApplicationDesiredState.Stopped, ApplicationReadinessLevel.Http,
            "/ready", 8080, port, "127.0.0.1", new(), [], [], null, null, null, null, null, null, now, now, null);
        var revision = new RevisionRecord(Guid.NewGuid(), applicationId, 1, application.SourceKind, "1.0.0",
            ApplicationDeploymentValidation.Reference(imageId), imageId, imageId, platform, null,
            application.WorkloadKind, application.ReadinessLevel, application.HealthCheckPath, "sh",
            ["sh", "-ec", $"mkdir -p /tmp/site; echo {marker} > /tmp/site/ready; exec httpd -f -p 8080 -h /tmp/site"],
            application.ContainerPort, application.HostPort, application.BindAddress, application.Limits, [], [], null,
            application.OwnerReference, DateTimeOffset.UtcNow);

        try
        {
            var operation = Guid.NewGuid();
            var created = await runtime.CreateContainerAsync(application, revision, name, [], operation, "candidate", null, ct);
            Require(created.Success, $"Create failed: {created.ProblemCode}");
            var owned = await runtime.FindOwnedContainerAsync(applicationId, name, ct)
                ?? throw new InvalidOperationException("The created container did not have the expected ownership labels.");
            Require(owned.Id == created.ContainerId, "The inspected ID must match the original Docker create receipt.");
            async Task CheckPortsAsync(string state)
            {
                var expected = new DockerDeploymentPort(8080, port, "127.0.0.1", state);
                Require((await engine.InspectDeploymentMountsAsync(owned.Id, null, expected, ct)).Count == 0,
                    "Unexpected deployment mounts.");
                foreach (var changed in new[] { expected with { HostPort = null }, expected with { BindAddress = "0.0.0.0" },
                    expected with { HostPort = port == 65535 ? port - 1 : port + 1 },
                    expected with { State = state == "running" ? "exited" : "running" } })
                {
                    try
                    {
                        await engine.InspectDeploymentMountsAsync(owned.Id, null, changed, ct);
                        throw new InvalidOperationException("Mismatched deployment port evidence accepted.");
                    }
                    catch (DockerReadException error) when (error.ProblemCode == "docker.api_incompatible") { }
                }
                Console.WriteLine($"PASS real deployment port evidence {state}, rejected missing, wildcard, changed port and wrong state.");
            }
            await CheckPortsAsync("created");
            var bound = application with { ContainerId = owned.Id, ContainerName = name, CurrentRevisionId = revision.Id };
            var deletion = await engine.PinLifecycleAsync(bound, DeploymentOperationKind.Delete, true, ct);
            var deletionId = bound.ContainerId!;
            Require(deletion.PermitsPinnedWrite(["stop", "--time=0", deletionId]) &&
                !deletion.PermitsPinnedWrite(["stop", "--time=0", deletionId[..12]]) &&
                !deletion.PermitsPinnedWrite(["rm", "--force", deletionId]) &&
                !deletion.PermitsPinnedWrite(["start", deletionId]), "Deletion admitted a premature or unrelated command.");
            Console.WriteLine("PASS deletion pin rejected premature removal, short ID and unrelated command.");
            var stale = await engine.PinLifecycleAsync(bound with { CurrentRevisionId = Guid.NewGuid() },
                DeploymentOperationKind.Start, false, ct);
            try
            {
                await stale.ApplyContainerActionAsync(owned.Id, "start", new(), ct);
                throw new InvalidOperationException("Revision mismatch started a container.");
            }
            catch (ApplicationDeploymentException ex) when (ex.ProblemCode == ApplicationDeploymentProblemCodes.DriftUnownedResource) { }
            Require((await engine.GetContainerAsync(owned.Id, ct))?.State == "created", "Refused start reached Docker.");
            var launch = await engine.PinLifecycleAsync(bound, DeploymentOperationKind.Start, false, ct);
            Require(launch.PermitsPinnedWrite(["start", owned.Id]) && !launch.PermitsPinnedWrite(["start", owned.Id[..12]]) &&
                !launch.PermitsPinnedWrite(["start", new string('a', 64)]) && !launch.PermitsPinnedWrite(["stop", owned.Id]) &&
                !launch.PermitsPinnedWrite(["rm", "--force", owned.Id]), "Start escaped lifecycle binding.");
            var started = await launch.ApplyContainerActionAsync(owned.Id, "start", new(), ct);
            Require(!launch.PermitsPinnedWrite(["start", owned.Id]), "Start permit was reusable.");
            Console.WriteLine("PASS real Docker rejected wrong revision before start, fixed full ID, command and one-shot admission.");
            Require(started.Success, $"Start failed: {started.ProblemCode}");
            while (!await runtime.IsReadyAsync(application, owned.Id, ct, requireSuccessStatus: true))
                await Task.Delay(250, ct);
            var body = await http.GetStringAsync($"http://127.0.0.1:{port}/ready", ct);
            Require(body.Trim() == marker, "The published health endpoint returned the wrong fixture marker.");
            var restart = await engine.PinLifecycleAsync(bound, DeploymentOperationKind.Restart, true, ct);
            Require(!restart.PermitsPinnedWrite(["start", owned.Id]) && !restart.PermitsPinnedWrite(["stop", owned.Id]) &&
                restart.PermitsPinnedWrite(["stop", "--time=0", owned.Id]), "Restart accepted start or changed force before stop.");
            Require((await restart.ApplyContainerActionAsync(owned.Id, "stop", new(Force: true, Confirmed: true), ct)).Success &&
                !restart.PermitsPinnedWrite(["stop", "--time=0", owned.Id]) &&
                (await restart.ApplyContainerActionAsync(owned.Id, "start", new(), ct)).Success &&
                !restart.PermitsPinnedWrite(["start", owned.Id]), "Restart did not consume exactly two commands.");
            await restart.VerifyLifecycleAsync(ct);
            while (!await runtime.IsReadyAsync(application, owned.Id, ct, requireSuccessStatus: true))
                await Task.Delay(250, ct);
            await CheckPortsAsync("running");
            Require(!await runtime.CleanCandidateAsync(revision, Guid.NewGuid(), owned.Id, true, ct) &&
                !await runtime.CleanCandidateAsync(revision, operation, owned.Id, false, ct) &&
                !(await runtime.RemoveStoppedAsync(owned.Id, ct)).Success &&
                await runtime.IsReadyAsync(application, owned.Id, ct), "Live candidate or unrelated operation permitted removal.");
            Console.WriteLine("PASS foreign operation, wrong name and non-forced removal refused while workload stayed ready.");
            var halt = await runtime.PinLifecycleAsync(bound, DeploymentOperationKind.Stop, true, ct);
            var stopped = await halt.StopAsync(owned.Id, force: true, ct);
            await halt.VerifyLifecycleAsync(ct);
            try
            {
                await launch.VerifyLifecycleAsync(ct);
                throw new InvalidOperationException("Stopped container was accepted as proof of a running workload.");
            }
            catch (ApplicationDeploymentException ex) when (ex.ProblemCode == ApplicationDeploymentProblemCodes.ResourceConflict) { }
            Console.WriteLine("PASS stopped container refused as running proof before catalog update.");
            Console.WriteLine("PASS pinned stop/start order, force restriction, post-restart HTTP health and final target verification.");
            Require(stopped.Success && !await runtime.IsReadyAsync(application, owned.Id, ct), "The stopped container remained ready.");
            await CheckPortsAsync("exited");
            Require(await runtime.CleanCandidateAsync(revision, operation, owned.Id, true, ct), "Candidate compensation failed.");
            Console.WriteLine("PASS candidate cleanup after original operation and stopped state verified.");
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var owned = await runtime.FindOwnedContainerAsync(applicationId, name, cleanup.Token);
            if (owned is not null)
            {
                var removed = await engine.ApplyContainerActionAsync(owned.Id, "delete", new(Force: true, Confirmed: true), cleanup.Token);
                Require(removed.Success, $"Cleanup failed for {name}: {removed.ProblemCode}");
            }
            Require(!(await ApplicationContainerObservation.ListAsync(engine, cleanup.Token)).Any(container => container.Names == name),
                $"The fixture container {name} remains in Docker.");
        }
        Console.WriteLine("Live Application Deployments runtime create, HTTP readiness, stop and cleanup passed.");
        using var deploymentDeadline = new CancellationTokenSource(TimeSpan.FromMinutes(device == null ? 2 : 4));
        await VerifyHttpDeploymentAsync(engine, imageId, http, port, desktopRunner, package, device, mountedMode, retainVolume, compensation, deploymentDeadline.Token);
    }

    private static async Task VerifyHttpDeploymentAsync(IDockerEngineService engine, string imageId, HttpClient workload,
        int port, string? desktopRunner, string? package, DeploymentDeviceReview? device, string? mountedMode, bool retainVolume, bool compensation, CancellationToken ct)
    {
        var mounted = mountedMode != null;
        if (mountedMode == "user" && !OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Linux personal installations exclude application deployments.");
        const string cachedReference = "busybox:1.37";
        Require((await engine.InspectImageAsync(cachedReference, ct))?.Id == imageId,
            $"The local {cachedReference} tag must identify the supplied image.");
        var pullFromRegistry = Environment.GetEnvironmentVariable("RK_TEST_DEPLOYMENTS_PULL_IMAGE") == "1";
        var dotNetArchive = Environment.GetEnvironmentVariable("RK_TEST_DEPLOYMENTS_DOTNET_ARCHIVE");
        var javaArchive = Environment.GetEnvironmentVariable("RK_TEST_DEPLOYMENTS_JAVA_ARCHIVE");
        Require(dotNetArchive is null || javaArchive is null, "Select one archive fixture.");
        var archivePath = dotNetArchive ?? javaArchive;
        var buildArchive = archivePath is not null || Environment.GetEnvironmentVariable("RK_TEST_DEPLOYMENTS_BUILD_ARCHIVE") == "1";
        var concurrent = Environment.GetEnvironmentVariable("RK_TEST_DEPLOYMENTS_CONCURRENT_ARCHIVE") == "1";
        Require(!concurrent || (buildArchive && desktopRunner is null), "Concurrent archive acceptance uses HTTP submission.");
        var sourceKind = dotNetArchive is not null ? ApplicationSourceKind.DotNetPublish : javaArchive is not null ? ApplicationSourceKind.JavaJar
            : buildArchive ? ApplicationSourceKind.PythonProject : ApplicationSourceKind.Image;
        var healthPath = archivePath is not null ? "/healthz" : "/ready";
        Require(archivePath is null || File.Exists(archivePath), "The selected acceptance archive must exist.");
        var installedRoot = Environment.GetEnvironmentVariable("RK_TEST_DEPLOYMENTS_INSTALLED_ROOT");
        var coldImage = Environment.GetEnvironmentVariable("RK_TEST_DEPLOYMENTS_COLD_IMAGE");
        Require(!buildArchive || coldImage is null, "Archive build acceptance does not use cold image deployment mode.");
        Require(device == null || (!buildArchive && !pullFromRegistry && coldImage == null && installedRoot == null),
            "Tablet review requires the cached image and bundled execution assembly.");
        var imageReference = coldImage ?? cachedReference;
        HashSet<string>? priorImageIds = null;
        if (coldImage is not null)
        {
            Require(pullFromRegistry && Regex.IsMatch(coldImage, @"\Abusybox:[0-9]+\.[0-9]+\.[0-9]+\z"),
                "Cold-image acceptance requires a pinned BusyBox patch version and registry pull mode.");
            Require(await engine.InspectImageAsync(coldImage, ct) is null, $"Image {coldImage} is already available locally.");
            priorImageIds = (await engine.ListImagesAsync(ct)).Select(image => image.Id).ToHashSet(StringComparer.Ordinal);
        }
        var deploymentEngine = engine;
        if (!pullFromRegistry)
        {
            deploymentEngine = DispatchProxy.Create<IDockerEngineService, CachedImageEngine>();
            ((CachedImageEngine)(object)deploymentEngine).Engine = engine;
        }
        var directory = Directory.CreateTempSubdirectory("rk-deployment-http-");
        if (buildArchive)
            deploymentEngine = new DockerCliEngineService(new() { DeploymentBuildRoot = Path.Combine(directory.FullName, new ApplicationDeploymentOptions().RootDirectory, "build") },
                new DisabledDockerProxyResolver(), NullLogger<DockerCliEngineService>.Instance);
        ConcurrentArchiveEngine? concurrencyProbe = null;
        if (concurrent)
        {
            var synchronized = DispatchProxy.Create<IDockerEngineService, ConcurrentArchiveEngine>();
            concurrencyProbe = (ConcurrentArchiveEngine)(object)synchronized;
            concurrencyProbe.Engine = deploymentEngine;
            deploymentEngine = synchronized;
        }
        var applicationId = Guid.Empty;
        var applicationsToClean = new List<(Guid Id, string Name)>();
        var marker = "http-fixture-" + Guid.NewGuid().ToString("N")[..12];
        var cleanupRuntime = new ApplicationDeploymentRuntime(engine, new(), new HealthClientFactory(workload), NullLogger<ApplicationDeploymentRuntime>.Instance);
        try
        {
            var keyFile = Path.Combine(directory.FullName, "operator.key");
            var host = Guid.NewGuid().ToString("D");
            var subject = Guid.NewGuid().ToString("D");
            const string binding = "BusinessRecovery:Subjects:Linux:10001:";
            BusinessRecoveryKeyChecks.Create(keyFile, RandomNumberGenerator.GetBytes(32));
            var workspace = Guid.NewGuid();
            var retainedUser = Guid.NewGuid();
            var identityFault = 0;
            var subscription = new SubscriptionProbe();
            WebApplication NewHost(DirectoryInfo hostRoot, bool native = false)
            {
                var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = hostRoot.FullName });
                builder.Logging.ClearProviders();
                builder.Logging.AddSimpleConsole().SetMinimumLevel(LogLevel.Warning);
                if (device == null || native) builder.WebHost.UseUrls("http://127.0.0.1:0");
                else device.Configure(builder);
                var logChecks = new DeploymentLogChecks();
                var userId = native ? retainedUser : Guid.NewGuid();
                var users = new InMemoryUserRepository();
                users.Add(new() { Id = userId, SecurityVersion = 1, Username = "fixture", Platform = RelaxKonOS.Protocol.Common.HostPlatformKind.Linux,
                    PlatformIdentity = "10001" });
                builder.Services.AddSingleton<IUserRepository>(users);
                builder.Configuration["BusinessRecovery:HostId"] = host;
                builder.Configuration[binding + "SubjectId"] = subject;
                builder.Configuration[binding + "Username"] = "fixture";
                builder.Configuration[binding + "KeyFile"] = keyFile;
                builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ProgressTestAuthentication>("test", config => config.ClaimsIssuer = userId.ToString("D"));
                builder.Services.AddAuthorization(policies =>
                {
                    policies.AddPolicy(ApplicationDeploymentEndpoints.ReadPolicy, policy => policy.RequireRole("controller", "reader"));
                    policies.AddPolicy(ApplicationDeploymentEndpoints.ManagePolicy, policy => policy.RequireRole("controller"));
                });
                var protection = builder.Services.AddDataProtection().PersistKeysToFileSystem(hostRoot.CreateSubdirectory("keys"));
                if (OperatingSystem.IsWindows()) protection.ProtectKeysWithDpapi();
                if (mounted)
                {
                    builder.Configuration["Server:Mode"] = mountedMode;
                    if (mountedMode == "user")
                    {
                        builder.Configuration["Personal:OwnerSid"] = ServerProcessIdentity.CurrentStableIdentity();
                        builder.Configuration["Privileges:Backend"] = "helper";
                        // No Helper calls or installed secrets. This host touches only the interactive Docker context.
                        builder.Configuration["PrivilegedHelper:SharedSecret"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
                    }
                    var mode = new ServerModeResolver(builder.Configuration, UserExecutionBackend.Helper);
                    Require(mode.Supports(ServerHostFeature.ApplicationDeployments) &&
                        mode.Mode.ToString().Equals(mountedMode, StringComparison.OrdinalIgnoreCase), "Deployment mode unavailable.");
                    Console.WriteLine($"Resolved {mode.Mode} mode, native log engine: {native}.");
                    builder.Services.AddSingleton<IServerModeResolver>(mode);
                }
                else builder.Services.AddSingleton<IServerModeResolver, ProgressTestMode>();
                var hubs = builder.Services.AddSignalR();
                if (desktopRunner != null)
                    hubs.AddHubOptions<ApplicationDeploymentLogsHub>(options => options.AddFilter(subscription));
                // Only initial deployment needs the cached pull interceptor. Recovery uses the production engine.
                builder.Services.AddSingleton<IDockerEngineService>(native || hostRoot != directory ? engine : deploymentEngine);
                logChecks.Configure(builder.Services, users);
                builder.Services.AddSingleton(logChecks);
                builder.Services.AddSingleton<IDockerProxyResolver, DisabledDockerProxyResolver>();
                builder.Services.AddSingleton<IOutboundProxyHttpClientFactory, OutboundProxyHttpClientFactory>();
                builder.Services.AddSingleton<IWebServerManager>(new WebServerManager([]));
                builder.Services.AddApplicationDeploymentState();
                builder.Services.AddBackupRecoveryState();
                var moduleContext = ServerModuleContext.Create(builder.Configuration, builder.Environment, "memory");
                var installed = installedRoot is null ? [] : InstalledModuleCatalog.Load(Path.GetFullPath(installedRoot));
                if (installedRoot is not null)
                    Require(installed.OfType<InstalledApplicationDeploymentsModule>().SingleOrDefault() is
                        { InstalledVersion: "1.0.0", TrustState: "installed" }, "Expected the restored signed deployment execution version.");
                var modules = RelaxKonOS.Server.Startup.ServerModules.CreateManaged(new HashSet<string> { RelaxKonOS.Server.Startup.ServerModules.ApplicationDeploymentsId }, installed);
                modules.ConfigureServices(builder, moduleContext);
                builder.Services.AddSingleton<RelaxKonOS.Server.EventAlerts.IOperationalEventPublisher, CatalogUpdateEventPublisher>();
                builder.Services.AddSingleton<IFileService>(_ => throw new NotSupportedException("No staged input is used."));
                if (!native && deploymentEngine is CachedImageEngine)
                {
                    // The cached pull interceptor is not an observation engine. Use the real CLI and
                    // native daemon ID, with a controlled identity fault for the negative cases.
                    var local = DeploymentObservationEngine.ForEngine(engine, null);
                    builder.Services.AddSingleton(new DeploymentObservationEngine(async token =>
                    {
                        var actual = await local.Identify(token);
                        if (identityFault < 0 || identityFault > 0 && Interlocked.Decrement(ref identityFault) == 0)
                            return (actual.Endpoint, "different-test-engine");
                        return actual;
                    }, local.Pin));
                }
                var instance = builder.Build();
                device?.Restrict(instance, source: hostRoot == directory);
                if (desktopRunner != null) logChecks.AttachDesktopReader(instance);
                instance.UseAuthentication();
                AttachScope(instance, workspace, userId);
                if (native) logChecks.Attach(instance);
                instance.UseAuthorization();
                modules.MapEndpoints(instance, moduleContext);
                return instance;
            }

            await using var app = NewHost(directory);
            await app.StartAsync(ct);
            try
            {
                var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single(url => new Uri(url).IsLoopback);
                using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(address) };
                http.DefaultRequestHeaders.Add("X-Test-Role", "controller");
                Require(!mounted || (!buildArchive && !pullFromRegistry && !concurrent), "Mounted fixture requires local cached execution.");
                var definition = new CreateApplicationRequest(marker, sourceKind, HealthCheckPath: healthPath, HostPort: port,
                    Volumes: mounted ? [new ApplicationVolumeDto("state", "/data")] : null);
                using var created = await SendAsync(http, ApplicationDeploymentApiRoutes.Applications, definition, "create", ct);
                var application = (await created.Content.ReadFromJsonAsync<ApplicationDto>(RelaxKonOsJsonOptions.Default, ct))!;
                applicationId = application.Id;
                applicationsToClean.Add((application.Id, marker));
                if (desktopRunner is not null && package is not null)
                {
                    var desktopSource = imageReference;
                    if (archivePath is not null)
                        desktopSource = "archive:" + Path.GetFullPath(archivePath);
                    else if (buildArchive)
                    {
                        var path = Path.Combine(directory.FullName, "python-fixture.zip");
                        using var archive = CreatePythonFixture(marker);
                        await using var file = File.Create(path);
                        await archive.CopyToAsync(file, ct);
                        desktopSource = "archive:" + path;
                    }
                    await EventAlertChecks.RunDesktopPackageAsync(desktopRunner, package, "RK_TEST_DEPLOYMENTS_PORT", new Uri(address).Port,
                        new("RK_TEST_DEPLOYMENTS_SUBMIT", desktopSource),
                        new("RK_TEST_DEPLOYMENTS_HUB", app.Services.GetRequiredService<DeploymentLogChecks>().DesktopCredential));
                    Require(subscription.Subscribed is { } operationId &&
                        app.Services.GetRequiredService<ApplicationDeploymentOperationStore>().Get(operationId)?.Operation.ApplicationId == application.Id,
                        "The installed desktop did not subscribe to its own deployment.");
                    Console.WriteLine("PASS installed deployment wizard subscribed to its own operation via authenticated SignalR.");
                    var deployed = await http.GetFromJsonAsync<ApplicationDeploymentSnapshotDto>(ApplicationDeploymentApiRoutes.Application(application.Id), RelaxKonOsJsonOptions.Default, ct);
                    Require(deployed is not null && deployed.Application.CurrentRevisionId is { } activeId
                        && deployed.Revisions.Single().Id == activeId && deployed.Operations.Single() is
                        { State: DeploymentOperationState.Succeeded, Kind: DeploymentOperationKind.Deploy }, "The window did not activate exactly one revision through a completed deployment.");
                    await VerifyWorkloadResponseAsync();
                    await VerifyPulledIdentityAsync(deployed!.Revisions.Single().ImageId);
                    if (buildArchive) VerifyBuiltRevision(deployed.Revisions.Single(), deployed.Operations.Single().OperationId);
                    Console.WriteLine($"Installed Application Deployments window activated a real Docker workload (registry pull: {pullFromRegistry}).");
                    return;
                }
                var source = buildArchive ? await UploadArchiveAsync(http, marker, archivePath, ct) : new DeploymentSourceInputDto(ImageReference: imageReference,
                    Arguments: ["sh", "-ec", compensation
                        ? $"if [ ! -f /data/proof ]; then cat /proc/sys/kernel/random/uuid > /data/proof; fi; echo {marker} > /data/ready; exec httpd -f -p 8080 -h /data"
                        : mounted
                        ? $"mkdir -p /tmp/site; echo {marker} > /data/ready; cp /data/ready /tmp/site/ready; echo {marker} password=never-disclose; exec httpd -f -p 8080 -h /tmp/site"
                        : $"mkdir -p /tmp/site; echo {marker} > /tmp/site/ready; exec httpd -f -p 8080 -h /tmp/site"]);
                if (concurrent)
                {
                    var secondMarker = marker + "-other";
                    var secondPortProbe = new TcpListener(IPAddress.Loopback, 0);
                    secondPortProbe.Start();
                    var secondPort = ((IPEndPoint)secondPortProbe.LocalEndpoint).Port;
                    secondPortProbe.Stop();
                    Require(secondPort != port, "Concurrent fixture endpoints need distinct ports.");
                    using var secondCreated = await SendAsync(http, ApplicationDeploymentApiRoutes.Applications,
                        definition with { Name = secondMarker, HostPort = secondPort }, "create-second", ct);
                    var second = (await secondCreated.Content.ReadFromJsonAsync<ApplicationDto>(RelaxKonOsJsonOptions.Default, ct))!;
                    applicationsToClean.Add((second.Id, secondMarker));
                    await Task.WhenAll(VerifyConcurrentDeploymentAsync(application, marker, port), VerifyConcurrentDeploymentAsync(second, secondMarker, secondPort));
                    Console.WriteLine("Two concurrent deployments used isolated Docker contexts, and retention preserved the active build.");
                    var contextRoot = Path.Combine(directory.FullName, new ApplicationDeploymentOptions().RootDirectory, "build");
                    var secondContexts = Directory.GetDirectories(contextRoot, $"{second.Id:N}-*");
                    Require(secondContexts.Length == 1 && Directory.GetDirectories(contextRoot, $"{application.Id:N}-*").Length == 1,
                        "Both applications must have a retained context before deleting one.");
                    var reviewed = (await http.GetFromJsonAsync<ApplicationDeploymentSnapshotDto>(
                        ApplicationDeploymentApiRoutes.Application(application.Id), RelaxKonOsJsonOptions.Default, ct))!.Application;
                    using var delete = new HttpRequestMessage(HttpMethod.Delete, ApplicationDeploymentApiRoutes.Application(application.Id))
                    {
                        Content = JsonContent.Create(new DeleteApplicationRequest(reviewed.UpdatedAt, Confirmed: true), options: RelaxKonOsJsonOptions.Default),
                    };
                    delete.Headers.Add("Idempotency-Key", "delete-first-archive");
                    using var deleted = await http.SendAsync(delete, ct);
                    Require(deleted.StatusCode == HttpStatusCode.Accepted, "Delete did not return an accepted operation.");
                    var deletion = (await deleted.Content.ReadFromJsonAsync<DeploymentOperationDto>(RelaxKonOsJsonOptions.Default, ct))!;
                    deletion = await WaitForReceiptAsync(http, deletion, ct);
                    Require(deletion is { State: DeploymentOperationState.Succeeded, Kind: DeploymentOperationKind.Delete }
                        && Directory.GetDirectories(contextRoot, $"{application.Id:N}-*").Length == 0
                        && File.Exists(Path.Combine(secondContexts[0], "Dockerfile"))
                        && (await cleanupRuntime.FindApplicationContainersAsync(application.Id, ct)).Count == 0,
                        "Deleting the first workload must remove its own container and context while preserving the second context.");
                    await VerifyWorkloadResponseAsync(secondPort);
                    Console.WriteLine("The signed execution package removed the deleted application's build context and preserved the other live workload.");
                    return;

                    async Task VerifyConcurrentDeploymentAsync(ApplicationDto target, string name, int hostPort)
                    {
                        using var response = await SendAsync(http, ApplicationDeploymentApiRoutes.Deploy(target.Id),
                            new DeployApplicationRequest(source, target.UpdatedAt, Confirmed: true), "deploy-" + name, ct);
                        var submitted = (await response.Content.ReadFromJsonAsync<DeploymentOperationDto>(RelaxKonOsJsonOptions.Default, ct))!;
                        var receipt = await WaitForReceiptAsync(http, submitted, ct);
                        concurrencyProbe!.OnReceipt(target.Id, receipt.OperationId);
                        Require(receipt.State == DeploymentOperationState.Succeeded, $"Concurrent deployment {name} failed: {receipt.ProblemCode}");
                        var snapshot = (await http.GetFromJsonAsync<ApplicationDeploymentSnapshotDto>(
                            ApplicationDeploymentApiRoutes.Application(target.Id), RelaxKonOsJsonOptions.Default, ct))!;
                        VerifyBuiltRevision(snapshot.Revisions.Single(), receipt.OperationId, target.Id, name);
                        await VerifyWorkloadResponseAsync(hostPort);
                    }
                }
                var request = new DeployApplicationRequest(source, application.UpdatedAt, Confirmed: true);
                var route = ApplicationDeploymentApiRoutes.Deploy(application.Id);
                if (buildArchive)
                {
                    using var foreign = new HttpRequestMessage(HttpMethod.Post, route)
                    {
                        Content = JsonContent.Create(request, options: RelaxKonOsJsonOptions.Default)
                    };
                    foreign.Headers.Add("X-Other-Workspace", "1");
                    foreign.Headers.Add("Idempotency-Key", "deploy");
                    using var rejected = await http.SendAsync(foreign, ct);
                    Require(rejected.StatusCode == HttpStatusCode.Conflict &&
                        (await rejected.Content.ReadAsStringAsync(ct)).Contains(ApplicationDeploymentProblemCodes.FileReferenceUnavailable)
                        && app.Services.GetRequiredService<ApplicationDeploymentOperationStore>().Read().Length == 0,
                        "Cross-workspace archive reached the deployment queue.");
                    Console.WriteLine("PASS same account in another workspace refused before operation allocation.");
                }
                using var submitted = await SendAsync(http, route, request, "deploy", ct);
                Require(submitted.StatusCode == HttpStatusCode.Accepted, "Deploy did not return an accepted operation.");
                var receipt = (await submitted.Content.ReadFromJsonAsync<DeploymentOperationDto>(RelaxKonOsJsonOptions.Default, ct))!;
                receipt = await WaitForReceiptAsync(http, receipt, ct);
                Require(receipt.State == DeploymentOperationState.Succeeded && receipt.ApplicationId == application.Id && receipt.CompletedAt.HasValue,
                    $"Deploy receipt is {receipt.State} at {receipt.Stage}: {receipt.ProblemCode}; recovery {receipt.RecoveryProblemCode}");
                using var replay = await SendAsync(http, route, request, "deploy", ct);
                var replayed = await replay.Content.ReadFromJsonAsync<DeploymentOperationDto>(RelaxKonOsJsonOptions.Default, ct);
                Require(replayed == receipt, "Replaying the deployment did not return the terminal receipt.");
                var snapshot = await http.GetFromJsonAsync<ApplicationDeploymentSnapshotDto>(ApplicationDeploymentApiRoutes.Application(application.Id), RelaxKonOsJsonOptions.Default, ct);
                Require(snapshot is not null && snapshot.Application.CurrentRevisionId is { } activeRevisionId
                    && snapshot.Revisions.Count == 1 && snapshot.Revisions[0].Id == activeRevisionId
                    && snapshot.Operations.Contains(receipt), "The application did not expose the active revision and completed deployment receipt.");
                await VerifyWorkloadResponseAsync();
                await VerifyPulledIdentityAsync(snapshot!.Revisions.Single().ImageId);
                if (compensation)
                {
                    var injected = (CachedImageEngine)(object)deploymentEngine;
                    var proofUrl = $"http://127.0.0.1:{port}/proof";
                    var proof = (await workload.GetStringAsync(proofUrl, ct)).Trim();
                    Require(Guid.TryParseExact(proof, "D", out _), "Missing volume proof.");
                    async Task VerifyOriginalVolumeAsync()
                    {
                        await VerifyWorkloadResponseAsync();
                        Require((await workload.GetStringAsync(proofUrl, ct)).Trim() == proof, "Volume proof changed.");
                        Console.WriteLine("PASS original random proof read directly from volume over HTTP.");
                    }
                    var original = snapshot.Application;
                    var detail = ApplicationDeploymentApiRoutes.Application(application.Id);
                    async Task<ApplicationDeploymentSnapshotDto> ReadAsync(HttpClient client) =>
                        (await client.GetFromJsonAsync<ApplicationDeploymentSnapshotDto>(detail, RelaxKonOsJsonOptions.Default, ct))!;
                    async Task<DeploymentOperationDto> FailAsync(bool refuseStop)
                    {
                        injected.RejectStart = true;
                        injected.RejectCandidateStop = refuseStop;
                        var current = await ReadAsync(http);
                        using var attempt = await SendAsync(http, route, request with { ExpectedUpdatedAt = current.Application.UpdatedAt },
                            refuseStop ? "interrupt" : "restore", ct);
                        var accepted = await attempt.Content.ReadFromJsonAsync<DeploymentOperationDto>(RelaxKonOsJsonOptions.Default, ct);
                        var result = await WaitForReceiptAsync(http, accepted!, ct);
                        Require(result.ProblemCode == ApplicationDeploymentProblemCodes.ContainerStartFailed &&
                            !injected.RejectStart && !injected.RejectCandidateStop,
                            $"Fault not reached: {result.State} {result.ProblemCode} {result.RecoveryProblemCode}");
                        return result;
                    }
                    var restored = await FailAsync(false);
                    Require(restored.State == DeploymentOperationState.Failed &&
                        restored.RecoveryProblemCode == ApplicationDeploymentProblemCodes.PreviousInstanceRestored &&
                        (await ReadAsync(http)).Application.ContainerId == original.ContainerId,
                        $"Missing verified restoration: {restored.State} {restored.RecoveryProblemCode}");
                    await VerifyOriginalVolumeAsync();
                    Console.WriteLine("PASS injected start failure removed candidate, restored original binding and served original volume.");
                    var held = await FailAsync(true);
                    var pending = await ReadAsync(http);
                    Require(held.State == DeploymentOperationState.Interrupted &&
                        held.RecoveryProblemCode == ApplicationDeploymentProblemCodes.CandidateUnverified &&
                        (await cleanupRuntime.FindApplicationContainersAsync(application.Id, ct)).Count == 2,
                        "Rejected candidate stop failed to fence both containers.");
                    using var blocked = new HttpRequestMessage(HttpMethod.Post, route)
                    {
                        Content = JsonContent.Create(request with { ExpectedUpdatedAt = pending.Application.UpdatedAt },
                            options: RelaxKonOsJsonOptions.Default)
                    };
                    blocked.Headers.Add("Idempotency-Key", "blocked");
                    using var conflict = await http.SendAsync(blocked, ct);
                    Require(conflict.StatusCode == HttpStatusCode.Conflict &&
                        (await ReadAsync(http)).Operations.Count == pending.Operations.Count,
                        $"Unverified candidate allowed more work: {conflict.StatusCode}");
                    Console.WriteLine("PASS injected stop failure preserved both containers, interrupted receipt and HTTP 409 without allocation.");
                    await app.StopAsync(ct);
                    await using var recoveredHost = NewHost(directory, native: true);
                    await recoveredHost.StartAsync(ct);
                    try
                    {
                        using var after = new HttpClient(new HttpClientHandler { UseProxy = false })
                            { BaseAddress = new Uri(recoveredHost.Urls.Single()) };
                        after.DefaultRequestHeaders.Add("X-Test-Role", "controller");
                        var final = await ReadAsync(after);
                        var resolved = final.Operations.Single(x => x.OperationId == held.OperationId);
                        Require(resolved.RecoveryProblemCode == ApplicationDeploymentProblemCodes.PreviousInstanceRestored &&
                            final.Application.ContainerId == original.ContainerId &&
                            final.Application.CurrentRevisionId == original.CurrentRevisionId &&
                            (await cleanupRuntime.FindApplicationContainersAsync(application.Id, ct)).Count == 1,
                            $"Restart did not reconcile candidate: {resolved.State} {resolved.RecoveryProblemCode}");
                        await VerifyOriginalVolumeAsync();
                        Console.WriteLine("PASS reopened host reconciled original receipt, removed only candidate and served original revision and volume.");
                    }
                    finally { await recoveredHost.StopAsync(); }
                    return;
                }
                if (deploymentEngine is CachedImageEngine)
                {
                    Require(snapshot.Application.ActualState == ApplicationActualState.Running, "Unverified initial deployment observation.");
                    identityFault = 2;
                    var list = await http.GetFromJsonAsync<ApplicationDto[]>(ApplicationDeploymentApiRoutes.Applications,
                        RelaxKonOsJsonOptions.Default, ct);
                    Require(identityFault == 0 && list!.Single(row => row.Id == application.Id) is
                        { ActualState: ApplicationActualState.Unknown, DriftProblemCode: null },
                        "A daemon change between listing and inspect leaked runtime state.");
                    identityFault = 3;
                    var late = await http.GetFromJsonAsync<ApplicationDeploymentSnapshotDto>(
                        ApplicationDeploymentApiRoutes.Application(application.Id), RelaxKonOsJsonOptions.Default, ct);
                    Require(identityFault == 0 && late!.Application is
                        { ActualState: ApplicationActualState.Unknown, DriftProblemCode: null },
                        "A daemon change after inspect leaked runtime state.");
                    var resumed = await http.GetFromJsonAsync<ApplicationDto[]>(ApplicationDeploymentApiRoutes.Applications,
                        RelaxKonOsJsonOptions.Default, ct);
                    Require(resumed!.Single(row => row.Id == application.Id).ActualState == ApplicationActualState.Running,
                        "Deployment observation did not recover on a stable engine.");
                    Console.WriteLine("PASS real deployment list and snapshot, simulated ID changes before and after inspect, stable listing recovered.");
                }
                if (buildArchive)
                {
                    VerifyBuiltRevision(snapshot.Revisions.Single(), receipt.OperationId);
                    Console.WriteLine($"The staged {sourceKind} archive built and served its HTTP fixture (installed execution: {installedRoot is not null}).");
                }
                if (!buildArchive && !pullFromRegistry)
                {
                    var firstRevision = snapshot.Revisions.Single().Id;
                    using var next = await SendAsync(http, route, request with { ExpectedUpdatedAt = snapshot.Application.UpdatedAt }, "redeploy", ct);
                    var nextReceipt = await next.Content.ReadFromJsonAsync<DeploymentOperationDto>(RelaxKonOsJsonOptions.Default, ct);
                    var second = await WaitForReceiptAsync(http, nextReceipt!, ct);
                    Require(second.State == DeploymentOperationState.Succeeded, $"Replacement failed: {second.ProblemCode}");
                    snapshot = (await http.GetFromJsonAsync<ApplicationDeploymentSnapshotDto>(
                        ApplicationDeploymentApiRoutes.Application(application.Id), RelaxKonOsJsonOptions.Default, ct))!;
                    Require(snapshot.Revisions.Count == 2 && snapshot.Application.CurrentRevisionId != firstRevision, "Missing revision.");
                    var canonical = ApplicationDeploymentValidation.ContainerName(application.Id);
                    var active = await engine.GetContainerAsync(canonical, ct);
                    Require(active is not null && active.Id == snapshot.Application.ContainerId && active.Id.Length == 64,
                        "The active revision must bind the full inspected container ID.");
                    using var exported = await http.PostAsync(BackupRecoveryApiRoutes.ExportDeployment(application.Id), null, ct);
                    Require(exported.StatusCode == HttpStatusCode.OK && exported.Headers.CacheControl?.NoStore == true,
                        $"Descriptor export failed: {exported.StatusCode}");
                    var backup = await exported.Content.ReadFromJsonAsync<DeploymentDescriptorBackup>(RelaxKonOsJsonOptions.Default, ct);
                    Require(backup is not null && !System.Text.Encoding.UTF8.GetString(backup.Data).Contains(marker),
                        "Missing or plaintext descriptor.");
                    if (device == null) await app.StopAsync(ct);
                    await VerifyWorkloadResponseAsync();
                    if (mounted && device == null) Console.WriteLine("PASS mounted workload still serves its volume marker after host stop.");
                    var recoveryRoot = directory.CreateSubdirectory("fresh");
                    await using var fresh = NewHost(recoveryRoot);
                    await fresh.StartAsync(ct);
                    using var restoredHttp = new HttpClient(new HttpClientHandler { UseProxy = false })
                    {
                        BaseAddress = new Uri(fresh.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single(url => new Uri(url).IsLoopback))
                    };
                    restoredHttp.DefaultRequestHeaders.Add("X-Test-Role", "controller");
                    var restore = BackupRecoveryApiRoutes.RestoreDeployment(application.Id);
                    var payload = new RestoreDeploymentDescriptorRequest(backup!.Data, true);
                    async Task CheckRestoreAsync(RestoreDeploymentDescriptorRequest input, HttpStatusCode expected,
                        string key = "rebind", string? problem = null)
                    {
                        using var message = new HttpRequestMessage(HttpMethod.Post, restore)
                            { Content = JsonContent.Create(input, options: RelaxKonOsJsonOptions.Default) };
                        message.Headers.Add("Idempotency-Key", key);
                        using var response = await restoredHttp.SendAsync(message, ct);
                        Require(response.StatusCode == expected && (expected == HttpStatusCode.BadRequest || response.Headers.CacheControl?.NoStore == true),
                            $"Descriptor import {response.StatusCode}, expected {expected} and no-store.");
                        if (problem != null)
                        {
                            using var body = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
                            Require(body.RootElement.GetProperty("problemCode").GetString() == problem, $"Unexpected rejection for {key}.");
                        }
                    }
                    if (mounted)
                    {
                        identityFault = -1;
                        await CheckRestoreAsync(payload, HttpStatusCode.Conflict, "wrong-daemon", ApplicationDeploymentProblemCodes.DriftUnownedResource);
                        identityFault = 2;
                        await CheckRestoreAsync(payload, HttpStatusCode.Conflict, "changed-daemon", ApplicationDeploymentProblemCodes.DriftUnownedResource);
                        Require(identityFault == 0, "Recovery omitted final engine identity check.");
                        Console.WriteLine("PASS simulated different engine and late daemon switch both rejected with real container metadata.");
                        var volume = ApplicationDeploymentValidation.VolumeName(application.Id, "state");
                        var consumer = await engine.CreateContainerAsync(new("recovery-reader-" + Guid.NewGuid().ToString("N"),
                            imageId, ["true"], Mounts: [$"{volume}:/probe:ro"]), ct);
                        Require(consumer.Success, "Cannot create a read-only volume consumer.");
                        try
                        {
                            Require((await engine.GetVolumeAsync(volume, ct))?.UsedBy.Count == 2, "Second consumer not observed.");
                            await CheckRestoreAsync(payload, HttpStatusCode.Conflict, "shared", ApplicationDeploymentProblemCodes.ResourceConflict);
                            await VerifyWorkloadResponseAsync();
                        }
                        finally
                        {
                            using var clean = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                            Require((await engine.ApplyContainerActionAsync(consumer.ContainerId!, "delete", new(Force: true, Confirmed: true), clean.Token)).Success, "Volume consumer cleanup failed.");
                        }
                        Console.WriteLine("PASS real second read-only volume consumer blocked catalog recovery while workload remained available.");
                    }
                    await CheckRestoreAsync(payload with { Confirmed = false }, HttpStatusCode.BadRequest);
                    fresh.Configuration[binding + "KeyFile"] = keyFile + ".missing";
                    await CheckRestoreAsync(payload, HttpStatusCode.Conflict);
                    fresh.Configuration[binding + "KeyFile"] = keyFile;
                    fresh.Configuration[binding + "SubjectId"] = Guid.NewGuid().ToString("D");
                    await CheckRestoreAsync(payload, HttpStatusCode.Conflict);
                    fresh.Configuration[binding + "SubjectId"] = subject;
                    var marked = BusinessTransferChecks.WithCredentialWatermark(backup.Data, keyFile);
                    await CheckRestoreAsync(payload with { Data = marked }, HttpStatusCode.Conflict,
                        "marked-descriptor", BackupRecoveryProblemCodes.BackupCorrupt);
                    await VerifyWorkloadResponseAsync();
                    Console.WriteLine("PASS authenticated descriptor with nonzero watermark refused, workload still available.");
                    byte[] damaged = [.. backup.Data];
                    damaged[^8] ^= 1;
                    await CheckRestoreAsync(payload with { Data = damaged }, HttpStatusCode.Conflict);
                    Require((await restoredHttp.GetAsync(ApplicationDeploymentApiRoutes.Application(application.Id), ct)).StatusCode == HttpStatusCode.NotFound,
                        "Failed restore created a catalog entry.");
                    if (device == null)
                    {
                        await CheckRestoreAsync(payload, HttpStatusCode.Created);
                        await CheckRestoreAsync(payload, HttpStatusCode.Created);
                    }
                    else
                    {
                        await device.TransferAsync(application.Id, app, fresh, ct);
                        await app.StopAsync(ct);
                    }
                    await CheckRestoreAsync(payload, HttpStatusCode.Conflict, "duplicate");
                    var recovered = await restoredHttp.GetFromJsonAsync<ApplicationDeploymentSnapshotDto>(
                        ApplicationDeploymentApiRoutes.Application(application.Id), RelaxKonOsJsonOptions.Default, ct);
                    Require(recovered!.Application.ContainerId == active!.Id && recovered.Application.ActualState == ApplicationActualState.Running
                        && recovered.Revisions.Select(r => r.Id).SequenceEqual(snapshot.Revisions.Select(r => r.Id))
                        && recovered.Application.CurrentRevisionId == snapshot.Application.CurrentRevisionId && recovered.Operations.Count == 0,
                        "Recovery lost the running revision or fabricated operation history.");
                    await VerifyWorkloadResponseAsync();
                    if (device != null) Console.WriteLine("PASS device deployment recovery, same live container with volume, two revisions, healthy after source stop.");
                    else Console.WriteLine("PASS fresh catalog and user, encrypted descriptor, missing key, subject, integrity, confirmation, replay, collision and health.");

                    var shadow = canonical + "-external";
                    var duplicate = await engine.CreateContainerAsync(new(shadow, imageId, ["sleep", "120"],
                        Labels: active!.Labels.Select(pair => $"{pair.Key}={pair.Value}").ToArray()), ct);
                    Require(duplicate.Success, "Could not prepare a duplicate label fixture.");
                    var other = (await engine.GetContainerAsync(shadow, ct))!;
                    await VerifyDeleteAsync("suffix", ApplicationDeploymentProblemCodes.ResourceConflict);
                    await VerifyWorkloadResponseAsync();
                    Require((await cleanupRuntime.RenameAsync(active.Id, canonical + "-old", ct)).Success
                        && (await cleanupRuntime.RenameAsync(other.Id, canonical, ct)).Success, "Rename fixture failed.");
                    await VerifyDeleteAsync("replacement", ApplicationDeploymentProblemCodes.DriftUnownedResource);
                    var drifted = await restoredHttp.GetFromJsonAsync<ApplicationDeploymentSnapshotDto>(
                        ApplicationDeploymentApiRoutes.Application(application.Id), RelaxKonOsJsonOptions.Default, ct);
                    Require(drifted!.Application.ActualState == ApplicationActualState.Unknown
                        && (await engine.GetContainerAsync(canonical, ct))?.Id == other.Id,
                        "A replacement must survive deletion and cannot be presented as the original container.");
                    await VerifyWorkloadResponseAsync();
                    Require((await engine.ApplyContainerActionAsync(other.Id, "delete", new(Force: true, Confirmed: true), ct)).Success
                        && (await cleanupRuntime.RenameAsync(active.Id, canonical, ct)).Success, "Could not restore fixture name.");
                    var rollbackRoute = ApplicationDeploymentApiRoutes.Rollback(application.Id);
                    var review = new RollbackApplicationRequest(firstRevision, drifted.Application.UpdatedAt, true);
                    async Task RefuseRollbackAsync(RollbackApplicationRequest body, string key)
                    {
                        using var request = new HttpRequestMessage(HttpMethod.Post, rollbackRoute)
                            { Content = JsonContent.Create(body, options: RelaxKonOsJsonOptions.Default) };
                        request.Headers.Add("Idempotency-Key", key);
                        using var result = await restoredHttp.SendAsync(request, ct);
                        Require(result.StatusCode == HttpStatusCode.Conflict, "Stale rollback was not rejected.");
                    }
                    await RefuseRollbackAsync(review with { ExpectedUpdatedAt = review.ExpectedUpdatedAt.AddTicks(-1) }, "rollback");
                    Require((await engine.GetContainerAsync(canonical, ct))?.Id == active.Id, "Stale rollback replaced live workload.");
                    using var rollback = await SendAsync(restoredHttp, rollbackRoute, review, "rollback", ct);
                    var rollbackPending = await rollback.Content.ReadFromJsonAsync<DeploymentOperationDto>(RelaxKonOsJsonOptions.Default, ct);
                    var rolledBack = await WaitForReceiptAsync(restoredHttp, rollbackPending!, ct);
                    using var rollbackReplay = await SendAsync(restoredHttp, rollbackRoute, review, "rollback", ct);
                    Require(await rollbackReplay.Content.ReadFromJsonAsync<DeploymentOperationDto>(RelaxKonOsJsonOptions.Default, ct) == rolledBack,
                        "Rollback replay lost original receipt.");
                    await RefuseRollbackAsync(review, "rollback-new-key");
                    Console.WriteLine("PASS rollback one-tick drift preserved original container, exact replay and stale new key refusal.");
                    var original = await restoredHttp.GetFromJsonAsync<ApplicationDeploymentSnapshotDto>(
                        ApplicationDeploymentApiRoutes.Application(application.Id), RelaxKonOsJsonOptions.Default, ct);
                    Require(rolledBack.State == DeploymentOperationState.Succeeded && original!.Application.CurrentRevisionId == firstRevision
                        && original.Application.ContainerId != active.Id, $"Recovered rollback failed: {rolledBack.ProblemCode}");
                    await VerifyWorkloadResponseAsync();
                    Console.WriteLine("PASS recovered rollback with the original port and revision.");
                    if (mounted)
                    {
                        await fresh.StopAsync(ct);
                        await VerifyWorkloadResponseAsync();
                        await using var restarted = NewHost(recoveryRoot, native: true);
                        await restarted.StartAsync(ct);
                        Guid deletion;
                        try
                        {
                            deletion = await VerifyMountedAsync(restarted, restarted.Services.GetRequiredService<DeploymentLogChecks>(),
                                engine, original!.Application, marker, retainVolume, ct);
                        }
                        finally { await restarted.StopAsync(); }
                        if (retainVolume)
                        {
                            await using var retired = NewHost(recoveryRoot, native: true);
                            await retired.StartAsync(ct);
                            try { await VerifyRetainedAsync(retired, engine, application.Id, deletion, ct); }
                            finally { await retired.StopAsync(); }
                        }
                        return;
                    }
                    await VerifyDeleteAsync("bound", null);
                    Require(await engine.GetContainerAsync(canonical, ct) is null, "Restored container remained after deletion.");
                    await CheckRestoreAsync(payload, HttpStatusCode.Conflict, "missing-runtime");
                    await fresh.StopAsync(ct);
                    Require(await engine.GetContainerAsync(active.Id, ct) is null, "The bound container was not removed.");
                    Console.WriteLine("PASS duplicate and replacement refused before stop, active health and exact deletion verified.");

                    async Task VerifyDeleteAsync(string key, string? problem)
                    {
                        var reviewed = (await restoredHttp.GetFromJsonAsync<ApplicationDeploymentSnapshotDto>(
                            ApplicationDeploymentApiRoutes.Application(application.Id), RelaxKonOsJsonOptions.Default, ct))!.Application;
                        using var delete = new HttpRequestMessage(HttpMethod.Delete, ApplicationDeploymentApiRoutes.Application(application.Id))
                        {
                            Content = JsonContent.Create(new DeleteApplicationRequest(reviewed.UpdatedAt, Confirmed: true), options: RelaxKonOsJsonOptions.Default),
                        };
                        delete.Headers.Add("Idempotency-Key", "delete-" + key);
                        using var result = await restoredHttp.SendAsync(delete, ct);
                        Require(result.StatusCode == HttpStatusCode.Accepted, $"Delete {key} rejected: {result.StatusCode}");
                        var pending = await result.Content.ReadFromJsonAsync<DeploymentOperationDto>(RelaxKonOsJsonOptions.Default, ct);
                        var completed = await WaitForReceiptAsync(restoredHttp, pending!, ct);
                        Require(completed.ProblemCode == problem && completed.State == (problem is null
                            ? DeploymentOperationState.Succeeded : DeploymentOperationState.Failed),
                            $"Delete {key}: {completed.State} {completed.ProblemCode}");
                    }
                }
                Console.WriteLine($"Live deployment HTTP submission, terminal receipt, replay and activated workload passed (registry pull: {pullFromRegistry}).");
            }
            finally { await app.StopAsync(); }
        }

        finally
        {
            try
            {
                foreach (var (cleanupId, cleanupName) in applicationsToClean)
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                    foreach (var container in await cleanupRuntime.FindApplicationContainersAsync(cleanupId, cleanup.Token))
                        Require((await engine.ApplyContainerActionAsync(container.Id, "delete", new(Force: true, Confirmed: true), cleanup.Token)).Success, $"Failed to remove fixture container {container.Id}.");
                    Require((await cleanupRuntime.FindApplicationContainersAsync(cleanupId, cleanup.Token)).Count == 0, "Deployment fixture containers remain.");
                    if (mounted && (await engine.ListVolumesAsync(cleanup.Token)).Any(v =>
                        v.Name == ApplicationDeploymentValidation.VolumeName(cleanupId, "state")))
                    {
                        var cli = (DockerCliEngineService)engine;
                        using var reader = LocalDockerInventoryReader.Open((await cli.SelectedLocalEndpointAsync(cleanup.Token))!);
                        var owned = await reader.CapturePurgeAsync(cleanupId, ["state"], cleanup.Token);
                        await reader.PurgeAsync(cleanupId, owned, cleanup.Token);
                    }
                    if (buildArchive)
                    {
                        var repository = $"relaxkonos-ad/{cleanupName}";
                        var images = await engine.ListImagesAsync(cleanup.Token);
                        foreach (var image in images.Where(image => image.Repository == repository))
                        {
                            if (concurrent)
                                await RemoveFixtureImageAsync($"{image.Repository}:{image.Tag}", cleanup.Token);
                            else
                            {
                                Require(images.Count(candidate => candidate.Id == image.Id) == 1, "The fixture image has another tag.");
                                Require(DockerImageRemoval.FullId(image.Id), "Expected the full fixture image ID.");
                                await RemoveFixtureImageAsync(image.Id, cleanup.Token);
                            }
                        }
                        Require(!(await engine.ListImagesAsync(cleanup.Token)).Any(image => image.Repository == repository), "Build fixture image remains.");
                    }
                }
            }
            finally
            {
                var temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                Require(directory.FullName.StartsWith(temp, StringComparison.OrdinalIgnoreCase)
                    && directory.Name.StartsWith("rk-deployment-http-", StringComparison.Ordinal), "Unexpected HTTP fixture directory.");
                directory.Delete(recursive: true);
            }
        }

        async Task VerifyWorkloadResponseAsync(int? hostPort = null)
        {
            var endpoint = $"http://127.0.0.1:{hostPort ?? port}";
            Require((await workload.GetStringAsync(endpoint + healthPath, ct)).Trim() == (archivePath is null ? marker : "ok"),
                "The activated workload did not serve the expected readiness response.");
            if (dotNetArchive is not null)
                Require((await workload.GetStringAsync(endpoint, ct)).Contains("relaxkonos-ad-dotnet-web", StringComparison.Ordinal),
                    "The activated workload did not serve the .NET sample.");
            if (javaArchive is not null)
                Require((await workload.GetStringAsync(endpoint, ct)).Contains("relaxkonos-ad-java-http", StringComparison.Ordinal),
                    "The activated workload did not serve the Java sample.");
        }

        void VerifyBuiltRevision(ApplicationRevisionDto revision, Guid operationId, Guid? targetId = null, string? targetName = null)
        {
            Require(revision.ImageReference.StartsWith($"relaxkonos-ad/{targetName ?? marker}:", StringComparison.Ordinal)
                && revision.EntryPoint == (sourceKind switch
                {
                    ApplicationSourceKind.DotNetPublish => "dotnet DotNetWebDemo.dll",
                    ApplicationSourceKind.JavaJar => "java -jar /app/app.jar",
                    _ => "python -m fixture",
                }),
                "The active revision did not bind the image and entry point built from the staged archive.");
            var context = Path.Combine(directory.FullName, new ApplicationDeploymentOptions().RootDirectory, "build",
                $"{targetId ?? applicationId:N}-{operationId:N}");
            Require(File.Exists(Path.Combine(context, "Dockerfile")), "The build context was not retained under its application and operation.");
        }

        async Task VerifyPulledIdentityAsync(string? revisionImageId)
        {
            if (priorImageIds is null) return;
            var pulled = await engine.InspectImageAsync(imageReference, ct);
            Require(pulled is not null && pulled.Id == revisionImageId && !priorImageIds.Contains(pulled.Id),
                "The activated revision did not bind an image newly present in the local Docker image inventory.");
            Console.WriteLine($"Registry pulled a new local image for {imageReference} and the revision bound its ID.");
        }
    }

    private static async Task<Guid> VerifyMountedAsync(WebApplication host, DeploymentLogChecks checks, IDockerEngineService engine,
        ApplicationDto original, string marker, bool retainVolume, CancellationToken ct)
    {
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(host.Urls.Single()) };
        client.DefaultRequestHeaders.Add("X-Test-Role", "reader");
        var detail = ApplicationDeploymentApiRoutes.Application(original.Id);
        var reviewed = (await client.GetFromJsonAsync<ApplicationDeploymentSnapshotDto>(detail, RelaxKonOsJsonOptions.Default, ct))!.Application;
        var volume = ApplicationDeploymentValidation.VolumeName(original.Id, "state");
        Require(reviewed.ContainerId is { Length: 64 } && original.ContainerId == reviewed.ContainerId &&
            original.CurrentRevisionId == reviewed.CurrentRevisionId && (await engine.GetVolumeAsync(volume, ct))?.UsedBy.Count == 1,
            "Restart lost the original volume binding or revision.");
        var cli = (DockerCliEngineService)engine;
        var endpoint = (await cli.SelectedLocalEndpointAsync(ct))!;
        var target = reviewed.ContainerId!;
        Require(!cli.PinRead(endpoint).PermitsPinnedWrite(["rm", "--force", target]), "Read pin permitted removal.");
        var logs = ApplicationDeploymentApiRoutes.Logs(original.Id);
        client.DefaultRequestHeaders.Add("X-Log-Read", "1");
        using var response = await client.GetAsync(logs, ct);
        response.EnsureSuccessStatusCode();
        var tail = (await response.Content.ReadFromJsonAsync<DeploymentLogDto>(RelaxKonOsJsonOptions.Default, ct))!;
        Require(response.Headers.CacheControl?.NoStore == true && tail.ContainerId == original.ContainerId &&
            tail.RevisionId == original.CurrentRevisionId && tail.Lines.Any(line => line.Contains(marker)) &&
            tail.Lines.All(line => !line.Contains("never-disclose")), "Native log identity or sanitization failed.");
        checks.Revoke();
        using var denied = await client.GetAsync(logs, ct);
        Require(denied.StatusCode == HttpStatusCode.Forbidden && !(await denied.Content.ReadAsStringAsync(ct)).Contains(marker),
            "Revoked log scope returned data.");
        Console.WriteLine("PASS restarted host reattached same container/revision, native no-store logs redacted, revoked scope denied.");
        client.DefaultRequestHeaders.Remove("X-Log-Read");
        async Task<DeploymentOperationDto?> DeleteAsync(DateTimeOffset version, HttpStatusCode expected)
        {
            using var message = new HttpRequestMessage(HttpMethod.Delete, detail)
            {
                Content = JsonContent.Create(new DeleteApplicationRequest(version, true, DeleteVolumes: !retainVolume), options: RelaxKonOsJsonOptions.Default)
            };
            message.Headers.Add("Idempotency-Key", "delete-mounted");
            using var result = await client.SendAsync(message, ct);
            Require(result.StatusCode == expected, $"Mounted delete expected {expected}, received {result.StatusCode}.");
            return expected == HttpStatusCode.Accepted
                ? await result.Content.ReadFromJsonAsync<DeploymentOperationDto>(RelaxKonOsJsonOptions.Default, ct) : null;
        }
        await DeleteAsync(reviewed.UpdatedAt, HttpStatusCode.Forbidden);
        client.DefaultRequestHeaders.Remove("X-Test-Role");
        client.DefaultRequestHeaders.Add("X-Test-Role", "controller");
        client.DefaultRequestHeaders.Add("X-No-Scope", "1");
        await DeleteAsync(reviewed.UpdatedAt, HttpStatusCode.Forbidden);
        client.DefaultRequestHeaders.Remove("X-No-Scope");
        if (retainVolume)
        {
            foreach (var (kind, route) in new[]
            {
                (DeploymentOperationKind.Stop, ApplicationDeploymentApiRoutes.Stop(original.Id)),
                (DeploymentOperationKind.Start, ApplicationDeploymentApiRoutes.Start(original.Id)),
                (DeploymentOperationKind.Restart, ApplicationDeploymentApiRoutes.Restart(original.Id))
            })
            {
                var version = reviewed.UpdatedAt;
                async Task<DeploymentOperationDto?> SendAsync(DateTimeOffset expected, string key, HttpStatusCode status)
                {
                    using var message = new HttpRequestMessage(HttpMethod.Post, route)
                    {
                        Content = JsonContent.Create(new ApplicationLifecycleRequest(expected, Force: kind != DeploymentOperationKind.Start,
                            Confirmed: true), options: RelaxKonOsJsonOptions.Default)
                    };
                    message.Headers.Add("Idempotency-Key", key);
                    using var result = await client.SendAsync(message, ct);
                    Require(result.StatusCode == status, $"{kind} expected {status}, received {result.StatusCode}.");
                    return status == HttpStatusCode.Accepted
                        ? await result.Content.ReadFromJsonAsync<DeploymentOperationDto>(RelaxKonOsJsonOptions.Default, ct) : null;
                }
                var key = "mounted-" + kind;
                await SendAsync(version.AddTicks(-1), key, HttpStatusCode.Conflict);
                var pending = await SendAsync(version, key, HttpStatusCode.Accepted);
                var completed = await WaitForReceiptAsync(client, pending!, ct);
                Require(completed.Kind == kind && completed.ApplicationId == original.Id &&
                    completed.State == DeploymentOperationState.Succeeded, $"{kind} failed at {completed.Stage}: {completed.ProblemCode}");
                reviewed = (await client.GetFromJsonAsync<ApplicationDeploymentSnapshotDto>(detail, RelaxKonOsJsonOptions.Default, ct))!.Application;
                Require(reviewed.UpdatedAt != version && reviewed.ContainerId == target &&
                    reviewed.CurrentRevisionId == original.CurrentRevisionId &&
                    (await engine.GetContainerAsync(target, ct))?.State == (kind == DeploymentOperationKind.Stop ? "exited" : "running"),
                    $"{kind} did not preserve the reviewed runtime.");
                client.DefaultRequestHeaders.Add("X-Other-Workspace", "1");
                await SendAsync(version, key, HttpStatusCode.Conflict);
                client.DefaultRequestHeaders.Remove("X-Other-Workspace");
                Require(await SendAsync(version, key, HttpStatusCode.Accepted) == completed, $"{kind} replay changed receipt.");
                await SendAsync(version, key + "-other", HttpStatusCode.Conflict);
                Console.WriteLine($"PASS {kind} changed version, verified original Docker container state, foreign workspace conflict, exact replay and stale new key rejection.");
            }
        }
        await DeleteAsync(reviewed.UpdatedAt.AddSeconds(-1), HttpStatusCode.Conflict);
        Require((await engine.GetVolumeAsync(volume, ct))?.UsedBy.Count == 1, "Rejected delete detached the workload.");
        var accepted = await DeleteAsync(reviewed.UpdatedAt, HttpStatusCode.Accepted);
        var done = await WaitForReceiptAsync(client, accepted!, ct);
        Require(done.State == DeploymentOperationState.Succeeded, $"Volume delete failed at {done.Stage}: {done.ProblemCode}");
        Require(await DeleteAsync(reviewed.UpdatedAt, HttpStatusCode.Accepted) == done, "Mounted delete replay changed receipt.");
        using var absent = await client.GetAsync(detail, ct);
        Require(absent.StatusCode == HttpStatusCode.NotFound && await engine.GetContainerAsync(original.ContainerId!, ct) == null,
            "Deployment or container remains.");
        client.DefaultRequestHeaders.Add("X-Other-Workspace", "1");
        await DeleteAsync(reviewed.UpdatedAt, HttpStatusCode.Conflict);
        if (retainVolume)
        {
            Require((await engine.GetVolumeAsync(volume, ct))?.UsedBy.Count == 0, "Default delete lost or retained a consumer of the volume.");
            Console.WriteLine("PASS reader and missing scope 403, stale and foreign workspace 409, exact replay, detail 404, detached volume present.");
        }
        else
        {
            Require((await engine.ListVolumesAsync(ct)).All(v => v.Name != volume), "Purged volume remains.");
            Console.WriteLine("PASS reader and missing scope 403, stale and foreign workspace 409, exact replay, detail 404, container and volume absent.");
        }
        return done.OperationId;
    }

    private static async Task VerifyRetainedAsync(WebApplication host, IDockerEngineService engine, Guid id, Guid deletion, CancellationToken ct)
    {
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(host.Urls.Single()) };
        client.DefaultRequestHeaders.Add("X-Test-Role", "controller");
        const string key = "state";
        var name = ApplicationDeploymentValidation.VolumeName(id, key);
        async Task<RetainedVolumeDto[]> ListAsync() => (await client.GetFromJsonAsync<RetainedVolumeDto[]>(
            ApplicationDeploymentApiRoutes.RetainedVolumes, RelaxKonOsJsonOptions.Default, ct))!;
        var reviewRoute = ApplicationDeploymentApiRoutes.RetainedVolumeReview(id, key);
        client.DefaultRequestHeaders.Add("X-Other-Workspace", "1");
        Require((await ListAsync()).Length == 0, "Another workspace listed retired volumes.");
        using var foreign = await client.PostAsync(reviewRoute, null, ct);
        Require(foreign.StatusCode == HttpStatusCode.Conflict, "Another workspace obtained a review.");
        client.DefaultRequestHeaders.Remove("X-Other-Workspace");
        var listed = (await ListAsync()).Single();
        Require(listed.ApplicationId == id && listed.Name == name && listed.Key == key && listed.LastAttempt == null &&
            listed.InstanceRemovalPlanId == $"uplan-{deletion:N}", "Wrong retired volume after restart.");
        using var reviewed = await client.PostAsync(reviewRoute, null, ct);
        reviewed.EnsureSuccessStatusCode();
        var review = (await reviewed.Content.ReadFromJsonAsync<RetainedVolumeReview>(RelaxKonOsJsonOptions.Default, ct))!;
        Require(review.InstanceRemovalPlanId == listed.InstanceRemovalPlanId && review.Name == name, "Review changed the target.");
        var apply = ApplicationDeploymentApiRoutes.RetainedVolumeApply(id, key);
        var request = new RetainedVolumeRequest(review, id, name);
        using var incorrect = await client.PostAsJsonAsync(apply, request with { ConfirmedVolumeName = name + "-other" },
            RelaxKonOsJsonOptions.Default, ct);
        Require(incorrect.StatusCode == HttpStatusCode.Conflict && (await engine.GetVolumeAsync(name, ct))?.UsedBy.Count == 0,
            "Incorrect confirmation changed the original volume.");
        Console.WriteLine("PASS restarted empty catalog lists only the retiring workspace's volume, wrong confirmation refused.");
        async Task<RetainedVolumeReceipt> ApplyAsync()
        {
            using var applied = await client.PostAsJsonAsync(apply, request, RelaxKonOsJsonOptions.Default, ct);
            applied.EnsureSuccessStatusCode();
            return (await applied.Content.ReadFromJsonAsync<RetainedVolumeReceipt>(RelaxKonOsJsonOptions.Default, ct))!;
        }
        var receipt = await ApplyAsync();
        Require(receipt.Outcome == RetainedVolumeOutcome.Removed && receipt.PlanId == review.PlanId && receipt.ApplicationId == id &&
            receipt.Key == key && await ApplyAsync() == receipt && (await ListAsync()).Single().LastAttempt == receipt &&
            await client.GetFromJsonAsync<RetainedVolumeReceipt>(ApplicationDeploymentApiRoutes.RetainedVolumeReceipt(id, key, review.PlanId),
                RelaxKonOsJsonOptions.Default, ct) == receipt && (await engine.ListVolumesAsync(ct)).All(v => v.Name != name),
            "Retained removal outcome, replay, receipt or engine readback failed.");
        Console.WriteLine("PASS separate approved removal, identical replay, receipt lookup, history and CLI volume absence.");
    }

    private static async Task<DeploymentOperationDto> WaitForReceiptAsync(HttpClient http, DeploymentOperationDto receipt, CancellationToken ct)
    {
        var route = ApplicationDeploymentApiRoutes.Operation(receipt.OperationId);
        while (receipt.State is DeploymentOperationState.Queued or DeploymentOperationState.Running)
        {
            await Task.Delay(250, ct);
            receipt = (await http.GetFromJsonAsync<DeploymentOperationDto>(route, RelaxKonOsJsonOptions.Default, ct))!;
        }
        return receipt;
    }

    private static async Task RemoveFixtureImageAsync(string imageReference, CancellationToken ct)
    {
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("docker")
        {
            UseShellExecute = false,
            ArgumentList = { "image", "rm", "--no-prune", imageReference },
        }) ?? throw new InvalidOperationException("Could not start Docker fixture cleanup.");
        await process.WaitForExitAsync(ct);
        Require(process.ExitCode == 0, $"Failed to remove fixture image {imageReference}.");
    }

    private static async Task<DeploymentSourceInputDto> UploadArchiveAsync(HttpClient http, string marker, string? archivePath, CancellationToken ct)
    {
        using Stream archive = archivePath is null ? CreatePythonFixture(marker) : File.OpenRead(archivePath);
        using var form = new MultipartFormDataContent();
        form.Add(new StreamContent(archive), "file", "fixture.zip");
        using var upload = await http.PostAsync(ApplicationDeploymentApiRoutes.Uploads, form, ct);
        upload.EnsureSuccessStatusCode();
        var staged = await upload.Content.ReadFromJsonAsync<DeploymentStagedFileDto>(RelaxKonOsJsonOptions.Default, ct)
            ?? throw new InvalidOperationException("The upload returned no staged archive.");
        return new(ArchiveReferenceId: staged.ReferenceId, ProgramEntry: archivePath is null ? "fixture" : null);
    }

    private static MemoryStream CreatePythonFixture(string marker)
    {
        var archive = new MemoryStream();
        using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var requirements = zip.CreateEntry("publish/requirements.txt").Open()) requirements.Write("# Standard library only\n"u8);
            using var program = new StreamWriter(zip.CreateEntry("publish/fixture.py").Open());
            program.Write($$"""
                from http.server import BaseHTTPRequestHandler, HTTPServer

                class Handler(BaseHTTPRequestHandler):
                    def do_GET(self):
                        self.send_response(200 if self.path == '/ready' else 404)
                        self.end_headers()
                        self.wfile.write(b'{{marker}}')

                HTTPServer(('0.0.0.0', 8080), Handler).serve_forever()
                """);
        }
        archive.Position = 0;
        return archive;
    }

    private static async Task<HttpResponseMessage> SendAsync<T>(HttpClient client, string route, T body, string key, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, route) { Content = JsonContent.Create(body, options: RelaxKonOsJsonOptions.Default) };
        request.Headers.Add("Idempotency-Key", key);
        var response = await client.SendAsync(request, ct);
        if (response.IsSuccessStatusCode) return response;
        using (response)
            throw new InvalidOperationException($"POST {route} returned {response.StatusCode}: {await response.Content.ReadAsStringAsync(ct)}");
    }

    public class CachedImageEngine : DispatchProxy
    {
        public IDockerEngineService Engine { get; set; } = null!;

        internal volatile bool RejectStart;
        internal volatile bool RejectCandidateStop;
        private string? _failedCandidate;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IDockerEngineService.ApplyContainerActionAsync))
            {
                if (RejectStart && Equals(args![1], "start"))
                {
                    _failedCandidate = (string)args[0]!;
                    RejectStart = false;
                    return Task.FromResult(new DockerOperationResult(false, "fixture.start"));
                }
                if (RejectCandidateStop && Equals(args![0], _failedCandidate) && Equals(args[1], "stop"))
                {
                    RejectCandidateStop = false;
                    return Task.FromResult(new DockerOperationResult(false, "fixture.stop"));
                }
            }
            if (targetMethod?.Name == nameof(IDockerEngineService.PullImageAsync))
                return Task.FromResult(args?[0] is DockerImageOperationRequest { ImageReference: "busybox:1.37" }
                    ? new DockerOperationResult(true, "") : new DockerOperationResult(false, "docker.validation_failed"));
            return targetMethod!.Invoke(Engine, args);
        }
    }

    public class ConcurrentArchiveEngine : DispatchProxy
    {
        private readonly object gate = new();
        private readonly TaskCompletionSource<bool> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource secondCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private string? firstContext;
        public IDockerEngineService Engine { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod!.Name == nameof(IDockerEngineService.BuildDeploymentImageAsync)
                ? BuildAsync((DeploymentImageBuild)args![0]!, (CancellationToken)args[1]!, (Action<string>?)args[2])
                : targetMethod.Invoke(Engine, args);

        private async Task<DockerOperationResult> BuildAsync(DeploymentImageBuild request,
            CancellationToken ct, Action<string>? onOutput)
        {
            bool isFirst;
            lock (gate)
            {
                isFirst = firstContext is null;
                if (isFirst) firstContext = request.ContextDirectory;
                else
                {
                    var distinct = !string.Equals(firstContext, request.ContextDirectory, StringComparison.Ordinal);
                    if (distinct)
                    {
                        var root = Path.GetDirectoryName(firstContext!)!;
                        Directory.SetLastWriteTimeUtc(firstContext!, DateTime.UtcNow.AddDays(-1));
                        for (var index = 0; index < 21; index++)
                            Directory.CreateDirectory(Path.Combine(root, $"retention-fixture-{index}"));
                        Directory.SetLastWriteTimeUtc(request.ContextDirectory, DateTime.UtcNow.AddHours(1));
                    }
                    ready.TrySetResult(distinct);
                }
            }
            Require(await ready.Task.WaitAsync(TimeSpan.FromSeconds(30), ct), "Concurrent Docker builds received the same build context.");
            if (isFirst)
            {
                await secondCompleted.Task.WaitAsync(TimeSpan.FromSeconds(90), ct);
                Require(File.Exists(Path.Combine(request.ContextDirectory, "Dockerfile")), "Retention removed the active Docker context.");
                Require(Directory.GetDirectories(Path.GetDirectoryName(request.ContextDirectory)!, "retention-fixture-*").Length < 21,
                    "Retention did not remove any completed fixture contexts.");
                Directory.SetLastWriteTimeUtc(request.ContextDirectory, DateTime.UtcNow.AddHours(1));
            }
            return await Engine.BuildDeploymentImageAsync(request, ct, onOutput);
        }

        public void OnReceipt(Guid applicationId, Guid operationId)
        {
            lock (gate)
                if (Path.GetFileName(firstContext) != $"{applicationId:N}-{operationId:N}")
                    secondCompleted.TrySetResult();
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class HealthClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }
}
