using RelaxKonOS.ServerModule.Docker.Contracts;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using RelaxKonOS.Server.Endpoints;
using Microsoft.AspNetCore.Builder;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.UserExecution;
using RelaxKonOS.Server.Startup;

internal static partial class DockerChecks
{
private static readonly ObservationScope LiveStackScope = new(Environment.MachineName,
    Guid.Parse("21af9c85-f2a5-4dc8-8188-1ca06c1e7734"), Guid.Parse("9fff23a3-f501-4be6-9823-81cecd98903f"),
    Guid.Parse("17c63069-ce5a-4719-934b-4cb9113ddb34"), Guid.Parse("7e6bd9c4-29d0-44a0-ad27-19a2d20f92bf"),
    null, ObservationPolicy.Docker, null);
private static string LiveActor => ObservationRequestAccess.Owner(LiveStackScope);
private static ClaimsPrincipal LiveStackPrincipal() => new(new ClaimsIdentity([
    new Claim("sub", LiveStackScope.SubjectId.ToString()), new Claim("role", "controller"),
    new Claim("workspace_id", LiveStackScope.WorkspaceId.ToString()), new Claim("device_id", LiveStackScope.DeviceId.ToString()),
    new Claim("sid", LiveStackScope.SessionId!.Value.ToString()), new Claim("security_version", "1"),
    new Claim("amr", "system"), new Claim("auth_time", "1")], "Fixture"));

private static void RegisterLiveStackScope(IServiceCollection services)
{
    var users = new InMemoryUserRepository();
    var user = users.Add(new() { Id = LiveStackScope.SubjectId, SecurityVersion = 1 });
    services.AddSingleton<IUserRepository>(users);
    ObservationAuthorizationChecks.RegisterLogin(services, user.Id, LiveStackScope.WorkspaceId,
        LiveStackScope.DeviceId, LiveStackScope.SessionId!.Value);
    services.AddSingleton<SessionValidityService>();
    services.AddSingleton<IUserExecutionContextResolver>(new EditorHttpChecks.CurrentUser(user.Id));
    services.AddScoped<ObservationScopeFactory>();
}

/// <summary>
/// AD04-T1/T3/T5 on a real Compose host. <see cref="VerifyStackOperationsAsync" /> proves what the
/// coordinator decides once the Engine's answers are chosen for it; this proves that the commands those
/// decisions rest on behave that way — that <c>config --format json</c> really has the shape the parser
/// reads, that the recorded operation matches its instantaneous Engine observation, that a deliberately
/// exiting service is later observable as stopped, and that taking a project down leaves its named volume in place.
///
/// It is opt-in (<c>--stack-live</c>) and skips unless an Engine answers and its image is already on the
/// host, because a live check that quietly passes without Docker would be worse than no check at all.
/// </summary>
internal static async Task VerifyStackOperationsLiveAsync(string root)
{
    // One small image that can both idle and exit, so a single document can produce a service that
    // reaches its target state and one that does not.
    var image = Environment.GetEnvironmentVariable("RELAXKONOS_TEST_STACK_IMAGE") ?? "alpine:3.20";
    if (image != "alpine:3.20" && !(image.StartsWith("sha256:", StringComparison.Ordinal) && image.Length == 71
        && image.AsSpan(7).ToString().All(Uri.IsHexDigit)))
        throw new InvalidOperationException("A selected live fixture must be an immutable cached image ID.");
    var variableDocument = "services:\n  web:\n    image: " + image + "\n    environment:\n      TOKEN: ${AD04_UNSET}\n";
    var dataDirectory = Path.Combine(root, "docker-stack-live", "compose");
    var ledgerDirectory = Path.Combine(root, "docker-stack-live", "ledger");
    Directory.CreateDirectory(dataDirectory);

    var engine = new DockerCliEngineService(new DockerCliEngineOptions(), new DisabledDockerProxyResolver(),
        NullLogger<DockerCliEngineService>.Instance);
    var status = await engine.GetStatusAsync();
    if (!status.IsAvailable)
    {
        Console.WriteLine($"SKIP DOCKER STACK LIVE: no reachable Docker Engine ({status.ProblemCode}).");
        return;
    }
    var images = await engine.ListImagesAsync();
    if (!images.Any(item => item.Id == image || image == "alpine:3.20" && item.Repository == "alpine" && item.Tag == "3.20"))
    {
        Console.WriteLine($"SKIP DOCKER STACK LIVE: {image} is not cached; select an existing fixture ID with RELAXKONOS_TEST_STACK_IMAGE.");
        return;
    }

    var project = "ad04live" + Guid.NewGuid().ToString("N")[..8];
    Console.WriteLine($"LIVE DOCKER FIXTURE project={project} image={image}");
    var volume = $"{project}_data";
    using var compose = new DockerComposeService(new TestHostEnvironment(dataDirectory),
        Options.Create(new DockerComposeOptions { DataDirectory = dataDirectory }));
    var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        { ContentRootPath = root, EnvironmentName = Microsoft.Extensions.Hosting.Environments.Production });
    builder.Logging.ClearProviders();
    var modules = RelaxKonOS.Server.Startup.ServerModules.CreateManaged(new HashSet<string> { RelaxKonOS.Server.Startup.ServerModules.DockerId });
    modules.ConfigureServices(builder, ServerModuleContext.Create(builder.Configuration, builder.Environment, "memory"));
    await using var ownerHost = builder.Build();
    var residency = ownerHost.Services.GetRequiredService<ModuleResidencyCoordinator>();
    var events = new LiveWorkEvents(residency);
    var coordinator = NewStackCoordinator(ledgerDirectory, compose, new TestApplicationLifetime(), 4, events,
        ownerHost.Services.GetRequiredService<IResidentModuleWorkLeaseSource>());
    await coordinator.StartAsync(CancellationToken.None);

