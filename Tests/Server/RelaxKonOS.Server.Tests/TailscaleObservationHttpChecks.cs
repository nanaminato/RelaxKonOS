using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.ServerModule.Tailscale.Contracts;
using RelaxKonOS.Server.Settings;
using RelaxKonOS.Server.Startup.Modules;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Tailscale;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Tailscale;

internal sealed class TailscaleObservationHttpChecks : IPrivilegedOperationTransport, IHostElevationSessionStore
{
    private int calls, dispatches, challenges;
    private string? dispatchedFingerprint;
    private Guid? issuedId;
    private int closes;
    private TailscaleRecoveryClosure? closure;
    private Action? duringPreview;
    private char recoveryRevision = 'E';
    private const string ChallengeUrl = "https://login.tailscale.com/a/testChallenge123";
    private string deliveredUrl = ChallengeUrl;
    private bool allowExecution;
    private bool details;
    private Action? during;
    private TailscaleNodeSample node = new(TailscaleNodeState.Connected, TailscaleServiceState.Running, new string('A', 64),
        new("observed", "1.0", "Running", new("private-id", "private-name", "private-dns", [], true, false),
            [new("private-peer", "peer", "peer-dns", [], false, false)], TailnetName: "private-net",
            Account: new("private-login", "private-owner")), true, false);

    public Task<PrivilegedOperationResult> ExecuteAsync(PrivilegedOperationRequest request, CancellationToken cancellationToken)
    {
        if (request.OperationId is Guid operationId)
        {
            TailscaleControlSnapshot control = new(new(recoveryRevision, 64), true, true, true, Preferences: new(true,false,false,null,false,false,false,false));
            TailscaleLoginObservation login = new(new(recoveryRevision, 64), new('D', 64), "NeedsLogin", false);
            switch (request.Operation)
            {
                case PrivilegedOperationKind.TailscaleRecoveryRead:
                    duringPreview?.Invoke();
                    return Task.FromResult(new PrivilegedOperationResult(true, TailscaleRecovery: new(operationId, control, true)));
                case PrivilegedOperationKind.TailscaleLoginRecoveryRead:
                    duringPreview?.Invoke();
                    return Task.FromResult(new PrivilegedOperationResult(true, TailscaleLoginRecovery: new(operationId, login, true)));
                case PrivilegedOperationKind.TailscaleRecoveryClose:
                    closes++;
                    closure = new(operationId, control, DateTimeOffset.UtcNow, request.TailscaleRecovery!.Actor);
                    return Task.FromResult(new PrivilegedOperationResult(false, ProblemCode: PrivilegedProblemCode.HelperUnavailable));
                case PrivilegedOperationKind.TailscaleRecoveryReceipt when closure?.OperationId == operationId:
                    return Task.FromResult(new PrivilegedOperationResult(true, TailscaleClosure: closure));
                case PrivilegedOperationKind.TailscaleLoginClose:
                    closes++;
                    return Task.FromResult(new PrivilegedOperationResult(true, TailscaleLoginClosure:
                        new(request.TailscaleLoginIdentity!, login, DateTimeOffset.UtcNow)));
            }
        }
        if (issuedId is Guid issued && request.OperationId == issued)
        {
            if (request.Operation == PrivilegedOperationKind.TailscaleLoginReceipt)
                return Task.FromResult(new PrivilegedOperationResult(true, TailscaleLoginReceipt:
                    new(issued, TailscaleLoginState.Issued, DateTimeOffset.UtcNow, new('D', 64), new('C', 64), TailscaleLoginUrl.Fingerprint(ChallengeUrl))));
            if (request.Operation == PrivilegedOperationKind.TailscaleLoginChallenge)
            {
                challenges++;
                return Task.FromResult(new PrivilegedOperationResult(true, TailscaleLoginChallenge: new(issued, deliveredUrl,
                    new(new('C', 64), new('D', 64), "NeedsLogin", false))));
            }
        }
        if (request.Operation is PrivilegedOperationKind.TailscaleControlExecute or PrivilegedOperationKind.TailscaleLoginBegin)
        {
            dispatches++;
            dispatchedFingerprint = request.TailscaleChange?.ExitNodeFingerprint;
            return Task.FromResult(new PrivilegedOperationResult(false, ProblemCode: PrivilegedProblemCode.HelperUnavailable));
        }
        if (request.Operation is PrivilegedOperationKind.TailscaleControlReceipt or PrivilegedOperationKind.TailscaleLoginReceipt
            or PrivilegedOperationKind.TailscaleRecoveryReceipt or PrivilegedOperationKind.TailscaleLoginRecoveryReceipt)
            return Task.FromResult(new PrivilegedOperationResult(true));
        if (request.Operation == PrivilegedOperationKind.TailscaleLoginObserve)
            return Task.FromResult(new PrivilegedOperationResult(true,
                TailscaleLoginObservation: new(new string('C', 64), new string('D', 64), "NeedsLogin", true)));
        if (request.Operation == PrivilegedOperationKind.TailscaleControlRead)
            return Task.FromResult(new PrivilegedOperationResult(true, TailscaleControl:
                new(new string('C', 64), true, true, true,
                    Preferences: new(true, false, false, null, false, false, false, false))));
        TestAssert.Assert(request == new PrivilegedOperationRequest(PrivilegedOperationKind.TailscaleObserveNode,
            OperationId: request.OperationId) && request.OperationId.HasValue, "Unexpected Tailscale command");
        calls++;
        during?.Invoke();
        return Task.FromResult(new PrivilegedOperationResult(true, TailscaleNode: node));
    }

