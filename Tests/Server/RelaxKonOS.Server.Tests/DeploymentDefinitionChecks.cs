using System.Net.Http.Json;
using System.Text.Json.Nodes;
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
using RelaxKonOS.Server.Startup.Modules;
using RelaxKonOS.Server.BackupRecovery;

internal static class DeploymentDefinitionChecks
{
    public static async Task RunAsync(string? desktopRunner = null, string? archive = null)
    {
        var root = Path.Combine(Path.GetTempPath(), "relaxkonos-bp16-definition-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try { await VerifyAsync(root, desktopRunner, archive); }
        finally
        {
            var resolved = Path.GetFullPath(root);
            var temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!resolved.StartsWith(temp, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(resolved).StartsWith("relaxkonos-bp16-definition-", StringComparison.Ordinal))
                throw new InvalidOperationException("Unexpected definition fixture directory.");
            Directory.Delete(resolved, recursive: true);
        }
    }

    private static async Task VerifyAsync(string root, string? desktopRunner, string? archive)
    {
        using var payload = new MemoryStream();
        using (var zip = new ZipArchive(payload, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var entry = zip.CreateEntry("published/demo.py").Open()) entry.Write("print('demo')"u8);
            using (var entry = zip.CreateEntry("published/requirements.txt").Open()) entry.Write("# No external requirements"u8);
        }
        var buildContext = Path.Combine(root, "extracted");
        var plan = new DeploymentPlan(ApplicationSourceKind.PythonProject, "1.0", "test:1", "python:3.12-slim",
            "archive", null, "demo", [], false);
        var archiveOptions = new ApplicationDeploymentOptions { MaximumArchiveEntries = 10, MaximumExpandedBytes = 100, MaximumPathDepth = 4 };
        Check(!typeof(ApplicationArchiveExecution).Assembly.GetReferencedAssemblies().Any(reference => reference.Name == "RelaxKonOS.ServerModule.ApplicationDeployments"),
            "Core must not reference the archive execution assembly at compile time.");
        payload.Position = 0;
        Check(await ApplicationArchiveExecution.Bundled.PrepareBuildContextAsync(payload, buildContext, plan,
                ApplicationWorkloadKind.Web, 8080, archiveOptions, default) == "python -m demo"
            && File.ReadAllText(Path.Combine(buildContext, "demo.py")) == "print('demo')",
            "The deployment execution assembly must materialize the bounded build context.");
        payload.Position = 0;
        archiveOptions.MaximumExpandedBytes = 3;
        try
        {
            await ApplicationArchiveExecution.Bundled.PrepareBuildContextAsync(payload, Path.Combine(root, "over-limit"), plan,
                ApplicationWorkloadKind.Web, 8080, archiveOptions, default);
            throw new InvalidOperationException("The execution assembly accepted an archive over the byte limit.");
        }
        catch (ApplicationDeploymentException error) when (error.ProblemCode == ApplicationDeploymentProblemCodes.ArchiveExpandedTooLarge) { }

        var guardRoot = Directory.CreateDirectory(Path.Combine(root, "module-guard")).FullName;
        var disabledBuilder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = guardRoot });
        var disabled = RelaxKonOS.Server.Startup.ServerModules.CreateManaged(new HashSet<string>());
        var context = ServerModuleContext.Create(disabledBuilder.Configuration, disabledBuilder.Environment, "memory");
        disabledBuilder.Services.AddApplicationDeploymentState();
        disabledBuilder.Services.AddBackupRecoveryState();
        disabled.ConfigureServices(disabledBuilder, context);
        Check(disabledBuilder.Services.Any(service => service.ServiceType == typeof(ApplicationContainerObservation)),
            "Core must keep the read-only container observer available for website publication.");
        await using (var disabledHost = disabledBuilder.Build())
        {
            disabled.MapEndpoints(disabledHost, context);
            Check(!disabled.Capabilities.Contains(ServerCapabilities.ApplicationDeployments)
                && disabledHost.Services.GetService<ApplicationDeploymentCoordinator>() is null
                && disabledHost.Services.GetService<ApplicationDeploymentManager>() is null
                && disabledHost.Services.GetService<ApplicationDeploymentRuntime>() is null
                && disabledHost.Services.GetService<ApplicationDeploymentSecretStore>() is null
                && disabledHost.Services.GetService<ApplicationDeploymentImageTagCatalog>() is null
                && !((Microsoft.AspNetCore.Routing.IEndpointRouteBuilder)disabledHost).DataSources.Any(),
                "A disabled deployment module must expose no coordinator, routes, Hub or capability.");
            IServerModuleDeactivationGuard guard = new ApplicationDeploymentsModule();
            var services = disabledHost.Services;
            Check((await guard.InspectDisabledStartupAsync(services, context, default)).Count == 0,
                "Empty ledgers must allow the module to remain disabled.");
            var guardOperations = services.GetRequiredService<ApplicationDeploymentOperationStore>();
            var backups = services.GetRequiredService<BackupRecoveryManifestStore>();
            var id = Guid.NewGuid();
            var operation = guardOperations.Create(id, "guard-fixture", DeploymentOperationKind.Deploy, "fixture", "deploy",
                ApplicationDeploymentValidation.Reference("deploy"), out _).Operation;
            var backup = backups.Create(id, null, "fixture", ApplicationDeploymentValidation.Reference("backup"), out _).Manifest;
            var pending = await guard.InspectOrphanedWorkAsync(services, context, default);
            Check(pending.Count == 2 && pending.All(item => !item.RecoveryRequired)
                && pending.Any(item => item.Description.Contains(operation.OperationId.ToString(), StringComparison.Ordinal))
                && pending.Any(item => item.Description.Contains(backup.BackupId.ToString(), StringComparison.Ordinal)),
                "Queued deployment and backup receipts must both block module deactivation.");
            guardOperations.Update(operation.OperationId, previous => previous with
            {
                State = DeploymentOperationState.Failed, Stage = DeploymentStage.Failed, Cancellable = false,
                CompletedAt = DateTimeOffset.UtcNow, RecoveryProblemCode = ApplicationManagedComposeDispatch.OutcomeUnknown,
            }, "failed");
            backups.MarkInterruptedAtStartup();
            Check((await guard.InspectDisabledStartupAsync(services, context, default)).Single() is { RecoveryRequired: true },
                "An unknown deployment outcome must remain visible as recovery required after work stops.");
        }
        var corrupt = Path.Combine(guardRoot, new BackupRecoveryOptions().RootDirectory, "manifests.json");
        await File.WriteAllTextAsync(corrupt, "invalid ledger");
        await using (var services = new ServiceCollection().AddSingleton<IHostEnvironment>(new TestHostEnvironment(guardRoot))
            .AddSingleton(new ApplicationDeploymentOptions()).AddSingleton<ApplicationDeploymentOperationStore>()
            .AddSingleton(new BackupRecoveryOptions()).AddSingleton<BackupRecoveryManifestStore>().BuildServiceProvider())
        {
            var guard = new ApplicationDeploymentsModule();
            Check((await guard.InspectOrphanedWorkAsync(services, context, default)).Single() is { RecoveryRequired: true },
                "An unreadable persisted ledger must fail closed and surface recovery required.");
        }

