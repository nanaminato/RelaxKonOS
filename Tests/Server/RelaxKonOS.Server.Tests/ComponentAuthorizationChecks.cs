using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using RelaxKonOS.Protocol.Privileged;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Protocol.ManagedRuntimes;
using RelaxKonOS.Protocol.Installations;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Components;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.Installations;
using RelaxKonOS.Server.ManagedRuntimes;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.UserExecution;

internal sealed class ComponentAuthorizationChecks : IComponentLifecycleAdapter, IRuntimeDownloadProxyProvider
{
    private Action during = () => { };
    private int calls;
    public string ComponentId => ComponentIds.Nginx;
    private static ComponentSourceMode Mode => OperatingSystem.IsWindows()
        ? ComponentSourceMode.ManagedArchive : ComponentSourceMode.SystemPackage;
    public IReadOnlyList<ComponentModeSupport> Modes => [new(Mode, OperatingSystem.IsWindows() ? "windows" : "linux", true, null)];

    public Task<ComponentObservationFacts> ReadFactsAsync(CancellationToken ct)
    {
        calls++;
        during();
        return Task.FromResult(new ComponentObservationFacts(ComponentId, null, Modes, []).From("native"));
    }

    public Task<ComponentPlanResult> PlanAsync(ComponentPlanRequest request, CancellationToken ct)
    {
        calls++;
        during();
        return Task.FromResult(new ComponentPlanResult(request, null, null, [ComponentProblemCodes.RequestInvalid], []));
    }

    public Task<ComponentExecutionResult> ExecuteAsync(ComponentExecuteRequest frozen, CancellationToken ct) =>
        throw new Exception("Observation must not install anything.");

    public Task<RuntimeDownloadProxy?> ResolveAsync(CancellationToken ct)
    {
        calls++;
        during();
        throw new IOException("Release index unavailable");
    }

    internal static async Task RunAsync(ClaimsPrincipal principal, SessionValidityService validity, IUserExecutionContextResolver users)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ProgressTestAuthentication>("test", _ => { });
        var control = true;
        var live = true;
        var handoff = false;
        Func<bool>? revokeOnStage = null;
        builder.Services.AddAuthorization(options => AuthenticationServiceRegistration.AddWorkspacePolicies(options,
            (_, manage) =>
            {
                if (!manage) return live;
                if (revokeOnStage?.Invoke() == true) control = false;
                var allowed = live && control;
                if (handoff) control = false;
                return allowed;
            }));
        var probe = new ComponentAuthorizationChecks();
        builder.Services.AddSingleton<IServerModeResolver, ProgressTestMode>();
        builder.Services.AddSingleton(validity);
        builder.Services.AddSingleton(users);
        builder.Services.AddScoped<ObservationScopeFactory>();
        builder.Services.AddScoped<ComponentObservationService>();
        builder.Services.AddSingleton(new ComponentLifecycleRegistry([probe]));
        builder.Services.AddSingleton<IRuntimeDownloadProxyProvider>(probe);
        var ledger = Directory.CreateTempSubdirectory("rk-component-receipts-");
        try { await ExerciseAsync(); }
        finally { ledger.Delete(true); }

