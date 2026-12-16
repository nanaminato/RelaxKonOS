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
    private int reads, plans;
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
        handler.mixed = true;
        await Reject<InvalidOperationException>(Read);
        await Reject<UnauthorizedAccessException>(() => Prepare(active));
        handler.mixed = false;
        handler.signIn = true;
        var service = await Read();
        if ((await Prepare(service, "login")).Before != TailscaleNodeState.NeedsLogin)
            throw new Exception("Login route did not bind service");
        handler.tamper = true;
        await Reject<JsonException>(() => Prepare(service, "login"));
        handler.beforeReturn = () => auth.Role = DeviceRole.Observer;
        await Reject<InvalidOperationException>(Read);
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
            return Response(new TailscaleControlView(mixed ? new string('F', 64) : Scope, Revision, state, null,
                new[] { "login", "connect", "disconnect", "preferences", "logout" }.Select(a => a == allowed
                    ? new ActionDecision(a, ActionAvailability.RequiresConfirmation, "review_required")
                    : new ActionDecision(a, ActionAvailability.Denied, "blocked")).ToArray()));
        if (request.Method != HttpMethod.Post || path != (signIn ? TailscaleEndpoints.LoginOperations : TailscaleEndpoints.Operations))
            throw new Exception("Wrong Tailscale operation domain");
        var body = await request.Content!.ReadFromJsonAsync<TailscaleScopedPrepare>(RelaxKonOsJsonOptions.Default, ct);
        if (body?.ScopeRef != Scope || body.ExpectedRevision != Revision || body.Action != allowed)
            throw new Exception("Unexpected Tailscale plan");
        plans++;
        return Response(new TailscaleScopedPlan(tamper ? body with { OperationId = Guid.NewGuid() } : body,
            state, null, DateTimeOffset.UtcNow.AddSeconds(45), new string('C', 64)));
    }
}
