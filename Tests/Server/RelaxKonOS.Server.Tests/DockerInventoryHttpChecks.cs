using System.Net;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Storage.Sqlite;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.UserExecution;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Identity;

internal static class DockerInventoryHttpChecks
{
    internal static async Task RunAsync(ObservationScopeFactory factory, ClaimsPrincipal principal, Action revoke, Action refresh)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ProgressTestAuthentication>("test", _ => { });
        builder.Services.AddAuthorization(options => AuthenticationServiceRegistration.AddWorkspacePolicies(options, (_, _) => true));
        builder.Services.AddSingleton(factory);
        var files = new ComposeUserSourceChecks.Transport();
        var renderer = new Renderer();
        var clock = new Clock();
        builder.Services.AddSingleton<IUserExecutionTransport>(files);
        builder.Services.AddSingleton<IComposePreviewRenderer>(renderer);
        builder.Services.AddSingleton<TimeProvider>(clock);
        using var fixture = new Deployment();
        var path = Path.Combine(fixture.Root.FullName, "host.db");
        await HostGlobalMigrationRunner.MigrateAsync(new SqliteConnectionStringBuilder
            { DataSource = path, Pooling = false }.ToString(), default);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Storage:Provider"] = "sqlite", ["Storage:DatabasePath"] = path }).Build();
        builder.Services.AddSingleton(new ComposeDeploymentJournal(config, new TestHostEnvironment(fixture.Root.FullName),
            new EphemeralDataProtectionProvider(), clock));
        var controller = new RecordingDockerEngineHostController();
        builder.Services.AddSingleton(new DockerEngineControlService(controller,
            DispatchProxy.Create<IDockerEngineService, StubDockerEngine>(), NullLogger<DockerEngineControlService>.Instance));
        builder.Services.AddSingleton(new DockerChangeJournal<DockerEngineChange, DockerEngineSnapshot>(
            config, new TestHostEnvironment(fixture.Root.FullName), new EphemeralDataProtectionProvider()));
        builder.Services.AddSingleton<IHostElevationSessionStore>(fixture);
        builder.Services.AddSingleton<IReviewedComposeHost>(fixture);
        await using var app = builder.Build();
        app.UseAuthentication();
        app.Use((context, next) =>
        {
            if (context.User.IsInRole("observer")) context.User = principal;
            else if (context.User.IsInRole("controller"))
            {
                var identity = new ClaimsIdentity(principal.Identity!);
                identity.AddClaim(new("role", "controller"));
                if (context.Request.Headers.ContainsKey("X-Test-Files"))
                    identity.AddClaim(new(RelaxKonOsAuthSchemes.ScopeClaim,
                        FileAuthorizationPolicies.ScopeForPolicy(FileAuthorizationPolicies.Read)));
                context.User = new ClaimsPrincipal(identity);
            }
            return next(context);
        });
        app.UseAuthorization();
        bool selected = false, rotate = false, partial = true;
        var generation = Guid.NewGuid();
        var calls = 0;
        var catalogCalls = 0;
        var revokeAt = 0;
        int revokeAfterRead = 0, nativeReads = 0;
        void OnRead()
        {
            if (++nativeReads == revokeAfterRead) revoke();
        }
        async Task<DockerReadGrant?> Authorize(ObservationScope scope, CancellationToken ct)
        {
            if (!selected) return null;
            var grant = new DockerReadGrant(scope, generation, "local", "engine");
            await Task.Yield();
            ct.ThrowIfCancellationRequested();
            if (revokeAt > 0 && --revokeAt == 0) revoke();
            return grant;
        }
        app.MapDockerInventory(Authorize, async (grant, current, ct) =>
        {
            calls++;
            var result = await new DockerEngineObservation(new Reader(partial, OnRead), TimeProvider.System).ObserveAsync(grant, ct, null, current);
            if (rotate) generation = Guid.NewGuid();
            return result;
        });
        app.MapDockerCatalog(Authorize, async (grant, current, ct) =>
        {
            catalogCalls++;
            var rows = new LocalDockerInventoryReader.CatalogRows();
            using var container = JsonDocument.Parse("""{"Image":"demo","Status":"Up","Labels":{"private":"secret"}}""");
            rows.Add(new(EngineResourceKind.Container, "app", new string('a', 64), "running"), container.RootElement);
            using var image = JsonDocument.Parse("""{"Size":100,"Created":1,"RepoTags":["registry:5000/demo:v1","registry:5000/demo:v2"]}""");
            rows.Add(new(EngineResourceKind.Image, "demo", "sha256:" + new string('b', 64), ""), image.RootElement);
            var snapshot = await new DockerEngineObservation(new Reader(partial, OnRead), clock).ObserveAsync(grant, ct, null, current);
            if (rotate) generation = Guid.NewGuid();
            return rows.Complete(snapshot);
        });
        Action? duringSourceRead = null;
        app.MapDockerSourceReview((scope, _) => Task.FromResult<DockerReadGrant?>(
            new(scope, generation, "local", "engine")), (grant, current, ct) =>
            new DockerEngineObservation(new Reader(false, duringSourceRead), clock).ObserveAsync(grant, ct, null, current));
        var revokeEngineAt = 0;
        app.MapDockerEngineChanges(async (scope, _) =>
        {
            await Task.Yield();
            if (revokeEngineAt > 0 && --revokeEngineAt == 0) revoke();
            return new(scope, generation, OperatingSystem.IsWindows() ? "npipe:////./pipe/docker_engine" : "unix:///var/run/docker.sock",
                "local-docker-service");
        });
        var receiptEngine = "engine";
        app.MapReviewedCompose((scope, _) => Task.FromResult<DockerReadGrant?>(
            new(scope, generation, "local", receiptEngine)), (grant, current, ct) =>
            new DockerEngineObservation(new Reader(false, duringSourceRead), clock).ObserveAsync(grant, ct, null, current));
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        async Task<HttpResponseMessage> Read(string? role, string route = DockerApiRoutes.Inventory)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, route);
            if (role != null) request.Headers.Add("X-Test-Role", role);
            return await http.SendAsync(request);
        }
        using var anonymous = await Read(null);
        using var denied = await Read("unknown");
        using var missing = await Read("observer");
        TestAssert.Assert(anonymous.StatusCode == HttpStatusCode.Unauthorized && denied.StatusCode == HttpStatusCode.Forbidden &&
            missing.StatusCode == HttpStatusCode.Forbidden && calls == 0, "Unselected Engine or unauthorized inventory reached reader");
        using var noGrant = await Read("observer", DockerApiRoutes.Catalog);
        TestAssert.Assert(noGrant.StatusCode == HttpStatusCode.Forbidden, "Catalog bypassed Engine selection.");
        selected = true;
        using var incomplete = await Read("observer", DockerApiRoutes.Catalog);
        TestAssert.Assert(incomplete.StatusCode == HttpStatusCode.ServiceUnavailable &&
            !(await incomplete.Content.ReadAsStringAsync()).Contains("demo"), "Incomplete catalog leaked partial rows.");
        using var ok = await Read("observer");
        var result = await ok.Content.ReadFromJsonAsync<DockerInventorySnapshot>(RelaxKonOsJsonOptions.Default);
        var key = result!.Resources.Items.Single().ResourceKey;
        TestAssert.Assert(ok.IsSuccessStatusCode && result.Projects.Items.Single().Value.Members.Single().ContainerRef == key &&
            result.Resources.Summary.Outcome == ObservationOutcome.Partial && result.Projects.Summary.Outcome == ObservationOutcome.Complete,
            "Inventory HTTP projection lost members or collapsed source coverage");
        var json = await ok.Content.ReadAsStringAsync();
        TestAssert.Assert(!json.Contains("private"), "Source path escaped HTTP");
        try
        {
            JsonSerializer.Deserialize<DockerInventorySnapshot>(json.Replace("\"containerRef\":\"" + key, "\"containerRef\":\"other"),
                RelaxKonOsJsonOptions.Default);
            throw new Exception("Broken project association accepted");
        }
        catch (JsonException) { }
        partial = false;
        using var catalog = await Read("observer", DockerApiRoutes.Catalog);
        var display = await catalog.Content.ReadFromJsonAsync<DockerResourceCatalog>(RelaxKonOsJsonOptions.Default);
        foreach (var invalid in new[]
        {
            """{"containers":[],"networks":[],"images":[]}""",
            """{"containers":[],"networks":[],"volumes":null,"images":[]}""",
            JsonSerializer.Serialize(display! with { Containers = [display.Containers.Single(), display.Containers.Single()] },
                RelaxKonOsJsonOptions.Default)
        })
        {
            try
            {
                JsonSerializer.Deserialize<DockerResourceCatalog>(invalid, RelaxKonOsJsonOptions.Default);
                throw new Exception("Invalid or duplicate catalog accepted.");
            }
            catch (JsonException) { }
        }
        TestAssert.Assert(display!.Containers.Single().Names == "app" && display.Images.Count == 2 &&
            display.Images.All(x => x.Repository == "registry:5000/demo") && display.Images[1].Tag == "v2" &&
            !(await catalog.Content.ReadAsStringAsync()).Contains("secret"), "Invalid catalog projection.");
        using var complete = await Read("observer");
        var completeResult = await complete.Content.ReadFromJsonAsync<DockerInventorySnapshot>(RelaxKonOsJsonOptions.Default);
        var project = completeResult!.Projects.Items.Single();
        var target = new ComposeSourceTarget(project.ResourceKey, project.Revision);
        var folder = fixture.Root;
        {
            var file = Path.Combine(folder.FullName, "compose.yml");
            await File.WriteAllTextAsync(file, "services: {api: {image: app:1}}");
            var select = new SelectComposeSource(target, new(folder.FullName, ["compose.yml"], [], []));
            async Task<HttpResponseMessage> Post(string route, object value, HttpStatusCode expected,
                string role = "controller", bool fileGrant = true)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, route)
                    { Content = JsonContent.Create(value, options: RelaxKonOsJsonOptions.Default) };
                request.Headers.Add("X-Test-Role", role);
                if (fileGrant) request.Headers.Add("X-Test-Files", "yes");
                var response = await http.SendAsync(request);
                TestAssert.Assert(response.StatusCode == expected, $"Compose {route}: {response.StatusCode} instead of {expected}");
                return response;
            }
            if (OperatingSystem.IsLinux() || OperatingSystem.IsWindows())
            {
                DockerChangeCommit<DockerEngineChange> commit;
                using (LocalEngineWrites.TryBuild() ?? throw new Exception("Unexpected pending Docker changes"))
                {
                    using var reviewResult = await Post(DockerApiRoutes.EngineReview, new DockerEngineChange("start", false), HttpStatusCode.OK);
                    commit = new((await reviewResult.Content.ReadFromJsonAsync<DockerChangeReview<DockerEngineChange>>(RelaxKonOsJsonOptions.Default))!, true);
                    using var refused = await Post(DockerApiRoutes.EngineApply, commit, HttpStatusCode.Conflict);
                    TestAssert.Assert((await refused.Content.ReadAsStringAsync()).Contains("docker.engine_busy") &&
                        controller.Requests.Count == 0, "Engine control dispatched during Git build");
                }
                using var extraReview = await Post(DockerApiRoutes.EngineReview, new DockerEngineChange("start", false), HttpStatusCode.OK);
                var extraCommit = new DockerChangeCommit<DockerEngineChange>(
                    (await extraReview.Content.ReadFromJsonAsync<DockerChangeReview<DockerEngineChange>>(RelaxKonOsJsonOptions.Default))!, true);
                // Initial grant, first inspection, reservation and final pre-dispatch grant.
                revokeEngineAt = 4;
                using var revoked = await Post(DockerApiRoutes.EngineApply, extraCommit, HttpStatusCode.Forbidden);
                TestAssert.Assert(revokeEngineAt == 0 && controller.Requests.Count == 0,
                    "Engine dispatch crossed revocation during final authorization.");
                refresh();
                using var refusedReplay = await Post(DockerApiRoutes.EngineApply, extraCommit, HttpStatusCode.OK);
                TestAssert.Assert(controller.Requests.Count == 0 && (await refusedReplay.Content.ReadAsStringAsync()).Contains("refused"),
                    "Revoked reservation was dispatched or lost its refusal.");
                Console.WriteLine("PASS Docker Engine final pre-dispatch revocation, no controller call and durable refused replay.");
                using var started = await Post(DockerApiRoutes.EngineApply, commit, HttpStatusCode.OK);
                using (LocalEngineWrites.TryBuild() ?? throw new Exception("Engine slot leaked"))
                using (var prior = await Post(DockerApiRoutes.EngineApply, commit, HttpStatusCode.OK))
                    TestAssert.Assert(controller.Requests.Count == 1 && await prior.Content.ReadAsStringAsync() ==
                        await started.Content.ReadAsStringAsync(), "Engine action replay was lost or dispatched twice");
                Console.WriteLine("PASS Engine HTTP review while building, 409 before dispatch, one host call after drain, replay during build");
            }
            using var forbidden = await Post(DockerApiRoutes.ComposeSource, select, HttpStatusCode.Forbidden, "observer");
            using var noFiles = await Post(DockerApiRoutes.ComposeSource, select, HttpStatusCode.Forbidden, fileGrant: false);
            using var noRevision = await Post(DockerApiRoutes.ComposeSource,
                select with { Target = target with { ExpectedRevision = null } }, HttpStatusCode.PreconditionRequired);
            using var traversal = await Post(DockerApiRoutes.ComposeSource, select with
                { Selection = select.Selection with { Files = ["../outside"] } }, HttpStatusCode.BadRequest);
            TestAssert.Assert(files.Calls == 0, "Rejected source request read files");
            var sourceReads = 0;
            duringSourceRead = () => { if (++sourceReads == 2) revoke(); };
            using var lostSession = await Post(DockerApiRoutes.ComposeSource, select, HttpStatusCode.Forbidden);
            TestAssert.Assert(sourceReads == 2 && files.Calls == 0, "Compose source continued after revocation.");
            duringSourceRead = null;
            refresh();
            using var accepted = await Post(DockerApiRoutes.ComposeSource, select, HttpStatusCode.OK);
            var reference = (await accepted.Content.ReadFromJsonAsync<ComposeSourceReference>(RelaxKonOsJsonOptions.Default))!;
            var review = new ReviewComposeSource(target, reference.SourceRef);
            using var mixed = await Post(DockerApiRoutes.ComposeReview, new { target, review.SourceRef, root = folder.FullName },
                HttpStatusCode.BadRequest);
            using var approved = await Post(DockerApiRoutes.ComposeReview, review, HttpStatusCode.OK);
            var preview = (await approved.Content.ReadFromJsonAsync<ComposePreview>(RelaxKonOsJsonOptions.Default))!;
            TestAssert.Assert(approved.Headers.CacheControl?.NoStore == true && preview.ReviewId != null &&
                preview.SourceRevision == reference.SourceRevision && renderer.Calls == 1 && files.Calls == 3 &&
                !JsonSerializer.Serialize(new { reference, preview }).Contains("compose.yml"), "Review leaked or skipped revalidation");
            var apply = new ApplyReviewedCompose(Guid.NewGuid(), new(target, reference.SourceRef, preview.ReviewId!));
            const string route = DockerApiRoutes.ComposeApply;
            async Task<HttpResponseMessage> Query(string role)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get,
                    DockerApiRoutes.ComposeOperation.Replace("{operationId:guid}", apply.OperationId.ToString("D")));
                request.Headers.Add("X-Test-Role", role);
                return await http.SendAsync(request);
            }
            using var unknown = await Query("controller");
            using var deniedQuery = await Query("observer");
            using var deniedApply = await Post(route, apply, HttpStatusCode.Forbidden, "observer");
            using var deniedFiles = await Post(route, apply, HttpStatusCode.Forbidden, fileGrant: false);
            fixture.Target = (apply with { OperationId = Guid.NewGuid() }).ElevationTarget();
            using var deniedGrant = await Post(route, apply, HttpStatusCode.Forbidden);
            TestAssert.Assert(unknown.StatusCode == HttpStatusCode.NotFound && deniedQuery.StatusCode == HttpStatusCode.Forbidden &&
                (await deniedGrant.Content.ReadAsStringAsync()).Contains("elevation-required") && files.Calls == 3 &&
                fixture.Writes == 0, "Compose operation crossed authority boundary");
            fixture.Target = apply.ElevationTarget();
            sourceReads = 0;
            duringSourceRead = () => { if (++sourceReads == 3) fixture.Target = null; };
            using var lostElevation = await Post(route, apply, HttpStatusCode.Forbidden);
            using var absent = await Query("controller");
            TestAssert.Assert(sourceReads == 3 && files.Calls == 3 && renderer.Calls == 1 &&
                absent.StatusCode == HttpStatusCode.NotFound && fixture.Writes == 0,
                "Compose revalidation crossed elevation loss.");
            Console.WriteLine("PASS Compose source session and apply elevation revoked mid-inventory, no file read, render, reservation or dispatch.");
            duringSourceRead = null;
            fixture.Target = apply.ElevationTarget();
            using (LocalEngineWrites.TryBuild() ?? throw new Exception("Leaked Docker change"))
            {
                using var busy = await Post(route, apply, HttpStatusCode.Conflict);
                using var notReserved = await Query("controller");
                TestAssert.Assert((await busy.Content.ReadAsStringAsync()).Contains("docker.engine_busy") &&
                    notReserved.StatusCode == HttpStatusCode.NotFound && fixture.Writes == 0,
                    "Git conflict consumed a Compose operation or dispatched");
            }
            fixture.Inventory.Drift = "mount";
            using var applied = await Post(route, apply, HttpStatusCode.OK);
            var receipt = await applied.Content.ReadFromJsonAsync<ComposeReceipt>(RelaxKonOsJsonOptions.Default);
            TestAssert.Assert(receipt?.Phase == ComposePhase.Unconfirmed && receipt.OperationId == apply.OperationId &&
                fixture.Writes == 1, "Compose dispatch missing verification");
            fixture.Target = null;
            using var mismatch = await Post(route, apply with { Intent = apply.Intent with { ReviewId = "different" } },
                HttpStatusCode.Conflict, fileGrant: false);
            var reads = files.Calls;
            var renders = renderer.Calls;
            await File.WriteAllTextAsync(file, "services: {api: {image: app:2}}");
            using var changed = await Post(DockerApiRoutes.ComposeReview, review, HttpStatusCode.Conflict);
            using var conflict = JsonDocument.Parse(await changed.Content.ReadAsStringAsync());
            TestAssert.Assert(conflict.RootElement.GetProperty("problemCode").GetString() == "docker.source_conflict" &&
                !conflict.RootElement.GetRawText().Contains("compose.yml"), "Source conflict leaked path or lost its domain code");
            clock.Now = reference.ExpiresAt;
            using var expired = await Post(DockerApiRoutes.ComposeReview, review, HttpStatusCode.Conflict);
            ComposeReceipt? replayReceipt;
            using (LocalEngineWrites.TryBuild() ?? throw new Exception("Compose operation leaked"))
            using (var replay = await Post(route, apply, HttpStatusCode.OK, fileGrant: false))
            {
                replayReceipt = await replay.Content.ReadFromJsonAsync<ComposeReceipt>(RelaxKonOsJsonOptions.Default);
                TestAssert.Assert(fixture.Writes == 1, "Replay dispatched during a Git build");
                Console.WriteLine("PASS reviewed Compose HTTP 409 before reservation, original retry and read-only replay during Git build");
            }
            generation = Guid.NewGuid();
            receiptEngine = "replacement";
            using var foreign = await Query("controller");
            TestAssert.Assert(foreign.StatusCode == HttpStatusCode.Forbidden, "Receipt crossed Engine identity");
            receiptEngine = "engine";
            using var drifted = await Query("controller");
            TestAssert.Assert(await drifted.Content.ReadFromJsonAsync<ComposeReceipt>(RelaxKonOsJsonOptions.Default) == receipt,
                "Changed volume was accepted during recovery");
            fixture.Inventory.Drift = "";
            for (var boundary = 1; boundary <= 3; boundary++)
            {
                var readCount = 0;
                fixture.Inventory.OnRead = () => { if (++readCount == boundary) revoke(); };
                using var interruptedQuery = await Query("controller");
                TestAssert.Assert(interruptedQuery.StatusCode == HttpStatusCode.Forbidden && readCount == boundary &&
                    (await interruptedQuery.Content.ReadAsByteArrayAsync()).Length == 0 && fixture.Writes == 1,
                    "Compose receipt query continued after revocation.");
                refresh();
            }
            fixture.Inventory.OnRead = null;
            Console.WriteLine("PASS Compose receipt HTTP stopped at each of three reads, empty 403, no redispatch.");
            fixture.OnReadback = () => generation = Guid.NewGuid();
            using var switched = await Query("controller");
            TestAssert.Assert(switched.StatusCode == HttpStatusCode.Forbidden, "Receipt escaped a late connection switch");
            fixture.OnReadback = null;
            using var query = await Query("controller");
            var recovered = await query.Content.ReadFromJsonAsync<ComposeReceipt>(RelaxKonOsJsonOptions.Default);
            using var terminal = await Query("controller");
            TestAssert.Assert(replayReceipt == receipt &&
                recovered?.Phase == ComposePhase.Verified && recovered.OperationId == apply.OperationId &&
                await terminal.Content.ReadFromJsonAsync<ComposeReceipt>(RelaxKonOsJsonOptions.Default) == recovered &&
                fixture.Readbacks == 7 &&
                query.Headers.CacheControl?.NoStore == true && fixture.Writes == 1, "Receipt query redispatched or lost state");
            TestAssert.Assert(renderer.Calls == renders && files.Calls == reads + 1, "Invalid source rendered or expired source read");
            Console.WriteLine("PASS Docker Compose HTTP selection, review, denied, stale, expiry, Engine isolation and receipt reconciliation.");
        }

        rotate = true;
        using var staleCatalog = await Read("observer", DockerApiRoutes.Catalog);
        TestAssert.Assert(staleCatalog.StatusCode == HttpStatusCode.Forbidden, "Late catalog escaped its Engine grant.");
        Console.WriteLine("PASS Docker catalog rejects absent or changed grants and partial reads, preserves registry ports and multiple tags.");
        using var stale = await Read("observer");
        TestAssert.Assert(stale.StatusCode == HttpStatusCode.Forbidden && calls == 3, "Late Engine response escaped scope");
        Console.WriteLine("PASS Docker inventory HTTP authorization, mixed coverage, membership integrity and late target switch.");
        rotate = false;
        foreach (var route in new[] { DockerApiRoutes.Inventory, DockerApiRoutes.Catalog })
        for (var boundary = 1; boundary <= 6; boundary++)
        {
            nativeReads = 0;
            revokeAfterRead = boundary;
            using var interrupted = await Read("observer", route);
            TestAssert.Assert(interrupted.StatusCode == HttpStatusCode.Forbidden && nativeReads == boundary &&
                (await interrupted.Content.ReadAsByteArrayAsync()).Length == 0,
                "Docker inventory continued or disclosed data after session revocation.");
            refresh();
        }
        revokeAfterRead = 0;
        Console.WriteLine("PASS Docker inventory and catalog HTTP stopped after each of six reads on session revocation.");
        foreach (var route in new[] { DockerApiRoutes.Inventory, DockerApiRoutes.Catalog })
        foreach (var boundary in new[] { 1, 2 })
        {
            var before = calls + catalogCalls;
            revokeAt = boundary;
            using var deniedAfterProbe = await Read("observer", route);
            TestAssert.Assert(deniedAfterProbe.StatusCode == HttpStatusCode.Forbidden && revokeAt == 0 &&
                calls + catalogCalls == before + boundary - 1 &&
                (await deniedAfterProbe.Content.ReadAsByteArrayAsync()).Length == 0,
                "Revocation during Docker Engine authorization allowed a read or disclosed inventory.");
            refresh();
        }
        Console.WriteLine("PASS Docker inventory and catalog refused session revocation during initial and final Engine authorization.");
    }

    private sealed class Deployment : IHostElevationSessionStore, IReviewedComposeHost, IDisposable
    {
        internal readonly DirectoryInfo Root = Directory.CreateTempSubdirectory("docker-http-");
        internal readonly ComposeReadbackFixture Inventory = new();
        internal int Readbacks;
        internal Action? OnReadback;
        internal string? Target;
        internal int Writes;
        public bool IsGranted(ClaimsPrincipal principal, HostElevationCapability capability, string target) =>
            capability == HostElevationCapability.DockerComposeDeploy && target == Target;
        public DateTimeOffset Grant(ClaimsPrincipal principal, HostElevationCapability capability, string target,
            bool includeDescendants, string authenticationMethod, string? correlationId = null) => throw new NotSupportedException();
        public void Revoke(ClaimsPrincipal principal) => Target = null;
        public IDockerInventoryReader OpenInventory(DockerReadGrant grant)
        {
            Readbacks++;
            OnReadback?.Invoke();
            return Inventory;
        }
        public async Task<ComposeCompletion> DispatchAsync(DockerReadGrant grant, Guid operation, VerifiedComposeCandidate candidate,
            Func<CancellationToken, Task<bool>> canObserve, Func<CancellationToken, Task> beginDispatch, CancellationToken ct)
        {
            await beginDispatch(ct);
            Writes++;
            return Inventory.Complete(grant, operation, candidate);
        }
        public void Dispose() => Root.Delete(true);
    }

    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Renderer : IComposePreviewRenderer
    {
        internal int Calls;
        public Task<ComposeRenderResult> RenderAsync(string project, IReadOnlyList<ComposeSourceInput> inputs,
            IReadOnlyList<string> profiles, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new ComposeRenderResult("fixture",
                """{"name":"team","services":{"api":{"image":"app:1"}}}"""u8.ToArray(), false));
        }
    }

    private sealed class Reader(bool partial = true, Action? onRead = null) : IDockerInventoryReader
    {
        public Task<string> EngineIdAsync(DockerReadGrant grant, CancellationToken ct)
        {
            onRead?.Invoke();
            return Task.FromResult("engine");
        }

        public Task<IReadOnlyList<EngineFact>> ReadAsync(DockerReadGrant grant, EngineResourceKind kind,
            Func<Task> requireCurrent, CancellationToken ct)
        {
            onRead?.Invoke();
            return Task.FromResult<IReadOnlyList<EngineFact>>(kind switch
            {
                EngineResourceKind.Container => [new(kind, "api", new string('a', 64), "running", Mounts: [],
                    Compose: new("team", "/private", "private.yml", "api"), ImageId: "sha256:" + new string('b', 64), Ports: [])],
                EngineResourceKind.Volume when partial => throw new DockerReadException("private"),
                _ => []
            });
        }
    }
}