        async Task ExerciseAsync()
        {
            var store = new InstallationOperationStore(new TestHostEnvironment(ledger.FullName));
            builder.Services.AddSingleton(store);
            var references = new InstallationFileReferenceStore(new TestHostEnvironment(ledger.FullName),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<InstallationFileReferenceStore>.Instance);
            builder.Services.AddSingleton(references);
            var installer = new ArchiveInstaller(references);
            builder.Services.AddSingleton<IInstallationService>(installer);
            builder.Services.AddSingleton<IHostElevationSessionStore>(installer);
            builder.Services.AddSingleton<InstallationCoordinator>();
            builder.Services.AddHttpContextAccessor();
            await using var app = builder.Build();
            app.UseAuthentication();
            app.Use((http, next) =>
            {
                var identity = new ClaimsIdentity(principal.Identity!);
                identity.AddClaim(new("role", "controller"));
                if (http.Request.Headers.ContainsKey("X-Unknown-Session"))
                {
                    identity.RemoveClaim(identity.FindFirst("sid")!);
                    identity.AddClaim(new("sid", Guid.NewGuid().ToString()));
                }
                http.User = new ClaimsPrincipal(identity);
                return next(http);
            });
            app.UseAuthorization();
            app.MapComponentEndpoints();
            app.MapInstallationEndpoints();
            await app.StartAsync();
            var accessor = app.Services.GetRequiredService<IHttpContextAccessor>();
            using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
            client.DefaultRequestHeaders.Add("X-Test-Role", "controller");
            var coordinator = app.Services.GetRequiredService<InstallationCoordinator>();
            await coordinator.StartAsync(default);
            await VerifyArchivesAsync(client, ledger.FullName, references, principal,
                callback => { revokeOnStage = callback; control = true; });
            var start = InstallationApiRoutes.Start(installer.Id, InstallationOperationKind.Install);
            client.DefaultRequestHeaders.Add("Idempotency-Key", "archive-install");
            var local = Path.Combine(ledger.FullName, "source.gz");
            using var selection = await client.PostAsJsonAsync(InstallationApiRoutes.FileReference(installer.Id),
                new CreateInstallationFileReferenceRequest(local));
            var selected = (await selection.Content.ReadFromJsonAsync<InstallationFileReferenceDto>())!;
            foreach (Action revoke in new Action[] { () => control = false, () => installer.Elevated = false })
            {
                installer.DuringValidation = revoke;
                using var response = await client.PostAsJsonAsync(start, new { selected.Id });
                TestAssert.Assert(response.StatusCode == HttpStatusCode.Forbidden && store.Read().Length == 0,
                    $"An expired installation grant allocated an operation: {response.StatusCode}");
                control = installer.Elevated = true;
            }
            installer.DuringValidation = null;
            using var accepted = await client.PostAsJsonAsync(start, new { selected.Id });
            TestAssert.Assert(accepted.StatusCode == HttpStatusCode.Accepted, $"Installation refused: {accepted.StatusCode}");
            await coordinator.StopAsync(default);
            TestAssert.Assert(store.Read().Single().Operation.State == InstallationOperationState.Succeeded &&
                installer.Consumed == 1 && File.Exists(local), "Approved archive did not reach the worker exactly once.");
            client.DefaultRequestHeaders.Remove("Idempotency-Key");
            Console.WriteLine("PASS installation lost control or elevation during validation without allocation, approved retry delivered original file once.");
            var state = ComponentRoutes.State(probe.ComponentId);
            var plan = ComponentRoutes.Plan(probe.ComponentId);
            var releases = ComponentRoutes.Releases(ComponentIds.Tailscale);
            async Task Check(string route, Action change, HttpStatusCode expected)
            {
                live = control = true;
                probe.during = change;
                var before = probe.calls;
                using var reply = route == plan ? await client.PostAsJsonAsync(plan,
                    new ComponentPlanRequest(probe.ComponentId, "host", RuntimeChange.Update, 12, Mode,
                        "source", 5, 6, "release-next", null, false, "original-key")) : await client.GetAsync(route);
                var body = await reply.Content.ReadAsStringAsync();
                TestAssert.Assert(reply.StatusCode == expected && probe.calls == before + 1 &&
                    (expected == HttpStatusCode.Forbidden ? body.Length == 0 : reply.Headers.CacheControl?.NoStore == true),
                    $"Component {route}: expected {expected}, received {reply.StatusCode}, calls {probe.calls - before}");
            }

            foreach (var route in new[] { state, plan, releases })
            {
                await Check(route, () => { }, route == releases ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK);
                await Check(route, () => live = false, HttpStatusCode.Forbidden);
                await Check(route, () =>
                {
                    var http = accessor.HttpContext!;
                    http.User = new ClaimsPrincipal(new ClaimsIdentity(http.User.Identity!));
                }, HttpStatusCode.Forbidden);
                if (route != releases) await Check(route, () => control = false, HttpStatusCode.Forbidden);
            }
            Console.WriteLine("PASS component HTTP state, plan and release error: late principal replacement, revocation and controller handoff.");
            var foreign = store.Create(InstallationServiceId.Git, InstallationOperationKind.Install, "another",
                "test", InstallationOperationStore.Reference("request"), ["git"], out _);
            live = true;
            foreach (var route in new[] { InstallationApiRoutes.Active(InstallationServiceId.Git),
                InstallationApiRoutes.Operation(foreign.Operation.OperationId) })
            {
                foreach (var expected in new[] { HttpStatusCode.OK, HttpStatusCode.Forbidden, HttpStatusCode.NotFound })
                {
                    handoff = expected == HttpStatusCode.Forbidden;
                    control = expected != HttpStatusCode.NotFound;
                    using var response = await client.GetAsync(route);
                    var body = await response.Content.ReadAsStringAsync();
                    TestAssert.Assert(response.StatusCode == expected &&
                        (expected == HttpStatusCode.OK ? response.Headers.CacheControl?.NoStore == true &&
                            body.Contains(foreign.Operation.OperationId.ToString()) : body.Length == 0),
                        $"Installation receipt expected {expected}, got {response.StatusCode}");
                }
            }
            Console.WriteLine("PASS installation HTTP active and ID reads: control, in-flight handoff, observer isolation.");
        }
    }

    private sealed class ArchiveInstaller(InstallationFileReferenceStore files) : IInstallationService, IHostElevationSessionStore
    {
        public InstallationServiceId Id => InstallationServiceId.Mihomo;
        public IReadOnlyList<string> Resources => ["archive-fixture"];
        public Action? DuringValidation;
        public bool Elevated = true;
        public int Consumed;

        public object Validate(InstallationOperationKind kind, JsonElement options, string key)
        {
            DuringValidation?.Invoke();
            return options.GetProperty("id").GetString()!;
        }

        public Task StartAsync(InstallationOperationKind kind, object options, string actor, IInstallationProgress progress, CancellationToken ct)
        {
            using var source = files.Open(Id, actor, (string)options);
            using var reader = new StreamReader(source.Stream);
            if (reader.ReadToEnd() == "original") Consumed++;
            return Task.CompletedTask;
        }

        public bool IsGranted(ClaimsPrincipal user, HostElevationCapability capability, string target) =>
            Elevated && capability == InstallationEndpoints.Capability(Id) && target == InstallationEndpoints.Target(Id);
        public DateTimeOffset Grant(ClaimsPrincipal user, HostElevationCapability capability, string target, bool descendants,
            string method, string? correlationId = null) => throw new NotSupportedException();
        public void Revoke(ClaimsPrincipal user) => Elevated = false;
        public Task<InstallationRecovery> RecoverAsync(InstallationOperationDto operation, CancellationToken ct) => throw new NotSupportedException();
        public bool Cancel(InstallationOperationDto operation) => false;
        public bool CooperativeCancel => false;
        public Task RequestCancelAsync(InstallationOperationDto operation, CancellationToken ct) => throw new NotSupportedException();
    }

    private static async Task VerifyArchivesAsync(HttpClient client, string root, InstallationFileReferenceStore files,
        ClaimsPrincipal principal, Action<Func<bool>?> setRevocation)
    {
        const InstallationServiceId service = InstallationServiceId.Mihomo;
        var path = Path.Combine(root, "data", "installation-packages");
        var route = InstallationApiRoutes.Package(service);
        var actor = ObservationRequestAccess.Owner(Environment.MachineName, Guid.Parse(principal.FindFirstValue("sub")!),
            Guid.Parse(principal.FindFirstValue("workspace_id")!), principal.FindFirstValue("app_id"));
        var body = "original"u8.ToArray();
        async Task<HttpResponseMessage> Upload(string? extra = null, bool chunked = false)
        {
            using var form = new MultipartFormDataContent();
            form.Add(new ByteArrayContent(body), "package", "test.gz");
            if (extra != null) form.Add(new ByteArrayContent(body), extra, "another.gz");
            using var request = new HttpRequestMessage(HttpMethod.Post, route) { Content = form };
            if (chunked) request.Headers.TransferEncodingChunked = true;
            return await client.SendAsync(request);
        }
        static void Reject(Action attempt)
        {
            try { attempt(); }
            catch (InstallationException ex) when (ex.ProblemCode == InstallationProblemCodes.FileReferenceUnavailable) { return; }
            throw new Exception("Unexpected archive access.");
        }
        client.DefaultRequestHeaders.Add("X-Unknown-Session", "1");
        using (var denied = await Upload())
            TestAssert.Assert(denied.StatusCode == HttpStatusCode.Forbidden && !Directory.Exists(path),
                $"Unknown login reached archive staging: {denied.StatusCode}");
        client.DefaultRequestHeaders.Remove("X-Unknown-Session");
        setRevocation(() => InstallationUploadProbe.Held(path));
        using (var denied = await Upload())
            TestAssert.Assert(denied.StatusCode == HttpStatusCode.Forbidden && denied.Headers.CacheControl?.NoStore == true
                && Directory.Exists(path) && !InstallationUploadProbe.Held(path) && !Directory.EnumerateFiles(path).Any(), $"Late control loss left a staged package: {denied.StatusCode}");
        setRevocation(null);
        foreach (var extra in new[] { "package", "metadata" })
        {
            using var duplicate = await Upload(extra, chunked: extra == "metadata");
            TestAssert.Assert(duplicate.StatusCode == HttpStatusCode.BadRequest && !InstallationUploadProbe.Held(path),
                $"Trailing part accepted or leaked: {duplicate.StatusCode}");
        }
        Console.WriteLine("PASS installation multipart rejected duplicate package and chunked extra field without leaking staging.");
        using var uploaded = await Upload(chunked: true);
        TestAssert.Assert(uploaded.IsSuccessStatusCode && uploaded.Headers.CacheControl?.NoStore == true,
            $"Authorized upload failed: {uploaded.StatusCode}");
        var reference = (await uploaded.Content.ReadFromJsonAsync<InstallationFileReferenceDto>())!;
        Reject(() => files.Open(service, "foreign", reference.Id));
        Reject(() => files.Open(InstallationServiceId.Frp, actor, reference.Id));
        using (var source = files.Open(service, actor, reference.Id))
        {
            var received = new byte[body.Length];
            source.Stream.ReadExactly(received);
            TestAssert.Assert(received.SequenceEqual(body), "Archive bytes changed.");
        }
        Reject(() => files.Open(service, actor, reference.Id));
        TestAssert.Assert(!Directory.EnumerateFiles(path).Any(), "Consumed archive was retained.");
        Console.WriteLine("PASS installation upload refused absent login, discarded after handoff and survived foreign actor and service attempts exactly once.");

        var original = Path.Combine(root, "source.gz");
        File.WriteAllBytes(original, body);
        var local = files.Create(service, actor, original);
        File.Move(original, original + ".old");
        File.Copy(original + ".old", original);
        Reject(() => files.Open(service, actor, local.Id));
        local = files.Create(service, actor, original);
        File.WriteAllText(original, "modified");
        Reject(() => files.Open(service, actor, local.Id));
        local = files.Create(service, actor, original);
        using (var source = files.Open(service, actor, local.Id))
        {
            File.WriteAllBytes(original, body);
            using var reader = new StreamReader(source.Stream);
            TestAssert.Assert(reader.ReadToEnd() == "modified", "Open archive changed after verification.");
        }
        var late = await files.StageUploadAsync(service, actor, "fixture.gz", new MemoryStream(body), body.Length, default);
        var unrelated = Path.Combine(path, Guid.NewGuid().ToString("N") + ".package");
        File.WriteAllBytes(unrelated, body);
        using (files.Open(service, actor, late.Id))
            TestAssert.Assert(InstallationUploadProbe.Held(path), "Source lost the upload handle before disposal.");
        TestAssert.Assert(!InstallationUploadProbe.Held(path) && File.ReadAllBytes(unrelated).SequenceEqual(body)
            && File.Exists(original), "Cleanup removed an unrelated or user file.");
        Console.WriteLine("PASS installation archive rejected identical replacement and same-size drift, froze consumed bytes and preserved unrelated files.");
    }
}