    string Document(string workerCommand) => $$"""
services:
  web:
    image: {{image}}
    command: ["sh", "-c", "sleep 600"]
    volumes:
      - data:/data
  worker:
    image: {{image}}
    command: ["sh", "-c", "{{workerCommand}}"]
    volumes:
      - data:/work
volumes:
  data: {}
""";

    // A real deployment takes longer than the fake engine's instant answer, so the live waits are their
    // own budget rather than the 30 seconds the offline checks use.
    static async Task<DockerStackOperationDto> WaitAsync(DockerStackOperationCoordinator coordinator, Guid operationId, int seconds)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(seconds);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (coordinator.Get(operationId) is { } operation && !DockerStackOperationStore.Active(operation)) return operation;
            await Task.Delay(200);
        }
        throw new InvalidOperationException($"Live operation {operationId} did not reach a terminal state within {seconds} seconds.");
    }

    try
    {
        // AD04-T2 — this server exposes no way to supply a variable, and `docker compose config`
        // substitutes an empty string and still exits 0. Refusing has to happen before the Engine runs.
        var variableVersion = DockerStackValidation.DefinitionVersion(project, variableDocument);
        var refusal = await CaptureStackFailureAsync(async () => (await coordinator.DeployAsync(static () => Task.FromResult(true),
            new DockerStackDeployRequest(new DockerStackDefinitionDto(project, variableDocument), variableVersion),
            LiveActor, "live-key-variable")),
            "A definition with an unset variable was queued instead of refused.");
        TestAssert.Assert(refusal.ProblemCode == DockerStackProblem.VariableUnresolved && refusal.StatusCode == 400,
            $"An unresolved variable was not refused before execution: {refusal.ProblemCode}/{refusal.StatusCode}.");

        // AD04-T1/T3 — two services, one of which exits immediately. Compose can acknowledge startup
        // before exit 7 has happened. The operation records that instant; it is not a stable-running guarantee.
        var failing = Document("exit 7");
        var preview = await compose.PreviewAsync(new DockerStackDefinitionDto(project, failing));
        TestAssert.Assert(preview.Services.Select(service => service.Service).SequenceEqual(["web", "worker"])
            && preview.Volumes.Contains(volume) && preview.Networks.Contains($"{project}_default"),
            $"The live parser did not report the services, volume and network the coordinator reasons about: "
            + $"{string.Join(", ", preview.Services.Select(service => $"{service.Service}/{service.Image}/[{string.Join(",", service.Ports)}]"))}; "
            + $"volumes {string.Join(",", preview.Volumes)}; networks {string.Join(",", preview.Networks)}");

        var submitted = (await coordinator.DeployAsync(static () => Task.FromResult(true),
            new DockerStackDeployRequest(new DockerStackDefinitionDto(project, failing), preview.DefinitionVersion),
            LiveActor, "live-key-failing"));
        var classified = await WaitAsync(coordinator, submitted.OperationId, 180);
        var recordedServices = string.Join(", ", classified.Services.Select(service => $"{service.Service}={service.State} ({service.Status})"));
        var recordedWorker = classified.Services.SingleOrDefault(service => service.Service == "worker");
        TestAssert.Assert(classified.Services.Any(service => service.Service == "web" && service.State.Equals("running", StringComparison.OrdinalIgnoreCase))
            && recordedWorker is not null, "The immediate live observation omitted an expected service: " + recordedServices);
        var workerWasRunning = recordedWorker!.State.Equals("running", StringComparison.OrdinalIgnoreCase);
        TestAssert.Assert(workerWasRunning
                ? classified.State == DockerStackOperationState.Succeeded && classified.ProblemCode is null
                : classified.State == DockerStackOperationState.PartialFailed && classified.ProblemCode == DockerStackProblem.PartialFailure,
            $"Live operation {classified.State}/{classified.ProblemCode} disagreed with its immediate Engine snapshot: {recordedServices}.");
        Console.WriteLine($"LIVE DOCKER INITIAL operation={classified.State} services={recordedServices}");

        IReadOnlyList<DockerStackServiceDto> laterServices = [];
        var exitDeadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (DateTimeOffset.UtcNow < exitDeadline)
        {
            laterServices = await compose.ListServicesAsync(project);
            if (laterServices.Any(service => service.Service == "worker" && service.State.Equals("exited", StringComparison.OrdinalIgnoreCase))) break;
            await Task.Delay(200);
        }
        TestAssert.Assert(laterServices.Any(service => service.Service == "web" && service.State.Equals("running", StringComparison.OrdinalIgnoreCase))
                && laterServices.Any(service => service.Service == "worker" && service.State.Equals("exited", StringComparison.OrdinalIgnoreCase)
                    && service.Status.Contains("(7)", StringComparison.Ordinal)),
            "The independent later observation did not confirm the fixture's exit 7 while web stayed running: "
                + string.Join(", ", laterServices.Select(service => $"{service.Service}={service.State} ({service.Status})")));
        Console.WriteLine("LIVE DOCKER LATER services=" + string.Join(", ", laterServices.Select(service => $"{service.Service}={service.State} ({service.Status})")));
        TestAssert.Assert(coordinator.Get(submitted.OperationId)!.State == classified.State,
            "A later fixture observation rewrote the immutable operation outcome instead of remaining a separate observation.");

        // The repair is the same project and the same volume, which is what makes it an update rather
        // than a second project.
        var repaired = Document("sleep 600");
        var repairedPreview = await compose.PreviewAsync(new DockerStackDefinitionDto(project, repaired));
        TestAssert.Assert(repairedPreview.DefinitionVersion != preview.DefinitionVersion,
            "A changed document produced the same definition version, so an old approval would still be valid.");
        var repair = (await coordinator.DeployAsync(static () => Task.FromResult(true),
            new DockerStackDeployRequest(new DockerStackDefinitionDto(project, repaired), repairedPreview.DefinitionVersion),
            LiveActor, "live-key-repair"));
        var recovered = await WaitAsync(coordinator, repair.OperationId, 180);
        TestAssert.Assert(recovered.State == DockerStackOperationState.Succeeded,
            $"A repaired project was not reported as succeeded: {recovered.State}/{recovered.ProblemCode}.");

        // Same key and same document: the ledger answers with the operation it already ran.
        var replay = (await coordinator.DeployAsync(static () => Task.FromResult(true),
            new DockerStackDeployRequest(new DockerStackDefinitionDto(project, repaired), repairedPreview.DefinitionVersion),
            LiveActor, "live-key-repair"));
        TestAssert.Assert(replay.OperationId == repair.OperationId,
            "A repeated submission created a second live deployment instead of replaying the recorded operation.");

        // AD04-T5 — the volume holds the project's data, not leftover state.
        var retained = await engine.GetVolumeAsync(volume);
        TestAssert.Assert(retained is not null && retained.UsedBy.Count == 2,
            $"A running two-service project did not report both containers as volume references: {retained?.UsedBy.Count}.");
        var inUse = await engine.DeleteVolumeAsync(volume, confirmed: true);
        TestAssert.Assert(!inUse.Success && inUse.ProblemCode == "docker.volume_in_use",
            $"A volume with live references was not refused: {inUse.Success}/{inUse.ProblemCode}.");

        // A stopped project still reserves its volume: the containers exist, so their mounts are held.
        var stopped = await WaitAsync(coordinator,
            (await coordinator.ApplyActionAsync(static () => Task.FromResult(true), project, DockerStackOperationKind.Stop, (await compose.InspectActionAsync(project)).Revision, confirmed: true, LiveActor, "live-key-stop")).OperationId, 180);
        TestAssert.Assert(stopped.State == DockerStackOperationState.Succeeded,
            $"Stopping a live project was not reported as succeeded: {stopped.State}/{stopped.ProblemCode}.");
        var afterStop = await engine.GetVolumeAsync(volume);
        TestAssert.Assert(afterStop is not null && afterStop.UsedBy.Count == 2,
            "A stopped project stopped counting as a volume reference, so its data would be releasable by accident.");
        var stoppedDelete = await engine.DeleteVolumeAsync(volume, confirmed: true);
        TestAssert.Assert(!stoppedDelete.Success && stoppedDelete.ProblemCode == "docker.volume_in_use",
            $"A volume held by stopped containers was not refused: {stoppedDelete.Success}/{stoppedDelete.ProblemCode}.");

        // Taking the project down removes the containers and the project network, never the named volume.
        var removed = await WaitAsync(coordinator,
            (await coordinator.ApplyActionAsync(static () => Task.FromResult(true), project, DockerStackOperationKind.Delete, (await compose.InspectActionAsync(project)).Revision, confirmed: true, LiveActor, "live-key-delete")).OperationId, 180);
        TestAssert.Assert(removed.State == DockerStackOperationState.Succeeded,
            $"Removing a live project was not reported as succeeded: {removed.State}/{removed.ProblemCode}.");
        var survivor = await engine.GetVolumeAsync(volume);
        TestAssert.Assert(survivor is not null && survivor.UsedBy.Count == 0,
            "Taking the project down removed the project's named volume instead of retaining it.");
        var released = await engine.DeleteVolumeAsync(volume, confirmed: true);
        TestAssert.Assert(released.Success, $"A volume with no references could not be released: {released.ProblemCode}.");

        await coordinator.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(30));
        TestAssert.Assert(events.Calls >= 4 && !events.Unprotected && !residency.HasBackgroundWork(RelaxKonOS.Server.Startup.ServerModules.DockerId),
            "Real Compose execution and terminal publication must remain protected until actual owner drain.");
        if (OperatingSystem.IsLinux())
            await VerifyLiveStopRecoveryAsync(project, image, ledgerDirectory, dataDirectory, compose, ownerHost.Services, residency, events);
        Console.WriteLine("PASS DOCKER STACK LIVE: real Compose parsed and deployed; its recorded outcome matched the immediate Engine snapshot; "
            + "independent later observation confirmed worker exit 7, repair succeeded, replay stayed idempotent, and the named volume was released only after removal; "
            + "real resident work protection drained after terminal publication. Instant success is not stable-running or partial-failure proof.");
    }
    finally
    {
        try { await coordinator.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(30)); }
        finally
        {
            // Cleanup addresses only this random test project and its own named volume.
            try { await compose.ApplyActionAsync(project, DockerStackOperationKind.Delete, (await compose.InspectActionAsync(project)).Revision); } catch { /* best-effort cleanup */ }
            try { await engine.DeleteVolumeAsync(volume, confirmed: true); } catch { /* best-effort cleanup */ }
            try { Directory.Delete(Path.Combine(root, "docker-stack-live"), recursive: true); } catch { /* best-effort cleanup */ }
        }
    }
}

