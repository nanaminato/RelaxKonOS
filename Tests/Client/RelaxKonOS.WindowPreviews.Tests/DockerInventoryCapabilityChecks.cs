using System.Net;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Protocol.Privileged;
using System.Net.Http.Json;
using System.Reflection;
using RelaxKonOS.App.Docker;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Apps.Docker;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Protocol.ImageMirrors;

internal static class DockerInventoryCapabilityChecks
{
    public static async Task RunAsync()
    {
        var auth = WorkspaceRecoveryChecks.Login();
        var session = (WorkspaceLoginFixture)(object)auth;
        var grants = new Permission();
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "docker-memory.json"));
        using var transport = new StatusTransport();
        using var http = new HttpClient(transport);
        var broker = new Broker();
        var sdk = new ServerDockerResourcesCapability(new AppId("relaxkonos.docker"), grants,
            memory.Capture(auth), new RemoteDockerClient(http, auth), new DockerImageMirrorClient(http, auth), broker);
        IServerDockerResources capability = sdk;
        IServerDockerImageMirrors mirrors = sdk;

        await RejectAsync<UnauthorizedAccessException>(() => capability.GetCatalogAsync());
        await RejectAsync<UnauthorizedAccessException>(() => capability.ObserveInventoryAsync());
        await RejectAsync<UnauthorizedAccessException>(() => capability.GetStatusAsync());
        Check(transport.Requests == 0, "A missing read grant sent an inventory request.");
        grants.Granted = true;
        var commit = new DockerChangeCommit<DockerContainerChange>(new(Guid.NewGuid(), new(new string('a', 64), "fixture", "running", "stop"),
            new string('B', 64), DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds(), new string('C', 64)), true);
        await VerifyDispatchAsync(memory, commit);
        var status = await capability.GetStatusAsync();
        Check(status is { IsAvailable: true, ServerVersion: "fixture" } && transport.Requests == 1,
            "The captured connection did not return Docker status.");
        await RejectAsync<UnauthorizedAccessException>(() => capability.ApplyContainerChangeAsync(commit));
        var network = new DockerNetworkRemoval(new string('b', 64), "standalone", "bridge", "local");
        var volume = new DockerVolumeChange("demo", "local", "remove");
        await RejectAsync<UnauthorizedAccessException>(() => capability.ReviewVolumeAsync(volume));
        await RejectAsync<UnauthorizedAccessException>(() => capability.ApplyVolumeAsync(new(
            new(Guid.NewGuid(), volume, commit.Review.Revision, commit.Review.ExpiresAt, commit.Review.ReviewId), true)));
        await RejectAsync<UnauthorizedAccessException>(() => capability.GetVolumeOperationAsync(Guid.NewGuid()));
        var draft = new DockerContainerCreateRequest("demo", "demo:v1", []);
        await RejectAsync<UnauthorizedAccessException>(() => capability.ReviewContainerCreationAsync(draft));
        await RejectAsync<UnauthorizedAccessException>(() => capability.ApplyContainerCreationAsync(new(
            new(Guid.NewGuid(), draft, commit.Review.Revision, commit.Review.ExpiresAt, commit.Review.ReviewId), true)));
        await RejectAsync<UnauthorizedAccessException>(() => capability.GetContainerCreationOperationAsync(Guid.NewGuid()));
        var create = new DockerNetworkCreateRequest("sample", "bridge");
        await RejectAsync<UnauthorizedAccessException>(() => capability.ReviewNetworkCreationAsync(create));
        await RejectAsync<UnauthorizedAccessException>(() => capability.ApplyNetworkCreationAsync(new(
            new(Guid.NewGuid(), create, commit.Review.Revision, commit.Review.ExpiresAt, commit.Review.ReviewId), true)));
        await RejectAsync<UnauthorizedAccessException>(() => capability.GetNetworkCreationOperationAsync(Guid.NewGuid()));
        var build = new DockerImageBuild(new string('a', 64), "AA==");
        await RejectAsync<UnauthorizedAccessException>(() => capability.ReviewImageBuildAsync(build));
        await RejectAsync<UnauthorizedAccessException>(() => capability.ApplyImageBuildAsync(new(
            new(Guid.NewGuid(), build, commit.Review.Revision, commit.Review.ExpiresAt, commit.Review.ReviewId), true)));
        await RejectAsync<UnauthorizedAccessException>(() => capability.GetImageBuildOperationAsync(Guid.NewGuid()));
        var archive = new DockerImageImport("sha256:" + new string('a', 64), "AA==");
        await RejectAsync<UnauthorizedAccessException>(() => capability.ExportImageAsync(archive.ImageId));
        await RejectAsync<UnauthorizedAccessException>(() => capability.ReviewImageImportAsync(archive));
        await RejectAsync<UnauthorizedAccessException>(() => capability.ApplyImageImportAsync(new(
            new(Guid.NewGuid(), archive, commit.Review.Revision, commit.Review.ExpiresAt, commit.Review.ReviewId), true)));
        await RejectAsync<UnauthorizedAccessException>(() => capability.GetImageImportOperationAsync(Guid.NewGuid()));
        var pull = new DockerImageOperationRequest("demo:stable");
        await RejectAsync<UnauthorizedAccessException>(() => capability.ReviewImagePullAsync(pull));
        await RejectAsync<UnauthorizedAccessException>(() => capability.ApplyImagePullAsync(new(
            new(Guid.NewGuid(), pull, commit.Review.Revision, commit.Review.ExpiresAt, commit.Review.ReviewId), true)));
        await RejectAsync<UnauthorizedAccessException>(() => capability.GetImagePullOperationAsync(Guid.NewGuid()));
        var imageRemoval = new DockerImageRemoval("sha256:" + new string('a', 64), "sample:edge");
        await RejectAsync<UnauthorizedAccessException>(() => capability.ReviewImageRemovalAsync(imageRemoval));
        await RejectAsync<UnauthorizedAccessException>(() => capability.ApplyImageRemovalAsync(new(
            new(Guid.NewGuid(), imageRemoval, commit.Review.Revision, commit.Review.ExpiresAt, commit.Review.ReviewId), true)));
        await RejectAsync<UnauthorizedAccessException>(() => capability.GetImageOperationAsync(Guid.NewGuid()));
        await RejectAsync<UnauthorizedAccessException>(() => capability.ReviewNetworkRemovalAsync(network));
        await RejectAsync<UnauthorizedAccessException>(() => capability.ApplyNetworkRemovalAsync(new(
            new(Guid.NewGuid(), network, commit.Review.Revision, commit.Review.ExpiresAt, commit.Review.ReviewId), true)));
        await RejectAsync<UnauthorizedAccessException>(() => capability.GetNetworkOperationAsync(Guid.NewGuid()));
        await RejectAsync<UnauthorizedAccessException>(() => mirrors.SelectAsync(null));
        var fullId = new string('a', 64);
        await RejectAsync<UnauthorizedAccessException>(() => capability.GetContainerAsync(fullId));
        await RejectAsync<UnauthorizedAccessException>(() => capability.GetContainerLogsAsync(fullId));
        await RejectAsync<UnauthorizedAccessException>(() => capability.GetNetworkAsync(fullId));
        await RejectAsync<UnauthorizedAccessException>(() => capability.GetVolumeAsync("data"));
        await RejectAsync<ArgumentException>(() => capability.GetContainerStatsAsync(fullId[..12]));
        Check(transport.Requests == 1, "The Docker read grant must not authorize a management or mirror selection request.");
        await RejectAsync<UnauthorizedAccessException>(() => capability.GetProxyStatusAsync());
        await RejectAsync<UnauthorizedAccessException>(() => capability.GetStackDefinitionAsync("demo"));
        await RejectAsync<UnauthorizedAccessException>(() => capability.PreviewStackAsync(new("demo", "services: {}")));
        await RejectAsync<UnauthorizedAccessException>(() => capability.GetStackOperationDiagnosticsAsync(Guid.NewGuid()));
        Check(transport.Requests == 1, "Read-only access dispatched a protected Docker request.");
        grants.Manage = true;
        session.Role = RelaxKonOS.Protocol.Workspace.DeviceRole.Observer;
        await RejectAsync<UnauthorizedAccessException>(() => capability.ApplyContainerChangeAsync(commit));
        await RejectAsync<UnauthorizedAccessException>(() => capability.ReviewVolumeAsync(volume));
        Check(transport.Requests == 1, "An observer dispatched Docker management with application grants.");
        session.Role = RelaxKonOS.Protocol.Workspace.DeviceRole.Controller;
        var proxyModel = new DockerProxyStatusViewModel(capability, new DockerText(key => key));
        await proxyModel.LoadAsync();
        Check(transport.Requests == 2 && !proxyModel.HasProblem && proxyModel.HasDesktopProxy
            && proxyModel.DesktopProxyHttp == "http://proxy.fixture.invalid:3128"
            && proxyModel.EngineLayerText == "docker.proxy.layer.state.applied",
            "The management grant did not populate the Docker proxy status workspace.");
        var operation = await capability.ApplyContainerChangeAsync(commit);
        Check(operation.Success && transport.Requests == 3, "A Docker management grant must forward the typed operation.");
        var engineReview = await capability.ReviewEngineChangeAsync(new("restart", false));
        var unconfirmed = await capability.ApplyEngineChangeAsync(new(engineReview, false));
        Check(unconfirmed is { Success: false, ProblemCode: "docker.engine.problem.confirmation_required" }
            && transport.Requests == 4, "An unconfirmed engine restart must not reach the server.");
        var confirmed = await capability.ApplyEngineChangeAsync(new(engineReview, true));
        var mirrorModel = new DockerImageMirrorsViewModel(mirrors, new DockerText(key => key));
        await mirrorModel.LoadAsync();
        var customMirror = mirrorModel.Mirrors.Single(item => !item.IsDefault);
        await mirrorModel.SelectCommand.ExecuteAsync(customMirror);
        Check(confirmed.Success && transport.Requests == 7 && transport.SelectedMirror == customMirror.Id
            && customMirror.IsSelected && !mirrorModel.Mirrors.Single(item => item.IsDefault).IsSelected,
            "The mirror workspace did not persist and display the selected account mirror.");
        var snapshot = await capability.ObserveInventoryAsync();
        Check(snapshot.Resources.Items.Single().ResourceKey == snapshot.Projects.Items.Single().Value.Members.Single().ContainerRef &&
            transport.Requests == 8, "Docker native inventory associations lost.");
        var target = new ComposeSourceTarget(new string('A', 64), new string('B', 64));
        var select = new SelectComposeSource(target, new("/private-root", ["compose.yml"], ["private.env"], []));
        await RejectAsync<UnauthorizedAccessException>(() => capability.SelectComposeSourceAsync(select));
        grants.Files = true;
        grants.Manage = false;
        await RejectAsync<UnauthorizedAccessException>(() => capability.SelectComposeSourceAsync(select));
        grants.Manage = true;
        grants.Granted = false;
        await RejectAsync<UnauthorizedAccessException>(() => capability.SelectComposeSourceAsync(select));
        grants.Granted = true;
        Check(transport.Requests == 8, "Missing Compose grant reached the network.");
        var selected = await capability.SelectComposeSourceAsync(select);
        var review = new ReviewComposeSource(target, selected.SourceRef);
        var preview = await capability.ReviewComposeSourceAsync(review);
        Check(preview.ReviewId == "review" && preview.SourceRevision == selected.SourceRevision,
            "Compose preview lost the selected source.");
        var apply = new ApplyReviewedCompose(Guid.NewGuid(), new(target, selected.SourceRef, preview.ReviewId!));
        await RejectAsync<ComposeAuthorizationException>(() => capability.ApplyReviewedComposeAsync(apply));
        broker.Target = apply.ElevationTarget();
        broker.DuringPrompt = () => grants.FilesRevision++;
        await RejectAsync<ComposeAuthorizationException>(() => capability.ApplyReviewedComposeAsync(apply));
        broker.DuringPrompt = null;
        Check(transport.Requests == 10, "Authorization failure dispatched a deployment.");
        var receipt = await capability.ApplyReviewedComposeAsync(apply);
        grants.Files = false;
        await RejectAsync<UnauthorizedAccessException>(() => capability.ApplyReviewedComposeAsync(apply));
        Check((await capability.GetReviewedComposeOperationAsync(apply.OperationId)).OperationId == receipt.OperationId,
            "Receipt recovery required a file grant.");
        await RejectAsync<System.Text.Json.JsonException>(() => capability.GetReviewedComposeOperationAsync(Guid.NewGuid()));
        grants.Files = true;
        transport.BeforeResponse = () => grants.FilesRevision++;
        await RejectAsync<UnauthorizedAccessException>(() => capability.ReviewComposeSourceAsync(review));
        Check(transport.Requests == 14, "A changed permission revision was retried.");
        grants.Granted = false;
        await RejectAsync<UnauthorizedAccessException>(() => capability.ApplyEngineChangeAsync(new(engineReview, true)));
        await RejectAsync<UnauthorizedAccessException>(() => mirrors.SelectAsync(null));
        await RejectAsync<UnauthorizedAccessException>(() => capability.ApplyContainerChangeAsync(commit));
        Check(transport.Requests == 14, "A management grant alone must not bypass the observation grant.");
        grants.Granted = true;

        // Regrant before response still invalidates the earlier operation.
        transport.BeforeResponse = () => grants.ReadRevision++;
        await RejectAsync<UnauthorizedAccessException>(() => capability.GetStatusAsync());
        await RejectAsync<UnauthorizedAccessException>(() => capability.ApplyContainerChangeAsync(commit));
        transport.BeforeResponse = () => grants.ManageRevision++;
        await RejectAsync<UnauthorizedAccessException>(() => capability.ApplyEngineChangeAsync(new(engineReview, true)));
        await RejectAsync<UnauthorizedAccessException>(() => mirrors.SelectAsync(customMirror.Id));
        Check(transport.Requests == 18, "A stale Docker operation was retried.");
        Check((await capability.GetStatusAsync()).IsAvailable, "Changing manage permission invalidated a read-only request.");
        transport.BeforeResponse = null;
        grants.Manage = false;
        await RejectAsync<UnauthorizedAccessException>(() => capability.ReviewSourceUninstallAsync("other"));
        grants.Manage = true;
        var selection = await capability.ReviewSourceUninstallAsync("other");
        var grant = await capability.AuthorizeSourceUninstallAsync("other", new(selection, true));
        await capability.RevokeSourceUninstallAsync(grant.AuthorizationId);
        transport.Protect = false;
        await RejectAsync<InvalidDataException>(() => capability.ReviewSourceUninstallAsync("other"));
        Check(transport.Requests == 23, "Unexpected uninstall dispatch count.");
        Console.WriteLine("PASS Desktop Compose uninstall SDK permissions, protected POST bodies and no-store checks.");
        transport.Protect = true;
        await RejectAsync<System.Text.Json.JsonException>(() => capability.GetContainerStatsAsync(fullId));
        var catalog = await capability.GetCatalogAsync();
        Check(catalog.Containers.Single().Names == "catalog" && catalog.Volumes.Count == 0, "Invalid catalog.");
        transport.BeforeResponse = () => grants.ReadRevision++;
        await RejectAsync<UnauthorizedAccessException>(() => capability.GetCatalogAsync());
        Check(transport.Requests == 26, "A catalog read retried after a permission change.");
        Console.WriteLine("PASS Desktop Docker catalog uses one authorized read and discards late rows after revocation.");
        transport.BeforeResponse = null;
        foreach (var statusCode in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden })
        {
            transport.Denied = statusCode;
            await RejectAsync<UnauthorizedAccessException>(() => capability.GetCatalogAsync());
            await RejectAsync<UnauthorizedAccessException>(() => capability.GetContainerStatsAsync(fullId));
        }
        transport.Denied = null;
        Console.WriteLine("PASS desktop Docker SDK propagates 401 and 403 for catalog and detail reads.");
        transport.BeforeResponse = () => session.ServiceId = "https://replacement.invalid";
        await RejectAsync<InvalidOperationException>(() => capability.ObserveInventoryAsync());
        await RejectAsync<InvalidOperationException>(() => capability.GetCatalogAsync());
        await RejectAsync<InvalidOperationException>(() => capability.GetStatusAsync());
        await RejectAsync<InvalidOperationException>(() => capability.ApplyContainerChangeAsync(commit));
        await RejectAsync<InvalidOperationException>(() => mirrors.SelectAsync(null));
        await mirrorModel.SelectCommand.ExecuteAsync(mirrorModel.Mirrors.Single(item => item.IsDefault));
        Check(transport.Requests == 31 && customMirror.IsSelected && !mirrorModel.IsLoading
            && mirrorModel.StatusText.StartsWith("docker.mirrors.select_failed", StringComparison.Ordinal),
            "A stale mirror workspace contacted the replacement server or lost its observed selection.");
        await proxyModel.LoadAsync();
        Check(transport.Requests == 31 && proxyModel.HasProblem && !proxyModel.HasDesktopProxy
            && proxyModel.DesktopProxyHttp.Length == 0, "A stale proxy workspace retained data or contacted the replacement server.");
        Console.WriteLine("Docker inventory SDK permission checks and connection binding passed.");
    }

    private static async Task RejectAsync<TException>(Func<Task> read) where TException : Exception
    {
        try { await read(); }
        catch (TException) { return; }
        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static async Task VerifyDispatchAsync(UsageMemoryStore memory, DockerChangeCommit<DockerContainerChange> commit)
    {
        var auth = WorkspaceRecoveryChecks.Login();
        var login = (WorkspaceLoginFixture)(object)auth;
        var grants = new Permission { Granted = true, Manage = true, Files = true };
        var transport = new StatusTransport();
        using var http = new HttpClient(new AuthenticatedHttpHandler(auth) { InnerHandler = transport });
        var client = new RemoteDockerClient(http, auth);
        var mirrors = new DockerImageMirrorClient(http, auth);
        var sdk = new ServerDockerResourcesCapability(new AppId("relaxkonos.docker"), grants,
            memory.Capture(auth), client, mirrors, null);
        foreach (Func<Task> invoke in new Func<Task>[]
        {
            () => sdk.ApplyContainerChangeAsync(commit, default),
            () => sdk.SelectAsync(null, default),
            () => sdk.RevokeSourceUninstallAsync(DockerSubmissionStub.SourceId, default)
        })
        {
            login.OnToken = () => grants.ManageRevision++;
            await RejectAsync<UnauthorizedAccessException>(invoke);
        }
        login.OnToken = () => grants.ReadRevision++;
        await RejectAsync<UnauthorizedAccessException>(() => sdk.GetStatusAsync(default));
        login.OnToken = () => login.Address = "https://changed.invalid";
        await RejectAsync<InvalidOperationException>(() => sdk.GetStatusAsync(default));
        login.Address = "http://fixture.invalid";
        Check(transport.Requests == 0, "Docker dispatch escaped the grant or origin guard.");
        transport.Denied = HttpStatusCode.Unauthorized;
        await RejectAsync<HttpRequestException>(() => sdk.SelectAsync(null, default));
        Check(transport.Requests == 1, "Mirror change replayed after 401.");
        transport.Denied = null;
        login.Login = login.Login! with { };
        await RejectAsync<InvalidOperationException>(() => sdk.GetStatusAsync(default));
        Check(transport.Requests == 1, "The retired Docker window rebound to another login.");
        await client.GetStatusAsync(default);
        Check(transport.Requests == 2, "The shared client did not serve a fresh caller.");
        var labels = new DockerText(key => key switch
        {
            "docker.mirrors.load_failed" => "Load: {0}",
            "docker.error.not_signed_in" => "Sign in",
            _ => key
        });
        var oldMirrors = new DockerImageMirrorsViewModel(mirrors, labels);
        login.OnToken = () => login.Login = login.Login! with { };
        await oldMirrors.LoadAsync();
        Check(oldMirrors.StatusText == "Load: Sign in" && transport.Requests == 2,
            "Mirror failed to localize a session change before dispatch.");
        Console.WriteLine("PASS Docker mirror session error translated by app without sending.");
        Console.WriteLine("PASS Docker bearer-time revocation for inventory, container, mirror and Compose uninstall, origin replacement, mirror 401 once and login isolation.");
    }

    private sealed class Broker : IHostElevationBroker
    {
        public string? Target;
        public Action? DuringPrompt;
        public Task<bool> RequestGrantAsync(HostElevationCapability capability, string target, CancellationToken cancellationToken)
        {
            DuringPrompt?.Invoke();
            return Task.FromResult(capability == HostElevationCapability.DockerComposeDeploy && target == Target);
        }

        public Task<T> ExecuteAsync<T>(HostElevationCapability capability, string target, Func<Task<T>> operation,
            CancellationToken cancellationToken) => throw new InvalidOperationException("Retry is forbidden.");
    }

    private sealed class StatusTransport : HttpMessageHandler
    {
        private ComposeReceipt? _receipt;
        private readonly Guid _mirrorId = Guid.NewGuid();
        public int Requests { get; private set; }
        public bool Protect = true;
        public HttpStatusCode? Denied;
        private readonly DockerSourceUninstallReview _source = new("other", "uplan-" + new string('a', 32),
            new string('A', 64), "proof", DateTimeOffset.UtcNow.AddMinutes(4));
        public Action? BeforeResponse { get; set; }
        public Guid? SelectedMirror { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Check(request.RequestUri?.Host == "fixture.invalid" && request.Headers.Authorization?.Parameter == "fixture-token",
                "The Docker capability did not use the captured authenticated connection.");
            Check(request.Options.TryGetValue(RelaxKonOS.Client.Services.Diagnostics.NetworkDiagnosticsHandler.SkipRequestBodyCapture,
                out var skip) && skip, "Docker diagnostics could capture a request body.");
            Requests++;
            BeforeResponse?.Invoke();
            if (Denied is { } denied) return new HttpResponseMessage(denied);
            if (request.RequestUri!.AbsolutePath.Contains("/sources/"))
            {
                Check(request.Method == HttpMethod.Post && request.RequestUri.Query == "", "Expected body-only POST.");
                var response = new HttpResponseMessage(HttpStatusCode.OK);
                response.Headers.Add("Referrer-Policy", "no-referrer");
                if (Protect) response.Headers.Add("Cache-Control", "no-store");
                var route = request.RequestUri.AbsolutePath;
                if (route == DockerApiRoutes.SourceUninstallReview.Replace("{name}", "other"))
                    response.Content = JsonContent.Create(_source, options: RelaxKonOsJsonOptions.Default);
                else if (route == DockerApiRoutes.SourceUninstallAuthorize.Replace("{name}", "other"))
                {
                    var body = await request.Content!.ReadFromJsonAsync<DockerSourceUninstallRequest>(RelaxKonOsJsonOptions.Default, cancellationToken);
                    Check(body == new DockerSourceUninstallRequest(_source, true), "Review changed before issue.");
                    response.Content = JsonContent.Create(new DockerSourceUninstallAuthorization(_source.PlanId, "other",
                        DockerSubmissionStub.SourceId, _source.ExpiresAt), options: RelaxKonOsJsonOptions.Default);
                }
                else
                {
                    var body = await request.Content!.ReadFromJsonAsync<DockerSourceUninstallRevoke>(RelaxKonOsJsonOptions.Default, cancellationToken);
                    Check(route == DockerApiRoutes.SourceUninstallRevoke && body?.AuthorizationId == DockerSubmissionStub.SourceId, "Bad revoke.");
                    response.StatusCode = HttpStatusCode.NoContent;
                }
                return response;
            }
            if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == DockerApiRoutes.ComposeApply)
            {
                var apply = await request.Content!.ReadFromJsonAsync<ApplyReviewedCompose>(RelaxKonOsJsonOptions.Default, cancellationToken);
                Check(apply?.Intent is { SourceRef: "opaque", ReviewId: "review" } && _receipt == null, "Unexpected deploy.");
                _receipt = new(apply!.OperationId, ComposePhase.Unconfirmed, DateTimeOffset.UtcNow);
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(_receipt, options: RelaxKonOsJsonOptions.Default) };
            }
            if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.Contains("/compose/operations/"))
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(_receipt, options: RelaxKonOsJsonOptions.Default) };
            if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == DockerApiRoutes.ComposeSource)
            {
                var choice = await request.Content!.ReadFromJsonAsync<SelectComposeSource>(RelaxKonOsJsonOptions.Default, cancellationToken);
                Check(choice?.Selection is { Root: "/private-root", Files: ["compose.yml"], EnvironmentFiles: ["private.env"] },
                    "Selection did not preserve the explicit files.");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(
                    new ComposeSourceReference("opaque", new string('C', 64), DateTimeOffset.UtcNow.AddMinutes(5)),
                    options: RelaxKonOsJsonOptions.Default) };
            }
            if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == DockerApiRoutes.ComposeReview)
            {
                var review = await request.Content!.ReadFromJsonAsync<ReviewComposeSource>(RelaxKonOsJsonOptions.Default, cancellationToken);
                Check(review?.SourceRef == "opaque", "Review did not use a reference-only body.");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(
                    new ComposePreview("review", DateTimeOffset.UtcNow.AddMinutes(1), new string('C', 64),
                        [new("api", "create", 0, 0, 0)], []), options: RelaxKonOsJsonOptions.Default) };
            }
            if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath ==
                DockerApiRoutes.ContainerStats.Replace("{id}", new string('a', 64)))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new DockerContainerStatsDto(new string('b', 64), "0", "0", "0", "0"))
                };
            if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath == DockerApiRoutes.Catalog)
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new DockerResourceCatalog(
                        [new(new string('a', 64), "catalog", "demo", "running", "Up")], [], [], []))
                };
            if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath == DockerApiRoutes.Inventory)
            {
                var summary = ObservationSummary.Create(DateTimeOffset.UtcNow,
                    [new("docker.container", ObservationSourceStatus.Succeeded, [])]);
                var snapshot = new DockerInventorySnapshot(
                    new(summary, [new("docker.engine", "id", "native", "version",
                        new(EngineResourceKind.Container, "web", "running", [], true), [])]),
                    new(summary, [new("docker.compose", "project", "native", "revision",
                        new("demo", [new("id", "web", "running")], false, ["authorized_source"]), [])]));
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(snapshot, options: RelaxKonOsJsonOptions.Default) };
            }
            if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == DockerApiRoutes.ContainerApply)
            {
                var commit = await request.Content!.ReadFromJsonAsync<DockerChangeCommit<DockerContainerChange>>(RelaxKonOsJsonOptions.Default, cancellationToken);
                Check(commit is { Confirmed: true, Review.Change.Action: "stop" }, "A reviewed stop changed on the wire.");
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new DockerChangeReceipt(commit!.Review.OperationId, "verified", true, "")),
                };
            }
            if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == DockerApiRoutes.EngineReview)
            {
                var change = await request.Content!.ReadFromJsonAsync<DockerEngineChange>(cancellationToken);
                Check(change == new DockerEngineChange("restart", false), "Unexpected engine review.");
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new DockerChangeReview<DockerEngineChange>(Guid.NewGuid(), change!,
                        new string('A', 64), DateTimeOffset.UtcNow.AddMinutes(3).ToUnixTimeSeconds(), new string('B', 64))),
                };
            }
            if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == DockerApiRoutes.EngineApply)
            {
                var action = await request.Content!.ReadFromJsonAsync<DockerChangeCommit<DockerEngineChange>>(cancellationToken);
                Check(action is { Confirmed: true, Review.Change: { Action: "restart", StopActivationSocket: false } },
                    "Restart cannot stop the activation socket.");
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new DockerChangeReceipt(action!.Review.OperationId, "verified", true, "")),
                };
            }
            if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath == ImageMirrorApiRoutes.Target.Replace("{target}", "docker"))
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new ImageMirrorDto[]
                    {
                        new(Guid.Empty, ImageMirrorTarget.Docker, "Default", "", true),
                        new(_mirrorId, ImageMirrorTarget.Docker, "Fixture", "mirror.invalid", false),
                    }),
                };
            if (request.Method == HttpMethod.Put && request.RequestUri!.AbsolutePath == ImageMirrorApiRoutes.Selection.Replace("{target}", "docker"))
            {
                SelectedMirror = (await request.Content!.ReadFromJsonAsync<SelectImageMirrorRequest>(cancellationToken))?.MirrorId;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }
            if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath == DockerProxyApiRoutes.Proxy)
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = JsonContent.Create(new DockerProxyStatusDto(
                        new(true, DockerProxySource.Custom, "", "", "", true, false, false, false),
                        [new(DockerProxyTarget.Engine, DockerProxyLayerState.Applied, "", "")],
                        "http://http.docker.internal:3128", "", "", "", false, "windows", new string('A', 64),
                        new("manual", "http://proxy.fixture.invalid:3128", "", "", "fixture.json"))),
                };
            Check(request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath == DockerApiRoutes.Status,
                "The Docker capability did not use the expected read or management route.");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new DockerStatusDto(true, "", "fixture", "linux", "x64")),
            };
        }
    }

    private sealed class Permission : IAppPermissionManager
    {
        public bool Granted { get; set; }
        public bool Manage { get; set; }
        public bool Files { get; set; }
        public long ReadRevision { get; set; }
        public long ManageRevision { get; set; }
        public long FilesRevision { get; set; }
        public bool IsGranted(AppId id, string permission) =>
            id.Value == "relaxkonos.docker" && (permission == AppPermissions.ServerDockerRead && Granted
                || permission == AppPermissions.ServerDockerManage && Manage
                || permission == AppPermissions.ServerFilesRead && Files);
        public long GetRevision(AppId id, string permission) => permission switch
        {
            AppPermissions.ServerFilesRead => FilesRevision,
            AppPermissions.ServerDockerRead => ReadRevision,
            AppPermissions.ServerDockerManage => ManageRevision,
            _ => throw new InvalidOperationException()
        };
        public AppPermissionStatus GetUserDecision(AppId id, string permission) => AppPermissionStatus.Undecided;
        public AppPermissionStatus GetStatus(AppId id, string permission) =>
            IsGranted(id, permission) ? AppPermissionStatus.Granted : AppPermissionStatus.Denied;
        public void SetStatus(AppId id, string permission, AppPermissionStatus status) => throw new NotSupportedException();
        public void SetGranted(AppId id, string permission, bool granted) => throw new NotSupportedException();
        public void Clear(AppId id) => throw new NotSupportedException();
    }
}
