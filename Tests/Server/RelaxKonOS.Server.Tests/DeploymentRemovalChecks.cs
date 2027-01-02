using RelaxKonOS.Protocol.ServerCenter;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using RelaxKonOS.Server.Storage.Sqlite;
using RelaxKonOS.Server.Stateless;
using Microsoft.Extensions.Hosting;
using Microsoft.AspNetCore.DataProtection;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Server.ApplicationDeployments;

internal static class DeploymentRemovalChecks
{
    public static async Task RunAsync(string root, ApplicationRecord template, RevisionRecord sample)
    {
        var host = new TestHostEnvironment(Directory.CreateDirectory(root).FullName);
        var options = new ApplicationDeploymentOptions();
        var catalog = new ApplicationDeploymentCatalogStore(host, options);
        var keys = new EphemeralDataProtectionProvider();
        var secrets = new ApplicationDeploymentSecretStore(host, options, keys, catalog);
        var operations = new ApplicationDeploymentOperationStore(host, options);
        var app = template with { CatalogTemplateId = null, CatalogTemplateVersion = null, CurrentRevisionId = null };
        var route = new DeploymentSiteBinding("nginx", "original", 18081, new string('A', 64), new string('B', 64));
        var pending = app with { SiteId = "target", SiteInstanceId = null, Domain = null, HostPort = 18089,
            PublishedRoute = route, DesiredState = ApplicationDesiredState.Running };
        var live = sample with { SiteId = route.SiteId, HostPort = route.Port, BindAddress = "127.0.0.1" };
        static bool Admits(ApplicationRecord item, RevisionRecord active) =>
            RelaxKonOS.Server.BackupRecovery.DeploymentCatalogRecovery.CanRestoreSite(item, active);
        Check(Admits(pending, live) && Admits(pending with { SiteId = null }, live)
            && !Admits(pending, live with { SiteId = pending.SiteId }) && !Admits(pending, live with { HostPort = pending.HostPort })
            && !Admits(pending with { PublishedRoute = null }, live)
            && !Admits(pending with { PublishedRoute = route with { DetachVersion = DateTimeOffset.UtcNow } }, live)
            && !Admits(pending with { Domain = "target" }, live));
        Console.WriteLine("Deployment site recovery checked active revision independently of draft and rejected detached or missing bindings.");
        var value = Guid.NewGuid().ToString();
        var other = Guid.NewGuid();
        var create = new DefinitionWrite(new string('1', 64), new string('2', 64), "create", new string('3', 64));
        catalog.Create(app, create);
        Check(catalog.FindReceipt(create)?.Application.Id == app.Id);
        secrets.Set(app.Id, "TOKEN", value);
        secrets.Set(other, "TOKEN", value);
        var revision = catalog.AddRevision(sample with { CatalogTemplateId = null, CatalogTemplateVersion = null }, out _);
        var directory = secrets.Materialize(app.Id, revision.Id, revision.Configuration);
        var input = Path.Combine(directory, "TOKEN");
        var unknown = Path.Combine(directory, "extra");
        var sibling = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(directory)!, Guid.NewGuid().ToString("N"))).FullName;
        var peer = Path.Combine(sibling, "unmanaged");
        File.WriteAllText(peer, value);
        void Preflight() => secrets.CheckMaterialized(app.Id, revision.Id);
        void Release() => secrets.ReleaseMaterialized(app.Id, revision.Id);
        void Prepare() => secrets.Materialize(app.Id, revision.Id, revision.Configuration);
        Preflight();
        File.SetLastWriteTimeUtc(input, DateTime.UtcNow.AddHours(-1));
        var before = File.GetLastWriteTimeUtc(input);
        Prepare();
        Check(File.GetLastWriteTimeUtc(input) == before);
        File.WriteAllText(unknown, value);
        Reject(Prepare);
        Reject(Preflight);
        Reject(Release);
        Check(File.ReadAllText(input) == value && File.ReadAllText(unknown) == value);
        File.Delete(unknown);
        Directory.CreateDirectory(unknown);
        Reject(Release);
        Check(Directory.Exists(unknown) && File.ReadAllText(input) == value);
        Directory.Delete(unknown);
        Preflight();
        File.WriteAllText(input, "changed");
        Reject(Prepare);
        Reject(Release);
        Check(File.ReadAllText(input) == "changed");
        File.WriteAllText(input, value);
        if (OperatingSystem.IsWindows())
        {
            using var locked = File.Open(input, FileMode.Open, FileAccess.Read, FileShare.None);
            Reject(Prepare);
            Reject(Preflight);
            Reject(Release);
        }
        else
        {
            File.Delete(input);
            File.CreateSymbolicLink(input, peer);
            Reject(Prepare);
            Reject(Preflight);
            Reject(Release);
            Check(File.ReadAllText(peer) == value);
            File.Delete(input);
            File.WriteAllText(input, value);
        }
        Release();
        Release();
        Check(!Directory.Exists(directory) && File.ReadAllText(peer) == value &&
            secrets.Reveal(app.Id, "TOKEN", 1) == value && catalog.FindRevision(revision.Id) != null);
        Directory.CreateDirectory(directory);
        Reject(Prepare);
        Check(!File.Exists(input));
        Directory.Delete(directory);
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(directory, sibling);
            Reject(Prepare);
            Check(!File.Exists(Path.Combine(sibling, "TOKEN")) && File.ReadAllText(peer) == value);
            Directory.Delete(directory);
        }
        Console.WriteLine("Deployment mount preparation rejected conflicting or incomplete inputs without overwriting existing files.");
        File.Delete(peer);
        Directory.Delete(sibling);
        Check(secrets.Materialize(app.Id, revision.Id, revision.Configuration) == directory && File.ReadAllText(input) == value);
        Console.WriteLine("Deployment revision mount cleanup refused unexpected entries and drift, preserved siblings, and rematerialized encrypted inputs.");
        File.WriteAllText(unknown, value);
        var deletionScope = new BusinessRemovalScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var request = new DeploymentRequest(app.Id, DeploymentOperationKind.Delete, ExpectedUpdatedAt: app.UpdatedAt,
            DeleteConfirmed: true, DeletionScope: deletionScope);
        var digest = ApplicationDeploymentService.Fingerprint(request);
        var op = operations.Create(app.Id, app.Name, request.Kind, "actor", "delete-key", digest, out _).Operation;
        void Delete() => secrets.RemoveApplication(app, op.OperationId, digest, deletionScope, purge: false);
        Reject(Delete);
        Check(File.ReadAllText(unknown) == value && File.ReadAllText(input) == value);
        File.Delete(unknown);
        File.WriteAllText(input, "modified");
        Reject(Delete);
        Check(File.ReadAllText(input) == "modified" && secrets.Reveal(app.Id, "TOKEN", 1) == value);
        File.WriteAllText(input, value);
        Reject(() => secrets.RemoveApplication(app with { Name = "changed" }, op.OperationId, digest, deletionScope, purge: false));
        Check(catalog.Find(app.Id) == app && File.ReadAllText(input) == value);
        operations.Update(op.OperationId, o => o with
        {
            State = DeploymentOperationState.Running, Stage = DeploymentStage.CleaningUp,
            StartedAt = DateTimeOffset.UtcNow, Cancellable = false
        }, "started");
        var entry = operations.Get(op.OperationId)!;
        Check(!secrets.CommittedDeletion(entry));
        Delete();
        Check(!Directory.Exists(directory) && !secrets.Has(app.Id, "TOKEN", 1) && secrets.Reveal(other, "TOKEN", 1) == value);
        Check(catalog.Find(app.Id) is null && catalog.FindRevision(revision.Id) is null && secrets.CommittedDeletion(entry));
        Reject(() => secrets.CommittedDeletion(entry with { RequestReference = new string('0', 64) }));
        Reject(() => catalog.Create(app));
        catalog.AcknowledgeDeletions([entry.Operation]);
        Check(catalog.PendingDeletion(op.OperationId) is not null);
        var file = Path.Combine(root, options.RootDirectory, "catalog.json");
        var proof = File.ReadAllText(file);
        Reject(() => catalog.FindReceipt(create));
        var plan = $"uplan-{op.OperationId:N}";
        Check(catalog.RemovalReceipt(app.Id, plan, deletionScope)?.ApplicationId == app.Id &&
            catalog.RemovalReceipt(app.Id, plan, deletionScope with { WorkspaceId = Guid.NewGuid() }) == null &&
            !proof.Contains(create.RequestReference, StringComparison.Ordinal));
        Console.WriteLine("PASS ordinary deletion retires the definition snapshot and fences its key within the removal transaction.");
        var broken = JsonNode.Parse(proof)!.AsObject();
        broken["deletions"]![0]!["proof"] = "broken";
        File.WriteAllText(file, broken.ToJsonString());
        await ReopenAsync(keys, valid: false);
        File.WriteAllText(file, proof);
        await ReopenAsync(new EphemeralDataProtectionProvider(), valid: false);
        await ReopenAsync(keys, valid: true);
        Check(!File.ReadAllText(file).Contains("deletions"));
        File.WriteAllText(file, proof); // Termination between terminal receipt and acknowledgement.
        await ReopenAsync(keys, valid: true);
        Check(!File.ReadAllText(file).Contains("deletions"));
        Console.WriteLine("Deployment deletion verified mount ownership, receipt recovery, damaged proof, key loss and exact replay.");

        async Task ReopenAsync(IDataProtectionProvider provider, bool valid)
        {
            var reopened = new ApplicationDeploymentCatalogStore(host, options);
            var store = new ApplicationDeploymentSecretStore(host, options, provider, reopened);
            var history = new ApplicationDeploymentOperationStore(host, options);
            var logs = new ApplicationDeploymentLiveLogs();
            var service = new ApplicationDeploymentService(reopened, store, null!, null!, null!, options, host,
                logs, null!, NullLogger<ApplicationDeploymentService>.Instance, ApplicationArchiveExecution.Bundled);
            var coordinator = new ApplicationDeploymentCoordinator(history, reopened, service, options, logs, new TestApplicationLifetime(),
                new CatalogUpdateEventPublisher(), NullLogger<ApplicationDeploymentCoordinator>.Instance, null!);
            await coordinator.StartAsync(default);
            var replay = coordinator.Start(request, "actor", "delete-key");
            Check(replay.OperationId == op.OperationId && replay.State ==
                (valid ? DeploymentOperationState.Succeeded : DeploymentOperationState.Running));
            Check((reopened.PendingDeletion(op.OperationId) is null) == valid && history.Read().Length == 1);
            Reject(() => coordinator.Start(request with { ExpectedUpdatedAt = app.UpdatedAt.AddTicks(1) }, "actor", "delete-key"));
            Reject(() => coordinator.Start(request with { DeleteVolumes = true }, "actor", "delete-key"));
            Reject(() => coordinator.Start(request with { DeletionScope = deletionScope with { WorkspaceId = Guid.NewGuid() } },
                "actor", "delete-key"));
            if (valid)
            {
                Reject(() => reopened.FindReceipt(create));
                Reject(() => reopened.Create(app));
                Check(reopened.RemovalReceipt(app.Id, plan, deletionScope)?.ApplicationId == app.Id);
                Check(coordinator.Start(request with { DeletionScope = deletionScope with { SessionId = Guid.NewGuid() } },
                    "actor", "delete-key").OperationId == op.OperationId);
            }
            Reject(() => coordinator.Start(request, "other-actor", "delete-key"));
            Reject(() => coordinator.Start(request, "actor", "new-key"));
            await coordinator.StopAsync(default);
        }
    }

    public static async Task RetainedAsync(ApplicationDeploymentManager manager, ApplicationDeploymentCatalogStore catalog,
        ApplicationDeploymentSecretStore secrets, ApplicationRecord sample, RevisionRecord revision,
        IHostEnvironment environment, ApplicationDeploymentOptions options, CatalogComposeInventory inventory,
        CatalogUpdateEngine engine, ApplicationDeploymentManager? live)
    {
        var scope = new BusinessRemovalScope(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var app = sample with { Id = Guid.NewGuid(), Name = "delete-retained", CurrentRevisionId = null, RetainedEngine = null,
            ContainerId = null, ContainerName = null, DesiredState = ApplicationDesiredState.Stopped };
        var id = app.Id;
        var write = new DefinitionWrite(new string('A', 64), new string('B', 64), "install", new string('C', 64));
        var value = Guid.NewGuid().ToString();
        catalog.Create(app, write);
        secrets.Set(id, "TOKEN", value);
        var published = catalog.AddRevision(revision with { Id = Guid.NewGuid(), ApplicationId = id }, out _);
        catalog.Activate(id, published.Id, DateTimeOffset.UtcNow);
        Task<CatalogRemovalReview> Review() => manager.ReviewRemovalAsync(id, scope, default);
        static async Task Refuse(Func<Task> run)
        {
            try { await run(); }
            catch (ApplicationDeploymentException e) when (e.ProblemCode == ApplicationDeploymentProblemCodes.ResourceConflict) { return; }
            throw new InvalidOperationException("Unverified retained deletion accepted.");
        }

        await Refuse(Review);
        RetainedVolumeChecks.Capture(catalog, secrets, app, published);
        Check(catalog.RetainedVolumes(scope).Length == 0);
        var fixtureId = inventory.EngineId;
        if (live != null)
        {
            var selected = new RelaxKonOS.Server.Docker.DockerCliEngineService(new(), new DisabledDockerProxyResolver(),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<RelaxKonOS.Server.Docker.DockerCliEngineService>.Instance);
            inventory.EngineId = (await DeploymentObservationEngine.ForEngine(selected, null).Identify(default)).EngineId;
            await Refuse(() => live.ReviewRemovalAsync(sample.Id, scope, default));
        }
        catalog.MarkRetained(catalog.Find(id)!, ApplicationDeploymentValidation.Reference(inventory.EngineId));
        var review = await Review();
        Check(review.RevisionId == published.Id && review.RevisionCount == 1 && review.PreservedVolumeCount == 1
            && review.SecretVersionCount == 1);
        var request = new CatalogRemovalRequest(review, id, app.Name);
        Task<CatalogRemovalReceipt> Apply(CatalogRemovalRequest body) => manager.ApplyRemovalAsync(id, scope, body, () => true, default);
        inventory.Platform = "windows";
        await Refuse(Review);
        inventory.Platform = "linux";
        var originalEngine = inventory.EngineId;
        var offlineReview = await manager.ReviewRemovalAsync(id, scope, default, uninstall: true);
        inventory.SystemEngineId = "different-system";
        await Refuse(() => manager.ConfirmUninstallAsync(id, scope, request with { Review = offlineReview }, default));
        Check(inventory.EngineId == inventory.SystemEngineId);
        inventory.SystemEngineId = null;
        inventory.EngineId = originalEngine;
        Console.WriteLine("PASS retained removal refused uninstall ticket for different system daemon.");
        inventory.EngineId = "replacement-daemon";
        await Refuse(Review);
        await Refuse(() => manager.ReviewRemovalAsync(id, scope, default, uninstall: true));
        await Refuse(() => Apply(request));
        Console.WriteLine("PASS first review, uninstall authorization review and confirmation all rejected a replacement retention engine.");
        inventory.EngineId = originalEngine;
        var reads = 0;
        inventory.BeforeContainerList = () =>
        {
            if (++reads == 2) inventory.EngineId = "switched-during-list";
        };
        await Refuse(Review);
        Check(reads == 2);
        inventory.EngineId = originalEngine;
        const string renamed = "renamed-after-review";
        reads = 0;
        inventory.BeforeContainerList = () =>
        {
            if (++reads == 2)
                engine.Containers.Add(renamed, new(new string('f', 64), renamed, "image", "", "exited", "", "", "", "",
                    [], [], [], [], new Dictionary<string, string> { [ApplicationDeploymentValidation.ApplicationIdLabel] = id.ToString("D") }));
        };
        await Refuse(() => Apply(request));
        inventory.BeforeContainerList = null;
        Check(reads == 2 && engine.Containers.Remove(renamed) && catalog.Find(id) != null &&
            secrets.Reveal(id, "TOKEN", 1) == value && catalog.RemovalReceipt(id, review.PlanId, scope) == null);
        Console.WriteLine("PASS retained removal refused changed daemon at confirmation, mid-list switch and late renamed stopped container.");
        if (live != null)
        {
            var real = await live.ReviewRemovalAsync(id, scope, default);
            var cli = new RelaxKonOS.Server.Docker.DockerCliEngineService(new(),
                new DisabledDockerProxyResolver(),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<RelaxKonOS.Server.Docker.DockerCliEngineService>.Instance);
            Check(await cli.SelectedLocalEndpointAsync(default) != null);
            var image = (await cli.ListImagesAsync()).Single(row => row.Repository == "busybox" && row.Tag == "1.37");
            var created = await cli.CreateContainerAsync(new("retirement-check-" + id.ToString("N"),
                image.Id, ["true"], Network: "none", Labels: [$"{ApplicationDeploymentValidation.ApplicationIdLabel}={id:D}"]));
            Check(created.Success);
            try
            {
                await Refuse(() => live.ApplyRemovalAsync(id, scope, request with { Review = real }, () => true, default));
                Check((await cli.GetContainerAsync(created.ContainerId!))?.State == "created" &&
                    catalog.RemovalReceipt(id, real.PlanId, scope) == null && secrets.Reveal(id, "TOKEN", 1) == value);
                Console.WriteLine("PASS real noncanonical never-started Docker container blocked removal, preserved container, secret and definition.");
            }
            finally
            {
                Check((await cli.ApplyContainerActionAsync(created.ContainerId!, "delete", new(Force: false, Confirmed: true))).Success);
            }
            inventory.EngineId = fixtureId;
            await Refuse(() => Apply(request with { Review = real }));
            inventory.EngineId = originalEngine;
            Check(catalog.Find(id) != null && secrets.Reveal(id, "TOKEN", 1) == value);
            Console.WriteLine("PASS real local Docker and fixture daemon rejected foreign retention identity and signed review without removing definition or secret.");
        }
        await Refuse(() => Apply(request with { ConfirmedApplicationId = sample.Id }));
        await Refuse(() => Apply(request with { ConfirmedName = sample.Name }));
        await Refuse(() => Apply(request with { Review = review with { SecretVersionCount = 0 } }));
        await Refuse(() => Apply(request with { Review = review with { ExpiresAt = DateTimeOffset.UtcNow.AddDays(-1) } }));
        await Refuse(() => manager.ApplyRemovalAsync(id, scope with { SessionId = Guid.NewGuid() }, request, () => true, default));
        var calls = 0;
        await Refuse(() => manager.ApplyRemovalAsync(id, scope, request, () => ++calls < 3, default));
        Check(calls == 3);
        var mount = secrets.Materialize(id, published.Id, published.Configuration);
        await Refuse(() => Apply(request));
        Check(File.ReadAllText(Path.Combine(mount, "TOKEN")) == value);
        secrets.ReleaseMaterialized(id, published.Id);
        secrets.Set(id, "TOKEN", Guid.NewGuid().ToString());
        await Refuse(() => Apply(request));
        Check(catalog.Find(id) != null && secrets.Has(id, "TOKEN", 2));

        inventory.EngineId = fixtureId;
        if (live != null) manager = live;
        var current = request with { Review = await Review() };
        Check(current.Review.SecretVersionCount == 2);
        OfflineDecision(environment, options, scope, current.Review, sample.Id);
        var receipt = await Apply(current);
        Check(receipt == await Apply(current) && receipt.PlanId == current.Review.PlanId);
        if (live != null) Console.WriteLine("PASS same real Docker engine accepted temporary catalog removal, original receipt replayed.");
        var reopened = new ApplicationDeploymentCatalogStore(environment, options);
        var reloaded = new ApplicationDeploymentSecretStore(environment, options,
            DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(environment.ContentRootPath, "keys"))), reopened);
        Check(reopened.Find(id) == null && reopened.ReadRevisions(id).Length == 0
            && !reloaded.Has(id, "TOKEN", 1) && !reloaded.Has(id, "TOKEN", 2));
        Check(reopened.RemovalReceipt(id, receipt.PlanId, scope with { SessionId = Guid.NewGuid() }) == receipt
            && reopened.RemovalReceipt(id, receipt.PlanId, scope with { WorkspaceId = Guid.NewGuid() }) == null
            && reopened.RemovalReceipt(sample.Id, receipt.PlanId, scope) == null);
        Check(reloaded.Reveal(sample.Id, "TOKEN", 1) == "retained_secret" && reopened.Find(sample.Id) != null);
        Reject(() => reopened.FindReceipt(write));
        Reject(() => reopened.Create(app));
        Check(reopened.RetainedVolumes(scope).Single().InstanceRemovalPlanId == receipt.PlanId);
        Console.WriteLine("Deployment retained removal checked scope, review drift, authority loss, residual mounts, receipts and sibling secrets.");
    }

    private static void OfflineDecision(IHostEnvironment original, ApplicationDeploymentOptions options,
        BusinessRemovalScope scope, CatalogRemovalReview review, Guid sibling)
    {
        var code = $"dpl-{review.ApplicationId:N}-{new string('a', 64)}";
        var compose = "cps-" + code[4..];
        Check(ApplicationDeploymentApiRoutes.IsCatalogUninstallAuthorization(code)
            && !ApplicationDeploymentApiRoutes.IsCatalogUninstallAuthorization(code.ToUpperInvariant())
            && OfflineBusinessRemoval.ValidSelection(code, ServerInstallMode.WindowsUser)
            && !OfflineBusinessRemoval.ValidSelection(code, ServerInstallMode.LinuxUser)
            && !OfflineBusinessRemoval.ValidSelection(code + "," + code, ServerInstallMode.WindowsSystem)
            && !OfflineBusinessRemoval.ValidSelection(code + "," + compose, ServerInstallMode.WindowsSystem)
            && OfflineBusinessRemoval.ValidSelection(compose + "," + code, ServerInstallMode.WindowsSystem) == (OperatingSystem.IsLinux() || OperatingSystem.IsWindows()));
        var source = ApplicationDeploymentSecretStore.CatalogRoot(original, options);
        foreach (var separate in new[] { false, true })
        foreach (var custom in new[] { false, true })
        foreach (var interrupt in new[] { false, true })
        {
            var home = new TestHostEnvironment(Directory.CreateDirectory(Path.Combine(original.ContentRootPath,
                $"offline-{custom}-{separate}-{interrupt}")).FullName);
            options = custom ? new() { RootDirectory = "data/custom/apps" } : new();
            var server = Path.Combine(home.ContentRootPath, "data");
            var root = Directory.CreateDirectory(ApplicationDeploymentSecretStore.CatalogRoot(home, options)).FullName;
            if (separate)
            {
                options.SecretDirectory = Directory.CreateDirectory(Path.Combine(server, "private", "inputs")).FullName;
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(options.SecretDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            var roots = new DeploymentUninstallRoots(root, options.SecretDirectory ?? root);
            var secretFile = Path.Combine(roots.Secrets, "secrets.json");
            File.Copy(Path.Combine(source, "secrets.json"), secretFile);
            foreach (var name in new[] { "catalog.json", "operations.json" })
                File.Copy(Path.Combine(source, name), Path.Combine(root, name));
            var keys = DataProtectionProvider.Create(new DirectoryInfo(Path.Combine(original.ContentRootPath, "keys")));
            var catalog = new ApplicationDeploymentCatalogStore(home, options);
            var secrets = new ApplicationDeploymentSecretStore(home, options, keys, catalog);
            var history = new ApplicationDeploymentOperationStore(home, options);
            var id = review.ApplicationId;
            DeploymentUninstallSelection? captured = null;
            secrets.WithDefinition(() => catalog.WithApplication(id, app =>
            {
                captured = catalog.PrepareUninstall(review, scope, secrets, history, app.RetainedEngine!);
                return app;
            }));
            var selection = captured!;
            Check(selection.MatchesRoots(roots) && selection.Ticket != null &&
                ApplicationDeploymentCatalogStore.ReadUninstallClaims(root, id, selection.Engine) == null);
            try
            {
                ApplicationDeploymentCatalogStore.ReadUninstallClaims(root, id, new string('D', 64));
                throw new InvalidOperationException("Offline reader accepted another engine.");
            }
            catch (InvalidDataException) { }
            using var db = new RelaxKonOsDbContext(new DbContextOptionsBuilder<RelaxKonOsDbContext>()
                .UseSqlite("Data Source=:memory:").Options);
            db.Database.OpenConnection();
            using var tx = db.Database.BeginTransaction();
            db.Database.ExecuteSqlRaw("CREATE TABLE application_deployment_roots(relative_path TEXT PRIMARY KEY) STRICT");
            DeploymentUninstallRoots? bound = null;
            bool Bind() => selection.Bind(db, server, value => bound = value);
            var secretRelative = Path.GetRelativePath(home.ContentRootPath, roots.Secrets);
            if (separate)
            {
                Check(!Bind() && bound == null && !selection.MatchesRoots(new(root, root)));
                db.Database.ExecuteSqlInterpolated($"INSERT INTO application_deployment_roots VALUES ({secretRelative})");
            }
            Check(Bind() == !custom);
            if (custom)
            {
                var outside = Path.Combine(home.ContentRootPath, "adjacent");
                db.Database.ExecuteSqlRaw("INSERT INTO application_deployment_roots VALUES ('adjacent')");
                Check(!Bind() && bound == null && !(selection with
                    { RootDigest = ApplicationDeploymentValidation.Reference(outside) }).Bind(db, server, null));
                var relative = Path.GetRelativePath(home.ContentRootPath, root);
                db.Database.ExecuteSqlInterpolated($"INSERT INTO application_deployment_roots VALUES ({relative})");
                Check(Bind() && bound == roots);
                db.Database.ExecuteSqlInterpolated($"DELETE FROM application_deployment_roots WHERE relative_path={relative}");
                Check(!Bind());
                db.Database.ExecuteSqlInterpolated($"INSERT INTO application_deployment_roots VALUES ({relative})");
            }
            Check(bound == roots && !selection.MatchesRoots(new(server, server)));
            var started = false;
            var catalogFile = Path.Combine(root, "catalog.json");
            var operations = Path.Combine(root, "operations.json");
            var bytes = File.ReadAllBytes(operations);
            var drifted = false;
            byte[]? publishedDecision = null;
            bool Commit(bool allowed) => Bind() && ApplicationDeploymentCatalogStore.CommitUninstall(bound!, selection, scope,
                () => allowed, () => started = true, () =>
                {
                    publishedDecision = File.ReadAllBytes(catalogFile);
                    if (interrupt && !custom) throw new OperationCanceledException();
                    if (interrupt)
                    {
                        File.AppendAllText(operations, " ");
                        drifted = true;
                    }
                });
            Check(!Commit(false) && !started);
            if (separate)
            {
                db.Database.ExecuteSqlInterpolated($"DELETE FROM application_deployment_roots WHERE relative_path={secretRelative}");
                Check(!Commit(true) && !started);
                db.Database.ExecuteSqlInterpolated($"INSERT INTO application_deployment_roots VALUES ({secretRelative})");
                var secretBytes = File.ReadAllBytes(secretFile);
                File.AppendAllText(secretFile, " ");
                Check(!Commit(true) && !started);
                File.WriteAllBytes(secretFile, secretBytes);
                var other = secretFile + ".original";
                File.Move(secretFile, other);
                File.Copy(other, secretFile);
                Check(!Commit(true) && !started);
                File.Move(other, secretFile, true);
                var mounts = Directory.CreateDirectory(Path.Combine(roots.Secrets, "mounts", id.ToString("N")));
                var marker = Path.Combine(mounts.FullName, "unknown");
                File.WriteAllText(marker, "unverified");
                Check(!Commit(true) && !started && File.ReadAllText(marker) == "unverified");
                File.Delete(marker);
                Check(Bind() && !File.Exists(Path.Combine(roots.Catalog, "secrets.json")));
            }
            File.Move(operations, operations + ".hidden");
            var exposed = false;
            Check(!selection.Bind(db, server, _ => exposed = true) && !exposed);
            File.Move(operations + ".hidden", operations);
            File.AppendAllText(operations, " ");
            Check(!Commit(true) && !started);
            File.WriteAllBytes(operations, bytes);
            Check(selection.MatchesRoots(roots));
            var initialSecrets = File.ReadAllBytes(secretFile);
            try { Check(Commit(true) && !interrupt); }
            catch (OperationCanceledException) when (interrupt && !custom) { }
            catch (InvalidDataException) when (drifted)
            {
                Check(File.ReadAllBytes(catalogFile).SequenceEqual(publishedDecision!) &&
                    File.ReadAllBytes(secretFile).SequenceEqual(initialSecrets));
                File.WriteAllBytes(operations, bytes);
            }
            Check(drifted == (interrupt && custom));
            if (interrupt)
            {
                var blocked = new ApplicationDeploymentCatalogStore(home, options);
                _ = new ApplicationDeploymentSecretStore(home, options, new EphemeralDataProtectionProvider(), blocked);
                Reject(() => blocked.Find(id));
                Check(secrets.Has(id, "TOKEN", 2));
                var retained = File.ReadAllBytes(secretFile);
                var saved = secretFile + ".original";
                File.Move(secretFile, saved);
                File.Copy(saved, secretFile);
                var replacement = new ApplicationDeploymentCatalogStore(home, options);
                _ = new ApplicationDeploymentSecretStore(home, options, keys, replacement);
                Check(File.ReadAllBytes(secretFile).SequenceEqual(retained));
                Reject(() => replacement.Find(id));
                File.Move(saved, secretFile, true);
                var pendingMount = Directory.CreateDirectory(Path.Combine(roots.Secrets, "mounts", id.ToString("N")));
                var input = Path.Combine(pendingMount.FullName, "unknown");
                File.WriteAllText(input, "unverified");
                var mounted = new ApplicationDeploymentCatalogStore(home, options);
                _ = new ApplicationDeploymentSecretStore(home, options, keys, mounted);
                Reject(() => mounted.Find(id));
                Check(File.ReadAllBytes(secretFile).SequenceEqual(retained) && File.ReadAllText(input) == "unverified");
                File.Delete(input);
                if (separate)
                {
                    // The same physical directory under another name still has the
                    // original file identities. Recovery must require the original path.
                    var moved = roots.Secrets + "-moved";
                    Directory.Move(roots.Secrets, moved);
                    options.SecretDirectory = moved;
                    var switched = new ApplicationDeploymentCatalogStore(home, options);
                    _ = new ApplicationDeploymentSecretStore(home, options, keys, switched);
                    Reject(() => switched.Find(id));
                    Directory.Move(moved, roots.Secrets);
                    options.SecretDirectory = roots.Secrets;
                }
            }
            Check(started && !Commit(true));
            // Simulate losing only the final ticket-clear write after the atomic rename.
            var renamed = new RelaxKonOS.Server.Files.PinnedDirectoryReader([roots.Secrets]);
            var identity = renamed.Identify(secretFile);
            if (!interrupt) File.WriteAllBytes(catalogFile, publishedDecision!);
            // Both sides of the secret rename still have an outstanding decision.
            var pending = File.ReadAllBytes(catalogFile);
            var ciphertext = File.ReadAllBytes(secretFile);
            void RefusePending()
            {
                var unsafeCatalog = new ApplicationDeploymentCatalogStore(home, options);
                _ = new ApplicationDeploymentSecretStore(home, options, keys, unsafeCatalog);
                Reject(() => unsafeCatalog.RemovalReceipt(id, review.PlanId, scope));
                Check(File.ReadAllBytes(catalogFile).SequenceEqual(pending)
                    && File.ReadAllBytes(secretFile).SequenceEqual(ciphertext)
                    && renamed.Identify(secretFile) == identity);
            }

            // A catalog already loaded by Core must not authorize a later disk change.
            var staleCatalog = new ApplicationDeploymentCatalogStore(home, options);
            File.AppendAllText(catalogFile, " ");
            var drift = File.ReadAllBytes(catalogFile);
            _ = new ApplicationDeploymentSecretStore(home, options, keys, staleCatalog);
            Reject(() => staleCatalog.RemovalReceipt(id, review.PlanId, scope));
            Check(File.ReadAllBytes(catalogFile).SequenceEqual(drift)
                && File.ReadAllBytes(secretFile).SequenceEqual(ciphertext)
                && renamed.Identify(secretFile) == identity);
            File.WriteAllBytes(catalogFile, pending);

            var originalOperations = operations + ".original";
            File.Move(operations, originalOperations);
            RefusePending();
            File.Copy(originalOperations, operations);
            RefusePending();
            File.Move(originalOperations, operations, true);
            File.AppendAllText(operations, " ");
            RefusePending();
            File.WriteAllBytes(operations, bytes);
            if (separate)
            {
                var mount = Directory.CreateDirectory(Path.Combine(root, "mounts", id.ToString("N")));
                var unknown = Path.Combine(mount.FullName, "unknown");
                File.WriteAllText(unknown, "foreign");
                RefusePending();
                Check(File.ReadAllText(unknown) == "foreign");
                File.Delete(unknown);

                // Preserve the operation file identity, but put both ledgers in a new directory.
                var prior = root + "-original";
                Directory.Move(root, prior);
                Directory.CreateDirectory(root);
                File.Move(Path.Combine(prior, "operations.json"), operations);
                File.Copy(Path.Combine(prior, "catalog.json"), catalogFile);
                RefusePending();
                File.Move(operations, Path.Combine(prior, "operations.json"));
                // Move the substitute aside first. A pending Windows directory
                // deletion can prevent the original from reclaiming its name.
                var substitute = root + "-substitute";
                Directory.Move(root, substitute);
                Directory.Move(prior, root);
                File.Delete(Path.Combine(substitute, "catalog.json"));
                Directory.Delete(substitute);
            }
            var reopened = new ApplicationDeploymentCatalogStore(home, options);
            var store = new ApplicationDeploymentSecretStore(home, options, keys, reopened);
            Check(reopened.Find(id) == null && reopened.Find(sibling) != null && !store.Has(id, "TOKEN", 2)
                && store.Reveal(sibling, "TOKEN", 1) == "retained_secret"
                && reopened.RemovalReceipt(id, review.PlanId, scope) != null);
            Check((renamed.Identify(secretFile) != identity) == interrupt);
            if (interrupt) RetainedVolumeChecks.Retire(reopened, store,
                reopened.RemovalReceipt(id, review.PlanId, scope)!, scope, () => new(home, options));
        }
        Console.WriteLine("PASS operation drift after the decision blocked the live write, catalog drift after load withheld recovery and preserved ciphertext.");
        Console.WriteLine("PASS before and after ciphertext rename, retirement refused missing, replaced and modified operations, catalog directory replacement and new catalog mounts without clearing the decision.");
        Console.WriteLine("PASS interrupted retirement refused identical replacement ciphertext and new mounts, then recovered with the original file.");
        Console.WriteLine("PASS Deployment offline decision checked default and registered catalogs, separate secret roots, drift, mounts, interrupted publication, key and path isolation and scoped receipt.");
    }

    private static void Check(bool condition)
    {
        if (!condition) throw new InvalidOperationException("Inconsistent deployment deletion.");
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (ApplicationDeploymentException) { return; }
        throw new InvalidOperationException("Unverified deployment deletion accepted.");
    }
}