private static async Task VerifyLiveStopRecoveryAsync(string project, string image, string ledgerDirectory, string dataDirectory,
    DockerComposeService compose, IServiceProvider services, ModuleResidencyCoordinator residency, LiveWorkEvents events)
{
    var definition = new DockerStackDefinitionDto(project, $$"""
services:
  witness:
    image: {{image}}
    command: ["sh", "-c", "trap 'echo stopping; sleep 7; exit 0' TERM; echo ready; while true; do sleep 1; done"]
""");
    var request = new DockerStackDeployRequest(definition, (await compose.PreviewAsync(definition)).DefinitionVersion);
    var leases = services.GetRequiredService<IResidentModuleWorkLeaseSource>();
    using var original = NewStackCoordinator(ledgerDirectory, compose, new TestApplicationLifetime(), 4, events, leases);
    await original.StartAsync(default);
    var deploy = await original.DeployAsync(static () => Task.FromResult(true), request, LiveActor, "live-key-stop-witness");
    await UntilAsync(() => Task.FromResult(original.Get(deploy.OperationId)?.State == DockerStackOperationState.Succeeded));
    var container = (await DockerAsync("ps", "--quiet", "--filter", $"label=com.docker.compose.project={project}")).Trim();
    TestAssert.Assert(container.Length == 12 && container.All(Uri.IsHexDigit), "Expected exactly one isolated witness container.");
    await UntilAsync(async () => (await DockerAsync("logs", container)).Contains("ready", StringComparison.Ordinal));

    var stopRevision = (await compose.InspectActionAsync(project)).Revision;
    var receipt = await original.ApplyActionAsync(static () => Task.FromResult(true), project, DockerStackOperationKind.Stop, stopRevision, true, LiveActor, "live-key-interrupted-stop");
    await UntilAsync(async () => (await DockerAsync("logs", container)).Contains("stopping", StringComparison.Ordinal));
    var cliPid = FindLiveStopCli(container);
    TestAssert.Assert(residency.HasBackgroundWork(RelaxKonOS.Server.Startup.ServerModules.DockerId)
        && original.Get(receipt.OperationId)?.State == DockerStackOperationState.Running,
        "The real Docker stop must retain the original operation and work lease while the CLI is in flight.");
    await original.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(20));
    TestAssert.Assert(!Directory.Exists(cliPid) && !residency.HasBackgroundWork(RelaxKonOS.Server.Startup.ServerModules.DockerId)
        && original.Get(receipt.OperationId)?.State == DockerStackOperationState.Running,
        "Host shutdown must drain the actual Docker CLI before releasing work, leaving the receipt for reconciliation.");

    using var restarted = NewStackCoordinator(ledgerDirectory, compose, new TestApplicationLifetime(), 4, events, leases);
    await restarted.StartAsync(default);
    var recovered = restarted.Get(receipt.OperationId);
    TestAssert.Assert(recovered is { State: DockerStackOperationState.Interrupted, ProblemCode: DockerStackProblem.Interrupted }
        && recovered.OperationId == receipt.OperationId && recovered.Services.Any(service => service.Service == "witness")
        && !events.Unprotected, "Startup must observe the real Engine under a work lease and persist the original interrupted receipt.");
    // The Engine can finish a stop it accepted before the CLI disconnected.
    await UntilAsync(async () => (await DockerAsync("inspect", "--format", "{{.State.Status}}", container)).Trim() == "exited");
    var start = await restarted.ApplyActionAsync(static () => Task.FromResult(true), project, DockerStackOperationKind.Start, (await compose.InspectActionAsync(project)).Revision, true, LiveActor, "live-key-witness-start");
    await UntilAsync(() => Task.FromResult(restarted.Get(start.OperationId)?.State == DockerStackOperationState.Succeeded));
    var replay = await restarted.ApplyActionAsync(static () => Task.FromResult(true), project, DockerStackOperationKind.Stop, stopRevision, true, LiveActor, "live-key-interrupted-stop");
    TestAssert.Assert(replay.OperationId == receipt.OperationId && replay.State == DockerStackOperationState.Interrupted
        && (await DockerAsync("inspect", "--format", "{{.State.Status}}", container)).Trim() == "running"
        && (await DockerAsync("logs", container)).Split('\n').Count(line => line == "stopping") == 1,
        "Repeating the original key must return the persisted receipt without stopping the restarted container.");
    await restarted.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(20));
    Console.WriteLine($"PASS DOCKER LIVE RECOVERY: operation={receipt.OperationId} state={replay.State}; real CLI drained, original receipt restored, no second stop");
    await VerifyLiveCrashRecoveryAsync(project, container, ledgerDirectory, dataDirectory, compose, leases, events);

}

