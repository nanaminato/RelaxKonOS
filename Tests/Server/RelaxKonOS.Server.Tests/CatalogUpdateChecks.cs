using RelaxKonOS.ServerModule.Docker.Contracts;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Storage;

internal static class CatalogUpdateChecks
{
    private static readonly RelaxKonOS.Server.Stateless.BusinessRemovalScope DeleteScope =
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
    internal static void VerifyGeneratedFixtures(string directory)
    {
        var releases = ApplicationCatalog.Load(directory);
        var webDb = releases.Single(release => release.Id == "fixture-web-db");
        var plan = webDb.CompileTopology(Guid.NewGuid(), 18083);
        Check(plan.WebService == "web" && plan.Services.Count == 2
            && plan.Services.Single(service => service.Id == "db").Volumes is [{ Name: "db-data", Path: "/var/lib/postgresql/data" }],
            "The generated PostgreSQL release must compile as the two-service acceptance plan.");
        var ntfy = releases.Where(release => release.Id == "fixture-ntfy").OrderBy(release => release.Version, StringComparer.Ordinal).ToArray();
        Check(ntfy.Length == 2 && ntfy[0].Version == "2.37.0" && ntfy[1].Version == "2.37.2"
            && ntfy[1].UpgradeFrom is [{ Version: "2.37.0" } edge] && edge.ImageReference == ntfy[0].ImageReference
            && ntfy[0].Volumes.SequenceEqual(ntfy[1].Volumes)
            && ntfy[0].ImageReference != ntfy[1].ImageReference,
            "Generated ntfy releases must bind the exact compatible predecessor with the same volume contract.");
        Console.WriteLine("Generated acceptance manifests loaded through the production catalog reader.");
    }

