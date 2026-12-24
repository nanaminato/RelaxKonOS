using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Tailscale;
using RelaxKonOS.Protocol.Workspace;

internal sealed class TailscaleObservationCapabilityChecks : HttpMessageHandler
{
    private bool signIn, mixed, tamper;
    private int reads, plans, submissions, closures;
    private bool switchedDomain, promoted;
    private readonly HashSet<Guid> closed = [];
    private bool drop, wrongAction, expired, cacheable, unsafeUrl;
    private const string ChallengeUrl = "https://login.tailscale.com/a/testChallenge123";
    private TaskCompletionSource? planDelay, dispatchDelay;
    private readonly TaskCompletionSource planStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource dispatchStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Action? beforeReturn;
    private TaskCompletionSource? delay;
    private static readonly string Scope = new('A', 64), Revision = new('B', 64);

    internal static async Task RunAsync(IHostElevationBroker broker)
    {
        var id = new AppId("relaxkonos.tailscale");
        var permissions = new CertificateCapabilityChecks.Permission(id.Value);
        var session = DispatchProxy.Create<IAuthSession, TailscaleScopeAuthFixture>();
        var auth = (TailscaleScopeAuthFixture)(object)session;
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "tailscale-observe.json"));
        using var handler = new TailscaleObservationCapabilityChecks();
        using var http = new HttpClient(handler);
        using var lifetime = new CancellationTokenSource();
        IServerTailscaleObservation client = new ServerTailscaleObservationCapability(id, permissions,
            new ExternalServerConnection(memory.Capture(session)), http, broker, lifetime.Token);
        async Task Reject<T>(Func<Task> invoke) where T : Exception
        {
            try { await invoke(); }
            catch (T) { return; }
            throw new Exception("Expected " + typeof(T).Name);
        }
        Task<TailscaleWorkspaceObservation> Read() => client.ObserveAsync(default);
        Task<TailscaleScopedPlan> Prepare(TailscaleWorkspaceObservation snapshot, string action = "disconnect") =>
            client.PrepareAsync(snapshot, Guid.NewGuid(), action, null, default);
        await Reject<UnauthorizedAccessException>(Read);
        permissions.Granted.Add(AppPermissions.ServerTailscaleRead);
        var restricted = await Read();
        if (restricted.Status.Items.Single() is not { Self: null, Network: null, ScopeRef: null, Peers: null,
            IdentitiesRestricted: true } || restricted.Control != null || handler.reads != 1)
            throw new Exception("Read-only SDK retained privileged details or queried control");
        await Reject<UnauthorizedAccessException>(() => client.RequestAccessAsync(default));
        permissions.Granted.Add(AppPermissions.ServerTailscaleManage);
        if (!await client.RequestAccessAsync(default)) throw new Exception("Explicit access request failed");
        var barrier = handler.delay = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = Read();
        handler.delay = null;
        var active = await Read();
        barrier.SetResult();
        await Reject<InvalidOperationException>(() => late);
        await Reject<UnauthorizedAccessException>(() => Prepare(active with { }));
        await Reject<UnauthorizedAccessException>(() => Prepare(active, "login"));
        if ((await Prepare(active)).Request.Action != "disconnect" || handler.plans != 1)
            throw new Exception("Control preparation was not scoped");
        var slow = handler.planDelay = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var older = Prepare(active);
        await handler.planStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        handler.planDelay = null;
        var confirm = new TailscaleScopedExecution(await Prepare(active), true);
        slow.SetResult();
        await Reject<InvalidOperationException>(() => older);
        await Reject<UnauthorizedAccessException>(() => client.ExecuteAsync(confirm with { Confirmed = false }, default));
        await Reject<UnauthorizedAccessException>(() => client.ExecuteAsync(confirm with { Plan = confirm.Plan with { } }, default));
        await Reject<UnauthorizedAccessException>(() => client.ExecuteLoginAsync(confirm, default));
        handler.dispatchDelay = new(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.drop = true;
        var first = client.ExecuteAsync(confirm, default);
        await handler.dispatchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Reject<UnauthorizedAccessException>(() => client.ExecuteAsync(confirm, default));
        handler.dispatchDelay.SetResult();
        await Reject<HttpRequestException>(() => first);
        handler.drop = false;
        await Reject<UnauthorizedAccessException>(() => client.ExecuteAsync(confirm, default));
        if ((await client.GetReceiptAsync(confirm.Plan.Request.OperationId, default)).State != TailscaleOperationState.Unknown ||
            handler.submissions != 1) throw new Exception("Lost response was replayed");
        async Task Recovery(Guid operationId, bool loginDomain)
        {
            Task<TailscaleScopedRecovery> Preview() => client.ReadRecoveryAsync(operationId, loginDomain, default);
            Task Close(TailscaleScopedRecovery p, bool confirmed = true) => loginDomain
                ? client.CloseLoginAsync(p, confirmed, default) : client.CloseAsync(p, confirmed, default);
            var count = handler.closures;
            handler.switchedDomain = true;
            await Reject<JsonException>(Preview);
            handler.switchedDomain = false;
            handler.expired = true;
            await Reject<JsonException>(Preview);
            handler.expired = false;
            var stale = await Preview();
            await Read();
            await Reject<UnauthorizedAccessException>(() => Close(stale));
            var firstPreview = await Preview();
            var preview = await Preview();
            await Reject<UnauthorizedAccessException>(() => Close(firstPreview));
            await Reject<UnauthorizedAccessException>(() => Close(preview with { }));
            await Reject<UnauthorizedAccessException>(() => Close(preview, false));
            await Reject<UnauthorizedAccessException>(() => loginDomain
                ? client.CloseAsync(preview, true, default) : (Task)client.CloseLoginAsync(preview, true, default));
            if (handler.closures != count) throw new Exception("Invalid closure reached server");
            if (loginDomain)
            {
                var result = await client.CloseLoginAsync(preview, true, default);
                if (!result.Closed || result.State != TailscaleLoginState.Issued) throw new Exception("Login outcome changed");
            }
            else
            {
                handler.drop = true;
                await Reject<HttpRequestException>(() => Close(preview));
                handler.drop = false;
                if (await client.GetReceiptAsync(operationId, default) is not { Closed: true, State: TailscaleOperationState.Unknown })
                    throw new Exception("Missing original closure after response loss");
            }
            await Reject<UnauthorizedAccessException>(() => Close(preview));
            var done = await Preview();
            if (!done.Closed || done.ReviewId != null || handler.closures != count + 1)
                throw new Exception("Repeated closure");
            await Reject<UnauthorizedAccessException>(() => Close(done));
            var invalid = await client.ReadRecoveryAsync(Guid.NewGuid(), loginDomain, default);
            handler.promoted = true;
            await Reject<JsonException>(() => Close(invalid));
            await Reject<JsonException>(() => loginDomain
                ? client.GetLoginReceiptAsync(invalid.OperationId, default) : (Task)client.GetReceiptAsync(invalid.OperationId, default));
            handler.promoted = false;
            var revoked = await client.ReadRecoveryAsync(Guid.NewGuid(), loginDomain, default);
            handler.beforeReturn = () => auth.Role = DeviceRole.Observer;
            await Reject<InvalidOperationException>(() => Close(revoked));
            await Reject<UnauthorizedAccessException>(Preview);
            handler.beforeReturn = null;
            auth.Role = DeviceRole.Controller;
            await Reject<UnauthorizedAccessException>(() => Close(revoked));
        }
        await Recovery(confirm.Plan.Request.OperationId, false);
        var awaitedPlan = await Prepare(await Read());
        handler.wrongAction = true;
        await Reject<JsonException>(() => client.ExecuteAsync(new(awaitedPlan, true), default));
        handler.wrongAction = false;
        handler.mixed = true;
        await Reject<InvalidOperationException>(Read);
        await Reject<UnauthorizedAccessException>(() => Prepare(active));
        handler.mixed = false;
        handler.signIn = true;
        var service = await Read();
        if ((await Prepare(service, "login")).Before != TailscaleNodeState.NeedsLogin)
            throw new Exception("Login route did not bind service");
        var login = new TailscaleScopedExecution(await Prepare(service, "login"), true);
        await Reject<UnauthorizedAccessException>(() => client.ExecuteAsync(login, default));
        var issued = await client.ExecuteLoginAsync(login, default);
        if (issued.State != TailscaleLoginState.Issued || issued != await client.GetLoginReceiptAsync(issued.OperationId, default)
            || handler.submissions != 3) throw new Exception("Login receipt mismatch");
        Task<TailscaleLoginChallengeResponse> Challenge() => client.ReadLoginChallengeAsync(issued.OperationId, default);
        var challenge = await Challenge();
        if (challenge.AuthenticationUrl != ChallengeUrl || challenge.ToString().Contains(ChallengeUrl))
            throw new Exception("Login challenge delivery or redaction failed");
        handler.expired = true;
        await Reject<JsonException>(Challenge);
        handler.expired = false;
        handler.cacheable = true;
        await Reject<JsonException>(Challenge);
        handler.cacheable = false;
        handler.unsafeUrl = true;
        await Reject<JsonException>(Challenge);
        handler.unsafeUrl = false;
        await Recovery(issued.OperationId, true);
        Console.WriteLine("PASS Tailscale desktop recovery scope, single-use closure, lost reply and outcome preservation.");
        handler.tamper = true;
        await Reject<JsonException>(Challenge);
        handler.beforeReturn = () => auth.Role = DeviceRole.Observer;
        await Reject<InvalidOperationException>(Challenge);
        await Reject<UnauthorizedAccessException>(Challenge);
        auth.Role = DeviceRole.Controller;
        handler.beforeReturn = null;
        Console.WriteLine("PASS Tailscale challenge origin, expiration, no-store, operation binding and late revocation.");
        await Reject<JsonException>(() => client.GetLoginReceiptAsync(issued.OperationId, default));
        service = await Read();
        await Reject<JsonException>(() => Prepare(service, "login"));
        handler.beforeReturn = () => auth.Role = DeviceRole.Observer;
        await Reject<InvalidOperationException>(() => client.GetLoginReceiptAsync(issued.OperationId, default));
        await Reject<UnauthorizedAccessException>(() => client.GetLoginReceiptAsync(issued.OperationId, default));
        auth.Role = DeviceRole.Controller;
        await Reject<InvalidOperationException>(Read);
        Console.WriteLine("PASS Tailscale single-use reviews, stale plans, response loss, scoped control and login receipts.");
        lifetime.Cancel();
        await Reject<OperationCanceledException>(Read);
        Console.WriteLine("PASS Tailscale desktop observation privacy, matched revisions, action binding and late role loss.");
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.Headers.Authorization is not { Scheme: "Bearer", Parameter: "fixture-token" } ||
            request.RequestUri?.Host != "fixture.invalid") throw new Exception("Unauthenticated observation");
        var path = request.RequestUri.PathAndQuery;
        var state = signIn ? TailscaleNodeState.NeedsLogin : TailscaleNodeState.Connected;
        var allowed = signIn ? "login" : "disconnect";
        HttpResponseMessage Response<T>(T value)
        {
            beforeReturn?.Invoke();
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(value, options: RelaxKonOsJsonOptions.Default) };
        }
        if (request.Method == HttpMethod.Get && path == TailscaleEndpoints.Status)
        {
            reads++;
            if (delay != null) await delay.Task.WaitAsync(ct);
            var item = new TailscaleNodeItem(state, TailscaleServiceState.Running, false, Scope, "1.0",
                signIn ? null : new("node", "host", "host.test", [], true, false), signIn ? null : "network",
                null, signIn ? null : []);
            return Response(new Observation<TailscaleNodeItem>(ObservationSummary.Create(DateTimeOffset.UtcNow,
                [new("tailscale.service", ObservationSourceStatus.Succeeded, [])]), [item]));
        }
        if (request.Method == HttpMethod.Get && path == TailscaleEndpoints.Control)
            return Response(new TailscaleControlView(mixed ? new string('F', 64) : Scope, Revision, state, null, null,
                new[] { "login", "connect", "disconnect", "preferences", "logout" }.Select(a => a == allowed
                    ? new ActionDecision(a, ActionAvailability.RequiresConfirmation, "review_required")
                    : new ActionDecision(a, ActionAvailability.Denied, "blocked")).ToArray()));
        var prefix = (signIn ? TailscaleEndpoints.LoginOperations : TailscaleEndpoints.Operations) + "/";
        if (path.StartsWith(prefix, StringComparison.Ordinal))
        {
            var post = request.Method == HttpMethod.Post;
            var id = Guid.ParseExact(path[prefix.Length..].Split('/')[0], "D");
            if (!post && path == prefix + id + "/recovery")
            {
                var done = closed.Contains(id);
                return Response(new TailscaleScopedRecovery(id, switchedDomain != signIn, signIn ? "NeedsLogin" : "Running",
                    done, done ? null : Revision, done ? null : DateTimeOffset.UtcNow.AddSeconds(expired ? -1 : 45)));
            }
            if (post && path == prefix + id + "/recovery/close")
            {
                var close = await request.Content!.ReadFromJsonAsync<TailscaleScopedClose>(RelaxKonOsJsonOptions.Default, ct);
                if (close != new TailscaleScopedClose(id, Revision, true) || !closed.Add(id))
                    throw new Exception("Unexpected recovery confirmation");
                closures++;
                if (drop) throw new HttpRequestException("Lost closure response");
                return signIn ? Response(new TailscaleScopedLoginReceipt(id,
                    promoted ? TailscaleLoginState.Completed : TailscaleLoginState.Issued, true))
                    : Response(new TailscaleScopedReceipt(id, TailscaleAction.Disconnect,
                        promoted ? TailscaleOperationState.Applied : TailscaleOperationState.Unknown, true));
            }
            if (signIn && request.Method == HttpMethod.Get && path == prefix + id + "/challenge")
            {
                var reply = Response(new TailscaleLoginChallengeResponse(tamper ? Guid.NewGuid() : id,
                    unsafeUrl ? ChallengeUrl + "?extra" : ChallengeUrl, DateTimeOffset.UtcNow.AddSeconds(expired ? -1 : 45)));
                if (!cacheable) reply.Headers.CacheControl = new() { NoStore = true };
                return reply;
            }
            if (path != prefix + id + (post ? "/execute" : "") || !post && request.Method != HttpMethod.Get)
                throw new Exception("Unexpected receipt route");
            if (post)
            {
                var execution = await request.Content!.ReadFromJsonAsync<TailscaleScopedExecution>(RelaxKonOsJsonOptions.Default, ct);
                if (execution?.Confirmed != true || execution.Plan.Request.OperationId != id || execution.Plan.Request.Action != allowed)
                    throw new Exception("Mismatched execution");
                submissions++;
                if (dispatchDelay is { } pause)
                {
                    dispatchStarted.TrySetResult();
                    await pause.Task.WaitAsync(ct);
                }
                if (drop) throw new HttpRequestException("Dropped response");
            }
            return signIn ? Response(new TailscaleScopedLoginReceipt(tamper ? Guid.NewGuid() : id,
                promoted ? TailscaleLoginState.Completed : TailscaleLoginState.Issued, closed.Contains(id)))
                : Response(new TailscaleScopedReceipt(id, wrongAction ? TailscaleAction.Logout : TailscaleAction.Disconnect,
                    promoted ? TailscaleOperationState.Applied : TailscaleOperationState.Unknown, closed.Contains(id)));
        }
        if (request.Method != HttpMethod.Post || path != (signIn ? TailscaleEndpoints.LoginOperations : TailscaleEndpoints.Operations))
            throw new Exception("Wrong Tailscale operation domain");
        var body = await request.Content!.ReadFromJsonAsync<TailscaleScopedPrepare>(RelaxKonOsJsonOptions.Default, ct);
        if (body?.ScopeRef != Scope || body.ExpectedRevision != Revision || body.Action != allowed)
            throw new Exception("Unexpected Tailscale plan");
        plans++;
        if (planDelay is { } pending)
        {
            planStarted.TrySetResult();
            await pending.Task.WaitAsync(ct);
        }
        return Response(new TailscaleScopedPlan(tamper ? body with { OperationId = Guid.NewGuid() } : body,
            state, null, DateTimeOffset.UtcNow.AddSeconds(45), new string('C', 64)));
    }
}