private const string LiveCrashKey = "live-key-crashed-stop";

internal static async Task RunLiveCrashWorkerAsync(string ledgerDirectory, string dataDirectory, string project)
{
    if (!OperatingSystem.IsLinux() || !System.Text.RegularExpressions.Regex.IsMatch(project, "^ad04live[a-f0-9]{8}$"))
        throw new ArgumentException("Expected a dedicated Linux live test project.");

    var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        { ContentRootPath = dataDirectory, EnvironmentName = Microsoft.Extensions.Hosting.Environments.Production });
    builder.Logging.ClearProviders();
    var modules = RelaxKonOS.Server.Startup.ServerModules.CreateManaged(new HashSet<string> { RelaxKonOS.Server.Startup.ServerModules.DockerId });
    modules.ConfigureServices(builder, ServerModuleContext.Create(builder.Configuration, builder.Environment, "memory"));
    builder.Services.Configure<DockerComposeOptions>(options => options.DataDirectory = dataDirectory);
    await using var host = builder.Build();
    var leases = host.Services.GetRequiredService<IResidentModuleWorkLeaseSource>();
    using var coordinator = new DockerStackOperationCoordinator(NewStackStore(ledgerDirectory, 4),
        host.Services.GetRequiredService<IServiceScopeFactory>(), Options.Create(new DockerComposeOptions { MaximumConcurrentOperations = 4 }),
        new TestApplicationLifetime(), new CaptureOperationalEvents(), NullLogger<DockerStackOperationCoordinator>.Instance, leases);
    await coordinator.StartAsync(default);
    var revision = (await coordinator.InspectActionAsync(project, DockerStackOperationKind.Stop)).Revision;
    await File.WriteAllTextAsync(Path.Combine(ledgerDirectory, "crash-revision.txt"), revision);
    var receipt = await coordinator.ApplyActionAsync(static () => Task.FromResult(true), project, DockerStackOperationKind.Stop, revision, true, LiveActor, LiveCrashKey);
    Console.WriteLine(receipt.OperationId);
    await Task.Delay(Timeout.InfiniteTimeSpan);
}