    public static async Task RunAsync(string? retainedFixture = null, bool liveRemoval = false)
    {
        RetainedVolumeChecks.CheckDetachedMounts();
        var root = Path.Combine(Path.GetTempPath(), "relaxkonos-catalog-update-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try { await VerifyAsync(root, retainedFixture, liveRemoval); }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static async Task VerifyAsync(string root, string? retainedFixture, bool liveRemoval)
    {
        var id = new string('d', 64);
        Check(DockerContainerCreation.FromOutput(id + "\r\n") is { Success: true, ContainerId: var createdId } && createdId == id,
            "Docker create must return one full ID.");
        foreach (var bad in new[] { "", id[..12], id + "\n" + id, "warning\n" + id, id.ToUpperInvariant(), " " + id })
            Check(DockerContainerCreation.FromOutput(bad) is { Success: false, OutcomeUnknown: true, ContainerId: null },
                "An ambiguous create receipt must never select a container.");
        DeploymentVolumeRecoveryChecks.Run();
        DeploymentSiteRecoveryChecks.Run();
        DeploymentSecretPublicationChecks.Run(Path.Combine(root, "publication"));
        DeploymentSecretRecoveryChecks.Run(root);
        VerifyManifestDirectory(root);
        VerifyTopologyManifest();
        VerifyComposeCapability();
        await VerifyEngineBoundariesAsync();
        await VerifyManagedComposeRecoveryAsync(Path.Combine(root, "compose-recovery"));
        var environment = new TestHostEnvironment(root);
        var options = new ApplicationDeploymentOptions();
        var catalog = new ApplicationDeploymentCatalogStore(environment, options);
        var secrets = new ApplicationDeploymentSecretStore(environment, options, DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(root, "keys"))), catalog);
        var operations = new ApplicationDeploymentOperationStore(environment, options);
        var engine = DispatchProxy.Create<IDockerEngineService, CatalogUpdateEngine>();
        var controlled = (CatalogUpdateEngine)(object)engine;
        var clients = new FixtureHttpClientFactory([]);
        var runtime = new ApplicationDeploymentRuntime(engine, options, clients, NullLogger<ApplicationDeploymentRuntime>.Instance);
        var inventory = new CatalogComposeInventory(controlled);
        var manager = new ApplicationDeploymentManager(catalog, secrets, operations, runtime, DefinitionReadEngine.Observation(engine), options,
            new ApplicationDeploymentImageTagCatalog(clients, NullLogger<ApplicationDeploymentImageTagCatalog>.Instance))
            { OpenRemovalInventory = inventory.OpenAsync, OpenUninstallInventory = inventory.OpenSystem };
        var target = ApplicationCatalog.Require("upgrade-fixture", "1.0.0");
        Check(!(target with { UpgradeFrom = [new("0.9.0", target.ImageReference.Replace("registry.example", "mirror.example"))] }).IsValid(),
            "A different repository name for the same digest cannot be declared as an upgrade source.");
        var bound = target.Bind(new InstallCatalogApplicationRequest(target.Id, target.Version, "new-site", 8088, [], true));
        Check(bound.Definition.HostPort == 8088 && bound.Definition.BindAddress == "127.0.0.1" && bound.Definition.ContainerPort == 80,
            "Catalog install must bind the explicitly selected host port for real HTTP readiness.");
        Expect(() => target.Bind(new(target.Id, target.Version, "new-site", 0, [], true)), ApplicationDeploymentProblemCodes.CatalogFieldInvalid);
        var oldInstall = """{"templateId":"personal-site","templateVersion":"1.0.0","name":"new-site","fields":[],"confirmed":true}""";
        try { JsonSerializer.Deserialize<InstallCatalogApplicationRequest>(oldInstall, RelaxKonOsJsonOptions.Default); throw new Exception("Versionless host port install accepted."); }
        catch (JsonException) { }
        var app = await manager.CreateAsync(new("upgrade-site", ApplicationSourceKind.Image, ContainerPort: 80, HostPort: 9080,
            Limits: new(2, 1024L * 1024 * 1024 + 1, 1024), Volumes: target.Volumes,
            Configuration: [new("TEXT", " custom=value "), new("TOKEN", "hidden_value", true)], SiteId: "Site01"), "catalog-test", default, target);
        catalog.Update(app.Id, before => before with { CatalogTemplateVersion = "0.9.0" });
        var before = catalog.Find(app.Id)!;
        var oldRevision = catalog.AddRevision(new(Guid.NewGuid(), app.Id, 0, before.SourceKind, "1.0",
            ApplicationDeploymentValidation.Reference("old-input"), target.UpgradeFrom!.Single().ImageReference, "sha256:" + new string('c', 64), "linux/amd64", null,
            before.WorkloadKind, before.ReadinessLevel, before.HealthCheckPath, "image default", [], before.ContainerPort,
            before.HostPort, before.BindAddress, before.Limits, before.Volumes, before.Configuration, before.SiteId, before.OwnerReference,
            DateTimeOffset.UtcNow, target.Id, "0.9.0"), out _);
        catalog.Activate(app.Id, oldRevision.Id, DateTimeOffset.Parse("2026-10-01T00:00:00.1234567+00:00"));
        before = catalog.Find(app.Id)!;
        await DeploymentRemovalChecks.RunAsync(Path.Combine(root, "delete-checks"), before, oldRevision);
        var preview = manager.CatalogUpdatePreview(app.Id, target.Version);
        Check(preview.Blockers.Count == 0 && preview.ExpectedUpdatedAt == before.UpdatedAt && preview.ExpectedRevisionId == oldRevision.Id,
            "A preview must bind exact definition ticks and current revision.");
        Check(preview.CurrentTemplateVersion == "0.9.0" && preview.Target.Version == "1.0.0" && preview.CurrentImageReference == oldRevision.ImageReference && preview.TargetImageReference == target.ImageReference,
            "Diff must expose the exact target image and the verified predecessor, even when the predecessor is no longer listed.");
        Check(ApplicationCatalogUpdates.Preview(before, oldRevision, target with { UpgradeFrom = null }, false)
            .Blockers.Contains(ApplicationDeploymentProblemCodes.CatalogUpdateSourceUnverified),
            "An undeclared predecessor must block an upgrade.");
        Check(ApplicationCatalogUpdates.Preview(before, oldRevision with { ImageReference = target.ImageReference }, target, false)
            .Blockers.Contains(ApplicationDeploymentProblemCodes.CatalogUpdateSourceUnverified),
            "A different image under the same source version cannot satisfy the declaration.");
        Check(catalog.Find(app.Id) == before && operations.Read().Length == 0 && !JsonSerializer.Serialize(preview).Contains("hidden_value"),
            "Preview and catalog refresh must not mutate the instance or expose secret values.");
        Check(ApplicationCatalogUpdates.Preview(before with { ContainerPort = 8080 }, oldRevision, target, false).Blockers.Contains(ApplicationDeploymentProblemCodes.CatalogUpdateDefinitionIncompatible),
            "Changed listening ports must require explicit definition editing.");
        Check(ApplicationCatalogUpdates.Preview(before with { Volumes = [] }, oldRevision, target, false).Blockers.Contains(ApplicationDeploymentProblemCodes.CatalogUpdateDefinitionIncompatible),
            "Missing data mounts cannot be recreated silently.");
        var withSecret = ApplicationCatalog.Require("file-service", "1.0.0");
        Check(ApplicationCatalogUpdates.Preview(before with { CatalogTemplateId = withSecret.Id, Volumes = [.. withSecret.Volumes.Select(v => new ApplicationVolumeRecord(v.Name, v.ContainerPath, v.ReadOnly))] }, oldRevision, withSecret, false)
            .Blockers.Contains(ApplicationDeploymentProblemCodes.CatalogUpdateDefinitionIncompatible), "New required secrets cannot be generated or exposed by updating a template.");
        Check(ApplicationCatalogUpdates.Preview(before with { Limits = new(0.5, 64L * 1024 * 1024, 10) }, oldRevision, target, false).Blockers.Contains(ApplicationDeploymentProblemCodes.CatalogUpdateDefinitionIncompatible),
            "Minimum resource changes must be reviewed explicitly.");
        Check(ApplicationCatalogUpdates.Preview(before with { CatalogTemplateVersion = target.Version }, oldRevision, target, false).Blockers.Contains(ApplicationDeploymentProblemCodes.CatalogUpdateAlreadyCurrent),
            "A current template must not create a phantom update.");
        var request = new UpdateCatalogApplicationRequest(target.Id, target.Version, before.UpdatedAt, oldRevision.Id, "0.9.0", target.ImageReference, true);
        var json = JsonSerializer.SerializeToNode(request, RelaxKonOsJsonOptions.Default)!.AsObject();
        json.Remove("expectedRevisionId");
        try { JsonSerializer.Deserialize<UpdateCatalogApplicationRequest>(json.ToJsonString(), RelaxKonOsJsonOptions.Default); throw new Exception("Missing revision baseline accepted."); }
        catch (JsonException) { }
        json = JsonSerializer.SerializeToNode(request, RelaxKonOsJsonOptions.Default)!.AsObject();
        json.Remove("expectedTargetImageReference");
        try { JsonSerializer.Deserialize<UpdateCatalogApplicationRequest>(json.ToJsonString(), RelaxKonOsJsonOptions.Default); throw new Exception("Missing target image accepted."); }
        catch (JsonException) { }
        Expect(() => ApplicationCatalogUpdates.Validate(before, oldRevision, request with { ExpectedUpdatedAt = before.UpdatedAt.AddTicks(1) }), ApplicationDeploymentProblemCodes.DefinitionConflict);
        Expect(() => ApplicationCatalogUpdates.Validate(before, oldRevision, request with { ExpectedRevisionId = Guid.NewGuid() }), ApplicationDeploymentProblemCodes.DefinitionConflict);
        Expect(() => ApplicationCatalogUpdates.Validate(before, oldRevision, request with { TemplateVersion = "2.0.0" }), ApplicationDeploymentProblemCodes.CatalogTemplateVersionUnavailable);
        Expect(() => ApplicationCatalogUpdates.Validate(before, oldRevision, request with { Confirmed = false }), ApplicationDeploymentProblemCodes.ConfirmationRequired);
        Expect(() => ApplicationCatalogUpdates.Validate(before, oldRevision, request with { ExpectedTargetImageReference = oldRevision.ImageReference }),
            ApplicationDeploymentProblemCodes.DefinitionConflict);

        var logs = new ApplicationDeploymentLiveLogs();
        var compose = new FakeComposeService();
        using var docker = DockerChecks.NewStackCoordinator(Path.Combine(root, "compose-install"), compose, new TestApplicationLifetime(), 4);
        await docker.StartAsync(default);
        var dispatch = new ApplicationManagedComposeDispatch(operations, docker);
        var install = new ApplicationManagedComposeInstall(catalog, secrets, runtime, dispatch, options) { OpenInventory = inventory.OpenAsync };
        var service = new ApplicationDeploymentService(catalog, secrets, new(environment, options, NullLogger<ApplicationDeploymentStagingStore>.Instance), runtime, null!, options, environment, logs, null!, NullLogger<ApplicationDeploymentService>.Instance,
            ApplicationArchiveExecution.Bundled, install) { OpenDeploymentInventory = (_, ct) => inventory.OpenAsync(ct) };
        var coordinator = new ApplicationDeploymentCoordinator(operations, catalog, service, options, logs, new TestApplicationLifetime(), new CatalogUpdateEventPublisher(), NullLogger<ApplicationDeploymentCoordinator>.Instance, dispatch);
        await coordinator.StartAsync(default);
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root });
        builder.Logging.ClearProviders(); builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ProgressTestAuthentication>("test", config => config.ClaimsIssuer = DeleteScope.UserId.ToString());
        builder.Services.AddAuthorization(p => {
            p.AddPolicy(ApplicationDeploymentEndpoints.ReadPolicy, x => x.RequireRole("controller", "reader"));
            p.AddPolicy(ApplicationDeploymentEndpoints.ManagePolicy, x => x.RequireRole("controller"));
        });
        builder.Services.AddSingleton<IServerModeResolver, ProgressTestMode>();
        builder.Services.AddSingleton(options); builder.Services.AddSingleton(manager); builder.Services.AddSingleton(coordinator);
        builder.Services.AddSingleton(dispatch);
        builder.Services.AddSingleton(catalog);
        builder.Services.AddSingleton<ApplicationDeploymentDefinitionMutationStore>(); builder.Services.AddSingleton<ApplicationDeploymentStagingStore>();
        builder.Services.AddSingleton<IFileService>(_ => throw new NotSupportedException());
        var users = new InMemoryUserRepository();
        users.Add(new() { Id = DeleteScope.UserId, SecurityVersion = 1 });
        builder.Services.AddSingleton<IUserRepository>(users);
        new DeploymentLogChecks().Configure(builder.Services, users);
        builder.Services.AddHttpContextAccessor();
        var composeLeases = new TestResidentBackgroundLeases();
        builder.Services.AddSingleton<IDockerComposeService>(compose);
        builder.Services.AddSingleton<IResidentModuleWorkLeaseSource>(composeLeases);
        await using var host = builder.Build();
        inventory.Map(host);
        host.UseAuthentication();
        DeploymentRuntimeLiveChecks.AttachScope(host, DeleteScope.WorkspaceId, DeleteScope.UserId);
        host.UseAuthorization(); host.MapApplicationDeploymentEndpoints(); await host.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single()) };
        var route = ApplicationDeploymentApiRoutes.CatalogUpdate(app.Id);
        var topologyRoute = ApplicationDeploymentApiRoutes.Catalog + "/fixture-web-db-plan/1.0.0/topology?hostPort=18083";
        using (var denied = await http.GetAsync(topologyRoute))
            Check(denied.StatusCode == HttpStatusCode.Unauthorized && composeLeases.Acquired == 0,
                "An unauthorized topology read must not admit Compose parser work.");
        using (var denied = await http.GetAsync(route + "?templateVersion=1.0.0")) Check(denied.StatusCode == HttpStatusCode.Unauthorized, "Preview requires authentication.");
        http.DefaultRequestHeaders.Add("X-Test-Role", "reader");
        using (var topology = await http.GetAsync(topologyRoute))
        {
            var reply = await topology.Content.ReadFromJsonAsync<CatalogApplicationTopologyDto>(RelaxKonOsJsonOptions.Default);
            Check(topology.IsSuccessStatusCode && reply is { BindAddress: "127.0.0.1", HostPort: 18083, WebService: "web", Services.Count: 2 }
                && compose.ManagedPreview is { HostPort: 18083 } && composeLeases.Acquired == 1 && operations.Read().Length == 0,
                "The topology route passes a typed plan to Compose and returns public topology without allocating an operation.");
        }
        compose.OnManagedPreview = () =>
        {
            var current = host.Services.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>().HttpContext!;
            current.User = new System.Security.Claims.ClaimsPrincipal(current.User);
        };
        using (var swapped = await http.GetAsync(topologyRoute))
            Check(swapped.StatusCode == HttpStatusCode.Forbidden && swapped.Headers.CacheControl?.NoStore == true
                && (await swapped.Content.ReadAsByteArrayAsync()).Length == 0 && composeLeases.Active == 0,
                "A replaced principal received topology or leaked the parser lease.");
        compose.OnManagedPreview = null;
        Console.WriteLine("PASS topology suppressed before serialization on principal replacement; lease released.");
        var detail = $"{ApplicationDeploymentApiRoutes.Catalog}/{target.Id}/{target.Version}";
        using (var release = await http.GetAsync(detail))
            Check((await release.Content.ReadFromJsonAsync<ApplicationCatalogTemplateDto>(RelaxKonOsJsonOptions.Default))?.Version == target.Version,
                "Catalogue detail must select the exact published release.");
        using (var missingVersion = await http.GetAsync($"{ApplicationDeploymentApiRoutes.Catalog}/{target.Id}"))
            Check(missingVersion.StatusCode == HttpStatusCode.NotFound, "The versionless catalogue route must not remain registered.");
        using (var denied = await http.PostAsJsonAsync(ApplicationDeploymentApiRoutes.Catalog + "/install",
            new InstallCatalogApplicationRequest(target.Id, target.Version, "denied-site", 8088, [], true), RelaxKonOsJsonOptions.Default))
            Check(denied.StatusCode == HttpStatusCode.Forbidden && catalog.FindByName("denied-site") is null && operations.Read().Length == 0,
                "A read-only caller cannot allocate an application or an operation through catalogue install.");
        using (var read = await http.GetAsync(route + "?templateVersion=1.0.0")) {
            var receipt = await read.Content.ReadFromJsonAsync<CatalogApplicationUpdatePreviewDto>(RelaxKonOsJsonOptions.Default);
            Check(read.IsSuccessStatusCode && receipt!.ExpectedUpdatedAt == before.UpdatedAt && receipt.CurrentTemplateVersion == "0.9.0", "Production GET must preserve complete baseline precision.");
        }
        using (var denied = await http.PostAsJsonAsync(route, request, RelaxKonOsJsonOptions.Default)) Check(denied.StatusCode == HttpStatusCode.Forbidden, "Reading a preview does not grant update permission.");
        http.DefaultRequestHeaders.Remove("X-Test-Role"); http.DefaultRequestHeaders.Add("X-Test-Role", "controller");
        using (var blockedInstall = new HttpRequestMessage(HttpMethod.Post, ApplicationDeploymentApiRoutes.CatalogInstall))
        {
            blockedInstall.Headers.Add("Idempotency-Key", "multi-execution-unavailable");
            blockedInstall.Content = JsonContent.Create(new InstallCatalogApplicationRequest("fixture-web-db-plan", "1.0.0",
                "unavailable-multi", 18083, [new("password", "fixture-only")], true), options: RelaxKonOsJsonOptions.Default);
            using var rejected = await http.SendAsync(blockedInstall);
            Check(rejected.StatusCode == HttpStatusCode.Conflict && catalog.FindByName("unavailable-multi") is null && operations.Read().Length == 0,
                "A preview-only release must not allocate a definition, secrets or an operation.");
        }
        using (var noKey = await http.PostAsJsonAsync(route, request, RelaxKonOsJsonOptions.Default)) Check(noKey.StatusCode == HttpStatusCode.BadRequest, "Update requires an idempotency key.");
        http.DefaultRequestHeaders.Add("Idempotency-Key", "catalog-update-test");
        using (var unconfirmed = await http.PostAsJsonAsync(route, request with { Confirmed = false }, RelaxKonOsJsonOptions.Default)) Check(unconfirmed.StatusCode == HttpStatusCode.BadRequest, "Update requires explicit confirmation.");
        using (var missingBaseline = await http.PostAsJsonAsync(ApplicationDeploymentApiRoutes.Deploy(app.Id), new { source = new { imageReference = target.ImageReference }, confirmed = true }))
            Check(missingBaseline.StatusCode == HttpStatusCode.BadRequest, "Deploy must reject the old versionless wire body.");
        using (var staleDeploy = await http.PostAsJsonAsync(ApplicationDeploymentApiRoutes.Deploy(app.Id), new DeployApplicationRequest(new(ImageReference: target.ImageReference), before.UpdatedAt.AddTicks(1), true), RelaxKonOsJsonOptions.Default))
            Check(staleDeploy.StatusCode == HttpStatusCode.Conflict && operations.Read().Length == 0, "Ordinary revision submission must atomically reject stale definition ticks before queueing.");
        using (var bypass = await http.PostAsJsonAsync(ApplicationDeploymentApiRoutes.Deploy(app.Id), new DeployApplicationRequest(new(ImageReference: target.ImageReference), before.UpdatedAt, true), RelaxKonOsJsonOptions.Default))
            Check(bypass.StatusCode == HttpStatusCode.Conflict && operations.Read().Length == 0, "Generic deployment cannot bypass the catalog upgrade gate.");
        using (LocalEngineWrites.TryBuild() ?? throw new Exception("Git admission failed before catalog update"))
        using (var busy = await http.PostAsJsonAsync(route, request, RelaxKonOsJsonOptions.Default))
            Check(busy.StatusCode == HttpStatusCode.Conflict && operations.Read().Length == 0 &&
                catalog.Find(app.Id) == before && !controlled.Started.Task.IsCompleted,
                "A conflict must leave the application and operation key untouched.");
        DeploymentOperationDto queued;
        using (var accepted = await http.PostAsJsonAsync(route, request, RelaxKonOsJsonOptions.Default)) {
            Check(accepted.StatusCode == HttpStatusCode.Accepted, "Confirmed exact update must queue a durable operation.");
            queued = (await accepted.Content.ReadFromJsonAsync<DeploymentOperationDto>(RelaxKonOsJsonOptions.Default))!;
        }
        await controlled.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        LocalEngineWriteChecks.DenyBuild();
        Console.WriteLine("PASS deployment update 409 without allocation, original key accepted, active worker blocks Git");
        Check(catalog.Find(app.Id) == before && operations.Read().Length == 1 && manager.CatalogUpdatePreview(app.Id, target.Version).Blockers.Contains(ApplicationDeploymentProblemCodes.ResourceConflict),
            "Queueing and failed preflight must not mark the template activated.");
        using (var replay = await http.PostAsJsonAsync(route, request, RelaxKonOsJsonOptions.Default)) Check((await replay.Content.ReadFromJsonAsync<DeploymentOperationDto>(RelaxKonOsJsonOptions.Default))!.OperationId == queued.OperationId, "Same key must return the original operation.");
        using (var conflict = await http.PostAsJsonAsync(route, request with { TemplateVersion = "2.0.0" }, RelaxKonOsJsonOptions.Default)) Check(conflict.StatusCode == HttpStatusCode.Conflict, "Same key with different intent must conflict.");
        controlled.Status.SetResult(new(false, "docker.unavailable", null, null, null));
        var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while (coordinator.Get(queued.OperationId)!.State is DeploymentOperationState.Queued or DeploymentOperationState.Running && DateTimeOffset.UtcNow < deadline) await Task.Delay(10);
        Check(coordinator.Get(queued.OperationId) is { State: DeploymentOperationState.Failed, TargetRevisionId: null, TargetRevisionNumber: null }
            && catalog.Find(app.Id) == before && catalog.ReadRevisions(app.Id).Length == 1,
            "A failed worker retains old binding, definition, data references and immutable revision.");
        var published = catalog.AddRevision(oldRevision with { Id = Guid.NewGuid(), Number = 0, CatalogTemplateVersion = target.Version, ImageReference = target.ImageReference }, out _);
        var creating = ApplicationDeploymentProgress.Creating(published, cancellable: true).ApplyTo(queued);
        var activating = new ApplicationDeploymentProgress(DeploymentStage.Activating).ApplyTo(creating);
        Check(activating.TargetRevisionId == published.Id && activating.TargetRevisionNumber == published.Number,
            "A later stage dropped the revision selected before creation.");
        Expect(() => ApplicationDeploymentProgress.Creating(oldRevision, true).ApplyTo(activating),
            ApplicationDeploymentProblemCodes.ResourceConflict);
        Expect(() => ApplicationDeploymentProgress.Creating(published with { ApplicationId = Guid.NewGuid() }, false).ApplyTo(queued),
            ApplicationDeploymentProblemCodes.ResourceConflict);
        catalog.Activate(app.Id, published.Id, DateTimeOffset.UtcNow);
        var activated = catalog.Find(app.Id)!;
        Check(activated.CatalogTemplateVersion == target.Version && activated.Limits == before.Limits && activated.Configuration.SequenceEqual(before.Configuration) && activated.Volumes.SequenceEqual(before.Volumes) && activated.SiteId == before.SiteId,
            "Successful activation changes the binding while preserving every operator field and secret version.");
        catalog.Activate(app.Id, oldRevision.Id, DateTimeOffset.UtcNow);
        Check(catalog.Find(app.Id)!.CatalogTemplateVersion == "0.9.0" && new ApplicationDeploymentCatalogStore(environment, options).Find(app.Id)!.CurrentRevisionId == oldRevision.Id,
            "Rollback restores the revision's real binding and the result survives reopening the store.");
        Check(secrets.Reveal(app.Id, "TOKEN", 1) == "hidden_value" && controlled.Calls.All(x => x is nameof(IDockerEngineService.ListContainersAsync) or nameof(IDockerEngineService.GetStatusAsync)), "Update verification must retain secrets and execute no Docker write.");

        var retention = await manager.CreateAsync(bound.Definition with
        {
            Name = "retained-site", Configuration = [new("TOKEN", "retained_secret", true)],
        }, "catalog-test", default, target);
        var retainedDefinition = catalog.Find(retention.Id)!;
        var retainedRevision = catalog.AddRevision(published with
        {
            Id = Guid.NewGuid(), ApplicationId = retention.Id, Number = 0, SiteId = null,
            Configuration = retainedDefinition.Configuration,
        }, out _);
        catalog.Activate(retention.Id, retainedRevision.Id, DateTimeOffset.UtcNow);
        var canonical = ApplicationDeploymentValidation.ContainerName(retention.Id);
        var fullId = new string('b', 64);
        catalog.BindRuntime(retention.Id, canonical, fullId, null);
        controlled.ReportedStatus = new(true, "", "29.0", "linux", "amd64");
        await VerifyOrdinaryDeletionAsync(http, manager, catalog, coordinator, operations, controlled, inventory);
        var volume = retainedRevision.Volumes.Single();
        inventory.RetentionMount = volume;
        var volumeName = ApplicationDeploymentValidation.VolumeName(retention.Id, volume.Name);
        controlled.Volume = new(volumeName, "local", "/private",
            ApplicationDeploymentValidation.Labels(retention.Id, retention.Name, retainedRevision.Id, retainedRevision.Number, Guid.NewGuid(),
                ApplicationDeploymentValidation.RoleVolume)
                .Select(label => label.Split('=', 2)).ToDictionary(pair => pair[0], pair => pair[1]), []);
        var reviewed = catalog.Find(retention.Id)!;
        var operationCount = operations.Read().Length;
        async Task RefuseDeleteAsync(object body, int status)
        {
            using var message = new HttpRequestMessage(HttpMethod.Delete, ApplicationDeploymentApiRoutes.Application(retention.Id))
            {
                Content = JsonContent.Create(body, options: RelaxKonOsJsonOptions.Default)
            };
            message.Headers.Add("Idempotency-Key", "refused-delete");
            using var response = await http.SendAsync(message);
            Check((int)response.StatusCode == status && operations.Read().Length == operationCount &&
                catalog.Find(retention.Id) == reviewed, $"Delete must fail before acceptance ({status}, got {response.StatusCode}).");
        }
        await RefuseDeleteAsync(new { confirmed = true, deleteVolumes = false }, 400);
        await RefuseDeleteAsync(new DeleteApplicationRequest(default, true), 400);
        await RefuseDeleteAsync(new DeleteApplicationRequest(reviewed.UpdatedAt, false), 400);
        await RefuseDeleteAsync(new DeleteApplicationRequest(reviewed.UpdatedAt.AddTicks(-1), true), 409);
        await RefuseDeleteAsync(new DeleteApplicationRequest(reviewed.UpdatedAt.AddTicks(-1), true, true), 409);
        Console.WriteLine("PASS HTTP deletion rejects old bodies, missing confirmation and one-tick drift before queuing or purging.");
        var uninstall = new DeploymentRequest(retention.Id, DeploymentOperationKind.Delete, ExpectedUpdatedAt: reviewed.UpdatedAt, DeleteConfirmed: true, DeletionScope: DeleteScope);
        Expect(() => coordinator.Start(uninstall with { DeleteVolumes = true }, "catalog-test", "no-purge"), ApplicationDeploymentProblemCodes.NotSupported);
        async Task DeniedAsync(DeploymentRequest request, string code, Action<DeploymentStage> progress)
        {
            try
            {
                await service.StartAsync(Guid.NewGuid(), request, "catalog-test", new RetentionProgress(progress), default);
                throw new InvalidOperationException("Unexpected retention transition.");
            }
            catch (ApplicationDeploymentException error) when (error.ProblemCode == code) { }
        }
        await DeniedAsync(uninstall, ApplicationDeploymentProblemCodes.DriftContainerMissing, _ => { });
        controlled.RetentionContainer = new(fullId, canonical, "fixture", "", "running", "", "", "", "", [], [], [], [],
            ApplicationDeploymentValidation.Labels(retention.Id, retention.Name, retainedRevision.Id, retainedRevision.Number,
                Guid.NewGuid(), ApplicationDeploymentValidation.RoleCandidate)
                .Select(label => label.Split('=', 2)).ToDictionary(pair => pair[0], pair => pair[1]));
        var originalContainer = controlled.RetentionContainer;
        controlled.RetentionContainer = originalContainer with { Name = ApplicationDeploymentValidation.CandidateContainerName(retention.Id) };
        var candidateOperation = Guid.Parse(originalContainer.Labels[ApplicationDeploymentValidation.OperationLabel]);
        controlled.RetentionContainer = controlled.RetentionContainer with { ImageId = retainedRevision.ImageId };
        controlled.FailStop = true;
        Check(!await runtime.CleanCandidateAsync(retainedRevision, candidateOperation, fullId, false, default)
            && controlled.RetentionActions.SequenceEqual(["stop"]), "Failed stop removed a candidate.");
        controlled.FailStop = false;
        Check(!await runtime.CleanCandidateAsync(retainedRevision, candidateOperation, fullId, false, default)
            && controlled.RetentionActions.SequenceEqual(["stop", "stop"]), "Running candidate removed after stop acknowledgement.");
        controlled.RetentionActions.Clear();
        Console.WriteLine("PASS failed stop and stale running state both blocked candidate removal.");
        var expectedMount = new LocalDockerInventoryReader.ReinstallCandidate(
            Guid.Parse(originalContainer.Labels[ApplicationDeploymentValidation.OperationLabel]), "/private/revision");
        using (var reader = await inventory.OpenAsync(default))
        {
            object Bind(string path = "/private/revision", bool writable = false,
                string destination = ApplicationDeploymentService.SecretsMountPath, string kind = "bind") =>
                new { Type = kind, Source = path, Destination = destination, RW = writable };
            async Task InspectCandidate(bool allowed, params object[] extra)
            {
                inventory.ExtraMounts = extra;
                try
                {
                    var rows = await reader.ReadMountedVolumesAsync(reviewed, retainedRevision, fullId, expectedMount, default);
                    Check(allowed && rows.Length == 1, "Unexpected candidate mounts accepted.");
                }
                catch (DockerReadException) when (!allowed) { }
            }
            await InspectCandidate(true, Bind());
            await InspectCandidate(false);
            await InspectCandidate(false, Bind(writable: true));
            await InspectCandidate(false, Bind("/private/other"));
            await InspectCandidate(false, Bind(destination: "/other"));
            await InspectCandidate(false, Bind(kind: "tmpfs"));
            await InspectCandidate(false, Bind(), Bind("/extra"));
            inventory.ExtraMounts = [];
            Console.WriteLine("PASS native candidate inspection required exact read-only bind and rejected missing, changed and extra mounts.");
        }
        controlled.RetentionContainer = originalContainer;
        inventory.RetentionMount = volume with { ReadOnly = !volume.ReadOnly };
        await DeniedAsync(uninstall, ApplicationDeploymentProblemCodes.DriftUnownedResource, _ => { });
        inventory.RetentionMount = volume with { ContainerPath = "/other-path" };
        await DeniedAsync(uninstall, ApplicationDeploymentProblemCodes.DriftUnownedResource, _ => { });
        inventory.RetentionMount = volume;
        Console.WriteLine("PASS retention rejected changed mount mode and destination before stop.");
        var originalDaemon = inventory.EngineId;
        await DeniedAsync(uninstall, ApplicationDeploymentProblemCodes.ResourceConflict, stage =>
        {
            if (stage == DeploymentStage.Deactivating) inventory.EngineId = "replacement";
        });
        Check(controlled.RetentionActions.Count == 0 && catalog.Find(retention.Id) == reviewed,
            "Changed daemon stopped a workload or retired the definition.");
        inventory.EngineId = originalDaemon;
        Console.WriteLine("PASS missing original or daemon switch before stop refused, zero container writes.");
        controlled.FailStop = true;
        await DeniedAsync(uninstall, ApplicationDeploymentProblemCodes.ContainerStopFailed, _ => { });
        Check(controlled.RetentionActions.SequenceEqual(["stop"]) && controlled.RetentionContainer == originalContainer &&
            catalog.Find(retention.Id) == reviewed && secrets.Reveal(retention.Id, "TOKEN", 1) == "retained_secret",
            "Failed stop must not remove the container or commit retirement.");
        controlled.FailStop = false;
        controlled.RetentionActions.Clear();
        Console.WriteLine("PASS failed stop prevented forced removal and preserved the original definition and secret.");
        var removed = coordinator.Start(uninstall, "catalog-test", "retention-uninstall");
        deadline = DateTimeOffset.UtcNow.AddSeconds(10);
        while (coordinator.Get(removed.OperationId)!.State is DeploymentOperationState.Queued or DeploymentOperationState.Running && DateTimeOffset.UtcNow < deadline) await Task.Delay(10);
        var retained = new ApplicationDeploymentCatalogStore(environment, options).Find(retention.Id)!;
        Check(coordinator.Get(removed.OperationId)!.State == DeploymentOperationState.Succeeded
            && retained.DesiredState == ApplicationDesiredState.Retained && retained.CurrentRevisionId == retainedRevision.Id
            && retained.RetainedEngine == ApplicationDeploymentValidation.Reference(inventory.EngineId)
            && controlled.RetentionActions.SequenceEqual(["stop", "delete"])
            && retained.ContainerId is null && retained.ContainerName is null && secrets.Reveal(retention.Id, "TOKEN", 1) == "retained_secret",
            "Uninstall clears the runtime binding but retains the original instance, revision, volume and secret version on disk.");
        Check(coordinator.Start(uninstall, "catalog-test", "retention-uninstall").OperationId == removed.OperationId,
            "Uninstall replay keeps its original operation after the retained state is committed.");
        var reinstallRoute = ApplicationDeploymentApiRoutes.CatalogReinstall(retention.Id);
        var priorCount = operations.Read().Length;
        foreach (var revisionRoute in new[] { reinstallRoute, ApplicationDeploymentApiRoutes.Rollback(retention.Id) })
        {
            async Task RefuseRevisionAsync(object body, HttpStatusCode status)
            {
                using var post = new HttpRequestMessage(HttpMethod.Post, revisionRoute)
                {
                    Content = JsonContent.Create(body, options: RelaxKonOsJsonOptions.Default)
                };
                post.Headers.Add("Idempotency-Key", "reviewed-revision");
                using var result = await http.SendAsync(post);
                Check(result.StatusCode == status && operations.Read().Length == priorCount &&
                    catalog.Find(retention.Id)!.UpdatedAt == retained.UpdatedAt, "Invalid revision request changed state.");
            }
            await RefuseRevisionAsync(new { revisionId = retainedRevision.Id, confirmed = true }, HttpStatusCode.BadRequest);
            await RefuseRevisionAsync(new { revisionId = Guid.Empty, expectedUpdatedAt = retained.UpdatedAt, confirmed = true }, HttpStatusCode.BadRequest);
            await RefuseRevisionAsync(new { revisionId = retainedRevision.Id, expectedUpdatedAt = reviewed.UpdatedAt, confirmed = true }, HttpStatusCode.Conflict);
        }
        Console.WriteLine("PASS rollback and reinstall refused old request, empty revision and stale version before allocation.");
        using (var unconfirmed = await http.PostAsJsonAsync(reinstallRoute, new ReinstallCatalogApplicationRequest(retainedRevision.Id, retained.UpdatedAt), RelaxKonOsJsonOptions.Default))
            Check(unconfirmed.StatusCode == HttpStatusCode.BadRequest, "Reinstall requires explicit confirmation.");
        using (var stale = await http.PostAsJsonAsync(reinstallRoute, new ReinstallCatalogApplicationRequest(Guid.NewGuid(), retained.UpdatedAt, true), RelaxKonOsJsonOptions.Default))
            Check(stale.StatusCode == HttpStatusCode.Conflict, "Reinstall rejects any revision other than the retained instance revision.");
        Expect(() => coordinator.Start(new(retention.Id, DeploymentOperationKind.Start, ExpectedUpdatedAt: retained.UpdatedAt), "catalog-test", "start-retained"),
            ApplicationDeploymentProblemCodes.NotSupported);

        if (retainedFixture != null)
        {
            // Windows cannot install Linux-only catalog templates. Export only synthetic state
            // produced by the retention service. No protection keys or materialized secrets.
            var source = ApplicationDeploymentSecretStore.CatalogRoot(environment, options);
            operations.RequireSnapshot(source);
            using var output = new FileStream(retainedFixture, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var archive = new System.IO.Compression.ZipArchive(output, System.IO.Compression.ZipArchiveMode.Create);
            foreach (var leaf in new[] { "catalog.json", "operations.json", "secrets.json" })
            {
                using var input = File.OpenRead(Path.Combine(source, leaf));
                using var entry = archive.CreateEntry(leaf).Open();
                input.CopyTo(entry);
            }
            Console.WriteLine("PASS exported synthetic retained catalog, operation history and ciphertext without keys.");
        }
        ApplicationDeploymentManager? live = null;
        if (liveRemoval)
        {
            var cli = new DockerCliEngineService(new(), new DisabledDockerProxyResolver(), NullLogger<DockerCliEngineService>.Instance);
            var native = new ApplicationDeploymentRuntime(cli, options, clients, NullLogger<ApplicationDeploymentRuntime>.Instance);
            var liveService = new ApplicationDeploymentService(catalog, secrets, null!, native, null!, options, environment,
                logs, null!, NullLogger<ApplicationDeploymentService>.Instance, ApplicationArchiveExecution.Bundled);
            live = new(catalog, secrets, operations, native, new(DeploymentObservationEngine.ForEngine(cli, null)), options,
                new ApplicationDeploymentImageTagCatalog(clients, NullLogger<ApplicationDeploymentImageTagCatalog>.Instance));
            var appId = Guid.NewGuid();
            var temporary = retained with
            {
                Id = appId, Name = "real-retention", CurrentRevisionId = null, RetainedEngine = null,
                DesiredState = ApplicationDesiredState.Stopped, Volumes = [new("probe", "/rk-data", false)], HostPort = 19281
            };
            catalog.Create(temporary);
            var input = Guid.NewGuid().ToString("N");
            secrets.Set(appId, "TOKEN", input);
            var source = DeploymentObservationEngine.ForEngine(cli, null);
            var identity = await source.Identify(default);
            var image = (await cli.ListImagesAsync()).Single(row => row.Repository == "busybox" && row.Tag == "1.37");
            var secretRevision = catalog.AddRevision(retainedRevision with
            {
                Id = Guid.NewGuid(), ApplicationId = appId, Number = 0, Volumes = temporary.Volumes,
                HostPort = temporary.HostPort, ImageId = image.Id
            }, out _);
            var revision = catalog.AddRevision(retainedRevision with
            {
                Id = Guid.NewGuid(), ApplicationId = appId, Number = 0, Volumes = temporary.Volumes, HostPort = temporary.HostPort,
                ImageId = image.Id, Configuration = []
            }, out _);
            var name = ApplicationDeploymentValidation.ContainerName(appId);
            var labels = ApplicationDeploymentValidation.Labels(appId, temporary.Name, revision.Id, revision.Number,
                Guid.NewGuid(), ApplicationDeploymentValidation.RoleCandidate);
            var probe = ApplicationDeploymentValidation.VolumeName(appId, "probe");
            var owner = ApplicationDeploymentValidation.Labels(appId, temporary.Name, revision.Id, revision.Number,
                Guid.NewGuid(), ApplicationDeploymentValidation.RoleVolume);
            using var reader = LocalDockerInventoryReader.Open(identity.Endpoint);
            async Task CreateProbe()
            {
                Check(await source.Identify(default) == identity && (await cli.ListVolumesAsync()).All(v => v.Name != probe) &&
                    (await cli.CreateVolumeAsync(new ManagedVolumeCreateRequest(probe, owner), default)).Success,
                    "Probe creation failed.");
            }
            async Task RemoveProbe()
            {
                Check(await source.Identify(default) == identity && await cli.GetVolumeAsync(probe) is { } row &&
                    row.Driver == "local" && row.UsedBy.Count == 0 &&
                    owner.All(label => row.Labels.Any(p => $"{p.Key}={p.Value}" == label)), "Probe ownership changed.");
                var bindings = await reader.CapturePurgeAsync(appId, ["probe"], default);
                await reader.PurgeAsync(appId, bindings, default);
            }
            string? container = null;
            await CreateProbe();
            try
            {
                var created = await cli.CreateContainerAsync(new(name, image.Id,
                    ["sh", "-c", "touch /rk-data/marker && exec sleep 90"], Mounts: [$"{probe}:/rk-data"], Network: "none", Labels: labels));
                Check(created.Success, "Failed to create isolated retention fixture.");
                container = created.ContainerId!;
                Check((await native.StartAsync(container, default)).Success, "Retention fixture did not start.");
                var active = catalog.Activate(appId, revision.Id, DateTimeOffset.UtcNow, (name, container));
                var retireRequest = new DeploymentRequest(appId, DeploymentOperationKind.Delete, ExpectedUpdatedAt: active.UpdatedAt,
                    DeleteConfirmed: true, DeletionScope: DeleteScope);
                await liveService.StartAsync(Guid.NewGuid(), retireRequest, "catalog-test", new RetentionProgress(_ => { }), default);
                var disk = new ApplicationDeploymentCatalogStore(environment, options);
                var reopened = disk.Find(appId)!;
                Check(reopened.DesiredState == ApplicationDesiredState.Retained && reopened.ContainerId == null &&
                    reopened.RetainedEngine == ApplicationDeploymentValidation.Reference(identity.EngineId) &&
                    !await native.HasContainerAsync(container, default) && secrets.Reveal(appId, "TOKEN", 1) == input,
                    "Real stop did not preserve exact engine identity and secret.");
                var claims = disk.ReinstallClaims(reopened, disk.FindRevision(revision.Id)!, secrets);
                await VerifyPinnedReinstallAsync(cli, identity.Endpoint, reopened, revision, claims, secrets, secretRevision);
                await RemoveProbe();
                await CreateProbe();
                var attempt = Guid.NewGuid();
                var pinned = cli.PinReinstall(identity.Endpoint, reopened, revision, attempt, claims, secrets);
                try
                {
                    var unexpected = await pinned.CreateContainerAsync(new(ApplicationDeploymentValidation.CandidateContainerName(appId),
                        image.Id, ["sleep", "90"], Mounts: [$"{probe}:/rk-data"], Network: "none",
                        Labels: ApplicationDeploymentValidation.Labels(appId, temporary.Name, revision.Id, revision.Number,
                            attempt, ApplicationDeploymentValidation.RoleCandidate)));
                    if (unexpected.Success) container = unexpected.ContainerId;
                    throw new Exception("Recreated volume reached Docker create.");
                }
                catch (InvalidOperationException error) when (error.InnerException is DockerReadException) { }
                Console.WriteLine("PASS marker survived pinned reinstall, same-name same-label replacement refused before create.");
                var review = await live.ReviewRemovalAsync(appId, DeleteScope, default);
                var receipt = await live.ApplyRemovalAsync(appId, DeleteScope, new(review, appId, temporary.Name), () => true, default);
                Check(receipt.PlanId == review.PlanId && catalog.Find(appId) == null && !secrets.Has(appId, "TOKEN", 1),
                    "The separate retirement did not commit.");
                Console.WriteLine("PASS real Docker isolated workload started, stopped and removed, reopened retention preserved daemon digest and secret, separate retirement committed.");
            }
            finally
            {
                if (container != null && await source.Identify(default) == identity && await native.HasContainerAsync(container, default))
                    Check((await cli.ApplyContainerActionAsync(container, "delete", new(Force: true, Confirmed: true), default)).Success, "Retention fixture cleanup failed.");
                await RemoveProbe();
            }
        }
        await DeploymentRemovalChecks.RetainedAsync(manager, catalog, secrets, retained, retainedRevision, environment, options,
            inventory, controlled, live);
        var reinstall = new DeploymentRequest(retention.Id, DeploymentOperationKind.Reinstall, RevisionId: retainedRevision.Id, ExpectedUpdatedAt: retained.UpdatedAt);
        inventory.EngineId = "replacement";
        var beforeReinstall = controlled.Calls.Count;
        await DeniedAsync(reinstall, ApplicationDeploymentProblemCodes.ResourceConflict, _ => { });
        Check(controlled.Calls.Count == beforeReinstall && catalog.Find(retention.Id)!.RetainedEngine == retained.RetainedEngine,
            "Another daemon reached the workload or lost the retention identity.");
        inventory.EngineId = originalDaemon;
        Console.WriteLine("PASS persisted engine digest survived reopen, replacement rejected before reinstall dispatch.");
        var pending = operations.Create(retention.Id, retention.Name, reinstall.Kind, "catalog-test", "original-reinstall",
            ApplicationDeploymentService.Fingerprint(reinstall), out _);
        operations.Update(pending.Operation.OperationId, current => current with { State = DeploymentOperationState.Running,
            Stage = DeploymentStage.Creating, StartedAt = DateTimeOffset.UtcNow }, "test-dispatched");
        var callCount = controlled.Calls.Count;
        using (LocalEngineWrites.TryBuild() ?? throw new Exception("Unexpected writer before recovery"))
        {
            await coordinator.StartAsync(default).WaitAsync(TimeSpan.FromSeconds(3));
            await Task.Delay(650);
            Check(coordinator.Get(pending.Operation.OperationId)!.State == DeploymentOperationState.Running
                && controlled.Calls.Count == callCount, "Busy recovery must preserve the original responsibility.");
            Expect(() => coordinator.Start(reinstall, "catalog-test", "blocked-reinstall"), ApplicationDeploymentProblemCodes.ResourceConflict);
        }
        using (var wait = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
            while (coordinator.Get(pending.Operation.OperationId)!.State == DeploymentOperationState.Running)
                await Task.Delay(20, wait.Token);
        Console.WriteLine("PASS deferred recovery kept original active receipt during build, then reconciled without redispatch");
        Check(coordinator.Start(reinstall, "catalog-test", "original-reinstall").OperationId == pending.Operation.OperationId
            && coordinator.Get(pending.Operation.OperationId)!.RecoveryProblemCode == ApplicationDeploymentService.RetainedOutcomeUnknown
            && controlled.Calls.Count == callCount,
            "Recovery keeps the interrupted reinstall receipt without dispatching a new Engine command.");
        Expect(() => coordinator.Start(reinstall, "catalog-test", "new-reinstall"), ApplicationDeploymentProblemCodes.ResourceConflict);

        await VerifyManagedInstallAsync(http, coordinator, install, dispatch, options, compose, controlled, clients, catalog, operations, secrets,
            manager, root);
        await coordinator.StopAsync(default); await host.StopAsync(); await docker.StopAsync(default);
        Console.WriteLine("Catalog checks passed, including exact predecessor and target digest, bypass refusal, retained records and original receipt fencing.");
    }

    private static async Task VerifyPinnedReinstallAsync(DockerCliEngineService cli, string endpoint,
        ApplicationRecord retained, RevisionRecord revision, DeploymentVolumeBinding[] claims,
        ApplicationDeploymentSecretStore secrets, RevisionRecord secretRevision)
    {
        var operation = Guid.NewGuid();
        var secretApp = retained with { CurrentRevisionId = secretRevision.Id };
        var secretClient = cli.PinReinstall(endpoint, secretApp, secretRevision, operation, claims, secrets);
        var data = $"{claims.Single().Name}:/rk-data";
        var source = secrets.MountDirectory(retained.Id, secretRevision.Id);
        var target = ApplicationDeploymentService.SecretsMountPath;
        Check(secretClient.PermitsReinstallMounts([data, $"{source}:{target}:ro"]) &&
            !secretClient.PermitsReinstallMounts([data]) &&
            !secretClient.PermitsReinstallMounts([data, $"{source}:{target}"]) &&
            !secretClient.PermitsReinstallMounts([data, $"{source}-other:{target}:ro"]),
            "Pinned reinstall did not require the exact read-only secret directory.");
        Console.WriteLine("PASS secret mount validator required original revision path and read-only mode.");
        var candidate = ApplicationDeploymentValidation.CandidateContainerName(retained.Id);
        var canonical = ApplicationDeploymentValidation.ContainerName(retained.Id);
        var request = new DockerContainerCreateRequest(candidate, revision.ImageId!,
            ["sh", "-c", "test -f /rk-data/marker && exec sleep 90"], Mounts: [$"{claims.Single().Name}:/rk-data"], Network: "none",
            Labels: ApplicationDeploymentValidation.Labels(retained.Id, retained.Name, revision.Id, revision.Number,
                operation, ApplicationDeploymentValidation.RoleCandidate));
        var secretRequest = request with
        {
            Mounts = [data, $"{source}:{target}:ro"],
            Labels = ApplicationDeploymentValidation.Labels(retained.Id, retained.Name, secretRevision.Id,
                secretRevision.Number, operation, ApplicationDeploymentValidation.RoleCandidate)
        };
        var materialized = secrets.Materialize(retained.Id, secretRevision.Id, secretRevision.Configuration);
        var tokenFile = Path.Combine(materialized, "TOKEN");
        try
        {
            File.WriteAllText(tokenFile, "changed");
            try
            {
                var unexpected = await secretClient.CreateContainerAsync(secretRequest);
                if (unexpected.Success)
                    await secretClient.ApplyContainerActionAsync(unexpected.ContainerId!, "delete", new(Force: false, Confirmed: true));
                throw new Exception("Changed secret reached create.");
            }
            catch (ApplicationDeploymentException e) when (e.ProblemCode == ApplicationDeploymentProblemCodes.DriftUnownedResource) { }
            Console.WriteLine("PASS changed materialized secret rejected before Docker create.");
        }
        finally
        {
            File.WriteAllText(tokenFile, secrets.Reveal(retained.Id, "TOKEN", 1));
            secrets.ReleaseMaterialized(retained.Id, secretRevision.Id);
            Check(!Directory.Exists(source) && secrets.Has(retained.Id, "TOKEN", 1), "Failed to release verified secret mount.");
        }
        try
        {
            cli.PinReinstall(endpoint, retained, revision with { ImageId = "busybox:1.37" }, operation, claims, secrets);
            throw new Exception("Mutable image reference authorized for reinstall.");
        }
        catch (DockerReadException) { }
        try
        {
            cli.PinReinstall(endpoint, retained, revision, operation, [], secrets);
            throw new Exception("Missing retained volume proof accepted.");
        }
        catch (DockerReadException) { }
        var pinned = cli.PinReinstall(endpoint, retained, revision, operation, claims, secrets);
        static async Task Deny(Func<Task> write)
        {
            try { await write(); }
            catch (InvalidOperationException) { return; }
            throw new Exception("Unbound reinstall command accepted.");
        }
        await Deny(() => pinned.CreateContainerAsync(request with { Name = canonical }));
        await Deny(() => pinned.CreateContainerAsync(request with { Labels = [] }));
        await Deny(() => pinned.CreateContainerAsync(request with { Image = "other" }));
        await Deny(() => pinned.CreateContainerAsync(request with { Mounts = [] }));
        await Deny(() => pinned.CreateContainerAsync(request with { Mounts = [$"{claims.Single().Name}:/rk-data:ro"] }));
        var replaced = cli.PinReinstall(endpoint, retained with { RetainedEngine = new string('A', 64) }, revision, operation, claims, secrets);
        await Deny(() => replaced.CreateContainerAsync(request));
        var context = Environment.GetEnvironmentVariable("DOCKER_CONTEXT");
        string? created = null;
        try
        {
            Environment.SetEnvironmentVariable("DOCKER_CONTEXT", "missing-" + operation.ToString("N"));
            var creation = await pinned.CreateContainerAsync(request);
            Check(creation.Success, "Pinned create failed after context switch.");
            var id = created = creation.ContainerId!;
            await Deny(() => pinned.CreateContainerAsync(request));
            Check(!pinned.PermitsPinnedWrite(["rm", "--force", id]) && !pinned.PermitsPinnedWrite(["rm", id[..12]]) &&
                !pinned.PermitsPinnedWrite(["start", new string('a', 64)]) &&
                !pinned.PermitsPinnedWrite(["rename", id, canonical + "-other"]) &&
                !pinned.PermitsPinnedWrite(["volume", "rm", "foreign"]), "Pinned command exceeded its receipt.");
            Check((await pinned.ApplyContainerActionAsync(id, "start", new())).Success &&
                (await pinned.UpdateContainerAsync(id, new(canonical))).Success &&
                await pinned.GetContainerAsync(id) is { State: "running" } row && row.Name == canonical,
                "Pinned candidate was not running under its canonical name.");
            Check((await pinned.ApplyContainerActionAsync(id, "stop", new(Force: true, Confirmed: true))).Success,
                "Pinned compensation stop failed.");
        }
        finally
        {
            Environment.SetEnvironmentVariable("DOCKER_CONTEXT", context);
            if (created != null)
                Check((await pinned.ApplyContainerActionAsync(created, "delete", new(Force: false, Confirmed: true))).Success,
                    "Pinned compensation cleanup failed.");
        }
        Console.WriteLine("PASS pinned reinstall ignored ambient context change, rejected foreign daemon, name, labels, image and replay, started, renamed and compensated one full receipt.");
    }

    private static async Task VerifyOrdinaryDeletionAsync(HttpClient http, ApplicationDeploymentManager manager,
        ApplicationDeploymentCatalogStore catalog, ApplicationDeploymentCoordinator coordinator,
        ApplicationDeploymentOperationStore operations, CatalogUpdateEngine engine, CatalogComposeInventory inventory)
    {
        var draft = await manager.CreateAsync(new("delete-review", ApplicationSourceKind.Image,
            ApplicationWorkloadKind.Worker, ApplicationReadinessLevel.Process, HealthCheckPath: null), "catalog-test", default);
        var route = ApplicationDeploymentApiRoutes.Application(draft.Id);
        using var editor = new HttpClient { BaseAddress = http.BaseAddress };
        editor.DefaultRequestHeaders.Add("X-Test-Role", "controller");
        editor.DefaultRequestHeaders.Add("Idempotency-Key", "edit-before-delete");
        using var edit = await editor.PutAsJsonAsync(route, new UpdateApplicationRequest("changed-draft",
            draft.WorkloadKind, draft.ReadinessLevel, draft.UpdatedAt, draft.HealthCheckPath,
            Volumes: [new("data", "/data")]), RelaxKonOsJsonOptions.Default);
        edit.EnsureSuccessStatusCode();
        var changed = (await edit.Content.ReadFromJsonAsync<ApplicationDto>(RelaxKonOsJsonOptions.Default))!;
        var count = operations.Read().Length;
        foreach (var action in new[] { ApplicationDeploymentApiRoutes.Start(draft.Id),
            ApplicationDeploymentApiRoutes.Stop(draft.Id), ApplicationDeploymentApiRoutes.Restart(draft.Id) })
        {
            async Task RefuseLifecycle(object body, HttpStatusCode expected)
            {
                using var message = new HttpRequestMessage(HttpMethod.Post, action)
                {
                    Content = JsonContent.Create(body, options: RelaxKonOsJsonOptions.Default)
                };
                message.Headers.Add("Idempotency-Key", "reviewed-lifecycle");
                using var response = await http.SendAsync(message);
                Check(response.StatusCode == expected && operations.Read().Length == count &&
                    catalog.Find(draft.Id)?.UpdatedAt == changed.UpdatedAt,
                    $"Lifecycle expected {expected}, got {response.StatusCode} or queued stale work.");
            }
            await RefuseLifecycle(new { force = false, confirmed = true }, HttpStatusCode.BadRequest);
            await RefuseLifecycle(new ApplicationLifecycleRequest(default, Confirmed: true), HttpStatusCode.BadRequest);
            await RefuseLifecycle(new ApplicationLifecycleRequest(draft.UpdatedAt, Confirmed: true), HttpStatusCode.Conflict);
            await RefuseLifecycle(new ApplicationLifecycleRequest(changed.UpdatedAt.AddTicks(-1), Confirmed: true), HttpStatusCode.Conflict);
            await RefuseLifecycle(new ApplicationLifecycleRequest(changed.UpdatedAt, Force: true), HttpStatusCode.BadRequest);
        }
        Console.WriteLine("PASS independent HTTP edit fences start, stop and restart before queueing. Old body, default version, one-tick drift and unconfirmed force rejected.");
        async Task<Guid?> DeleteAsync(DeleteApplicationRequest request, HttpStatusCode expected)
        {
            using var message = new HttpRequestMessage(HttpMethod.Delete, route)
            {
                Content = JsonContent.Create(request, options: RelaxKonOsJsonOptions.Default)
            };
            message.Headers.Add("Idempotency-Key", "reviewed-ordinary-delete");
            using var result = await http.SendAsync(message);
            Check(result.StatusCode == expected, $"Ordinary delete expected {expected}, got {result.StatusCode}.");
            return expected == HttpStatusCode.Accepted
                ? (await result.Content.ReadFromJsonAsync<DeploymentOperationDto>(RelaxKonOsJsonOptions.Default))!.OperationId : null;
        }
        await DeleteAsync(new(draft.UpdatedAt, true), HttpStatusCode.Conflict);
        await DeleteAsync(new(changed.UpdatedAt, false), HttpStatusCode.BadRequest);
        Check(catalog.Find(draft.Id)?.Name == "changed-draft" && operations.Read().Length == count,
            "A stale or unconfirmed ordinary deletion must leave the edited definition and queue intact.");
        var name = ApplicationDeploymentValidation.VolumeName(draft.Id, "data");
        engine.Volume = new(name, "local", "/fixture/data",
            ApplicationDeploymentValidation.Labels(draft.Id, changed.Name, Guid.NewGuid(), 1, Guid.NewGuid(),
                ApplicationDeploymentValidation.RoleVolume).Select(x => x.Split('=', 2)).ToDictionary(x => x[0], x => x[1]), []);
        using (var reader = await inventory.OpenAsync(default))
        {
            var bindings = await reader.CapturePurgeAsync(draft.Id, ["data"], default);
            var original = engine.ComposeCreated;
            engine.ComposeCreated = "2026-04-02T00:00:00Z";
            try
            {
                await reader.PurgeAsync(draft.Id, bindings, default);
                throw new InvalidOperationException("Same-name volume replacement was removed.");
            }
            catch (DockerReadException) { }
            finally { engine.ComposeCreated = original; }
            Check(engine.Volume != null && engine.ComposeCommands.Count == 0, "Volume drift reached the Docker DELETE endpoint.");
        }
        var current = new DeleteApplicationRequest(changed.UpdatedAt, true, DeleteVolumes: true);
        var id = (await DeleteAsync(current, HttpStatusCode.Accepted))!.Value;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (coordinator.Get(id)?.State is DeploymentOperationState.Queued or DeploymentOperationState.Running)
            await Task.Delay(10, deadline.Token);
        Check(coordinator.Get(id)?.State == DeploymentOperationState.Succeeded && catalog.Find(draft.Id) == null &&
            await DeleteAsync(current, HttpStatusCode.Accepted) == id && operations.Read().Length == count + 1,
            "A removed application must replay only its original reviewed delete receipt.");
        await DeleteAsync(current with { ExpectedUpdatedAt = draft.UpdatedAt }, HttpStatusCode.Conflict);
        await DeleteAsync(current with { DeleteVolumes = false }, HttpStatusCode.Conflict);
        Check(engine.Volume == null && engine.ComposeCommands.SequenceEqual(["volume " + name]) &&
            !engine.Calls.Contains(nameof(IDockerEngineService.DeleteVolumeAsync)),
            "Ordinary purge must issue one verified Engine request, never a name-only CLI deletion.");
        engine.ComposeCommands.Clear();
        Console.WriteLine("PASS same-name volume replacement withheld, original removed once with verified Engine readback.");
        Console.WriteLine("PASS independent HTTP edit invalidates ordinary delete, fresh delete succeeds once, exact replay survives removal.");
    }

    private static void VerifyComposeCapability()
    {
        var mode = new CatalogDescriptorMode();
        bool Has(HostPlatformKind platform, bool enabled, params string[] modules) =>
            ServerDescriptorFactory.Create(platform, mode, new(), new RelaxKonOS.Server.BackupRecovery.ConfigurationBackupRecoveryKeyProvider(new()),
                modules.ToHashSet(StringComparer.Ordinal), enabled).Capabilities.Contains(ServerCapabilities.ApplicationDeploymentsCompose);
        string[] requiredModules = [ServerCapabilities.Docker, ServerCapabilities.ApplicationDeployments];
        Check(Has(HostPlatformKind.Linux, true, requiredModules)
            && !Has(HostPlatformKind.Linux, false, requiredModules)
            && !Has(HostPlatformKind.Windows, true, requiredModules)
            && !Has(HostPlatformKind.Linux, true, ServerCapabilities.Docker)
            && !Has(HostPlatformKind.Linux, true, ServerCapabilities.ApplicationDeployments),
            "Managed Compose capability requires the explicit preview flag, Linux and both server modules.");
        mode.Deployments = false;
        Check(!Has(HostPlatformKind.Linux, true, requiredModules), "The host deployment boundary must also grant the capability.");
    }

    private sealed class CatalogDescriptorMode : IServerModeResolver
    {
        public bool Deployments { get; set; } = true;
        public ServerMode Mode => ServerMode.System;
        public bool Supports(ServerHostFeature feature) => false;
        public ServerCapabilitiesDto Describe() => new(Mode, new(0, "test", "/root"), new("loopback"), new("hostAccount", "helper"),
            new(false, false, false, false, false, false, true, false, false, false, false, false, false, false, Deployments), []);
    }

    private static async Task VerifyManagedInstallAsync(HttpClient http, ApplicationDeploymentCoordinator coordinator,
        ApplicationManagedComposeInstall install, ApplicationManagedComposeDispatch dispatch, ApplicationDeploymentOptions options, FakeComposeService compose, CatalogUpdateEngine engine, FixtureHttpClientFactory clients,
        ApplicationDeploymentCatalogStore catalog, ApplicationDeploymentOperationStore operations, ApplicationDeploymentSecretStore secrets,
        ApplicationDeploymentManager manager, string root)
    {
        var installReceipts = Path.Combine(root, options.RootDirectory, "catalog.json");
        var release = ApplicationCatalog.Require("fixture-web-db-plan", "1.0.0");
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        const string password = "compose-install-only-secret";
        var request = new InstallCatalogApplicationRequest(release.Id, release.Version, "managed-web-db", port, [new("password", password)], true);
        options.EnableManagedComposePreview = true;
        engine.LocalCompose = true;
        engine.Images = release.Services.ToDictionary(service => service.ImageReference,
            service => new DockerImageIdentity("sha256:" + service.ImageReference[^64..], "linux", "amd64", [service.ImageReference]));
        var sameSecret = false;
        var receiptPrecededDispatch = false;
        compose.OnManagedDeploy = (plan, environment) =>
        {
            using var state = JsonDocument.Parse(File.ReadAllBytes(installReceipts));
            receiptPrecededDispatch = state.RootElement.GetProperty("receipts").EnumerateArray().Any(row =>
                row.GetProperty("application").GetProperty("id").GetGuid() == plan.InstanceId
                && row.GetProperty("installation").GetProperty("applicationId").GetGuid() == plan.InstanceId);
            Dictionary<string, string> Labels(string kind, string value) => new()
            {
                [ApplicationDeploymentValidation.ManagedLabel] = "true",
                [ApplicationDeploymentValidation.OwnerLabel] = ApplicationDeploymentValidation.OwnerValue,
                [ApplicationDeploymentValidation.ApplicationIdLabel] = plan.InstanceId.ToString("D"),
                [DockerStackValidation.ComposeProjectLabel] = plan.Project,
                ["com.docker.compose." + kind] = value,
            };
            sameSecret = environment["web"]["DB_PASSWORD"] == password && environment["db"]["POSTGRES_PASSWORD"] == password;
            var details = plan.Services.Select(service => new DockerContainerDetailsDto(
                new string(service.Id == plan.WebService ? 'a' : 'b', 64), plan.ContainerName(service.Id), service.ImageReference, "", "running", "", "", "", "",
                [service.Id == plan.WebService ? $"{service.ContainerPort}/tcp → 127.0.0.1:{port}" : $"{service.ContainerPort}/tcp → "],
                [], [plan.NetworkName], [],
                Labels("service", service.Id), engine.Images[service.ImageReference].Id)).ToArray();
            engine.Containers = details.ToDictionary(container => container.Name);
            engine.Network = new(plan.NetworkName, plan.NetworkName, "bridge", "local", [.. engine.Containers.Keys], Labels("network", "private"));
            engine.Volume = new(plan.VolumeName("db-data"), "local", "/fixture", Labels("volume", "db-data"), [plan.ContainerName("db")]);
            compose.Observed = [.. plan.Services.Select(service => new DockerStackServiceDto(service.Id, plan.ContainerName(service.Id),
                service.ImageReference, "running", "running"))];
        };
        http.DefaultRequestHeaders.Remove("Idempotency-Key");
        http.DefaultRequestHeaders.Add("Idempotency-Key", "managed-compose-install");
        http.DefaultRequestHeaders.Remove("X-Test-Role");
        http.DefaultRequestHeaders.Add("X-Test-Role", "reader");
        using (var denied = await http.PostAsJsonAsync(ApplicationDeploymentApiRoutes.CatalogInstall, request, RelaxKonOsJsonOptions.Default))
            Check(denied.StatusCode == HttpStatusCode.Forbidden && catalog.FindByName(request.Name) is null,
                "Managed Compose preview remains restricted to the controller.");
        http.DefaultRequestHeaders.Remove("X-Test-Role");
        http.DefaultRequestHeaders.Add("X-Test-Role", "controller");
        compose.ManagedPreviewProblem = DockerStackProblem.DefinitionChanged;
        using (var refused = await http.PostAsJsonAsync(ApplicationDeploymentApiRoutes.CatalogInstall, request, RelaxKonOsJsonOptions.Default))
            Check(refused.StatusCode == HttpStatusCode.Conflict && catalog.FindByName(request.Name) is null
                && compose.ManagedDeployCalls == 0, "Server-side Compose parser rejection must precede allocation and dispatch.");
        compose.ManagedPreviewProblem = null;
        using (LocalEngineWrites.TryBuild() ?? throw new Exception("Unexpected writer before install"))
        using (var busy = await http.PostAsJsonAsync(ApplicationDeploymentApiRoutes.CatalogInstall, request, RelaxKonOsJsonOptions.Default))
            Check(busy.StatusCode == HttpStatusCode.Conflict && catalog.FindByName(request.Name) is null &&
                compose.ManagedDeployCalls == 0, "Git conflict must precede catalog allocation.");
        Console.WriteLine("PASS Git conflict before template allocation, no Compose dispatch");
        using var response = await http.PostAsJsonAsync(ApplicationDeploymentApiRoutes.CatalogInstall, request, RelaxKonOsJsonOptions.Default);
        if (response.StatusCode != HttpStatusCode.Accepted)
            throw new InvalidOperationException($"Managed catalog install returned {(int)response.StatusCode}. {await response.Content.ReadAsStringAsync()}");
        var accepted = (await response.Content.ReadFromJsonAsync<CatalogApplicationInstallDto>(RelaxKonOsJsonOptions.Default))!;
        using (var budget = new CancellationTokenSource(TimeSpan.FromSeconds(12)))
            while (coordinator.Get(accepted.Operation.OperationId)?.State is DeploymentOperationState.Queued or DeploymentOperationState.Running)
                await Task.Delay(20, budget.Token);
        var original = operations.Get(accepted.Operation.OperationId)!;
        var application = catalog.Find(accepted.Application.Id)!;
        Check(original.Operation.State == DeploymentOperationState.Succeeded && original.Compose?.ReceiptId is not null
            && original.Operation.TargetRevisionNumber == 1
            && application.CurrentRevisionId == original.Operation.TargetRevisionId && application.ContainerName?.EndsWith("-web-1") == true
            && catalog.FindRevision(application.CurrentRevisionId!.Value)?.ManagedImages is { Length: 2 }
            && sameSecret && receiptPrecededDispatch && application.Configuration is [{ IsSecret: true, SecretVersion: 1, Value: null }]
            && clients.LastClientName == ApplicationDeploymentRuntime.HealthClientName && accepted.Application.Configuration.All(field => field.Value is null),
            $"Activation must bind both verified images and the healthy Web service while retaining one protected secret. State={original.Operation.State}, recovery={original.Operation.RecoveryProblemCode}.");

        // Reopen a copy at the boundary between the operation write and the final installation receipt.
        var state = JsonNode.Parse(File.ReadAllBytes(installReceipts))!;
        var saved = state["receipts"]!.AsArray().Single(r => r!["application"]!["id"]!.GetValue<Guid>() == application.Id)!;
        saved["installation"] = null;
        var copy = Path.Combine(Path.GetDirectoryName(installReceipts)!, "interrupted-copy");
        var copyPath = Path.Combine(copy, options.RootDirectory, "catalog.json");
        Directory.CreateDirectory(Path.GetDirectoryName(copyPath)!);
        File.WriteAllText(copyPath, state.ToJsonString());
        var copiedCatalog = new ApplicationDeploymentCatalogStore(new TestHostEnvironment(copy), options);
        var pending = new ApplicationDeploymentDefinitionMutationStore(copiedCatalog);
        const string installKey = "managed-compose-install";
        var owner = ObservationRequestAccess.Owner(new(Environment.MachineName, DeleteScope.UserId, DeleteScope.WorkspaceId,
            DeleteScope.DeviceId, DeleteScope.SessionId, null, RelaxKonOS.Server.Observations.ObservationPolicy.Deployment, null));
        var requestReference = ApplicationDeploymentValidation.Reference(JsonSerializer.Serialize(
            new { Owner = owner, Request = request }, RelaxKonOsJsonOptions.Default));
        Task<CatalogApplicationInstallDto> ReplayInstall(Func<ApplicationDto, DeploymentOperationDto> resolve) =>
            pending.InstallAsync(DeleteScope.UserId.ToString(), installKey, requestReference, () => Task.CompletedTask,
                _ => throw new InvalidOperationException("Replayed template install must not run."), resolve, default);
        DeploymentOperationDto Resolve(ApplicationDto savedApp, string key) =>
            coordinator.FindCatalogInstall(new(savedApp.Id, DeploymentOperationKind.Deploy, release.Bind(request, true).Source,
                ExpectedUpdatedAt: savedApp.UpdatedAt, ManagedComposeInstall: true, RequestOwner: owner), DeleteScope.UserId.ToString(), key);
        try
        {
            await ReplayInstall(savedApp => Resolve(savedApp, "missing-operation"));
            throw new InvalidOperationException("An unverified operation must not be dispatched or accepted.");
        }
        catch (ApplicationDeploymentException error) when (error.ProblemCode == ApplicationDeploymentProblemCodes.ResourceConflict) { }
        var recovered = await ReplayInstall(savedApp => Resolve(savedApp, installKey));
        pending = new ApplicationDeploymentDefinitionMutationStore(new ApplicationDeploymentCatalogStore(new TestHostEnvironment(copy), options));
        var replayed = await ReplayInstall(_ => throw new InvalidOperationException("Recovered receipt was not durable."));
        Check(recovered.Operation.OperationId == original.Operation.OperationId && replayed.Operation.OperationId == original.Operation.OperationId
            && compose.ManagedDeployCalls == 1, "Only the original operation may finish the receipt.");
        Console.WriteLine("PASS incomplete install verifies existing operation, refuses missing operation and reopens without dispatch.");

        var originalChild = dispatch.ObserveOriginal(original.Operation.OperationId)!;
        Check(application.ManagedComposeProof is { Length: > 64 } && await install.RecoverAsync(original, originalChild, default),
            "The original activation must verify after both receipts are committed.");
        var db = engine.Containers.Values.Single(c => c.Labels["com.docker.compose.service"] == "db");
        engine.Containers[db.Name] = db with { Id = new string('d', 64) };
        Check(!await install.RecoverAsync(original, originalChild, default), "A replacement database cannot inherit the original activation.");
        engine.Containers[db.Name] = db;
        var created = engine.ComposeCreated;
        engine.ComposeCreated = "2026-01-01T00:00:01Z";
        Check(!await install.RecoverAsync(original, originalChild, default), "Volume identity includes native creation time.");
        engine.ComposeCreated = created;
        engine.ComposeWritable = false;
        try
        {
            await install.RecoverAsync(original, originalChild, default);
            throw new InvalidOperationException("Changed mount access must fail closed.");
        }
        catch (DockerReadException error) when (error.ProblemCode == "docker.invalid_inventory") { }
        engine.ComposeWritable = true;
        Check(catalog.Find(application.Id) == application, "A failed verification must leave the original binding untouched.");
        catalog.Update(application.Id, item => item with { ManagedComposeProof = "corrupt" });
        Check(!await install.RecoverAsync(original, originalChild, default)
            && catalog.Find(application.Id)?.ManagedComposeProof == "corrupt" && compose.ManagedDeployCalls == 1,
            "Corrupt activation proof must never authorize automatic rebinding.");
        Console.WriteLine("PASS managed Compose recovery rejects replaced database, recreated volume, changed access and corrupt proof.");

        catalog.Update(application.Id, item => item with { CurrentRevisionId = null, ManagedComposeProof = null, ContainerName = null, ContainerId = null, DesiredState = ApplicationDesiredState.Stopped });
        var mismatched = original with { Operation = original.Operation with { TargetRevisionNumber = 2 } };
        Check(!await install.RecoverAsync(mismatched, originalChild, default)
            && catalog.Find(application.Id)?.CurrentRevisionId is null,
            "Recovery must not activate a revision whose number differs from the original receipt.");
        operations.Update(original.Operation.OperationId, prior => prior with
        {
            State = DeploymentOperationState.Interrupted,
            Stage = DeploymentStage.Interrupted,
            RecoveryProblemCode = ApplicationManagedComposeDispatch.OutcomeUnknown,
        }, "test-before-activation");
        Expect(() => coordinator.Start(new(application.Id, DeploymentOperationKind.Deploy,
            new(ImageReference: release.ImageReference)), "catalog-test", "new-while-unverified"),
            ApplicationDeploymentProblemCodes.ResourceConflict);
        await coordinator.StartAsync(default);
        http.DefaultRequestHeaders.Add("X-Other-Workspace", "1");
        using (var foreign = await http.PostAsJsonAsync(ApplicationDeploymentApiRoutes.CatalogInstall, request, RelaxKonOsJsonOptions.Default))
            Check(foreign.StatusCode == HttpStatusCode.Conflict &&
                (await foreign.Content.ReadAsStringAsync()).Contains(ApplicationDeploymentProblemCodes.IdempotencyConflict),
                "A second workspace obtained the original install receipt.");
        http.DefaultRequestHeaders.Remove("X-Other-Workspace");
        Console.WriteLine("PASS catalog installation replay rejected another workspace before dispatch.");
        using var replay = await http.PostAsJsonAsync(ApplicationDeploymentApiRoutes.CatalogInstall, request, RelaxKonOsJsonOptions.Default);
        var repeated = (await replay.Content.ReadFromJsonAsync<CatalogApplicationInstallDto>(RelaxKonOsJsonOptions.Default))!;
        Check(repeated.Operation.OperationId == original.Operation.OperationId && compose.ManagedDeployCalls == 1
            && operations.Get(original.Operation.OperationId)?.Operation.State == DeploymentOperationState.Succeeded
            && catalog.Find(application.Id)?.CurrentRevisionId == application.CurrentRevisionId && !secrets.Has(application.Id, "password", 2),
            "Reconciliation must restore the original activation without another project or secret version.");
        Console.WriteLine($"Managed catalog install activated and recovered original app {original.Operation.OperationId} and Compose {original.Compose!.ReceiptId}.");

        var delete = new DeploymentRequest(application.Id, DeploymentOperationKind.Delete, ExpectedUpdatedAt: catalog.Find(application.Id)!.UpdatedAt, DeleteConfirmed: true, DeletionScope: DeleteScope);
        Expect(() => coordinator.Start(delete with { DeleteConfirmed = false }, "catalog-test", "no-confirmation"),
            ApplicationDeploymentProblemCodes.ConfirmationRequired);
        Expect(() => coordinator.Start(delete with { DeleteVolumes = true }, "catalog-test", "no-volume-purge"),
            ApplicationDeploymentProblemCodes.NotSupported);

        async Task<DeploymentEntry> RunDelete(string key)
        {
            var op = coordinator.Start(delete, "catalog-test", key);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            while (coordinator.Get(op.OperationId)?.State is DeploymentOperationState.Queued or DeploymentOperationState.Running)
                await Task.Delay(20, deadline.Token);
            return operations.Get(op.OperationId)!;
        }

        engine.ComposeCreated = "2026-03-02T12:00:00Z";
        var driftedRemoval = await RunDelete("compose-drifted");
        Check(driftedRemoval.Operation.State == DeploymentOperationState.Failed && driftedRemoval.Compose is null && engine.ComposeCommands.Count == 0,
            "Native ownership drift must fail before any Docker command or dispatch.");
        engine.ComposeCreated = created;
        compose.Observed = [];
        var retained = await RunDelete("compose-retain");
        var after = catalog.Find(application.Id)!;
        var child = dispatch.ObserveOriginal(retained);
        Check(retained.Operation.State == DeploymentOperationState.Succeeded && retained.Compose?.ReceiptId is not null &&
            child?.Kind == DockerStackOperationKind.Delete && after.DesiredState == ApplicationDesiredState.Retained &&
            after.ManagedComposeProof is not null && after.ContainerId is null && after.CurrentRevisionId == application.CurrentRevisionId &&
            secrets.Has(application.Id, "password", 1) && engine.ComposeCommands.SequenceEqual([
                "stop " + application.ContainerId, "remove " + application.ContainerId, "stop " + db.Id, "remove " + db.Id,
                "network " + new string('c', 64)]), $"Unexpected retention result {retained.Operation.State} {retained.Operation.ProblemCode}.");
        Check((await RunDelete("compose-retain")).Operation.OperationId == retained.Operation.OperationId &&
            await install.RecoverAsync(retained, child!, default) && engine.ComposeCommands.Count == 5,
            "Restoring a completed retention must not run another native command.");
        Console.WriteLine("PASS managed Compose retains original revision and volumes, checks drift before dispatch and replays without writes.");

        var activeBinding = secrets.ReadCompose(after, catalog.FindRevision(after.CurrentRevisionId!.Value)!)!;
        var reloaded = new ApplicationDeploymentCatalogStore(new TestHostEnvironment(root), options);
        var claim = reloaded.ComposeClaims(activeBinding, secrets).Single();
        var sealedVolume = secrets.ProtectVolume(claim);
        Check(after.Volumes.Length == 0 && claim.Key == "db-data" && claim.Name == engine.Volume!.Name &&
            secrets.AuthenticVolume(claim, sealedVolume) && !secrets.AuthenticVolume(claim with { ManagedCompose = false }, sealedVolume),
            "The database volume must survive reopening independently of the web service volume list.");
        Expect(() => reloaded.ComposeClaims(activeBinding with { Volumes = new() }, secrets), ApplicationDeploymentProblemCodes.ResourceConflict);
        Console.WriteLine("PASS managed database volume survived catalog reopen and rejected a changed owner kind or incomplete set.");

        var reinstall = new DeploymentRequest(application.Id, DeploymentOperationKind.Reinstall, RevisionId: after.CurrentRevisionId, ExpectedUpdatedAt: after.UpdatedAt);
        Expect(() => coordinator.Start(reinstall with { RevisionId = Guid.NewGuid() }, "catalog-test", "wrong-revision"),
            ApplicationDeploymentProblemCodes.DefinitionConflict);
        async Task<DeploymentEntry> RunReinstall(string key)
        {
            var op = coordinator.Start(reinstall, "catalog-test", key);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            while (coordinator.Get(op.OperationId)?.State is DeploymentOperationState.Queued or DeploymentOperationState.Running)
                await Task.Delay(20, deadline.Token);
            return operations.Get(op.OperationId)!;
        }
        engine.ComposeCreated = "2026-04-01T00:00:00Z";
        var changed = await RunReinstall("compose-reinstall-drift");
        Check(changed.Operation.State == DeploymentOperationState.Failed && changed.Compose is null && compose.ManagedDeployCalls == 1,
            "A replaced volume must block reinstall before creating services.");
        engine.ComposeCreated = created;
        var restored = await RunReinstall("compose-reinstall");
        var current = catalog.Find(application.Id)!;
        Check(restored.Operation.State == DeploymentOperationState.Succeeded && restored.Operation.TargetRevisionId == after.CurrentRevisionId &&
            current.CurrentRevisionId == after.CurrentRevisionId && current.DesiredState == ApplicationDesiredState.Running &&
            current.ManagedComposeProof != after.ManagedComposeProof && catalog.ReadRevisions(application.Id).Length == 1 &&
            sameSecret && !secrets.Has(application.Id, "password", 2) && compose.ManagedDeployCalls == 2,
            $"Reinstall must restore the original inputs, got {restored.Operation.State} {restored.Operation.ProblemCode}.");
        Check((await RunReinstall("compose-reinstall")).Operation.OperationId == restored.Operation.OperationId &&
            await install.RecoverAsync(restored, dispatch.ObserveOriginal(restored)!, default) &&
            !await install.RecoverAsync(original, originalChild, default) && !await install.RecoverAsync(retained, child!, default) &&
            compose.ManagedDeployCalls == 2 && engine.ComposeCommands.Count == 5,
            "Only the current activation receipt may verify after reinstall, even when test IDs are reused.");
        Console.WriteLine("PASS managed Compose reinstall checks original volume and image identities, preserves one revision and rejects stale receipts.");

        var scope = new RelaxKonOS.Server.Stateless.BusinessRemovalScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        compose.Observed = [];
        Expect(() => coordinator.Start(delete, "catalog-test", "stale-compose-retain"),
            ApplicationDeploymentProblemCodes.DefinitionConflict);
        delete = delete with { ExpectedUpdatedAt = catalog.Find(application.Id)!.UpdatedAt };
        var final = await RunDelete("compose-retain-again");
        Check(final.Operation.State == DeploymentOperationState.Succeeded, "New activation must support a second retention.");
        var review = await manager.ReviewRemovalAsync(application.Id, scope, default);
        Check(review.PreservedVolumeCount == 1 && review.SecretVersionCount == 1 && review.RevisionId == after.CurrentRevisionId,
            "Review must count all service volumes, not just web volumes.");
        var removalRequest = new CatalogRemovalRequest(review, application.Id, application.Name);
        async Task<CatalogRemovalReceipt> Apply() => await manager.ApplyRemovalAsync(application.Id, scope, removalRequest, () => true, default);
        var offline = await manager.ReviewRemovalAsync(application.Id, scope, default, uninstall: true);
        var selected = await manager.ConfirmUninstallAsync(application.Id, scope, removalRequest with { Review = offline }, default);
        var deploymentRoot = Path.GetDirectoryName(installReceipts)!;
        Check(selected.MatchesRoots(new(deploymentRoot, deploymentRoot)) &&
            ApplicationDeploymentCatalogStore.ReadUninstallClaims(Path.GetDirectoryName(installReceipts)!, application.Id, selected.Engine)!.Single() == claim,
            "The sealed snapshot must identify the same original database volume.");
        engine.ComposeCreated = "2026-04-01T00:00:00Z";
        try
        {
            await Apply();
            throw new InvalidOperationException("Volume drift after review cannot retire the definition.");
        }
        catch (ApplicationDeploymentException error) when (error.ProblemCode == ApplicationDeploymentProblemCodes.ResourceConflict) { }
        Check(catalog.Find(application.Id) != null && secrets.Has(application.Id, "password", 1), "A refused write changed the source.");
        engine.ComposeCreated = created;
        var receipt = await Apply();
        var volume = catalog.RetainedVolumes(scope).Single();
        Check(await Apply() == receipt && catalog.Find(application.Id) == null && !secrets.Has(application.Id, "password", 1) &&
            catalog.ReadRevisions(application.Id).Length == 0 && volume.Name == claim.Name &&
            catalog.RetainedVolumes(scope with { WorkspaceId = Guid.NewGuid() }).Length == 0 &&
            (await manager.ReviewVolumeAsync(application.Id, volume.Key, scope, default)).Name == volume.Name,
            "Only the original volume and scoped receipt may survive instance retirement.");
        var volumeReview = await manager.ReviewVolumeAsync(application.Id, volume.Key, scope, default);
        var removal = new RetainedVolumeRequest(volumeReview, application.Id, volume.Name);
        Task<RetainedVolumeReceipt> RemoveVolume() =>
            manager.ApplyVolumeAsync(application.Id, volume.Key, scope, removal, () => true, default);
        var commands = engine.ComposeCommands.Count;
        using (LocalEngineWrites.TryBuild() ?? throw new Exception("Unexpected writer before volume removal"))
        {
            try
            {
                await RemoveVolume();
                throw new InvalidOperationException("Git build admitted independent volume removal.");
            }
            catch (ApplicationDeploymentException error) when (error.ProblemCode == ApplicationDeploymentProblemCodes.ResourceConflict) { }
            Check(catalog.VolumeReceipt(application.Id, volume.Key, volumeReview.PlanId, scope) == null &&
                engine.ComposeCommands.Count == commands, "Refused removal must not reserve a receipt or send DELETE.");
        }
        var deleted = await RemoveVolume();
        Check(deleted.Outcome == RetainedVolumeOutcome.Removed && engine.Volume == null,
            "The original review must remain usable after Git drains.");
        using (LocalEngineWrites.TryBuild() ?? throw new Exception("Volume cleanup did not release the Engine"))
            Check(await RemoveVolume() == deleted && engine.ComposeCommands.Count == commands + 1,
                "Volume replay during a build must not dispatch another DELETE.");
        Console.WriteLine("PASS detached volume conflict before reservation, verified one DELETE after drain, replay during build");
        Console.WriteLine("PASS managed instance retirement counts the database, pins offline claims, rejects drift and retains scoped volume evidence.");
    }

    private static async Task VerifyManagedComposeRecoveryAsync(string root)
    {
        Directory.CreateDirectory(root);
        var environment = new TestHostEnvironment(root);
        var options = new ApplicationDeploymentOptions();
        var store = new ApplicationDeploymentOperationStore(environment, options);
        var lifetime = new TestApplicationLifetime();
        var compose = new FakeComposeService();
        var dockerRoot = Path.Combine(root, "docker");
        using var docker = DockerChecks.NewStackCoordinator(dockerRoot, compose, lifetime, 4);
        await docker.StartAsync(default);
        var dispatcher = new ApplicationManagedComposeDispatch(store, docker);
        var release = ApplicationCatalog.Require("fixture-web-db-plan", "1.0.0");
        const string actor = "compose-recovery-actor";
        const string revision = "credential-version-reference";
        const string secret = "synthetic-value-for-compose-recovery";
        var fingerprint = ApplicationDeploymentOperationStore.Reference("fixture-request");
        var inputs = new Dictionary<string, IReadOnlyDictionary<string, string>>
        {
            ["web"] = new Dictionary<string, string> { ["DB_PASSWORD"] = secret },
            ["db"] = new Dictionary<string, string> { ["POSTGRES_PASSWORD"] = secret },
        };

        (DeploymentOperationDto Operation, Guid RevisionId, ManagedComposePlan Plan, string Key) Prepare(string key, int port)
        {
            var applicationId = Guid.NewGuid();
            var entry = store.Create(applicationId, "compose-fixture", DeploymentOperationKind.Deploy, actor, key, fingerprint, out _);
            var operation = store.Update(entry.Operation.OperationId, prior => prior with
            {
                State = DeploymentOperationState.Running,
                Stage = DeploymentStage.Creating,
                Cancellable = false,
                TargetRevisionId = Guid.NewGuid(),
                TargetRevisionNumber = 1,
            }, "test-dispatch-stage");
            return (operation, operation.TargetRevisionId!.Value, release.CompileTopology(applicationId, port), key);
        }

        var binding = Prepare("candidate-binding", 18086);
        var bindingId = binding.Operation.OperationId;
        var candidate = new string('c', 64);
        Expect(() => store.Update(bindingId, op => op, "candidate", candidateContainerId: "short"),
            ApplicationDeploymentProblemCodes.InvalidRequest);
        store.Update(bindingId, op => op, "candidate", candidateContainerId: candidate);
        Expect(() => store.Update(bindingId, op => op, "candidate", candidateContainerId: new string('a', 64)),
            ApplicationDeploymentProblemCodes.ResourceConflict);
        var failure = new DeploymentFailure(ApplicationDeploymentProblemCodes.HealthCheckTimeout,
            ApplicationDeploymentProblemCodes.RecoveryFailed);
        var unresolved = failure.Outcome(false);
        Check(unresolved.State == DeploymentOperationState.Interrupted &&
            unresolved.ProblemCode == ApplicationDeploymentProblemCodes.HealthCheckTimeout &&
            unresolved.RecoveryProblemCode == ApplicationDeploymentProblemCodes.CandidateUnverified &&
            failure.Outcome(true).RecoveryProblemCode == ApplicationDeploymentService.RetainedOutcomeUnknown,
            "Failed compensation lost the cause or selected the wrong recovery path.");
        var held = store.Update(bindingId, op => op with
        {
            State = unresolved.State, Stage = DeploymentStage.Interrupted, ProblemCode = unresolved.ProblemCode,
            RecoveryProblemCode = unresolved.RecoveryProblemCode
        }, "completed");
        var restored = new DeploymentFailure(ApplicationDeploymentProblemCodes.HealthCheckTimeout,
            ApplicationDeploymentProblemCodes.PreviousInstanceRestored).Outcome(false);
        Check(restored.State == DeploymentOperationState.Failed &&
            !ApplicationDeploymentOperationStore.BlocksMutation(held with { State = restored.State,
                RecoveryProblemCode = restored.RecoveryProblemCode }) &&
            ApplicationDeploymentOperationStore.BlocksMutation(held with { RecoveryProblemCode = failure.Outcome(true).RecoveryProblemCode }),
            "The recovery fence did not distinguish restored and retained outcomes.");
        Console.WriteLine("PASS failed compensation preserves initial cause, blocks ordinary and retained writes, verified restoration releases admission.");
        Check(ApplicationDeploymentOperationStore.BlocksMutation(held) && store.Get(bindingId)?.CandidateContainerId == candidate,
            "An unverified candidate must keep the original full ID and block mutations.");
        store.Update(bindingId, op => op with { RecoveryProblemCode = null }, "recovered");

        var normal = Prepare("normal", 18083);
        Expect(() => store.PrepareComposeDispatch(normal.Operation.OperationId, normal.Plan.InstanceId, Guid.NewGuid(),
            new(fingerprint, fingerprint)), ApplicationDeploymentProblemCodes.IdempotencyConflict);
        var receipt = await dispatcher.DispatchAsync(normal.Operation.OperationId, normal.RevisionId, normal.Plan, inputs, revision, default);
        Check(store.Get(normal.Operation.OperationId)?.Compose?.ReceiptId == receipt.OperationId,
            "Normal acceptance must persist the child ID.");

        var accepted = Prepare("accepted-before-association", 18084);
        var missing = Prepare("intent-without-receipt", 18085);
        foreach (var pending in new[] { accepted, missing })
        {
            var definition = pending.Plan.RenderDeployment(out _, inputs);
            Check(store.PrepareComposeDispatch(pending.Operation.OperationId, pending.Plan.InstanceId, pending.RevisionId,
                new(DockerStackValidation.DefinitionVersion(definition.Name, definition.ComposeYaml),
                    DockerStackValidation.Reference(revision))), "The app intent must precede any Docker admission.");
        }
        // Persist only the child receipt to reproduce the durable boundary of a process exit.
        var lostResponse = await docker.DeployManagedAsync(accepted.Plan, inputs, accepted.Operation.OperationId, revision, default);
        Check(store.Get(accepted.Operation.OperationId)?.Compose?.ReceiptId is null, "The acceptance-response window must start unassociated.");
        using (var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
        {
            while (new[] { receipt.OperationId, lostResponse.OperationId }.Any(id =>
                docker.Get(id)?.State is DockerStackOperationState.Queued or DockerStackOperationState.Running))
                await Task.Delay(20, budget.Token);
        }
        await docker.StopAsync(default);
        var calls = compose.ManagedDeployCalls;
        using var reopenedDocker = DockerChecks.NewStackCoordinator(dockerRoot, compose, lifetime, 4);
        var reopened = new ApplicationDeploymentOperationStore(environment, options);
        var recovery = new ApplicationManagedComposeDispatch(reopened, reopenedDocker);
        var noActivation = new ApplicationDeploymentService(null!, null!, null!, null!, null!, options, environment,
            new(), null!, NullLogger<ApplicationDeploymentService>.Instance, ApplicationArchiveExecution.Bundled);
        var coordinator = new ApplicationDeploymentCoordinator(reopened, null!, noActivation, options, new(), lifetime,
            new CatalogUpdateEventPublisher(), NullLogger<ApplicationDeploymentCoordinator>.Instance, recovery);
        await coordinator.StartAsync(default);

        foreach (var pending in new[] { accepted, missing })
        {
            var operationId = pending.Operation.OperationId;
            var id = pending.Operation.ApplicationId;
            var same = reopened.FindIdempotent(id, DeploymentOperationKind.Deploy, actor, pending.Key, fingerprint);
            Check(same?.Operation.OperationId == operationId
                && same.Operation.RecoveryProblemCode == ApplicationManagedComposeDispatch.OutcomeUnknown
                && reopened.HasUnresolvedOutcome(id), "Unverified Compose intent must keep its original ID and mutation fence.");
            Expect(() => reopened.Create(id, "compose-fixture", DeploymentOperationKind.Deploy, actor, "conflicting-" + pending.Key, fingerprint, out _), ApplicationDeploymentProblemCodes.ResourceConflict);
        }
        Check(reopened.Get(accepted.Operation.OperationId)?.Compose?.ReceiptId == lostResponse.OperationId
            && reopened.Get(missing.Operation.OperationId)?.Compose?.ReceiptId is null,
            "Startup must associate an existing child by its original key and retain the missing case.");
        Check((await recovery.DispatchAsync(accepted.Operation.OperationId, accepted.RevisionId, accepted.Plan, inputs, revision, default)).OperationId
            == lostResponse.OperationId, "The handoff retry must return the original child.");
        try
        {
            await recovery.DispatchAsync(missing.Operation.OperationId, missing.RevisionId, missing.Plan, inputs, revision, default);
            throw new Exception("A missing receipt must block replay.");
        }
        catch (ApplicationDeploymentException error) when (error.ProblemCode == ApplicationManagedComposeDispatch.OutcomeUnknown) { }
        Check(compose.ManagedDeployCalls == calls && calls == 2
            && !File.ReadAllText(Path.Combine(root, options.RootDirectory, "operations.json")).Contains(secret, StringComparison.Ordinal),
            "Recovery must not dispatch a third child or persist the plaintext credential.");
        Console.WriteLine($"Managed Compose handoff preserved parent {accepted.Operation.OperationId} and child {lostResponse.OperationId}; missing receipt kept fenced.");
    }

    private static void VerifyTopologyManifest()
    {
        var release = ApplicationCatalog.Require("fixture-web-db-plan", "1.0.0");
        var web = release.Services.Single(service => service.Id == "web");
        var db = release.Services.Single(service => service.Id == "db");
        Check(!(release with { Services = [web, db with { DependsOn = ["web"] }] }).IsValid(),
            "A service dependency cycle cannot be admitted.");
        Check(!(release with { Services = [web with { DependsOn = ["external"] }, db] }).IsValid(),
            "An undeclared dependency cannot be admitted.");
        var password = release.Fields.Single();
        Check(!(release with { Fields = [password with { Bindings = [new("external", "PASSWORD")] }] }).IsValid(),
            "A package field cannot inject values into an undeclared service.");
        var compiled = release.CompileTopology(Guid.NewGuid(), 18083);
        Check(compiled.Services.Count == 2 && compiled.Services.Single(service => service.Id == "db").EnvironmentNames.SequenceEqual(["POSTGRES_PASSWORD"]),
            "Both service identities and the database secret target must be carried in the plan.");
        Expect(() => release.Bind(new(release.Id, release.Version, "not-deployed", 18083, [], true)), ApplicationDeploymentProblemCodes.NotSupported);
        Console.WriteLine("Managed catalog topology rejects cycles and undeclared injection targets before installation.");
    }

    private static void VerifyManifestDirectory(string root)
    {
        var directory = Directory.CreateDirectory(Path.Combine(root, "packages")).FullName;
        var original = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Assets", "ApplicationCatalog", "personal-site.json"));
        var source = Path.Combine(directory, "original.json");
        var addition = Path.Combine(directory, "addition.json");
        File.WriteAllText(source, original);
        Check(ApplicationCatalog.Load(directory) is [{ Id: "personal-site", Version: "1.0.0" }], "The server must read packaged JSON.");
        File.WriteAllText(addition, original.Replace("\"1.0.0\"", "\"1.1.0\"", StringComparison.Ordinal));
        Check(ApplicationCatalog.Load(directory).Select(release => release.Version).ToHashSet().SetEquals(["1.0.0", "1.1.0"]),
            "The same reader must admit two exact versions from package files.");

        foreach (var invalid in new[]
        {
            original,
            original.Replace("\"3\"", "\"2\"", StringComparison.Ordinal),
            original.Replace("\"schemaVersion\": \"3\"", "\"schemaVersion\": \"3\", \"schemaVersion\": \"3\"", StringComparison.Ordinal),
            original.Replace("\"healthPath\"", "\"privileged\": true, \"healthPath\"", StringComparison.Ordinal),
            original.Replace("docker.io/library/nginx@sha256:", "nginx:latest", StringComparison.Ordinal),
        })
        {
            File.WriteAllText(addition, invalid);
            try { ApplicationCatalog.Load(directory); throw new Exception("Unsafe catalogue was admitted."); }
            catch (InvalidDataException) { }
        }
    }

    private static async Task VerifyEngineBoundariesAsync()
    {
        var engine = DispatchProxy.Create<IDockerEngineService, CatalogUpdateEngine>();
        var fixture = (CatalogUpdateEngine)(object)engine;
        var runtime = new ApplicationDeploymentRuntime(engine, new(), new FixtureHttpClientFactory([]), NullLogger<ApplicationDeploymentRuntime>.Instance);
        var reference = ApplicationCatalog.Require("personal-site", "1.0.0").ImageReference;
        fixture.Image = new("sha256:" + new string('a', 64), "linux", "amd64", [reference]);
        Check((await runtime.ResolveImageIdentityAsync(reference, "linux/amd64", default)).ImageId == fixture.Image.Id,
            "A pulled digest must bind the observed immutable Engine image ID.");
        fixture.Image = fixture.Image with { RepositoryDigests = [] };
        Check((await runtime.ResolveImageIdentityAsync(reference, "linux/amd64", default)).ImageId is null,
            "An image without the declared digest cannot activate.");
        fixture.Image = fixture.Image with { RepositoryDigests = [reference], Architecture = "arm64" };
        Check((await runtime.ResolveImageIdentityAsync(reference, "linux/amd64", default)).ImageId is null,
            "A mismatched image platform cannot activate.");

        var publicId = "sha256:" + new string('b', 64);
        var privateId = "sha256:" + new string('c', 64);
        fixture.ListedImages = [new(privateId, "mirror.example/library/busybox", "1.37", "", ""),
            new(publicId, "busybox", "1.37", "", "")];
        foreach (var tag in new[] { "busybox:1.37", "library/busybox:1.37", "docker.io/library/busybox:1.37", "index.docker.io/busybox:1.37" })
            Check((await runtime.ResolveImageIdentityAsync(tag, "linux/amd64", default)).ImageId == publicId,
                $"Docker Hub tag {tag} must resolve to its observed image ID.");
        Check((await runtime.ResolveImageIdentityAsync("mirror.example/library/busybox:1.37", "linux/amd64", default)).ImageId == privateId,
            "An explicitly addressed registry must retain its own image identity.");

        Check(!VolumeSnapshot.Valid(new("relaxkonos-ca-project_db", "local", "remove")),
            "Docker Manager cannot review removal of a reserved application volume.");

        var owner = Guid.NewGuid();
        var other = Guid.NewGuid();
        var name = ApplicationDeploymentValidation.VolumeName(owner, "data");
        fixture.Calls.Clear();
        fixture.Volume = new(name, "local", "/private",
            ApplicationDeploymentValidation.Labels(other, "other-instance", null, null, null, ApplicationDeploymentValidation.RoleVolume)
                .Select(label => label.Split('=', 2)).ToDictionary(pair => pair[0], pair => pair[1]), []);
        try
        {
            await runtime.RequireRetainedVolumesAsync(owner, [new("data", "/data", false)], default);
            throw new Exception("A matching volume name must not substitute for ownership.");
        }
        catch (ApplicationDeploymentException error)
        {
            Check(error.ProblemCode == ApplicationDeploymentProblemCodes.DriftUnownedResource
                && fixture.Calls.SequenceEqual([nameof(IDockerEngineService.GetVolumeAsync)]),
                "Another instance's volume cannot be selected by name or lead to a Docker mutation.");
        }

        fixture.Volume = new(name, "local", "/private",
            ApplicationDeploymentValidation.Labels(owner, "volume-fixture", null, null, null, ApplicationDeploymentValidation.RoleVolume)
                .Select(label => label.Split('=', 2)).ToDictionary(pair => pair[0], pair => pair[1]), ["canonical"]);
        try
        {
            await runtime.CheckVolumeRemovalAsync(owner, "data", new HashSet<string> { "canonical" }, default);
            throw new Exception("Incomplete creation labels cannot authorize a managed volume.");
        }
        catch (ApplicationDeploymentException error) when (error.ProblemCode == ApplicationDeploymentProblemCodes.DriftUnownedResource) { }
        fixture.Volume = fixture.Volume with
        {
            Labels = ApplicationDeploymentValidation.Labels(owner, "volume-fixture", Guid.NewGuid(), 1, Guid.NewGuid(),
                ApplicationDeploymentValidation.RoleVolume).Select(label => label.Split('=', 2)).ToDictionary(pair => pair[0], pair => pair[1])
        };
        Check(await runtime.CheckVolumeRemovalAsync(owner, "data", new HashSet<string> { "canonical" }, default),
            "Only the bound application may still reference a volume at preflight.");
        fixture.Volume = fixture.Volume with { UsedBy = ["external"] };
        try
        {
            await runtime.CheckVolumeRemovalAsync(owner, "data", null, default);
            throw new Exception("A new external reference after preflight must block volume removal.");
        }
        catch (ApplicationDeploymentException error)
        {
            Check(error.ProblemCode == ApplicationDeploymentProblemCodes.ResourceConflict
                && !fixture.Calls.Contains(nameof(IDockerEngineService.DeleteVolumeAsync)), "Shared volume was sent to the engine.");
        }

        var managedLabel = new Dictionary<string, string> { [DockerStackValidation.ApplicationOwnerLabel] = DockerStackValidation.ApplicationOwnerValue };
        var emptyLabels = new Dictionary<string, string>();
        fixture.Container = new("immutable-container-id", "external-name", "", "", "running", "", "", "", "",
            [], [], [], [], managedLabel);
        Check(DockerApplicationResourcePolicy.IsManagedContainer(fixture.Container),
            "Application owner labels must protect containers independently of the name.");
        fixture.Container = fixture.Container with { Labels = emptyLabels };
        var ordinary = new DockerContainerChange(new string('a', 64), "ordinary", "running", "rename", "replacement");
        Check(ContainerSnapshot.Valid(ordinary) && !ContainerSnapshot.Valid(ordinary with { ContainerId = "alias" })
            && !ContainerSnapshot.Valid(ordinary with { NewName = "RELAXKONOS-CA-other" }),
            "Standalone changes require a full native ID and cannot allocate application names.");

        foreach (var key in new[] { "com.docker.compose.project", "Com.Docker.Compose.Network", "RELAXKONOS.owner" })
        {
            var owned = new Dictionary<string, string> { [key] = "external" };
            try
            {
                LocalDockerInventoryReader.CheckCreationOwner(System.Text.Json.JsonSerializer.SerializeToElement(new { Labels = owned }));
                throw new Exception("Standalone creation attached another owner's resource.");
            }
            catch (DockerReadException error) when (error.ProblemCode == DockerApplicationResourcePolicy.ManagedResource) { }
        }
        Check(!fixture.Calls.Contains(nameof(IDockerEngineService.CreateContainerAsync))
            && !fixture.Calls.Contains(nameof(IDockerEngineService.CreateVolumeAsync)), "Manager validation called a deployment write.");
        Console.WriteLine("Docker Manager ownership checks passed for container mutations and resource ownership labels.");
    }

    private static void Expect(Action action, string problem) {
        try { action(); throw new Exception("Expected " + problem); }
        catch (ApplicationDeploymentException error) { Check(error.ProblemCode == problem, "Unexpected problem code."); }
    }
    private static void Check(bool condition, string message) => TestAssert.Assert(condition, message);
}

internal sealed class RetentionProgress(Action<DeploymentStage> report) : IApplicationDeploymentProgress
{
    public Task ReportAsync(ApplicationDeploymentProgress progress, CancellationToken cancellationToken = default)
    {
        report(progress.Stage);
        return Task.CompletedTask;
    }
}

public class CatalogUpdateEngine : DispatchProxy
{
    public DockerContainerDetailsDto? RetentionContainer { get; set; }
    public bool FailStop { get; set; }
    public List<string> RetentionActions { get; } = [];
    public DockerContainerDetailsDto? Container { get; set; }
    public DockerNetworkDetailsDto? Network { get; set; }
    public DockerStatusDto? ReportedStatus { get; set; }
    public DockerImageIdentity? Image { get; set; }
    public IReadOnlyList<DockerImageDto> ListedImages { get; set; } = [];
    public Dictionary<string, DockerImageIdentity> Images { get; set; } = [];
    public Dictionary<string, DockerContainerDetailsDto> Containers { get; set; } = [];
    public bool LocalCompose { get; set; }
    public List<string> ComposeCommands { get; } = [];
    public bool ComposeWritable { get; set; } = true;
    public string ComposeCreated { get; set; } = "2026-01-01T00:00:00Z";
    public DockerVolumeDetailsDto? Volume { get; set; }
    public TaskCompletionSource<DockerStatusDto> Status { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public System.Collections.Concurrent.ConcurrentBag<string> Calls { get; } = [];
    protected override object? Invoke(MethodInfo? method, object?[]? args) {
        Calls.Add(method!.Name);
        if (RetentionContainer is { } held)
        {
            if (method.Name == nameof(IDockerEngineService.ListContainersAsync))
                return Task.FromResult<IReadOnlyList<DockerContainerDto>>([new(held.Id, held.Name, held.Image, held.State, held.Status)]);
            if (method.Name == nameof(IDockerEngineService.GetContainerAsync) && Equals(args![0], held.Id))
                return Task.FromResult(held);
            if (method.Name == nameof(IDockerEngineService.ApplyContainerActionAsync) && Equals(args![0], held.Id)
                && args[1] is "stop" or "delete")
            {
                RetentionActions.Add((string)args[1]!);
                if (FailStop && Equals(args[1], "stop")) return Task.FromResult(new DockerOperationResult(false, "failed"));
                if (Equals(args[1], "delete")) RetentionContainer = null;
                return Task.FromResult(new DockerOperationResult(true, ""));
            }
        }
        if (method.Name == nameof(IDockerEngineService.ListContainersAsync)) return Task.FromResult<IReadOnlyList<DockerContainerDto>>([]);
        if (method.Name == nameof(IDockerEngineService.ListImagesAsync)) return Task.FromResult(ListedImages);
        if (method.Name == nameof(IDockerEngineService.GetStatusAsync)) { Started.TrySetResult(); return ReportedStatus is { } status ? Task.FromResult(status) : Status.Task; }
        if (method.Name == nameof(IDockerEngineService.UsesLocalComposeEndpointAsync)) return Task.FromResult(LocalCompose);
        if (method.Name == nameof(IDockerEngineService.InspectImageAsync)) return Task.FromResult(Images.GetValueOrDefault((string)args![0]!) ?? Image);
        if (method.Name == nameof(IDockerEngineService.GetVolumeAsync)) return Task.FromResult(Volume);
        if (method.Name == nameof(IDockerEngineService.GetContainerAsync)) return Task.FromResult(Containers.GetValueOrDefault((string)args![0]!) ?? Containers.Values.FirstOrDefault(c => c.Id == (string)args[0]!) ?? Container);
        if (method.Name == nameof(IDockerEngineService.GetNetworkAsync)) return Task.FromResult(Network);
        if (method.Name == nameof(IDockerEngineService.ListVolumesAsync)) return Task.FromResult<IReadOnlyList<DockerVolumeDto>>(
            Volume is { } volume ? [new(volume.Name, volume.Driver, volume.Mountpoint)] : []);
        if (method.Name == nameof(IDockerEngineService.DeleteVolumeAsync)) return Task.FromResult(new DockerOperationResult(true, ""));
        throw new NotSupportedException("Docker writes are outside this fixture.");
    }
}

internal sealed class CatalogUpdateEventPublisher : RelaxKonOS.Server.EventAlerts.IOperationalEventPublisher
{
    public Task PublishAsync(RelaxKonOS.Server.EventAlerts.OperationalEventSignal signal, CancellationToken cancellationToken = default) => Task.CompletedTask;
}
