using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Tunnels;
using RelaxKonOS.Protocol.Workspace;

internal sealed class FrpcCapabilityChecks : HttpMessageHandler
{
    private readonly FrpcDraftDto draft = new(Guid.NewGuid(), "edge", 2, TunnelAuthKind.Token);
    private readonly Guid binding = Guid.NewGuid();
    private readonly Guid publishOp = Guid.NewGuid();
    private static readonly string Reference = new('A', 128), Revision = new('B', 64), Proof = new('E', 64);
    private bool bound;
    private int calls, writes;
    private string? fault;
    private Action? during;
    private TaskCompletionSource? pause;
    private readonly TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.Headers.Authorization?.Parameter != "fixture-token") throw new Exception("Missing session");
        calls++;
        var route = request.RequestUri!.PathAndQuery;
        var reply = new HttpResponseMessage(HttpStatusCode.OK);
        if (fault != "cache") reply.Headers.CacheControl = new() { NoStore = true };
        object body;
        if (request.Method == HttpMethod.Get && route == TunnelApiRoutes.Instances)
        {
            if (pause is { } pending) { started.TrySetResult(); await pending.Task.WaitAsync(ct); }
            if (fault == "instances") reply.StatusCode = HttpStatusCode.ServiceUnavailable;
            var item = new FrpcInstanceDto(Reference, Revision, FrpcInstanceOrigin.WindowsComponent, false,
                new("frpc.bind", bound ? ActionAvailability.Denied : ActionAvailability.RequiresConfirmation, "confirm"),
                new("frpc.unbind", bound ? ActionAvailability.RequiresConfirmation : ActionAvailability.Denied, "confirm"),
                new("frpc.publish", bound ? ActionAvailability.RequiresConfirmation : ActionAvailability.Denied, "confirm"),
                bound ? new(binding, draft.Id, draft.Revision) : null);
            body = new Observation<FrpcInstanceDto>(ObservationSummary.Create(DateTimeOffset.UtcNow,
                [new("frpc.instances", ObservationSourceStatus.Succeeded, [])]), fault == "duplicate" ? [item, item] : [item]);
        }
        else if (request.Method == HttpMethod.Get && route == TunnelApiRoutes.Drafts)
        {
            if (fault == "drafts") reply.StatusCode = HttpStatusCode.ServiceUnavailable;
            body = new[] { draft };
        }
        else if (request.Method == HttpMethod.Get && route == TunnelApiRoutes.InstanceProxies.Replace("{instanceRef}", Reference))
            body = new FrpcProxyView(Reference, fault == "drift" ? new('C', 64) : Revision, new('D', 64), 7000, true,
                [new("api", TunnelProtocol.Tcp, 80, 8080)]);
        else if (request.Method == HttpMethod.Post && route == TunnelApiRoutes.Bind)
        {
            writes++;
            var intent = await request.Content!.ReadFromJsonAsync<BindFrpcProfileRequest>(RelaxKonOsJsonOptions.Default, ct);
            if (intent != new BindFrpcProfileRequest(Reference, Revision, draft.Id, 2)) throw new Exception("Binding drift");
            body = new FrpcBindingReceipt(fault == "receipt" ? new('F', 128) : Reference, binding, false, draft.Id, 2);
            bound = true;
        }
        else if (request.Method == HttpMethod.Post && route == TunnelApiRoutes.Unbind)
        {
            writes++;
            var intent = await request.Content!.ReadFromJsonAsync<UnbindFrpcProfileRequest>(RelaxKonOsJsonOptions.Default, ct);
            if (intent != new UnbindFrpcProfileRequest(Reference, binding)) throw new Exception("Wrong binding");
            body = new FrpcBindingReceipt(Reference, binding, true, null, null);
            bound = false;
        }
        else if (request.Method == HttpMethod.Post && route == TunnelApiRoutes.PublishPreview)
        {
            var intent = await request.Content!.ReadFromJsonAsync<PreviewFrpcPublishRequest>(RelaxKonOsJsonOptions.Default, ct);
            if (intent != new PreviewFrpcPublishRequest(Reference, Revision, binding, draft.Revision))
                throw new Exception("Wrong publish preview");
            body = new FrpcPublishReviewDto(Reference, Revision, binding, draft.Revision, publishOp,
                DateTimeOffset.UtcNow.AddMinutes(2), 1, 2, Proof);
        }
        else if (request.Method == HttpMethod.Post && route == TunnelApiRoutes.PublishApply)
        {
            writes++;
            var req = await request.Content!.ReadFromJsonAsync<ApplyFrpcPublishRequest>(RelaxKonOsJsonOptions.Default, ct);
            if (req?.Confirmed != true || req.Review.OperationId != publishOp) throw new Exception("Wrong publish apply");
            body = new FrpcPublishReceiptDto(publishOp, FrpcPublishCommitState.Published, FrpcPublishOutcomeKind.Verified);
        }
        else if (request.Method == HttpMethod.Get && route == TunnelApiRoutes.PublicationStatus.Replace("{operationId:guid}", publishOp.ToString("D")))
        {
            body = new FrpcPublishReceiptDto(publishOp, FrpcPublishCommitState.Published, FrpcPublishOutcomeKind.Verified);
        }
        else throw new Exception("Unexpected tunnel operation");
        during?.Invoke();
        reply.Content = JsonContent.Create(body, body.GetType(), options: RelaxKonOsJsonOptions.Default);
        return reply;
    }

    internal static async Task RunAsync()
    {
        var id = new AppId("relaxkonos.tunnels");
        var permissions = new CertificateCapabilityChecks.Permission(id.Value);
        var session = DispatchProxy.Create<IAuthSession, TailscaleScopeAuthFixture>();
        var auth = (TailscaleScopeAuthFixture)(object)session;
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "frpc-observe.json"));
        using var handler = new FrpcCapabilityChecks();
        using var http = new HttpClient(handler);
        using var lifetime = new CancellationTokenSource();
        IServerFrpcObservation client = new ServerFrpcObservationCapability(id, permissions,
            new ExternalServerConnection(memory.Capture(session)), http, lifetime.Token);
        Task<FrpcWorkspace> Read() => client.ObserveAsync(default);
        static async Task Reject<T>(Func<Task> operation) where T : Exception
        {
            try { await operation(); }
            catch (T) { return; }
            throw new Exception("Expected " + typeof(T).Name);
        }
        await Reject<UnauthorizedAccessException>(Read);
        if (handler.calls != 0) throw new Exception("Denied read reached network");
        permissions.Granted.Add(AppPermissions.ServerTunnelsRead);
        var first = await Read();
        if (client.CanBind(first, first.Instances!.Items.Single(), first.Drafts!.Single())) throw new Exception("Read granted write");
        permissions.Granted.Add(AppPermissions.ServerTunnelsManage);
        foreach (var fault in new[] { "cache", "duplicate" })
        {
            handler.fault = fault;
            await Reject<JsonException>(Read);
        }
        handler.fault = "drafts";
        if (await Read() is not { Instances: not null, Drafts: null }) throw new Exception("Lost inventory");
        handler.fault = "instances";
        if (await Read() is not { Instances: null, Drafts: not null }) throw new Exception("Lost drafts");
        handler.fault = null;
        var pending = handler.pause = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var late = Read();
        await handler.started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        handler.pause = null;
        var current = await Read();
        pending.SetResult();
        await Reject<InvalidOperationException>(() => late);
        var item = current.Instances!.Items.Single();
        var draft = current.Drafts!.Single();
        if (!client.CanBind(current, item, draft) || client.CanBind(current, item with { }, draft) ||
            client.CanBind(current, item, draft with { }) || client.IsCurrent(current with { }))
            throw new Exception("Forged or stale frpc selection");
        if ((await client.DetailsAsync(current, item, default)).Proxies.Single().RemotePort != 8080)
            throw new Exception("Missing proxy");
        handler.fault = "drift";
        await Reject<JsonException>(() => client.DetailsAsync(current, item, default));
        await Reject<UnauthorizedAccessException>(() => client.BindAsync(current, item, draft, default));
        if (handler.writes != 0 || client.IsCurrent(current)) throw new Exception("Stale detail permitted bind");
        handler.fault = null;
        current = await Read();
        item = current.Instances!.Items.Single();
        draft = current.Drafts!.Single();
        handler.fault = "receipt";
        await Reject<JsonException>(() => client.BindAsync(current, item, draft, default));
        await Reject<UnauthorizedAccessException>(() => client.BindAsync(current, item, draft, default));
        if (handler.writes != 1 || client.IsCurrent(current)) throw new Exception("Ambiguous bind replay");
        handler.fault = null;
        var linked = await Read();
        var linkedItem = linked.Instances!.Items.Single();
        var linkedDraft = linked.Drafts!.Single();
        if (!client.CanPublish(linked, linkedItem, linkedDraft)) throw new Exception("Publish not enabled on bound draft");
        var review = await client.PreviewPublishAsync(linked, linkedItem, linkedDraft, default);
        await Reject<UnauthorizedAccessException>(() => client.ApplyPublishAsync(linked, review with { }, default));
        var publishReceipt = await client.ApplyPublishAsync(linked, review, default);
        if (publishReceipt.Outcome != FrpcPublishOutcomeKind.Verified) throw new Exception("Publish apply failed");
        await Reject<UnauthorizedAccessException>(() => client.ApplyPublishAsync(linked, review, default));
        if ((await client.QueryPublicationAsync(publishReceipt.OperationId, default)).Outcome != FrpcPublishOutcomeKind.Verified)
            throw new Exception("Publish query failed");
        linked = await Read();
        linkedItem = linked.Instances!.Items.Single();
        if (!client.CanUnbind(linked, linkedItem) || !(await client.UnbindAsync(linked, linkedItem, default)).Removed)
            throw new Exception("Explicit unlink failed");
        handler.during = () => permissions.Granted.Remove(AppPermissions.ServerTunnelsManage);
        await Reject<InvalidOperationException>(Read);
        handler.during = null;
        var last = await Read();
        auth.Role = DeviceRole.Observer;
        if (client.IsCurrent(last)) throw new Exception("Role drift ignored");
        lifetime.Cancel();
        if (client.IsCurrent(last)) throw new Exception("Closed workspace retained");
        Console.WriteLine("PASS frpc SDK permissions, independent reads, supersession, detail drift and single-use binding receipts.");
    }
}