internal static async Task VerifyLiveHttpDisconnectAsync(string ledgerDirectory, string dataDirectory, string project, string container)
{
    const string key = "live-http-disconnect";
    using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(45));
    var ct = budget.Token;
    using var compose = new DockerComposeService(new TestHostEnvironment(dataDirectory),
        Options.Create(new DockerComposeOptions { DataDirectory = dataDirectory }));
    var ownerBuilder = WebApplication.CreateBuilder(new WebApplicationOptions
        { ContentRootPath = dataDirectory, EnvironmentName = Microsoft.Extensions.Hosting.Environments.Production });
    ownerBuilder.Logging.ClearProviders();
    var modules = RelaxKonOS.Server.Startup.ServerModules.CreateManaged(new HashSet<string> { RelaxKonOS.Server.Startup.ServerModules.DockerId });
    modules.ConfigureServices(ownerBuilder, ServerModuleContext.Create(ownerBuilder.Configuration, ownerBuilder.Environment, "memory"));
    await using var owner = ownerBuilder.Build();
    var residency = owner.Services.GetRequiredService<ModuleResidencyCoordinator>();
    var events = new LiveWorkEvents(residency);
    using var coordinator = NewStackCoordinator(ledgerDirectory, compose, new TestApplicationLifetime(), 4, events,
        owner.Services.GetRequiredService<IResidentModuleWorkLeaseSource>());
    await coordinator.StartAsync(ct);
    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var disconnected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var responseExited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    var builder = WebApplication.CreateBuilder();
    builder.Logging.ClearProviders();
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Services.AddSingleton(coordinator);
    builder.Services.AddSingleton(new DockerProjectReviews(_ => true));
    builder.Services.AddSingleton(owner.Services.GetRequiredService<IResidentModuleWorkLeaseSource>());
    builder.Services.AddSingleton<IDockerComposeService>(compose);
    builder.Services.AddSingleton<IDockerEngineService>(_ => throw new NotSupportedException());
    builder.Services.AddSingleton<IDockerEngineControlService>(_ => throw new NotSupportedException());
    builder.Services.AddSingleton<RelaxKonOS.Server.ImageMirrors.IDockerImageMirrorResolver>(_ => throw new NotSupportedException());
    builder.Services.AddSingleton<RelaxKonOS.Server.HostMode.IServerModeResolver, ProgressTestMode>();
    RegisterLiveStackScope(builder.Services);
    builder.Services.AddAuthentication();
    builder.Services.AddAuthorization(options => RelaxKonOS.Server.Startup.AuthenticationServiceRegistration.AddWorkspacePolicies(options, (_, _) => true));
    await using var app = builder.Build();
    app.UseRouting();
    app.Use(async (context, next) =>
    {
        context.User = LiveStackPrincipal();
        if (context.Request.Headers.ContainsKey("X-Hold-Response"))
        {
            using var registration = context.RequestAborted.Register(() => disconnected.TrySetResult());
            context.Response.OnStarting(async () =>
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(ct);
            });
            try { await next(context); }
            finally { responseExited.TrySetResult(); }
        }
        else await next(context);
    });
    app.UseAuthorization();
    app.MapDockerEndpoints();
    await app.StartAsync(ct);
    var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
    using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = new Uri(address) };
    using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
    var route = $"/api/v1.0/docker/compose/projects/{project}/stop";
    using var reviewed = await client.PostAsJsonAsync(route + "/review", new { }, ct);
    reviewed.EnsureSuccessStatusCode();
    var impact = (await reviewed.Content.ReadFromJsonAsync<DockerStackActionReview>(ct))!;
    using var first = StopRequest();
    first.Headers.Add("X-Hold-Response", "1");
    var initialStops = (await DockerAsync("logs", container)).Split('\n').Count(line => line == "stopping");
    var send = client.SendAsync(first, cancel.Token);
    try
    {
        await entered.Task.WaitAsync(ct);
        await UntilAsync(async () => (await DockerAsync("logs", container)).Split('\n').Count(line => line == "stopping") == initialStops + 1);
        var running = coordinator.GetByRequest(LiveActor, key);
        TestAssert.Assert(running is { State: DockerStackOperationState.Running } && residency.HasBackgroundWork(RelaxKonOS.Server.Startup.ServerModules.DockerId),
            "The real stop must hold its work lease while the HTTP response is pending.");
        cancel.Cancel();
        await disconnected.Task.WaitAsync(ct);
        try { using var unexpected = await send; throw new InvalidOperationException("Expected the client to disconnect."); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        TestAssert.Assert(residency.HasBackgroundWork(RelaxKonOS.Server.Startup.ServerModules.DockerId) && coordinator.Get(running!.OperationId)?.State == DockerStackOperationState.Running,
            "Client disconnect must leave the actual work and original Running receipt intact.");
        await UntilAsync(() => Task.FromResult(!coordinator.HasResponsibility));
        TestAssert.Assert(residency.HasBackgroundWork(RelaxKonOS.Server.Startup.ServerModules.DockerId) && !responseExited.Task.IsCompleted,
            "A disconnected response must retain its independent lease after durable operation work ends.");
        release.SetResult();
        await responseExited.Task.WaitAsync(ct);
        await UntilAsync(() => Task.FromResult(!residency.HasBackgroundWork(RelaxKonOS.Server.Startup.ServerModules.DockerId)));
        var durable = NewStackStore(ledgerDirectory, 4).Get(running.OperationId)?.Operation;
        TestAssert.Assert(durable is { State: DockerStackOperationState.Succeeded } && !events.Unprotected,
            "The operation must persist its terminal receipt before releasing work.");
        using var replayRequest = StopRequest();
        using var replayResponse = await client.SendAsync(replayRequest, ct);
        var replay = await replayResponse.Content.ReadFromJsonAsync<DockerStackOperationDto>(RelaxKonOsJsonOptions.Default, ct);
        TestAssert.Assert(replayResponse.StatusCode == HttpStatusCode.Accepted && replay?.OperationId == running.OperationId
            && replay.State == durable!.State, "HTTP retry must return the original terminal receipt.");
        Console.WriteLine($"PASS DOCKER LIVE HTTP DISCONNECT: operation={running.OperationId}; state={durable!.State}; production work and response leases drained");
    }
    finally
    {
        release.TrySetResult();
        await app.StopAsync(CancellationToken.None);
        await coordinator.StopAsync(CancellationToken.None);
    }

    HttpRequestMessage StopRequest()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, route + "/apply")
            { Content = JsonContent.Create(new DockerStackActionRequest(impact.Revision, impact.ReviewId, true)) };
        request.Headers.Add("Idempotency-Key", key);
        return request;
    }
}

