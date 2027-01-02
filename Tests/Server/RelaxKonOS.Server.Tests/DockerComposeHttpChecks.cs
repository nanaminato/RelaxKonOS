extern alias desktopclient;

using RelaxKonOS.ServerModule.Docker.Contracts;
using System.Net.Http.Json;
using System.Reflection;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.UserExecution;
using System.Security.Claims;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Startup.Modules;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.ImageMirrors;
using RelaxKonOS.Server.Residency;

internal static class DockerComposeHttpChecks
{
    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Time = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Time;
    }

    // Enumerate the module itself. A new registration outside the reviewed
    // resources must be examined even if no client or retired-route test uses it.
    private static void CheckProductionRoutes(IEndpointRouteBuilder routes)
    {
        static string Operation(string route) => route.Replace("{operationId}", "{operationId:guid}");
        var reads = new HashSet<string>(StringComparer.Ordinal)
        {
            DockerApiRoutes.Inventory, DockerApiRoutes.Status, DockerApiRoutes.Catalog,
            DockerApiRoutes.ContainerStats, DockerApiRoutes.Stacks, DockerApiRoutes.StackServices,
            DockerApiRoutes.StackOperations, DockerApiRoutes.StackActiveOperation,
            Operation(DockerApiRoutes.StackOperationById), DockerApiRoutes.StackOperationByRequest
        };
        var privilegedReads = new HashSet<string>(StringComparer.Ordinal)
        {
            DockerApiRoutes.PendingResolutions,
            DockerApiRoutes.ContainerById, DockerApiRoutes.ContainerLogs, DockerApiRoutes.ImageExport,
            DockerApiRoutes.NetworkById, DockerApiRoutes.VolumeByName, DockerApiRoutes.StackDefinition,
            Operation(DockerApiRoutes.StackOperationDiagnostics), DockerApiRoutes.ComposeOperation,
            DockerApiRoutes.ContainerCreationOperation, DockerApiRoutes.ContainerOperation,
            DockerApiRoutes.ImagePullOperation, DockerApiRoutes.ImageOperation, DockerApiRoutes.ImageImportOperation, DockerApiRoutes.ImageBuildOperation,
            DockerApiRoutes.NetworkCreationOperation, DockerApiRoutes.NetworkOperation, DockerApiRoutes.VolumeOperation,
            DockerApiRoutes.EngineOperation, DockerProxyApiRoutes.Proxy + "/", DockerProxyApiRoutes.Operation
        };
        var posts = new HashSet<string>(StringComparer.Ordinal)
        {
            DockerApiRoutes.ResolutionReview, DockerApiRoutes.ResolutionApply,
            DockerApiRoutes.ContainerCreationReview, DockerApiRoutes.ContainerCreationApply,
            DockerApiRoutes.ContainerReview, DockerApiRoutes.ContainerApply,
            DockerApiRoutes.ImagePullReview, DockerApiRoutes.ImagePullApply,
            DockerApiRoutes.ImageReview, DockerApiRoutes.ImageApply,
            DockerApiRoutes.ImageBuildReview, DockerApiRoutes.ImageBuildApply,
            DockerApiRoutes.ImageImportReview, DockerApiRoutes.ImageImportApply,
            DockerApiRoutes.NetworkCreationReview, DockerApiRoutes.NetworkCreationApply,
            DockerApiRoutes.NetworkReview, DockerApiRoutes.NetworkApply,
            DockerApiRoutes.VolumeReview, DockerApiRoutes.VolumeApply,
            DockerApiRoutes.EngineReview, DockerApiRoutes.EngineApply,
            DockerProxyApiRoutes.Review, DockerProxyApiRoutes.Apply,
            DockerApiRoutes.ComposeSource, DockerApiRoutes.ComposeReview, DockerApiRoutes.ComposeApply,
            DockerApiRoutes.StackPreview, DockerApiRoutes.StackDeploy,
            DockerApiRoutes.StackActionReview, DockerApiRoutes.StackAction,
            DockerApiRoutes.SourceUninstallReview, DockerApiRoutes.SourceUninstallAuthorize, DockerApiRoutes.SourceUninstallRevoke,
            Operation(DockerApiRoutes.StackOperationCancel)
        };
        foreach (var endpoint in routes.DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>())
        {
            var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods;
            var path = endpoint.RoutePattern.RawText;
            var readOnly = methods is ["GET"] && path != null && reads.Remove(path);
            var control = path != null && (methods is ["POST"] && posts.Remove(path)
                || methods is ["GET"] && privilegedReads.Remove(path));
            TestAssert.Assert(readOnly || control, $"Unexpected, unrestricted or duplicate Docker route {path}.");
            var policies = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(item => item.Policy).ToArray();
            TestAssert.Assert(endpoint.Metadata.GetMetadata<IAllowAnonymous>() == null &&
                policies.Contains(ObservationPolicy.Docker.ReadPolicy) &&
                policies.Contains(DockerInventoryEndpoints.ManagePolicy) == control,
                $"Incorrect Docker scope or manage policy on {path}.");
        }
        var missing = reads.Concat(privilegedReads).Concat(posts).ToArray();
        TestAssert.Assert(missing.Length == 0, "Missing Docker routes " + string.Join(", ", missing));
    }

    private static void CheckReviews()
    {
        var active = true;
        var clock = new Clock();
        var authority = new DockerProjectReviews(_ => active, clock);
        var user = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            [new System.Security.Claims.Claim("sid", "first")], "test"));
        var review = authority.Issue(user, "project", "stop", new(new string('A', 64), 2, 1, 0));
        var request = new DockerStackActionRequest(review.Revision, review.ReviewId, true);
        authority.Verify(user, "project", "stop", request);
        static void Refuse(Action verify)
        {
            try { verify(); }
            catch (DockerStackException e) when (e.StatusCode == 409) { return; }
            throw new InvalidOperationException("An unrelated project review was accepted.");
        }
        Refuse(() => authority.Verify(new(), "project", "stop", request));
        Refuse(() => authority.Verify(user, "other", "stop", request));
        Refuse(() => authority.Verify(user, "project", "delete", request));
        Refuse(() => authority.Verify(user, "project", "discard", request));
        Refuse(() => authority.Verify(user, "project", "stop", request with { ExpectedRevision = new string('B', 64) }));
        active = false;
        try { authority.Verify(user, "project", "stop", request); throw new InvalidOperationException("Revoked session accepted."); }
        catch (UnauthorizedAccessException) { }
        active = true;
        clock.Time = clock.Time.AddMinutes(5);
        Refuse(() => authority.Verify(user, "project", "stop", request));
    }

    internal static async Task RunAsync()
    {
        CheckReviews();
        var leases = new TestResidentBackgroundLeases();
        var fixture = new ReadFixture();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ProgressTestAuthentication>("test", _ => { });
        var authorized = true;
        builder.Services.AddAuthorization(options => RelaxKonOS.Server.Startup.AuthenticationServiceRegistration.AddWorkspacePolicies(options, (_, _) => authorized));
        builder.Services.AddSingleton<IServerModeResolver, ProgressTestMode>();
        builder.Services.AddSingleton<IResidentModuleWorkLeaseSource>(leases);
        var engine = DispatchProxy.Create<IDockerEngineService, CatalogUpdateEngine>();
        var engineFixture = (CatalogUpdateEngine)(object)engine;
        var containerId = new string('a', 64);
        engineFixture.Container = new(containerId, "relaxkonos-ca-fixture-db-1", "", "", "running", "", "", "", "",
            [], [], [], ["POSTGRES_PASSWORD=managed-fixture-secret"], new Dictionary<string, string>());
        builder.Services.AddSingleton(engine);
        var users = new InMemoryUserRepository();
        var user = users.Add(new() { Id = Guid.NewGuid(), SecurityVersion = 1 });
        var login = Guid.NewGuid();
        var workspace = Guid.NewGuid();
        var device = Guid.NewGuid();
        var generation = Guid.NewGuid();
        var grants = 0;
        var rotate = false;
        var revokeAt = -1;
        builder.Services.AddSingleton<IUserRepository>(users);
        var logins = ObservationAuthorizationChecks.RegisterLogin(builder.Services, user.Id, workspace, device, login);
        builder.Services.AddSingleton<SessionValidityService>();
        builder.Services.AddSingleton<IUserExecutionContextResolver>(new EditorHttpChecks.CurrentUser(user.Id));
        builder.Services.AddScoped<ObservationScopeFactory>();
        builder.Services.AddSingleton(new DockerEndpointReader((scope, _, _) =>
        {
            grants++;
            if (rotate) generation = Guid.NewGuid();
            if (grants == revokeAt) { user.SecurityVersion++; users.Update(user); }
            return Task.FromResult<DockerReadGrant?>(new(scope, generation, "local", "engine"));
        }, endpoint => endpoint == "local" ? engine : throw new InvalidOperationException()));
        builder.Services.AddSingleton<IDockerProxyService>(_ => throw new NotSupportedException());
        builder.Services.AddSingleton<IDockerEngineControlService>(_ => throw new NotSupportedException());
        builder.Services.AddSingleton<IDockerImageMirrorResolver>(_ => throw new NotSupportedException());
        var actor = ObservationRequestAccess.Owner(new(Environment.MachineName, user.Id, workspace, device, login,
            null, ObservationPolicy.Docker, null));
        var ledger = Directory.CreateTempSubdirectory();
        var stored = DockerChecks.NewStackStore(ledger.FullName, 2);
        var entry = stored.Create("handoff", DockerStackOperationKind.Stop, actor, "handoff-key",
            DockerStackValidation.Reference("handoff"), out _);
        stored.Update(entry.Operation.OperationId, row => row with
        {
            State = DockerStackOperationState.Succeeded, Stage = DockerStackOperationStage.Completed,
            Cancellable = false, CompletedAt = DateTimeOffset.UtcNow
        }, "completed");
        using var receipts = DockerChecks.NewStackCoordinator(ledger.FullName, new FakeComposeService(),
            new TestApplicationLifetime(), 2);
        builder.Services.AddSingleton(receipts);
        string? appId = null;
        builder.Services.AddScoped<IDockerComposeService>(_ => new ComposeScope(fixture));
        await using var app = builder.Build();
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = budget.Token;
        app.Use(async (context, next) =>
        {
            var current = fixture;
            current.ReplacePrincipal = () => context.User = new ClaimsPrincipal(new ClaimsIdentity(context.User.Identity!));
            context.Response.OnStarting(async () =>
            {
                current.Responding.TrySetResult();
                await current.ReleaseResponse.Task.WaitAsync(ct);
            });
            try { await next(context); }
            finally { current.Exited.TrySetResult(); }
        });
        app.UseAuthentication();
        app.Use((context, next) =>
        {
            if (context.User.IsInRole("controller"))
                context.User = new ClaimsPrincipal(new ClaimsIdentity([
                    new Claim("sub", user.Id.ToString()), new Claim("role", "controller"),
                    new Claim("workspace_id", workspace.ToString()), new Claim("device_id", device.ToString()),
                    new Claim("security_version", "1"), new Claim("sid", login.ToString()),
                    new Claim("amr", "system"), new Claim("auth_time", "1")], "test"));
            if (appId != null && context.User.Identity is ClaimsIdentity identity)
                identity.AddClaim(new Claim("app_id", appId));
            return next(context);
        });
        app.UseAuthorization();
        new DockerModule().MapEndpoints(app, ServerModuleContext.Create(app.Configuration, app.Environment, "sqlite"));
        CheckProductionRoutes(app);
        await app.StartAsync(ct);
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = new Uri(app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.Single() + "/api/v1.0/docker/") };
        fixture.ReleaseResponse.TrySetResult();
        using (var anonymous = await http.GetAsync("stacks", ct))
            TestAssert.Assert(anonymous.StatusCode == HttpStatusCode.Unauthorized && leases.Acquired == 0 && !fixture.Entered.Task.IsCompleted,
                "An unauthorized Compose request must not admit CLI work.");
        http.DefaultRequestHeaders.Add("X-Test-Role", "reader");

        using (var missingLogin = await http.GetAsync("stacks", ct))
            TestAssert.Assert(missingLogin.StatusCode == HttpStatusCode.Forbidden && leases.Acquired == 0, "Incomplete login admitted Compose.");
        using (var unscoped = await http.GetAsync("inventory/catalog", ct))
            TestAssert.Assert(unscoped.StatusCode == HttpStatusCode.Forbidden, "Unscoped role reached the Docker CLI.");
        http.DefaultRequestHeaders.Remove("X-Test-Role");
        http.DefaultRequestHeaders.Add("X-Test-Role", "observer");
        foreach (var route in new[] {
            "POST compose/source", "POST compose/review", "POST compose/apply",
            "GET compose/operations/" + Guid.NewGuid(),
            "POST engine-changes/review", "POST engine-changes/apply", "GET engine-changes/operations/" + Guid.NewGuid(),
            "POST container-creations/review", "POST container-creations/apply",
            "GET container-creations/operations/" + Guid.NewGuid(), "POST container-changes/review", "POST container-changes/apply",
            "GET container-changes/operations/" + Guid.NewGuid(),
            "POST image-pulls/review", "POST image-pulls/apply", "GET image-pulls/operations/" + Guid.NewGuid(),
            "POST image-removals/review", "POST image-removals/apply", "GET image-removals/operations/" + Guid.NewGuid(),
            "POST image-builds/review", "POST image-builds/apply", "GET image-builds/operations/" + Guid.NewGuid(),
            "POST image-imports/review", "POST image-imports/apply", "GET image-imports/operations/" + Guid.NewGuid(),
            "POST network-creations/review", "POST network-creations/apply",
            "GET network-creations/operations/" + Guid.NewGuid(), "POST volume-changes/review", "POST volume-changes/apply", "POST network-removals/review", "POST network-removals/apply",
            "GET network-removals/operations/" + Guid.NewGuid(), "GET volume-changes/operations/" + Guid.NewGuid(),
            "GET containers/alias", "GET containers/alias/logs", "GET networks/id", "GET volumes/name",
            "GET image-exports/id", "GET proxy", "POST proxy/review", "POST proxy/apply", "GET proxy/operations/" + Guid.NewGuid(), "GET stacks/fixture/definition",
            "GET stack-operations/" + Guid.NewGuid() + "/diagnostics", "POST stack-operations/" + Guid.NewGuid() + "/cancel"
        })
        {
            var parts = route.Split(' ');
            using var attempt = new HttpRequestMessage(new HttpMethod(parts[0]), parts[1]);
            using var denied = await http.SendAsync(attempt, ct);
            TestAssert.Assert(denied.StatusCode == HttpStatusCode.Forbidden && !engineFixture.Calls.Any(),
                "Observer reached a privileged Docker endpoint: " + route);
        }

        foreach (var verb in new[] { HttpMethod.Put, HttpMethod.Delete })
            using (var old = await http.SendAsync(new HttpRequestMessage(verb, "proxy"), ct))
                TestAssert.Assert(old.StatusCode == HttpStatusCode.MethodNotAllowed, "Direct proxy write remains reachable.");
        using (var direct = await http.PostAsync("engine/restart", null, ct))
            TestAssert.Assert(direct.StatusCode == HttpStatusCode.NotFound, "Direct engine command remains reachable");
        using (var removedExport = await http.GetAsync("images/id/export", ct))
            TestAssert.Assert(removedExport.StatusCode == HttpStatusCode.NotFound, "Direct archive export remains reachable");
        using (var removed = await http.DeleteAsync("networks/id?confirmed=true", ct))
            TestAssert.Assert(removed.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed,
                "A direct network deletion endpoint remains reachable.");
        using (var rename = await http.PutAsJsonAsync("containers/alias", new { name = "legacy" }, ct))
            TestAssert.Assert(rename.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed,
                "A direct rename endpoint remains reachable.");
        foreach (var route in new[] { "containers", "networks", "images/import", "images/build", "containers/alias/stop", "stacks/deploy", "stacks/preview", "stacks/fixture/delete", "stacks/fixture/stop" })
            using (var retired = await http.PostAsJsonAsync(route, new { }, ct))
                TestAssert.Assert(retired.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed,
                    "An unreviewed Docker route remains reachable: " + route + ".");
        foreach (var route in new[] { "compose/drafts/review", "compose/drafts/apply", "compose/projects/fixture/delete/review", "compose/projects/fixture/delete/apply" })
            using (var forbidden = await http.PostAsJsonAsync(route, new { }, ct))
                TestAssert.Assert(forbidden.StatusCode == HttpStatusCode.Forbidden && !fixture.Entered.Task.IsCompleted,
                    "A reader reached project execution.");
        http.DefaultRequestHeaders.Remove("X-Test-Role");
        http.DefaultRequestHeaders.Add("X-Test-Role", "controller");

        try
        {
            async Task LookupAsync(HttpStatusCode expected)
            {
                using var query = new HttpRequestMessage(HttpMethod.Get, "stack-operations/by-request");
                query.Headers.Add("Idempotency-Key", "handoff-key");
                using var reply = await http.SendAsync(query, ct);
                var text = await reply.Content.ReadAsStringAsync(ct);
                TestAssert.Assert(reply.StatusCode == expected && reply.Headers.CacheControl?.NoStore == true &&
                    text.Contains(entry.Operation.OperationId.ToString("D")) == (expected == HttpStatusCode.OK),
                    $"Unexpected Compose receipt scope {reply.StatusCode} instead of {expected}.");
            }
            await LookupAsync(HttpStatusCode.OK);
            void RegisterCurrent() => logins.Add(new() { Id = login, UserId = user.Id, WorkspaceId = workspace,
                DeviceId = device, AuthenticationMethod = "system", Status = RelaxKonOS.Protocol.Workspace.SessionStatus.Active });
            login = Guid.NewGuid();
            device = Guid.NewGuid();
            await LookupAsync(HttpStatusCode.Forbidden);
            RegisterCurrent();
            await LookupAsync(HttpStatusCode.OK);
            var original = (workspace, login);
            workspace = Guid.NewGuid();
            await LookupAsync(HttpStatusCode.Forbidden);
            login = Guid.NewGuid();
            RegisterCurrent();
            await LookupAsync(HttpStatusCode.NotFound);
            (workspace, login) = original;
            Console.WriteLine("PASS Compose unregistered login and swapped workspace denied before receipt lookup.");
            appId = "another-app";
            await LookupAsync(HttpStatusCode.NotFound);
            appId = null;
            await LookupAsync(HttpStatusCode.OK);
            Console.WriteLine("PASS Compose receipt survives device handoff, isolates workspace and app for the same account and key.");
        }
        finally { ledger.Delete(true); }

        TestAssert.Assert(grants == 0, "An observer reached privileged Engine authorization.");
        using (var alias = await http.GetAsync("containers/alias", ct))
            TestAssert.Assert(alias.StatusCode == HttpStatusCode.NotFound && !engineFixture.Calls.Any(),
                "Container alias reached inspection.");
        using (var response = await http.GetAsync("containers/" + containerId, ct))
        {
            response.EnsureSuccessStatusCode();
            var details = await response.Content.ReadFromJsonAsync<DockerContainerDetailsDto>(ct);
            TestAssert.Assert(details is { Environment.Count: 0 }, "Managed container details must suppress environment values.");
        }
        var desktopAuth = DispatchProxy.Create<desktopclient::RelaxKonOS.Client.Services.Auth.IAuthSession, LoopbackDesktopSession>();
        ((LoopbackDesktopSession)(object)desktopAuth).BaseUrl = http.BaseAddress!.GetLeftPart(UriPartial.Authority);
        var desktop = new desktopclient::RelaxKonOS.Client.Apps.Docker.RemoteDockerClient(http, desktopAuth);
        var container = await desktop.GetContainerAsync(containerId, ct);
        TestAssert.Assert(container is { Environment.Count: 0 } && container.Id == containerId,
            "Desktop Docker details did not match the authorized and redacted target.");
        rotate = true;
        try
        {
            await desktop.GetContainerAsync(containerId, ct);
            throw new Exception("Desktop Docker accepted a stale Engine response.");
        }
        catch (UnauthorizedAccessException) { }
        Console.WriteLine("PASS desktop Docker Kestrel container exact ID, suppressed environment and Engine rotation refusal.");
        using (var stale = await http.GetAsync("containers/" + containerId, ct))
            TestAssert.Assert(stale.StatusCode == HttpStatusCode.Forbidden && stale.Headers.CacheControl?.NoStore == true,
                "Engine rotation disclosed a late container response.");
        rotate = false;
        using (var response = await http.GetAsync("containers/" + containerId + "/logs", ct))
            TestAssert.Assert(response.StatusCode == HttpStatusCode.Conflict
                && !engineFixture.Calls.Contains(nameof(IDockerEngineService.GetContainerLogsAsync)),
                "Managed logs can contain injected values and must be blocked before reading them.");

        revokeAt = grants + 2;
        using (var revoked = await http.GetAsync("containers/" + containerId, ct))
            TestAssert.Assert(revoked.StatusCode == HttpStatusCode.Forbidden && grants == revokeAt,
                "Workspace revocation before returning details was ignored.");
        Console.WriteLine("PASS Docker HTTP rejects aliases, late Engine changes and revocation, hides managed environment and blocks logs.");

        user.SecurityVersion = 1;
        users.Update(user);
        foreach (var replace in new[] { false, true })
        {
            fixture = new ReadFixture();
            fixture.ReleaseCleanup.TrySetResult();
            fixture.ReleaseResponse.TrySetResult();
            var pending = http.GetAsync("stacks/fixture/definition", ct);
            await fixture.Entered.Task.WaitAsync(ct);
            if (replace) fixture.ReplacePrincipal!();
            else authorized = false;
            fixture.ReleaseRead.TrySetResult();
            using var blocked = await pending;
            await fixture.Exited.Task.WaitAsync(ct);
            TestAssert.Assert(blocked.StatusCode == HttpStatusCode.Forbidden && blocked.Headers.CacheControl?.NoStore == true &&
                (await blocked.Content.ReadAsByteArrayAsync(ct)).Length == 0 && leases.Active == 0,
                "Revocation or equivalent principal replacement disclosed a Compose definition or leaked its lease.");
            authorized = true;
        }
        Console.WriteLine("PASS Compose incomplete login refused before lease, late control loss and equivalent principal replacement suppressed definitions.");
        foreach (var route in new[] { "stacks", "stacks/fixture/definition", "stacks/fixture/services", "compose/drafts/review" })
        {
            fixture = new ReadFixture();
            var request = route.EndsWith("/review", StringComparison.Ordinal)
                ? http.PostAsJsonAsync(route, new DockerStackDefinitionDto("fixture", "services: {}"), ct) : http.GetAsync(route, ct);
            try
            {
                await fixture.Entered.Task.WaitAsync(ct);
                TestAssert.Assert(leases.Active == 1, "The real Compose task must hold one lease.");
                fixture.ReleaseRead.TrySetResult();
                await fixture.Responding.Task.WaitAsync(ct);
                TestAssert.Assert(leases.Active == 1 && !fixture.Cleaning.Task.IsCompleted, "The Compose HTTP response must hold its lease.");
                fixture.ReleaseResponse.TrySetResult();
                await fixture.Cleaning.Task.WaitAsync(ct);
                TestAssert.Assert(leases.Active == 1, "The Compose request scope must clean up before returning the lease.");
            }
            finally { fixture.ReleaseRead.TrySetResult(); fixture.ReleaseResponse.TrySetResult(); fixture.ReleaseCleanup.TrySetResult(); }
            using var response = await request;
            response.EnsureSuccessStatusCode();
            await fixture.Exited.Task.WaitAsync(ct);
            TestAssert.Assert(leases.Active == 0, "The completed Compose request must return its lease.");
        }

        fixture = new ReadFixture { FailCleanup = true };
        fixture.ReleaseRead.TrySetResult();
        fixture.ReleaseCleanup.TrySetResult();
        fixture.ReleaseResponse.TrySetResult();
        using (var response = await http.GetAsync("stacks/fixture/services", ct))
            TestAssert.Assert(response.StatusCode == HttpStatusCode.InternalServerError, "Unconfirmed native cleanup must surface a failed HTTP response.");
        await fixture.Exited.Task.WaitAsync(ct);
        TestAssert.Assert(leases.Active == 1 && leases.RecoveryRequired == 1, "Unconfirmed native cleanup must retain its original work responsibility.");
        await app.StopAsync(ct);
        Console.WriteLine("PASS DOCKER COMPOSE HTTP DRAIN: authorization, task, response, scope and unconfirmed native cleanup");
    }

    private sealed class ReadFixture
    {
        internal Action? ReplacePrincipal;
        internal bool FailCleanup { get; init; }
        internal readonly TaskCompletionSource Entered = Signal(), Responding = Signal(), Cleaning = Signal(), Exited = Signal();
        internal readonly TaskCompletionSource ReleaseRead = Signal(), ReleaseResponse = Signal(), ReleaseCleanup = Signal();
        private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class ComposeScope(ReadFixture fixture) : IDockerComposeService, IAsyncDisposable
    {
        public Task<IReadOnlyList<DockerStackDto>> ListAsync(CancellationToken ct) => ReadAsync<IReadOnlyList<DockerStackDto>>([]);
        public Task<DockerStackPreviewDto> PreviewAsync(DockerStackDefinitionDto definition, CancellationToken ct) => ReadAsync(new DockerStackPreviewDto(definition.Name, "fixture", [], [], []));
        public Task<DockerStackPreviewDto> PreviewManagedAsync(ManagedComposePlan plan, CancellationToken ct) => throw new NotSupportedException();
        public Task<DockerStackMutationResult> DeployManagedAsync(ManagedComposePlan plan,
            IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> environment, CancellationToken ct) => throw new NotSupportedException();
        public Task<DockerStackDefinitionDto?> GetDefinitionAsync(string name, CancellationToken ct) => ReadAsync<DockerStackDefinitionDto?>(new(name, "services: {}"));
        public Task<IReadOnlyList<DockerStackServiceDto>> ListServicesAsync(string name, CancellationToken ct) => ReadAsync<IReadOnlyList<DockerStackServiceDto>>([]);
        public Task<DockerStackMutationResult> DeployAsync(DockerStackDeployRequest request, CancellationToken ct) => throw new NotSupportedException();
        public Task<DockerProjectImpact> InspectDiscardAsync(string name, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<DockerProjectImpact> InspectActionAsync(string name, CancellationToken ct) =>
            Task.FromResult(new DockerProjectImpact(new string('A', 64), 1, 0, 0));
        public Task<DockerStackMutationResult> ApplyActionAsync(string name, DockerStackOperationKind kind, string expectedRevision, CancellationToken ct) => throw new NotSupportedException();

        private async Task<T> ReadAsync<T>(T result)
        {
            fixture.Entered.TrySetResult();
            await fixture.ReleaseRead.Task;
            if (fixture.FailCleanup) throw new DockerComposeCleanupException();
            return result;
        }

        public async ValueTask DisposeAsync()
        {
            fixture.Cleaning.TrySetResult();
            await fixture.ReleaseCleanup.Task;
        }
    }
}