        var environment = new TestHostEnvironment(root);
        var options = new ApplicationDeploymentOptions();
        var catalog = new ApplicationDeploymentCatalogStore(environment, options);
        var secrets = new ApplicationDeploymentSecretStore(environment, options, DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(root, "keys"))), catalog);
        var operations = new ApplicationDeploymentOperationStore(environment, options);
        var engine = DispatchProxy.Create<IDockerEngineService, DefinitionReadEngine>();
        var clients = new FixtureHttpClientFactory([]);
        var runtime = new ApplicationDeploymentRuntime(engine, options, clients, NullLogger<ApplicationDeploymentRuntime>.Instance);
        var manager = new ApplicationDeploymentManager(catalog, secrets, operations, runtime, DefinitionReadEngine.Observation(engine), options,
            new ApplicationDeploymentImageTagCatalog(clients, NullLogger<ApplicationDeploymentImageTagCatalog>.Instance));
        var created = await manager.CreateAsync(new CreateApplicationRequest("website", ApplicationSourceKind.Image,
            HostPort: 9080, HealthCheckPath: "/ready", Limits: new(1.5, 16L * 1024 * 1024 + 1, 512),
            Volumes: [new("data", "/app/data:live", true)], Configuration: [new("TEXT", " value=kept "), new("TOKEN", "original_secret", true)], SiteId: "Site01"),
            "definition-test", default, ApplicationCatalog.Require("personal-site", "1.0.0"));
        var record = catalog.Find(created.Id)!;
        var revision = catalog.AddRevision(new RevisionRecord(Guid.NewGuid(), created.Id, 0, record.SourceKind, "1.0.0",
            ApplicationDeploymentValidation.Reference("fixture-image"), "nginx:1.27.3-alpine", "sha256:abc", "linux/amd64", null,
            record.WorkloadKind, record.ReadinessLevel, record.HealthCheckPath, "image-entry", [], record.ContainerPort, record.HostPort,
            record.BindAddress, record.Limits, record.Volumes, record.Configuration, record.SiteId, record.OwnerReference, DateTimeOffset.UtcNow,
            record.CatalogTemplateId, record.CatalogTemplateVersion), out _);
        var preciseVersion = DateTimeOffset.Parse("2026-10-01T00:00:00.1234567+00:00");
        catalog.Activate(created.Id, revision.Id, preciseVersion);
        var baseline = (await manager.SnapshotAsync(created.Id, static () => Task.CompletedTask, default)).Application;
        var request = new UpdateApplicationRequest("renamed", baseline.WorkloadKind, baseline.ReadinessLevel, baseline.UpdatedAt,
            baseline.HealthCheckPath, baseline.ContainerPort, baseline.HostPort, baseline.BindAddress, baseline.Limits, baseline.Volumes,
            [new("TEXT", " value=kept "), new("TOKEN", "rotated_secret", true, 1)], baseline.SiteId);

        var json = JsonSerializer.SerializeToNode(request, RelaxKonOsJsonOptions.Default)!.AsObject();
        var missingVersion = JsonNode.Parse(json.ToJsonString())!.AsObject(); missingVersion.Remove("expectedUpdatedAt");
        try { JsonSerializer.Deserialize<UpdateApplicationRequest>(missingVersion.ToJsonString(), RelaxKonOsJsonOptions.Default); throw new Exception("Missing definition version was accepted."); }
        catch (JsonException) { }
        Check(JsonSerializer.Deserialize<UpdateApplicationRequest>(json.ToJsonString(), RelaxKonOsJsonOptions.Default)!.ExpectedUpdatedAt == preciseVersion,
            "The complete seven-tick definition version must survive serialization.");

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root });
        builder.Logging.ClearProviders(); builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ProgressTestAuthentication>("test", _ => { });
        var hasControl = true;
        var queued = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        builder.Services.AddAuthorization(policies =>
        {
            policies.AddPolicy(ApplicationDeploymentEndpoints.ReadPolicy, p => p.RequireRole("controller", "reader"));
            policies.AddPolicy(ApplicationDeploymentEndpoints.ManagePolicy, p => p.RequireRole("controller").RequireAssertion(context =>
            {
                var active = Volatile.Read(ref hasControl);
                if (context.Resource is Microsoft.AspNetCore.Http.HttpContext http &&
                    http.Request.Headers["Idempotency-Key"] == "queued-create") queued.TrySetResult();
                return active;
            }));
        });
        builder.Services.AddSingleton<IServerModeResolver, ProgressTestMode>();
        builder.Services.AddSingleton(options); builder.Services.AddSingleton(manager);
        builder.Services.AddSingleton(catalog);
        builder.Services.AddSingleton<ApplicationDeploymentDefinitionMutationStore>();
        builder.Services.AddSingleton<ApplicationManagedComposeDispatch>();
        builder.Services.AddSingleton<ApplicationDeploymentCoordinator>();
        builder.Services.AddSingleton<ApplicationDeploymentStagingStore>();
        builder.Services.AddSingleton<IFileService>(_ => throw new NotSupportedException("File operations are outside this test."));
        var logChecks = new DeploymentLogChecks();
        logChecks.ConfigureRoutes(builder.Services);
        DefinitionBackupRemovalChecks.Configure(builder);
        await using var app = builder.Build();
        app.UseAuthentication();
        logChecks.Attach(app);
        app.MapLogsTimelineEndpoints();
        app.MapBackupRecoveryEndpoints();
        app.UseAuthorization(); app.MapApplicationDeploymentEndpoints(); await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        using var http = new HttpClient { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(20) };
        await DefinitionBackupRemovalChecks.RunAsync(app.Services, http.BaseAddress, created.Id, logChecks);
        var route = ApplicationDeploymentApiRoutes.Application(created.Id);
        using (var denied = await http.PutAsJsonAsync(route, request, RelaxKonOsJsonOptions.Default)) Check(denied.StatusCode == HttpStatusCode.Unauthorized, "Anonymous definition updates must be denied.");
        http.DefaultRequestHeaders.Add("X-Test-Role", "reader");
        using (var denied = await http.PutAsJsonAsync(route, request, RelaxKonOsJsonOptions.Default)) Check(denied.StatusCode == HttpStatusCode.Forbidden, "Read permission must not grant definition edits.");
        http.DefaultRequestHeaders.Remove("X-Test-Role"); http.DefaultRequestHeaders.Add("X-Test-Role", "controller");
        foreach (var mismatchHeader in new[] { "X-Ambiguous-Subject", "X-Swapped-Device", "X-Swapped-Workspace" })
        {
            http.DefaultRequestHeaders.Add(mismatchHeader, "1");
            using var deniedRead = await http.GetAsync(route);
            using var deniedWrite = await http.PutAsJsonAsync(route, request, RelaxKonOsJsonOptions.Default);
            http.DefaultRequestHeaders.Remove(mismatchHeader);
            Check(deniedRead.StatusCode == HttpStatusCode.Forbidden && deniedWrite.StatusCode == HttpStatusCode.Forbidden,
                "Deployment read or mutation accepted a mismatched login: " + mismatchHeader);
        }
        Console.WriteLine("PASS deployment reads and mutations denied for conflicting subject, swapped device or workspace.");
        foreach (var role in new[] { "reader", "controller" })
        {
            http.DefaultRequestHeaders.Remove("X-Test-Role");
            http.DefaultRequestHeaders.Add("X-Test-Role", role);
            foreach (var target in new[] { route, ApplicationDeploymentApiRoutes.Applications, ApplicationDeploymentApiRoutes.Revisions(created.Id) })
            {
                using var result = await http.GetAsync(target);
                var content = await result.Content.ReadAsStringAsync();
                Check(result.IsSuccessStatusCode && result.Headers.CacheControl?.NoStore == true &&
                    content.Contains("original_secret") == (role == "controller") && content.Contains("secretVersion")
                    && content.Contains(" value=kept "), "Deployment configuration visibility must follow current control on " + target);
            }
        }
        Console.WriteLine("Deployment listing, snapshot and revision reads exclude secret values for readers and prohibit caching.");
        using (var noKey = await http.PutAsJsonAsync(route, request, RelaxKonOsJsonOptions.Default)) Check(noKey.StatusCode == HttpStatusCode.BadRequest, "Definition edits require an idempotency key.");
        http.DefaultRequestHeaders.Add("Idempotency-Key", "definition-save");
        using (var missing = await http.PutAsJsonAsync(route, missingVersion)) Check(missing.StatusCode == HttpStatusCode.BadRequest, "The HTTP route must reject the old versionless update body.");
        ApplicationDto saved;
        using (var response = await http.PutAsJsonAsync(route, request, RelaxKonOsJsonOptions.Default))
        {
            Check(response.IsSuccessStatusCode, "Current definition update failed: " + response.StatusCode);
            saved = (await response.Content.ReadFromJsonAsync<ApplicationDto>(RelaxKonOsJsonOptions.Default))!;
        }
        Check(saved.Name == "renamed" && saved.UpdatedAt > baseline.UpdatedAt, "Definition edits must advance their optimistic version.");
        Check(saved.Id == baseline.Id && saved.SourceKind == baseline.SourceKind && saved.CatalogTemplateId == "personal-site" && saved.CatalogTemplateVersion == "1.0.0",
            "A definition edit must preserve source and exact catalog identity.");
        Check(saved.Limits == baseline.Limits && saved.Volumes.SequenceEqual(baseline.Volumes) && saved.SiteId == baseline.SiteId
            && saved.HealthCheckPath == baseline.HealthCheckPath && saved.HostPort == baseline.HostPort && saved.ContainerPort == baseline.ContainerPort && saved.BindAddress == baseline.BindAddress,
            "Unedited resource ceilings, paths, ports, readiness and site association must remain exact.");
        Check(saved.Configuration.Single(x => !x.IsSecret).Value == " value=kept " && saved.Configuration.Single(x => x.IsSecret) is { Value: "rotated_secret", SecretVersion: 2 },
            "A rotated secret must return its saved value and version; ordinary values must remain exact.");
        Check(catalog.FindRevision(revision.Id) == revision && saved.CurrentRevisionId == revision.Id && operations.Read().Length == 0,
            "Saving intent must not publish a revision, queue Docker work, or rewrite the current immutable revision.");
        Check(secrets.Reveal(created.Id, "TOKEN", 1) == "original_secret" && secrets.Reveal(created.Id, "TOKEN", 2) == "rotated_secret",
            "Both the current definition secret and the retained revision secret must remain resolvable.");
        var activeSecretsPath = Path.Combine(root, options.RootDirectory, "secrets.json");
        var unchangedLedger = File.ReadAllBytes(activeSecretsPath);
        try
        {
            await manager.UpdateAsync(created.Id, request with
            {
                ExpectedUpdatedAt = saved.UpdatedAt, ContainerPort = -1,
                Configuration = [new("TOKEN", "discarded", true), new("SECOND", "discarded", true)]
            }, default);
            throw new InvalidOperationException("Invalid ports must reject the entire draft.");
        }
        catch (ApplicationDeploymentException) { }
        Check(!secrets.Has(created.Id, "TOKEN", 3) && !secrets.Has(created.Id, "SECOND", 1)
            && unchangedLedger.SequenceEqual(File.ReadAllBytes(activeSecretsPath)) && !Directory.EnumerateFiles(Path.GetDirectoryName(activeSecretsPath)!, "*.stage").Any(),
            "Late validation failure must not publish any part of the credential batch.");
        http.DefaultRequestHeaders.Add("X-Other-Workspace", "1");
        using (var foreign = await http.PutAsJsonAsync(route, request, RelaxKonOsJsonOptions.Default))
        {
            var body = await foreign.Content.ReadAsStringAsync();
            Check(foreign.StatusCode == HttpStatusCode.Conflict && body.Contains(ApplicationDeploymentProblemCodes.IdempotencyConflict)
                && !body.Contains("rotated_secret") && foreign.Headers.CacheControl?.NoStore == true,
                "Another workspace replayed a definition or received secret values.");
        }
        http.DefaultRequestHeaders.Remove("X-Other-Workspace");
        http.DefaultRequestHeaders.Add("X-Log-Read", "1");
        using (var replay = await http.PutAsJsonAsync(route, request, RelaxKonOsJsonOptions.Default))
        {
            var replayed = await replay.Content.ReadFromJsonAsync<ApplicationDto>(RelaxKonOsJsonOptions.Default);
            Check(replay.IsSuccessStatusCode && replayed!.UpdatedAt == saved.UpdatedAt && replayed.Configuration.Single(x => x.IsSecret).SecretVersion == 2,
                "A repeated key must return the original response without rotating or updating again.");
        }
        http.DefaultRequestHeaders.Remove("X-Log-Read");
        Console.WriteLine("PASS update replay conflicts across workspaces and succeeds for a second device in the same workspace.");
        foreach (var (target, draft) in new[]
        {
            (route, request with { Name = "different" }),
            (ApplicationDeploymentApiRoutes.Application(Guid.NewGuid()), request)
        })
        {
            using var changed = await http.PutAsJsonAsync(target, draft, RelaxKonOsJsonOptions.Default);
            var body = await changed.Content.ReadAsStringAsync();
            Check(changed.StatusCode == HttpStatusCode.Conflict && body.Contains(ApplicationDeploymentProblemCodes.IdempotencyConflict)
                && !body.Contains("rotated_secret"), "An update key cannot replay another application or draft.");
        }
        http.DefaultRequestHeaders.Remove("Idempotency-Key"); http.DefaultRequestHeaders.Add("Idempotency-Key", "stale-save");
        using (var conflict = await http.PutAsJsonAsync(route, request, RelaxKonOsJsonOptions.Default))
            Check(conflict.StatusCode == HttpStatusCode.Conflict && (await conflict.Content.ReadAsStringAsync()).Contains(ApplicationDeploymentProblemCodes.DefinitionConflict),
                "A new key with a stale definition version must return a stable conflict.");
        Check(!secrets.Has(created.Id, "TOKEN", 3), "A known stale draft must be rejected before secret rotation.");
        Check(catalog.Find(created.Id)!.UpdatedAt == saved.UpdatedAt && catalog.Find(created.Id)!.Name == "renamed", "A stale save must not overwrite intent.");
        var retained = new ApplicationDeploymentCatalogStore(environment, options);
        Check(retained.Find(created.Id)!.UpdatedAt == saved.UpdatedAt && retained.FindRevision(revision.Id)!.CatalogTemplateVersion == "1.0.0",
            "Definition version and immutable catalog identity must survive reopening the real store.");
        var ledger = File.ReadAllText(Path.Combine(root, options.RootDirectory, "catalog.json"));
        Check(!ledger.Contains("rotated_secret") && !ledger.Contains("original_secret"), "The real idempotency ledger must never contain secret bodies.");
        var unchanged = await manager.UpdateAsync(created.Id, request with { ExpectedUpdatedAt = saved.UpdatedAt, Configuration = saved.Configuration }, CancellationToken.None);
        Check(unchanged.Configuration.Single(x => x.IsSecret) is { Value: null, SecretVersion: 2 }
            && manager.ReadReceipt(unchanged).Configuration.Single(x => x.IsSecret).Value == "rotated_secret",
            "Saving a displayed secret without changes must preserve its value and version.");
        saved = unchanged;
        operations.Create(created.Id, saved.Name, DeploymentOperationKind.Deploy, "fixture", "active-fixture", ApplicationDeploymentValidation.Reference("active"), out _);
        http.DefaultRequestHeaders.Remove("Idempotency-Key"); http.DefaultRequestHeaders.Add("Idempotency-Key", "blocked-save");
        using (var blocked = await http.PutAsJsonAsync(route, request with { ExpectedUpdatedAt = saved.UpdatedAt }, RelaxKonOsJsonOptions.Default))
            Check(blocked.StatusCode == HttpStatusCode.Conflict && (await blocked.Content.ReadAsStringAsync()).Contains(ApplicationDeploymentProblemCodes.ResourceConflict),
                "An active application operation must block definition replacement.");
        Check(((DefinitionReadEngine)(object)engine).Calls.All(call => call == nameof(IDockerEngineService.ListContainersAsync)), "Definition verification must not execute Docker actions.");
        var readEngine = (DefinitionReadEngine)(object)engine;
        foreach (var problem in new[] { "docker.not_installed", "docker.permission_denied", "docker.unavailable" })
        {
            readEngine.ReadProblem = problem;
            using var response = await http.GetAsync(ApplicationDeploymentApiRoutes.Applications);
            var applications = await response.Content.ReadFromJsonAsync<ApplicationDto[]>(RelaxKonOsJsonOptions.Default);
            Check(response.IsSuccessStatusCode && applications!.Length == 3 && applications.Single(x => x.Id == created.Id).ActualState == ApplicationActualState.Unknown,
                "Docker read failure must preserve definitions with unknown observed state instead of returning HTTP 500: " + problem);
        }
        readEngine.ReadProblem = null;
        readEngine.OnList = () =>
        {
            readEngine.EngineId = Guid.NewGuid().ToString();
            return Task.FromResult<IReadOnlyList<DockerContainerDto>>([]);
        };
        var switched = await http.GetFromJsonAsync<ApplicationDeploymentSnapshotDto>(route, RelaxKonOsJsonOptions.Default);
        Check(switched!.Application is { ActualState: ApplicationActualState.Unknown, DriftProblemCode: null },
            "A foreign empty inventory must not be treated as a missing container.");
        readEngine.OnList = null;
        Console.WriteLine("PASS deployment empty inventory on replaced engine withheld without missing-container drift.");
        var other = await manager.CreateAsync(new CreateApplicationRequest("other-app", ApplicationSourceKind.Image, ApplicationWorkloadKind.Worker,
            ApplicationReadinessLevel.Process, HealthCheckPath: null, Configuration: [new("OTHER", "other_1", true)]), "definition-test", default);
        for (var index = 2; index <= 4; index++) secrets.Set(other.Id, "OTHER", "other_" + index);
        catalog.Update(other.Id, before => before with { Configuration = [new("OTHER", true, 4, null)] });
        var otherRecord = catalog.Find(other.Id)!;
        var otherRevision = catalog.AddRevision(revision with
        {
            Id = Guid.NewGuid(), ApplicationId = other.Id, Number = 0, WorkloadKind = ApplicationWorkloadKind.Worker,
            ReadinessLevel = ApplicationReadinessLevel.Process, HealthCheckPath = null, HostPort = null, SiteId = null,
            Volumes = [], Limits = otherRecord.Limits, Configuration = otherRecord.Configuration, CatalogTemplateId = null, CatalogTemplateVersion = null,
        }, out _);
        for (var index = 5; index <= 9; index++) secrets.Set(other.Id, "OTHER", "other_" + index);
        for (var index = 3; index <= 6; index++) secrets.Set(created.Id, "TOKEN", "rotated_" + index);
        Check(secrets.Has(created.Id, "TOKEN", 1) && secrets.Has(created.Id, "TOKEN", 2) && secrets.Has(created.Id, "TOKEN", 6)
            && !secrets.Has(created.Id, "TOKEN", 3), "Multiple rotations must retain the immutable revision and definition versions while pruning unreferenced old values.");
        Check(secrets.Reveal(other.Id, "OTHER", 4) == "other_4" && secrets.Version(other.Id, "OTHER") == 9 && catalog.FindRevision(otherRevision.Id) is not null,
            "Rotating one application's secret must not prune another application's pinned secret version.");
        var reopenedSecrets = new ApplicationDeploymentSecretStore(environment, options, DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(root, "keys"))), catalog);
        Check(reopenedSecrets.Reveal(created.Id, "TOKEN", 1) == "original_secret" && reopenedSecrets.Reveal(other.Id, "OTHER", 4) == "other_4",
            "Pinned encrypted secret versions must survive reopening the actual protected store.");
        if (desktopRunner is not null && archive is not null)
        {
            Check(Path.GetFileName(archive) == "relaxkonos.application-deployments.roapp", "Supply the official Application Deployments archive.");
            await EventAlertChecks.RunDesktopPackageAsync(desktopRunner, archive, "RK_TEST_DEPLOYMENTS_PORT", new Uri(address).Port);
            Check(readEngine.Calls.All(call => call == nameof(IDockerEngineService.ListContainersAsync)),
                "The read-only packaged workspace must not execute Docker actions.");
        }
        // The first create has committed and is inspecting Docker. The next one is authorized but still queued.
        using var second = new HttpClient { BaseAddress = http.BaseAddress, Timeout = http.Timeout };
        second.DefaultRequestHeaders.Add("X-Test-Role", "controller");
        second.DefaultRequestHeaders.Add("Idempotency-Key", "queued-create");
        http.DefaultRequestHeaders.Remove("Idempotency-Key"); http.DefaultRequestHeaders.Add("Idempotency-Key", "committed-create");
        var inspecting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource<IReadOnlyList<DockerContainerDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
        readEngine.OnList = () => { inspecting.TrySetResult(); return resume.Task; };
        var draftCreate = new CreateApplicationRequest("handoff-app", ApplicationSourceKind.Image,
            ApplicationWorkloadKind.Worker, ApplicationReadinessLevel.Process, Configuration: [new("KEY", "handoff-value", true)]);
        var committed = http.PostAsJsonAsync(ApplicationDeploymentApiRoutes.Applications, draftCreate, RelaxKonOsJsonOptions.Default);
        await inspecting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var waiting = second.PostAsJsonAsync(ApplicationDeploymentApiRoutes.Applications,
            draftCreate with { Name = "queued-app" }, RelaxKonOsJsonOptions.Default);
        await queued.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Volatile.Write(ref hasControl, false);
        resume.SetResult([]);
        foreach (var pending in new[] { committed, waiting })
        {
            using var response = await pending;
            Check(response.StatusCode == HttpStatusCode.Forbidden && response.Headers.CacheControl?.NoStore == true
                && !(await response.Content.ReadAsStringAsync()).Contains("handoff-value"), "Lost control must withhold receipts.");
        }
        var prior = catalog.FindByName("handoff-app")!;
        Check(prior is not null && catalog.FindByName("queued-app") is null, "Only the committed create can survive handoff.");
        readEngine.OnList = null;
        Volatile.Write(ref hasControl, true);
        using var retried = await http.PostAsJsonAsync(ApplicationDeploymentApiRoutes.Applications, draftCreate, RelaxKonOsJsonOptions.Default);
        var resultDto = await retried.Content.ReadFromJsonAsync<ApplicationDto>(RelaxKonOsJsonOptions.Default);
        Check(retried.IsSuccessStatusCode && resultDto!.Id == prior!.Id && retried.Headers.CacheControl?.NoStore == true
            && resultDto.Configuration.Single().Value == "handoff-value", "The new controller must recover the exact committed receipt.");
        Console.WriteLine("PASS control handoff during inspection denies queued create and withholds committed response, then exact replay.");
        var pendingDraft = draftCreate with { Name = "interrupted-app" };
        var listingCancelled = new CancellationToken(canceled: true);
        readEngine.OnList = () => Task.FromCanceled<IReadOnlyList<DockerContainerDto>>(listingCancelled);
        http.DefaultRequestHeaders.Remove("Idempotency-Key"); http.DefaultRequestHeaders.Add("Idempotency-Key", "interrupted-create");
        using var interrupted = await http.PostAsJsonAsync(ApplicationDeploymentApiRoutes.Applications, pendingDraft, RelaxKonOsJsonOptions.Default);
        var interruptedRecord = catalog.FindByName(pendingDraft.Name)!;
        Check(interruptedRecord is not null && secrets.Has(interruptedRecord.Id, "KEY", 1),
            "Cancelled observation must never delete a committed application's secret.");
        Check(interrupted.IsSuccessStatusCode, "Cancelled observation must not erase a committed create receipt.");
        var interruptedDto = await interrupted.Content.ReadFromJsonAsync<ApplicationDto>(RelaxKonOsJsonOptions.Default);
        Check(interruptedDto!.ActualState == ApplicationActualState.Unknown, "Cancelled observation cannot claim a running or stopped container.");
        var edit = new UpdateApplicationRequest("interrupted-saved", pendingDraft.WorkloadKind, pendingDraft.ReadinessLevel,
            interruptedDto.UpdatedAt, Configuration: [new("KEY", "saved-after-cancel", true)]);
        var updateRoute = ApplicationDeploymentApiRoutes.Application(interruptedDto.Id);
        http.DefaultRequestHeaders.Remove("Idempotency-Key"); http.DefaultRequestHeaders.Add("Idempotency-Key", "interrupted-update");
        using var rotated = await http.PutAsJsonAsync(updateRoute, edit, RelaxKonOsJsonOptions.Default);
        Check(rotated.IsSuccessStatusCode, "Cancelled observation must not erase a committed update receipt.");
        readEngine.OnList = null;
        using var savedAgain = await http.PutAsJsonAsync(updateRoute, edit, RelaxKonOsJsonOptions.Default);
        var repeated = await savedAgain.Content.ReadFromJsonAsync<ApplicationDto>(RelaxKonOsJsonOptions.Default);
        Check(savedAgain.IsSuccessStatusCode && repeated!.Configuration.Single() is { Value: "saved-after-cancel", SecretVersion: 2 }
            && repeated.ActualState == ApplicationActualState.Unknown && !secrets.Has(interruptedDto.Id, "KEY", 3),
            "Replaying an interrupted update must preserve its original secret version and observation.");
        var secretPath = Path.Combine(root, options.RootDirectory, "secrets.json");
        var beforeInvalid = File.ReadAllBytes(secretPath);
        http.DefaultRequestHeaders.Remove("Idempotency-Key"); http.DefaultRequestHeaders.Add("Idempotency-Key", "invalid-create");
        using var invalid = await http.PostAsJsonAsync(ApplicationDeploymentApiRoutes.Applications,
            pendingDraft with { Name = "invalid-app", ContainerPort = 0 }, RelaxKonOsJsonOptions.Default);
        Check(invalid.StatusCode == HttpStatusCode.BadRequest && beforeInvalid.SequenceEqual(File.ReadAllBytes(secretPath)),
            "An invalid draft must leave no orphaned secret.");
        Console.WriteLine("PASS cancelled observation keeps committed secrets and receipts, invalid creation cleans provisional entries.");
        for (var i = 3; i <= 8; i++) secrets.Set(interruptedDto.Id, "KEY", "later-" + i);
        http.DefaultRequestHeaders.Remove("Idempotency-Key"); http.DefaultRequestHeaders.Add("Idempotency-Key", "interrupted-create");
        using var replayCreate = await http.PostAsJsonAsync(ApplicationDeploymentApiRoutes.Applications, pendingDraft, RelaxKonOsJsonOptions.Default);
        var firstVersion = await replayCreate.Content.ReadFromJsonAsync<ApplicationDto>(RelaxKonOsJsonOptions.Default);
        Check(replayCreate.IsSuccessStatusCode && firstVersion!.Id == interruptedDto.Id && firstVersion.Name == "interrupted-app"
            && firstVersion.Configuration.Single() is { Value: "handoff-value", SecretVersion: 1 },
            "A retained receipt must keep the referenced version after subsequent edits and rotations.");

        var statePath = Path.Combine(root, options.RootDirectory, "catalog.json");
        var state = JsonNode.Parse(File.ReadAllText(statePath))!.AsObject();
        var receipts = state["receipts"]!.AsArray();
        var damaged = Path.Combine(root, "damaged");
        var damagedPath = Path.Combine(damaged, options.RootDirectory, "catalog.json");
        Directory.CreateDirectory(Path.GetDirectoryName(damagedPath)!);
        void RejectCorruptCatalog()
        {
            File.WriteAllText(damagedPath, state.ToJsonString());
            var corrupt = new ApplicationDeploymentCatalogStore(new TestHostEnvironment(damaged), options);
            try { corrupt.ReadApplications(); }
            catch (ApplicationDeploymentException error) when (error.ProblemCode == ApplicationDeploymentProblemCodes.StoreUnavailable) { return; }
            throw new InvalidOperationException("Catalog with invalid receipts was accepted.");
        }
        receipts.Add(receipts[0]!.DeepClone());
        RejectCorruptCatalog();
        receipts.RemoveAt(receipts.Count - 1);
        receipts[0]!["application"]!["configuration"]![0]!["value"] = "unexpected";
        RejectCorruptCatalog();
        state.Remove("receipts");
        RejectCorruptCatalog();
        Console.WriteLine("PASS exact receipt through six rotations and rejection of duplicate, unmasked and missing receipts.");
        await logChecks.VerifyAsync(http.BaseAddress, catalog, created.Id);
        var reboundId = new string('e', 64);
        readEngine.OnList = () =>
        {
            catalog.BindRuntime(created.Id, ApplicationDeploymentValidation.ContainerName(created.Id), reboundId, ApplicationDesiredState.Running);
            return Task.FromResult<IReadOnlyList<DockerContainerDto>>([]);
        };
        var rebound = await http.GetFromJsonAsync<ApplicationDeploymentSnapshotDto>(route, RelaxKonOsJsonOptions.Default);
        Check(rebound!.Application is { ActualState: ApplicationActualState.Unknown, DriftProblemCode: null }
            && rebound.Application.ContainerId == reboundId, "Previous inventory crossed a runtime rebind.");
        Console.WriteLine("PASS deployment rebind during list returned the new definition without stale runtime evidence.");
        var start = readEngine.Calls.Count;
        readEngine.OnList = () =>
        {
            logChecks.RevokeRegular();
            return Task.FromResult<IReadOnlyList<DockerContainerDto>>([new(new string('f', 64),
                ApplicationDeploymentValidation.ContainerName(created.Id), "fixture", "running", "running")]);
        };
        using var revoked = await http.GetAsync(route);
        Check(revoked.StatusCode == HttpStatusCode.Forbidden &&
            readEngine.Calls.Skip(start).SequenceEqual([nameof(IDockerEngineService.ListContainersAsync)]),
            "Access revoked during listing must prevent further container inspection.");
        Console.WriteLine("PASS session revoked during deployment listing, HTTP 403 and zero subsequent inspections.");
        await app.StopAsync();
        Console.WriteLine("BP16 definition contract, HTTP authorization, replay, conflict, exact fields, secret retention, and immutable revision checks passed.");
    }

    private static void Check(bool condition, string message) => TestAssert.Assert(condition, message);
}

public class DefinitionReadEngine : DispatchProxy
{
    internal string EngineId { get; set; } = "fixture-engine";
    internal static ApplicationContainerObservation Observation(IDockerEngineService engine) =>
        new(new DeploymentObservationEngine(_ => Task.FromResult(("fixture", (engine as DefinitionReadEngine)?.EngineId ?? "engine")),
            endpoint => endpoint == "fixture" ? engine : throw new InvalidOperationException()));
    public List<string> Calls { get; } = [];
    public string? ReadProblem { get; set; }
    public Func<Task<IReadOnlyList<DockerContainerDto>>>? OnList { get; set; }
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        Calls.Add(targetMethod!.Name);
        if (targetMethod.Name == nameof(IDockerEngineService.ListContainersAsync) && ReadProblem is { } problem)
            throw new DockerReadException(problem);
        return targetMethod.Name == nameof(IDockerEngineService.ListContainersAsync)
            ? OnList?.Invoke() ?? Task.FromResult<IReadOnlyList<DockerContainerDto>>([])
            : throw new NotSupportedException("Docker writes are outside the definition fixture.");
    }
}