internal static async Task VerifyDiscardHttpAsync(string data, string project, IDockerComposeService compose, CancellationToken ct)
{
    var leases = new TestResidentBackgroundLeases();
    using var coordinator = NewStackCoordinator(data, compose, new TestApplicationLifetime(), 4, leases: leases);
    await coordinator.StartAsync(ct);
    var builder = WebApplication.CreateBuilder();
    builder.Logging.ClearProviders();
    builder.WebHost.UseUrls("http://127.0.0.1:0");
    builder.Services.AddSingleton(coordinator);
    builder.Services.AddSingleton(new DockerProjectReviews(_ => true));
    builder.Services.AddSingleton<IResidentModuleWorkLeaseSource>(leases);
    builder.Services.AddSingleton<IDockerComposeService>(compose);
    builder.Services.AddSingleton<IDockerEngineService>(_ => throw new NotSupportedException());
    builder.Services.AddSingleton<IDockerEngineControlService>(_ => throw new NotSupportedException());
    builder.Services.AddSingleton<RelaxKonOS.Server.ImageMirrors.IDockerImageMirrorResolver>(_ => throw new NotSupportedException());
    builder.Services.AddSingleton<RelaxKonOS.Server.HostMode.IServerModeResolver, ProgressTestMode>();
    RegisterLiveStackScope(builder.Services);
    builder.Services.AddAuthentication();
    builder.Services.AddAuthorization(options => RelaxKonOS.Server.Startup.AuthenticationServiceRegistration.AddWorkspacePolicies(options, (_, _) => true));
    await using var app = builder.Build();
    app.UseRouting();
    app.Use(async (context, next) =>
    {
        context.User = LiveStackPrincipal();
        await next(context);
    });
    app.UseAuthorization();
    app.MapDockerEndpoints();
    await app.StartAsync(ct);
    var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
    using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = new Uri(address) };
    var route = $"/api/v1.0/docker/compose/projects/{project}/discard";
    try
    {
        using var review = await client.PostAsJsonAsync(route + "/review", new { }, ct);
        review.EnsureSuccessStatusCode();
        var impact = (await review.Content.ReadFromJsonAsync<DockerStackActionReview>(RelaxKonOsJsonOptions.Default, ct))!;
        TestAssert.Assert(impact is { Action: "discard", Containers: 0, Networks: 0, Volumes: 0 }
            && impact.ProjectName == project, "Unexpected source review.");
        Task<HttpResponseMessage> Apply(bool confirmed)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, route + "/apply")
                { Content = JsonContent.Create(new DockerStackActionRequest(impact.Revision, impact.ReviewId, confirmed)) };
            request.Headers.Add("Idempotency-Key", "discard-test-fixture");
            return client.SendAsync(request, ct);
        }
        using var refused = await Apply(false);
        TestAssert.Assert(refused.StatusCode == HttpStatusCode.BadRequest, "Missing confirmation accepted.");
        var marker = Path.Combine(data, project, ".extra");
        File.WriteAllText(marker, "preserve");
        using var changed = await Apply(true);
        TestAssert.Assert(changed.StatusCode == HttpStatusCode.Conflict && File.Exists(marker), "Unexpected project entry ignored.");
        File.Delete(marker);
        using var applied = await Apply(true);
        TestAssert.Assert(applied.StatusCode == HttpStatusCode.Accepted, $"Source discard refused {applied.StatusCode}");
        var queued = (await applied.Content.ReadFromJsonAsync<DockerStackOperationDto>(RelaxKonOsJsonOptions.Default, ct))!;
        TestAssert.Assert(!queued.Cancellable, "Source deletion cannot be cancelled after submission.");
        while (coordinator.HasResponsibility) await Task.Delay(100, ct);
        var durable = NewStackStore(data, 4).Get(queued.OperationId)?.Operation;
        using var retry = await Apply(true);
        var replay = await retry.Content.ReadFromJsonAsync<DockerStackOperationDto>(RelaxKonOsJsonOptions.Default, ct);
        TestAssert.Assert(durable is { Kind: DockerStackOperationKind.Discard, State: DockerStackOperationState.Succeeded }
            && retry.StatusCode == HttpStatusCode.Accepted && replay?.OperationId == queued.OperationId &&
            replay.State == durable.State && !Directory.Exists(Path.Combine(data, project)), "Source discard or replay failed.");
        Console.WriteLine("PASS Docker HTTP discard explicit confirmation, extra-file refusal, durable receipt, replay and project directory removal.");
    }
    finally
    {
        await app.StopAsync(CancellationToken.None);
        await coordinator.StopAsync(CancellationToken.None);
    }
}