    public bool IsGranted(ClaimsPrincipal principal, HostElevationCapability capability, string target) =>
        details && capability == HostElevationCapability.HostNetworkChange && target == TailscaleAccess.Resource;
    public DateTimeOffset Grant(ClaimsPrincipal principal, HostElevationCapability capability, string target,
        bool includeDescendants, string authenticationMethod, string? correlationId = null) => throw new NotSupportedException();
    public void Revoke(ClaimsPrincipal principal) => details = false;

    // Keep the native sample in process. Never publish real node data on a test listener.
    internal static async Task CheckNativeProjectionAsync(TailscaleNodeSample sample)
    {
        var host = new TailscaleObservationHttpChecks { node = sample };
        var users = new InMemoryUserRepository();
        var user = users.Add(new() { Id = Guid.NewGuid(), SecurityVersion = 1 });
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<IUserRepository>(users);
        var workspace = Guid.NewGuid();
        var device = Guid.NewGuid();
        var login = Guid.NewGuid();
        ObservationAuthorizationChecks.RegisterLogin(builder.Services, user.Id, workspace, device, login);
        builder.Services.AddSingleton<SessionValidityService>();
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ProgressTestAuthentication>("test", _ => { });
        builder.Services.AddAuthorization(options => AuthenticationServiceRegistration.AddWorkspacePolicies(options, (_, _) => true));
        builder.Services.AddSingleton(sp => new ObservationScopeFactory(sp.GetRequiredService<IAuthorizationService>(),
            new UploadSessionChecks.SystemMode(), sp.GetRequiredService<SessionValidityService>(),
            new ObservationAuthorizationChecks.Resolver(user.Id)));
        builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
        builder.Services.AddSingleton<IHostElevationSessionStore>(host);
        builder.Services.AddSingleton<ITailscaleNodeReader>(new HelperTailscaleNodeReader(host));
        await using var app = builder.Build();
        app.MapTailscaleStatus((scope, _) => Task.FromResult(scope.SessionId));
        var route = ((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints).Single().RequestDelegate!;
        var identity = new ClaimsIdentity("test");
        identity.AddClaims([new("sub", user.Id.ToString()), new("security_version", "1"),
            new("role", "controller"), new("workspace_id", workspace.ToString()), new("device_id", device.ToString()),
            new("sid", login.ToString()), new("amr", "system"), new("auth_time", "1")]);

        async Task<TailscaleNodeItem?> Read(bool revoked = false)
        {
            await using var services = app.Services.CreateAsyncScope();
            var http = new DefaultHttpContext { RequestServices = services.ServiceProvider, User = new ClaimsPrincipal(identity) };
            using var body = new MemoryStream();
            http.Response.Body = body;
            http.Request.Method = "GET";
            await route(http);
            if (revoked)
            {
                TestAssert.Assert(http.Response.StatusCode == 403 && body.Length == 0, "Revoked native sample disclosed.");
                return null;
            }
            TestAssert.Assert(http.Response.StatusCode == 200 && http.Response.Headers.CacheControl == "no-store",
                "Missing private Tailscale status response.");
            return JsonSerializer.Deserialize<Observation<TailscaleNodeItem>>(body.ToArray(), RelaxKonOsJsonOptions.Default)!.Items.Single();
        }

        TestAssert.Assert(await Read() is { IdentitiesRestricted: true, Self: null, Peers: null, Account: null,
            Network: null, ScopeRef: null } redacted && redacted.State == sample.State, "Node identities leaked.");
        host.details = true;
        var visible = await Read();
        TestAssert.Assert(visible is { IdentitiesRestricted: false } && visible.State == sample.State &&
            visible.Self?.Id == sample.Status!.Self?.Id && visible.Peers?.Count == sample.Status.Peers?.Count,
            "Authorized native projection changed node identity or peer coverage.");
        host.during = () => host.details = false;
        await Read(revoked: true);
        Console.WriteLine("PASS native Tailscale sample through in-memory status endpoint: redacted, authorized, late grant lost (403 empty).");
    }

    internal static async Task RunAsync(ObservationScopeFactory scopes, ClaimsPrincipal principal)
    {
        var root = Directory.CreateTempSubdirectory();
        try { await RunIsolatedAsync(scopes, principal, root.FullName); }
        finally { root.Delete(true); }
    }

    private static async Task RunIsolatedAsync(ObservationScopeFactory scopes, ClaimsPrincipal principal, string root)
    {
        var host = new TailscaleObservationHttpChecks();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = root });
        builder.Services.AddSingleton<IDataProtectionProvider>(DataProtectionProvider.Create(Directory.CreateDirectory(Path.Combine(root, "keys"))));
        builder.Services.AddSingleton(new ServerRuntimeSettingsStore(Path.Combine(root, "settings.json")));
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, ProgressTestAuthentication>("test", _ => { });
        builder.Services.AddAuthorization(options => AuthenticationServiceRegistration.AddWorkspacePolicies(options, (_, _) => true));
        builder.Services.AddSingleton(scopes);
        builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
        builder.Services.AddSingleton<IHostElevationSessionStore>(host);
        builder.Services.AddSingleton<IPrivilegedOperationTransport>(host);
        var runtime = new TailscaleModuleRuntimeFactory(() => host.allowExecution ? new CollectibleTailscaleExecution() : throw new Exception("Status woke the control assembly"));
        var ids = new HashSet<string> { runtime.ModuleId };
        var context = ServerModuleContext.Create(builder.Configuration, builder.Environment, "memory");
        builder.Services.AddSingleton(sp => new ModuleResidencyCoordinator([runtime],
            ModuleResidencyOptions.Parse(builder.Configuration, ids, ids), sp, context, sp.GetRequiredService<ILogger<ModuleResidencyCoordinator>>()));
        new TailscaleModule().ConfigureServices(builder, context);
        builder.Services.AddHttpContextAccessor();
        await using var app = builder.Build();
        app.UseAuthentication();
        app.Use((http, next) =>
        {
            if (http.User.IsInRole("observer")) http.User = principal;
            if (http.User.IsInRole("controller"))
            {
                var identity = ObservationAuthorizationChecks.AsController(principal);
                http.User = new ClaimsPrincipal(identity);
            }
            return next(http);
        });
        app.UseAuthorization();
        Guid? generation = null;
        var now = DateTimeOffset.UtcNow;
        var witness = new TailscaleRecoveryConsole.Witness(Guid.NewGuid(), "127.0.0.1", now.AddMinutes(2));
        TailscaleAccessEvidence? Bound(TailscaleRecoveryConsole.Witness? value) =>
            TailscaleRecoveryConsole.Bind(value, "instance", IPAddress.Loopback, 5000, IPAddress.Loopback.MapToIPv6(), now);
        if (Bound(witness) is not { Instance: "instance" } || Bound(null) != null ||
            Bound(witness with { Peer = "127.0.0.2" }) != null || Bound(witness with { Generation = Guid.Empty }) != null ||
            Bound(witness with { Expires = now }) != null || Bound(witness with { Expires = now.AddMinutes(6) }) != null ||
            Bound(witness with { Generation = Guid.NewGuid() }) == Bound(witness))
            throw new Exception("Tailscale recovery witness must bind a live console and the transport peer.");
        var accessor = app.Services.GetRequiredService<Microsoft.AspNetCore.Http.IHttpContextAccessor>();
        var switchOn = 0;
        Task<Guid?> Generation(ObservationScope _, CancellationToken ct)
        {
            if (switchOn > 0 && --switchOn == 0)
            {
                var http = accessor.HttpContext!;
                http.User = new ClaimsPrincipal(new ClaimsIdentity(http.User.Identity!));
            }
            return Task.FromResult(generation);
        }
        app.MapTailscaleStatus(Generation);
        app.MapTailscaleReviewedControl(Generation, (_, _, instance, _) =>
            Task.FromResult<TailscaleAccessEvidence?>(new(instance, "private-path", "private-console", "private-recovery",
                DateTimeOffset.UtcNow.AddMinutes(1))));
        await app.StartAsync();
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        async Task<string> Read(string? role, HttpStatusCode expected = HttpStatusCode.OK, string query = "")
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, TailscaleEndpoints.Status + query);
            if (role != null) request.Headers.Add("X-Test-Role", role);
            using var response = await http.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            TestAssert.Assert(response.StatusCode == expected && !text.Contains(host.node.Instance ?? "no-instance") &&
                (expected != HttpStatusCode.OK || response.Headers.CacheControl?.NoStore == true) &&
                (expected == HttpStatusCode.OK || !text.Contains("private-")), $"Unexpected Tailscale response {response.StatusCode}");
            return text;
        }

        static Observation<TailscaleNodeItem> Parse(string json) =>
            JsonSerializer.Deserialize<Observation<TailscaleNodeItem>>(json, RelaxKonOsJsonOptions.Default)!;
        await Read(null, HttpStatusCode.Unauthorized);
        await Read("unrelated", HttpStatusCode.Forbidden);
        await Read("controller", HttpStatusCode.Forbidden);
        generation = Guid.NewGuid();
        await Read("observer", HttpStatusCode.BadRequest, "?login=true");
        TestAssert.Assert(host.calls == 0, "Rejected request woke Tailscale");
        async Task<TailscaleControlView> Control(string role)
        {
            using var message = new HttpRequestMessage(HttpMethod.Get, TailscaleEndpoints.Control);
            message.Headers.Add("X-Test-Role", role);
            using var result = await http.SendAsync(message);
            var json = await result.Content.ReadAsStringAsync();
            TestAssert.Assert(result.IsSuccessStatusCode && result.Headers.CacheControl?.NoStore == true &&
                !json.Contains("private-") && !json.Contains(new string('C', 64)) && !json.Contains(host.node.Instance!),
                "Control leaked private evidence or failed");
            return JsonSerializer.Deserialize<TailscaleControlView>(json, RelaxKonOsJsonOptions.Default)!;
        }
        var restricted = await Read("controller");
        host.details = true;
        var observer = await Read("observer");
        TestAssert.Assert(!restricted.Contains("private-") && !observer.Contains("private-") &&
            Parse(observer).Items.Single() is { IdentitiesRestricted: true, Self: null, Peers: null, State: TailscaleNodeState.Connected },
            "Tailscale identities escaped role or elevation");
        var visible = Parse(await Read("controller"));
        TestAssert.Assert(visible.Summary.Outcome == ObservationOutcome.Complete &&
            visible.Items.Single() is { Network: "private-net", Peers.Count: 1, Account.LoginName: "private-login" },
            "Authorized node lost its account or peers");
        var denied = await Control("observer");
        TestAssert.Assert(denied.ScopeRef == null && denied.Preferences == null &&
            denied.Actions.All(a => a.Availability == ActionAvailability.Denied), "Observer obtained control data");
        var control = await Control("controller");
        TestAssert.Assert(control.ScopeRef != null && visible.Items.Single().ScopeRef == control.ScopeRef &&
            control.Actions.Single(a => a.Action == "disconnect").Availability == ActionAvailability.RequiresConfirmation &&
            control.Actions.Single(a => a.Action == "connect").ReasonCode == "already_connected",
            "Control decisions not linked to the observed node");
        host.node = host.node with { PeersComplete = false, Status = host.node.Status! with { Peers = null } };
        var partial = Parse(await Read("controller"));
        TestAssert.Assert(partial.Summary.Outcome == ObservationOutcome.Partial &&
            partial.Items.Single() is { Self.Id: "private-id", Peers: null } &&
            Parse(await Read("observer")).Summary.Outcome == ObservationOutcome.Complete, "Peer gap changed self or disclosed coverage");
        host.during = () => host.details = false;
        await Read("controller", HttpStatusCode.Forbidden);
        host.during = () => generation = Guid.NewGuid();
        await Read("observer", HttpStatusCode.Forbidden);
        TestAssert.Assert(host.calls == 10, "Observation retried");
        host.during = null;
        host.details = true;
        async Task<TailscaleScopedPlan?> Prepare(string url, object body, HttpStatusCode expected, string role = "controller")
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url)
                { Content = JsonContent.Create(body, options: RelaxKonOsJsonOptions.Default) };
            request.Headers.Add("X-Test-Role", role);
            using var response = await http.SendAsync(request);
            var json = await response.Content.ReadAsStringAsync();
            TestAssert.Assert(response.StatusCode == expected && !json.Contains("private-") &&
                !json.Contains(new string('C', 64)) && !json.Contains(host.node.Instance!),
                $"Unexpected preparation reply {response.StatusCode}, expected {expected}");
            if (!response.IsSuccessStatusCode) return null;
            TestAssert.Assert(response.Headers.CacheControl?.NoStore == true, "Plan allowed caching");
            return JsonSerializer.Deserialize<TailscaleScopedPlan>(json, RelaxKonOsJsonOptions.Default);
        }
        async Task CheckDispatch(TailscaleScopedPlan plan, bool isLogin)
        {
            var path = (isLogin ? TailscaleEndpoints.LoginOperations : TailscaleEndpoints.Operations) + "/" + plan.Request.OperationId;
            var count = host.dispatches;
            async Task Send(TailscaleScopedExecution? payload, HttpStatusCode expected, string role = "controller")
            {
                using var req = new HttpRequestMessage(payload == null ? HttpMethod.Get : HttpMethod.Post,
                    payload == null ? path : path + "/execute");
                req.Headers.Add("X-Test-Role", role);
                if (payload != null) req.Content = JsonContent.Create(payload, options: RelaxKonOsJsonOptions.Default);
                using var reply = await http.SendAsync(req);
                var body = await reply.Content.ReadAsStringAsync();
                TestAssert.Assert(reply.StatusCode == expected && !body.Contains("private-") &&
                    !body.Contains(plan.ReviewId) && !body.Contains(new string('C', 64)),
                    $"Reviewed {plan.Request.Action} expected {expected}, got {reply.StatusCode}");
                if (!reply.IsSuccessStatusCode) return;
                TestAssert.Assert(reply.Headers.CacheControl?.NoStore == true && (isLogin
                    ? JsonSerializer.Deserialize<TailscaleScopedLoginReceipt>(body, RelaxKonOsJsonOptions.Default)
                        == new TailscaleScopedLoginReceipt(plan.Request.OperationId, TailscaleLoginState.Unknown, false)
                    : JsonSerializer.Deserialize<TailscaleScopedReceipt>(body, RelaxKonOsJsonOptions.Default)
                        == new TailscaleScopedReceipt(plan.Request.OperationId,
                            plan.Request.Action == "preferences" ? TailscaleAction.ConfigurePreferences : TailscaleAction.Disconnect,
                            TailscaleOperationState.Unknown, false)),
                    "Unexpected reviewed receipt");
            }
            var execution = new TailscaleScopedExecution(plan, true);
            await Send(execution, HttpStatusCode.Forbidden, "observer");
            await Send(new(plan, false), HttpStatusCode.BadRequest);
            await Send(new(plan with { Request = plan.Request with { OperationId = Guid.NewGuid() } }, true), HttpStatusCode.BadRequest);
            await Send(new(plan with
            {
                Request = plan.Request with { Action = isLogin ? "disconnect" : "login" },
                Before = isLogin ? TailscaleNodeState.Connected : TailscaleNodeState.NeedsLogin
            }, true), HttpStatusCode.BadRequest);
            host.allowExecution = true;
            await Send(new(plan with { ReviewId = new('F', 64) }, true), HttpStatusCode.Conflict);
            host.during = () => host.details = false;
            await Send(execution, HttpStatusCode.Forbidden);
            host.during = null;
            host.details = true;
            TestAssert.Assert(host.dispatches == count, "Invalid request reached Helper");
            await Send(execution, HttpStatusCode.OK);
            await Send(execution, HttpStatusCode.OK);
            await Send(null, HttpStatusCode.Forbidden, "observer");
            await Send(null, HttpStatusCode.OK);
            TestAssert.Assert(host.dispatches == count + 1, "Reviewed operation repeated");
        }

        var change = new TailscaleScopedPrepare(Guid.NewGuid(), control.ScopeRef!, control.Revision!, "disconnect");
        var url = TailscaleEndpoints.Operations;
        await Prepare(url, change, HttpStatusCode.Forbidden, "observer");
        await Prepare(TailscaleEndpoints.LoginOperations, change, HttpStatusCode.BadRequest);
        await Prepare(url, new { change.OperationId, change.ScopeRef, change.ExpectedRevision, change.Action, raw = "caller" },
            HttpStatusCode.BadRequest);
        await Prepare(url, new { change.OperationId, change.ScopeRef, change.ExpectedRevision, action = "preferences",
            preferences = new { acceptDns = true } }, HttpStatusCode.BadRequest);
        await Prepare(url, change with { ExpectedRevision = "" }, HttpStatusCode.PreconditionRequired);
        switchOn = 1;
        await Prepare(url, change, HttpStatusCode.Forbidden);
        switchOn = 1;
        await Read("controller", HttpStatusCode.Forbidden);
        TestAssert.Assert(host.calls == 10, "Rejected request invoked the Helper");
        switchOn = 2;
        await Read("controller", HttpStatusCode.Forbidden);
        TestAssert.Assert(switchOn == 0 && host.calls == 11, "Identity change after observation triggered another read.");
        Console.WriteLine("PASS Tailscale HTTP principal replacement denied during review and before and after node read.");
        await Prepare(url, change, HttpStatusCode.Conflict);
        var fresh = await Control("controller");
        change = change with { ScopeRef = fresh.ScopeRef!, ExpectedRevision = fresh.Revision! };
        var prepared = await Prepare(url, change, HttpStatusCode.OK);
        TestAssert.Assert(prepared?.Request == change && prepared.Before == TailscaleNodeState.Connected, "Lost reviewed control intent");
        await CheckDispatch(prepared!, false);
        var exit = new TailscalePeerDto("private-exit", "", "", ["100.64.0.9"], true, false, ExitNodeOption: true);
        host.node = host.node with { PeersComplete = true, Status = host.node.Status! with { Peers = [exit] } };
        var preference = change with { OperationId = Guid.NewGuid(), Action = "preferences",
            Preferences = fresh.Preferences! with { ExitNode = "100.64.0.9" } };
        var edit = await Prepare(url, preference, HttpStatusCode.OK);
        await CheckDispatch(edit!, false);
        TestAssert.Assert(host.dispatchedFingerprint is { Length: 64 } &&
            host.dispatchedFingerprint == TailscaleExitNodeBinding.Resolve(host.node, "100.64.0.9", DateTimeOffset.UtcNow) &&
            !JsonSerializer.Serialize(edit).Contains(host.dispatchedFingerprint), "Missing or public exit node fingerprint");
        Console.WriteLine("PASS Tailscale HTTP reviewed exit binding through module dispatch, private proof and single delivery.");
        host.during = () => generation = Guid.NewGuid();
        await Prepare(url, change, HttpStatusCode.Forbidden);
        host.during = null;
        host.node = host.node with { PeersComplete = false, State = TailscaleNodeState.NeedsLogin, Status = new("observed", "1.0", "NeedsLogin") };
        var service = await Control("controller");
        var signIn = new TailscaleScopedPrepare(Guid.NewGuid(), service.ScopeRef!, service.Revision!, "login");
        await Prepare(url, signIn, HttpStatusCode.BadRequest);
        var login = await Prepare(TailscaleEndpoints.LoginOperations, signIn, HttpStatusCode.OK);
        TestAssert.Assert(login?.Request == signIn && login.Before == TailscaleNodeState.NeedsLogin, "Service login plan mismatch");
        await CheckDispatch(login!, true);
        Console.WriteLine("PASS Tailscale reviewed HTTP dispatch, revocation, lost replies and redacted receipt replay.");
        host.node = host.node with { PendingChallenge = true };
        await Prepare(TailscaleEndpoints.LoginOperations, signIn, HttpStatusCode.Conflict);
        host.issuedId = signIn.OperationId;
        var loginPath = TailscaleEndpoints.LoginOperations + "/" + signIn.OperationId;
        async Task Challenge(string suffix, string role, HttpStatusCode expected, bool visible = false)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, loginPath + suffix);
            request.Headers.Add("X-Test-Role", role);
            using var response = await http.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            TestAssert.Assert(response.StatusCode == expected && body.Contains(ChallengeUrl) == visible &&
                (!response.IsSuccessStatusCode || response.Headers.CacheControl?.NoStore == true),
                $"Unexpected challenge status {response.StatusCode}, expected {expected}");
            if (visible)
            {
                var challenge = JsonSerializer.Deserialize<TailscaleLoginChallengeResponse>(body, RelaxKonOsJsonOptions.Default);
                TestAssert.Assert(challenge?.OperationId == signIn.OperationId && challenge.AuthenticationUrl == ChallengeUrl &&
                    response.Headers.GetValues("Referrer-Policy").Single() == "no-referrer", "Challenge was not isolated");
            }
        }
        await Challenge("", "controller", HttpStatusCode.OK);
        await Challenge("/challenge", "observer", HttpStatusCode.Forbidden);
        var original = generation;
        generation = Guid.NewGuid();
        await Challenge("/challenge", "controller", HttpStatusCode.NotFound);
        generation = original;
        var serviceNode = host.node;
        host.node = serviceNode with { Instance = new('B', 64) };
        await Challenge("/challenge", "controller", HttpStatusCode.NotFound);
        host.node = serviceNode with { PendingChallenge = false };
        await Challenge("/challenge", "controller", HttpStatusCode.Conflict);
        host.node = serviceNode;
        TestAssert.Assert(host.challenges == 0, "Rejected read consumed challenge");
        host.deliveredUrl = ChallengeUrl + "changed";
        await Challenge("/challenge", "controller", HttpStatusCode.Conflict);
        host.deliveredUrl = ChallengeUrl;
        await Challenge("/challenge", "controller", HttpStatusCode.OK, true);
        await Challenge("/challenge", "controller", HttpStatusCode.Conflict);
        TestAssert.Assert(host.challenges == 2, "A repeated request reached the native challenge");
        Console.WriteLine("PASS Tailscale substituted official URL withheld before one-time HTTP delivery of the original challenge.");
        async Task Recover(Guid id, bool isLogin)
        {
            var path = (isLogin ? TailscaleEndpoints.LoginOperations : TailscaleEndpoints.Operations) + "/" + id + "/recovery";
            async Task<string> Send(TailscaleScopedClose? close, HttpStatusCode expected, string role = "controller")
            {
                using var request = new HttpRequestMessage(close == null ? HttpMethod.Get : HttpMethod.Post,
                    close == null ? path : path + "/close");
                if (close != null) request.Content = JsonContent.Create(close, options: RelaxKonOsJsonOptions.Default);
                request.Headers.Add("X-Test-Role", role);
                using var response = await http.SendAsync(request);
                var body = await response.Content.ReadAsStringAsync();
                TestAssert.Assert(response.StatusCode == expected && !body.Contains(new string('E', 64)) &&
                    !body.Contains("private-") && !body.Contains(ChallengeUrl) &&
                    (!response.IsSuccessStatusCode || response.Headers.CacheControl?.NoStore == true),
                    $"Recovery expected {expected}, got {response.StatusCode}");
                return body;
            }
            var count = host.closes;
            await Send(null, HttpStatusCode.Forbidden, "observer");
            var preview = JsonSerializer.Deserialize<TailscaleScopedRecovery>(await Send(null, HttpStatusCode.OK), RelaxKonOsJsonOptions.Default)!;
            TestAssert.Assert(preview.OperationId == id && preview.Login == isLogin && !preview.Closed &&
                preview.ObservedState == (isLogin ? "NeedsLogin" : "Running") && preview.ExpiresAt > DateTimeOffset.UtcNow,
                "Unexpected recovery observation");
            var close = new TailscaleScopedClose(id, preview.ReviewId!, true);
            await Send(close, HttpStatusCode.Forbidden, "observer");
            await Send(close with { Confirmed = false }, HttpStatusCode.BadRequest);
            await Send(close with { ReviewId = new('B', 64) }, HttpStatusCode.Conflict);
            host.recoveryRevision = 'F';
            await Send(close, HttpStatusCode.Conflict);
            host.recoveryRevision = 'E';
            var prior = generation;
            host.duringPreview = () => generation = Guid.NewGuid();
            TestAssert.Assert((await Send(close, HttpStatusCode.Forbidden)).Length == 0,
                "Revoked recovery disclosed the prior generation's conflict.");
            host.duringPreview = null;
            TestAssert.Assert(host.closes == count, "Rejected recovery dispatched a closure");
            generation = prior;
            string receipt;
            if (isLogin) receipt = await Send(close, HttpStatusCode.OK);
            else
            {
                await Send(close, HttpStatusCode.ServiceUnavailable);
                using var query = new HttpRequestMessage(HttpMethod.Get, TailscaleEndpoints.Operations + "/" + id);
                query.Headers.Add("X-Test-Role", "controller");
                using var reply = await http.SendAsync(query);
                reply.EnsureSuccessStatusCode();
                receipt = await reply.Content.ReadAsStringAsync();
            }
            TestAssert.Assert(isLogin
                ? JsonSerializer.Deserialize<TailscaleScopedLoginReceipt>(receipt, RelaxKonOsJsonOptions.Default)
                    == new TailscaleScopedLoginReceipt(id, TailscaleLoginState.Issued, true)
                : JsonSerializer.Deserialize<TailscaleScopedReceipt>(receipt, RelaxKonOsJsonOptions.Default)
                    == new TailscaleScopedReceipt(id, TailscaleAction.Disconnect, TailscaleOperationState.Unknown, true),
                "Closure changed native outcome");
            var closed = JsonSerializer.Deserialize<TailscaleScopedRecovery>(await Send(null, HttpStatusCode.OK), RelaxKonOsJsonOptions.Default);
            await Send(close, HttpStatusCode.Conflict);
            TestAssert.Assert(closed is { Closed: true, ReviewId: null, ExpiresAt: null } && host.closes == count + 1,
                "Closure did not consume approval");
        }
        await Recover(change.OperationId, false);
        await Recover(signIn.OperationId, true);
        Console.WriteLine("PASS Tailscale scoped recovery, late generation change and closure without outcome promotion.");
        Console.WriteLine("PASS Tailscale scoped login challenge ownership, instance, generation and one-time delivery.");
        Console.WriteLine("PASS Tailscale stateless HTTP preparation, strict intent shape, stale generation and login isolation.");
        Console.WriteLine("PASS Tailscale HTTP role and grant separation, peer coverage, late revocation and connection change.");
    }
}