internal static async Task RecoverAfterDaemonRestartAsync(string ledgerDirectory, string dataDirectory, string project, Guid operationId)
{
    var observedScopes = 0;
    var composeEnvironment = new TestHostEnvironment(dataDirectory);
    var composeOptions = Options.Create(new DockerComposeOptions { DataDirectory = dataDirectory, MaximumConcurrentOperations = 4 });
    await using var services = new ServiceCollection().AddScoped<IDockerComposeService>(_ =>
    {
        Interlocked.Increment(ref observedScopes);
        return new DockerComposeService(composeEnvironment, composeOptions);
    }).BuildServiceProvider();
    var original = NewStackStore(ledgerDirectory, 4).Get(operationId)?.Operation;
    TestAssert.Assert(original?.State == DockerStackOperationState.Running, "The interrupted worker must leave its original Running receipt.");
    using var recovery = new DockerStackOperationCoordinator(NewStackStore(ledgerDirectory, 4), services.GetRequiredService<IServiceScopeFactory>(), composeOptions,
        new TestApplicationLifetime(), new CaptureOperationalEvents(), NullLogger<DockerStackOperationCoordinator>.Instance,
        new TestResidentBackgroundLeases());
    await recovery.StartAsync(default);
    var restored = recovery.Get(operationId);
    var replay = await recovery.ApplyActionAsync(static () => Task.FromResult(true), project, DockerStackOperationKind.Stop, await File.ReadAllTextAsync(Path.Combine(ledgerDirectory, "crash-revision.txt")), true, LiveActor, LiveCrashKey);
    var durable = NewStackStore(ledgerDirectory, 4).Get(operationId)?.Operation;
    TestAssert.Assert(restored is { State: DockerStackOperationState.Running, Stage: DockerStackOperationStage.Applying, CompletedAt: null }
        && JsonSerializer.Serialize(replay) == JsonSerializer.Serialize(restored)
        && JsonSerializer.Serialize(durable) == JsonSerializer.Serialize(restored) && observedScopes == 0 && recovery.HasResponsibility,
        "An Engine restart does not prove that the original worker's CLI and output drained.");
    await recovery.StopAsync(default);
    Console.WriteLine($"PASS DOCKER DAEMON OPERATION RECOVERY: operation={operationId}; state={restored!.State}; original cleanup gate retained; scopes=0");
}

private static async Task VerifyLiveCrashRecoveryAsync(string project, string container, string ledgerDirectory,
    string dataDirectory, DockerComposeService compose, IResidentModuleWorkLeaseSource leases, LiveWorkEvents events)
{
    async Task<int> StopCountAsync() =>
        (await DockerAsync("logs", container)).Split('\n').Count(line => line == "stopping");

    using var worker = DockerProcessRecoveryChecks.StartWorker("--docker-live-crash-worker", ledgerDirectory, dataDirectory, project);
    Guid operationId;
    try
    {
        var response = await worker.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30));
        TestAssert.Assert(Guid.TryParse(response, out operationId), $"Missing live worker receipt: {response}");
        await UntilAsync(async () => await StopCountAsync() == 2);
        var cli = FindLiveStopCli(container);
        TestAssert.Assert(!worker.HasExited
            && NewStackStore(ledgerDirectory, 4).Get(operationId)?.Operation.State == DockerStackOperationState.Running,
            "Crash injection requires a live worker, an in-flight CLI and a durable Running receipt.");
        worker.Kill();
        await worker.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
        TestAssert.Assert(worker.ExitCode != 0, "The live worker must exit abnormally.");
        await UntilAsync(async () => !Directory.Exists(cli)
            && (await DockerAsync("inspect", "--format", "{{.State.Status}}", container)).Trim() == "exited");
    }
    finally
    {
        await DockerProcessRecoveryChecks.StopWorkerAsync(worker);
    }

    using var recovery = NewStackCoordinator(ledgerDirectory, compose, new TestApplicationLifetime(), 4, events, leases);
    await recovery.StartAsync(default);
    var persisted = NewStackStore(ledgerDirectory, 4).Get(operationId)?.Operation;
    TestAssert.Assert(persisted is { State: DockerStackOperationState.Running, Stage: DockerStackOperationStage.Applying, CompletedAt: null }
        && recovery.HasResponsibility && !events.Unprotected, "The original owner did not persist proof of CLI and output cleanup.");
    var startingRevision = (await compose.InspectActionAsync(project)).Revision;
    var blocked = await CaptureStackFailureAsync(() => recovery.ApplyActionAsync(static () => Task.FromResult(true), project, DockerStackOperationKind.Start, startingRevision, true,
        LiveActor, "live-key-crash-witness-start"), "A new key crossed the original cleanup gate.");
    TestAssert.Assert(blocked.ProblemCode == DockerStackProblem.OperationConflict, "The affected project must keep its original gate.");
    await DockerAsync("start", container); // Restore the dedicated test witness outside the application.
    var replay = await recovery.ApplyActionAsync(static () => Task.FromResult(true), project, DockerStackOperationKind.Stop, await File.ReadAllTextAsync(Path.Combine(ledgerDirectory, "crash-revision.txt")), true, LiveActor, LiveCrashKey);
    TestAssert.Assert(replay.OperationId == operationId && JsonSerializer.Serialize(replay) == JsonSerializer.Serialize(persisted)
        && (await DockerAsync("inspect", "--format", "{{.State.Status}}", container)).Trim() == "running"
        && await StopCountAsync() == 2, "Retry must return the original crash receipt without a second stop.");
    await recovery.StopAsync(default).WaitAsync(TimeSpan.FromSeconds(20));
    Console.WriteLine($"PASS DOCKER LIVE CRASH RECOVERY: operation={operationId} state={replay.State}; original gate and one stop");
}

private static string FindLiveStopCli(string container)
{
    var stopArguments = $"docker\0stop\0{container}\0";
    return Directory.EnumerateDirectories("/proc").Where(path => int.TryParse(Path.GetFileName(path), out _))
        .Single(path =>
        {
            try { return File.ReadAllText(Path.Combine(path, "cmdline")) == stopArguments; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        });
}

private static async Task UntilAsync(Func<Task<bool>> condition)
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    while (!await condition()) await Task.Delay(50, timeout.Token);
}

private static async Task<string> DockerAsync(params string[] arguments)
{
    var info = new System.Diagnostics.ProcessStartInfo("docker") { RedirectStandardOutput = true, UseShellExecute = false };
    foreach (var argument in arguments) info.ArgumentList.Add(argument);
    using var process = System.Diagnostics.Process.Start(info) ?? throw new InvalidOperationException("Could not start Docker.");
    var output = process.StandardOutput.ReadToEndAsync();
    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
    TestAssert.Assert(process.ExitCode == 0, $"Docker fixture observation failed: {arguments[0]}.");
    return await output;
}
}
