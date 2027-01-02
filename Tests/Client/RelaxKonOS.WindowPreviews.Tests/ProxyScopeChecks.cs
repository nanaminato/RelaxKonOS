using RelaxKonOS.Protocol.Common;
using RelaxKonOS.App.ProxyManager;
using System.Net;
using System.Net.Http.Json;
using RelaxKonOS.Client.Apps.Proxy;
using System.Reflection;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Protocol.Workspace;

internal static class ProxyScopeChecks
{
    public static async Task RunAsync()
    {
        var id = new AppId("relaxkonos.proxy");
        var permissions = new CertificateCapabilityChecks.Permission(id.Value);
        var session = DispatchProxy.Create<IAuthSession, ProxyServerScopeAuthFixture>();
        var auth = (ProxyServerScopeAuthFixture)(object)session;
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "proxy-sdk-memory.json"));
        var transport = DispatchProxy.Create<IServerProxy, ProxyScopeTransport>();
        var fixture = (ProxyScopeTransport)(object)transport;
        using var lifetime = new CancellationTokenSource();
        var proxy = new ServerProxyCapability(id, permissions, new ExternalServerConnection(memory.Capture(session)),
            () => transport, lifetime.Token);
        var subscription = Guid.NewGuid();

        await DeniedAsync(() => proxy.GetTrafficAsync());
        permissions.Granted.Add(AppPermissions.ServerProxyRead);
        await DeniedAsync(() => proxy.GetSubscriptionContentAsync(subscription));
        await DeniedAsync(() => proxy.BackupSubscriptionAsync(subscription));
        await DeniedAsync(() => proxy.RestoreSubscriptionAsync(new([1], "https://example.test/new", true)));
        var plan = new SubscriptionRemovalReview("uplan-" + Guid.NewGuid().ToString("N"), subscription, Guid.NewGuid(),
            false, DateTimeOffset.UtcNow.AddMinutes(2), "proof");
        var draft = new ProfileRemovalReview(plan.PlanId, plan.ProfileId, "Draft", 1, plan.ExpiresAt, "proof");
        await CheckUninstallTransportAsync(plan, draft);
        await DeniedAsync(() => proxy.ReviewProfileUninstallAsync(draft.ProfileId));
        await DeniedAsync(() => proxy.ReviewSubscriptionUninstallAsync(subscription));
        await DeniedAsync(() => proxy.AuthorizeProfileUninstallAsync(draft.ProfileId, new(draft, draft.ProfileId)));
        await DeniedAsync(() => proxy.AuthorizeSubscriptionUninstallAsync(subscription, new(plan, subscription)));
        await DeniedAsync(() => proxy.RevokeUninstallAuthorizationAsync("prf-" + draft.ProfileId.ToString("N") + "-" + new string('a', 64)));
        await DeniedAsync(() => proxy.ReviewProfileRemovalAsync(draft.ProfileId));
        await DeniedAsync(() => proxy.RemoveProfileAsync(draft.ProfileId, new(draft, draft.ProfileId)));
        await DeniedAsync(() => proxy.GetProfileRemovalReceiptAsync(draft.PlanId));
        await DeniedAsync(() => proxy.ListOrphanedSubscriptionsAsync());
        await DeniedAsync(() => proxy.ReviewSubscriptionRemovalAsync(subscription));
        await DeniedAsync(() => proxy.RemoveSubscriptionAsync(subscription, new(plan, subscription)));
        await DeniedAsync(() => proxy.GetSubscriptionRemovalReceiptAsync(plan.PlanId));
        await DeniedAsync(() => proxy.EnableTunAsync(Guid.NewGuid()));
        permissions.Granted.Add(AppPermissions.ServerProxyManage);
        var login = WorkspaceRecoveryChecks.Login();
        var state = (WorkspaceLoginFixture)(object)login;
        var handler = new UninstallHandler(plan, draft);
        using var http = new HttpClient(new AuthenticatedHttpHandler(login) { InnerHandler = handler });
        var bound = new ServerProxyCapability(id, permissions, new ExternalServerConnection(memory.Capture(login)),
            () => new RemoteProxyRepository(http, login, null!), lifetime.Token);
        state.OnToken = () => permissions.Revision++;
        await DeniedAsync(() => bound.ReviewSubscriptionUninstallAsync(subscription));
        if (handler.Count != 0) throw new InvalidOperationException("Revoked proxy action reached HTTP.");
        Console.WriteLine("PASS Proxy Manager permission revision change during bearer acquisition blocked HTTP.");
        await proxy.GetSubscriptionContentAsync(subscription);
        await DeniedAsync(() => proxy.DisableTunAsync());
        permissions.Granted.Add(AppPermissions.ServerProxyTunManage);
        permissions.Granted.Remove(AppPermissions.ServerProxyManage);
        var queued = await proxy.DisableTunAsync();
        auth.Role = DeviceRole.Observer;
        await DeniedAsync(() => proxy.DisableTunAsync());
        if (await proxy.GetOperationAsync(queued.OperationId) is null)
            throw new InvalidOperationException("Proxy read access must allow its own operation receipt.");
        fixture.OperationKind = "squid.configuration.apply";
        if (await proxy.GetOperationAsync(queued.OperationId) is not null)
            throw new InvalidOperationException("The Proxy capability must hide operations owned by the Squid workspace.");

        var model = new ProxyManagerViewModel(proxy, (key, _) => key, true, true) { RuntimeSubscriptionText = "fixture" };
        var traffic = model.RefreshTrafficAsync(default);
        model.InvalidateSession();
        await traffic.WaitAsync(TimeSpan.FromSeconds(5));
        if (model.HasManagePermission || model.HasTunManagePermission || model.RuntimeSubscriptionText.Length != 0
            || model.StatusText.Resolve() != "proxy.problem.session_changed")
            throw new InvalidOperationException("An inactive Proxy window must cancel sampling and forget subscription content.");
        var pending = proxy.GetTrafficAsync();
        auth.ServiceId = "https://replacement.invalid";
        auth.NotifyStateChanged();
        try { await pending.WaitAsync(TimeSpan.FromSeconds(5)); throw new InvalidOperationException("The old request was not cancelled."); }
        catch (OperationCanceledException) { }
        Console.WriteLine("Proxy SDK read, management, TUN, operation scope, and session cancellation passed.");
    }

    private static async Task CheckUninstallTransportAsync(SubscriptionRemovalReview plan, ProfileRemovalReview draft)
    {
        var handler = new UninstallHandler(plan, draft);
        using var http = new HttpClient(handler);
        var login = WorkspaceRecoveryChecks.Login();
        IServerProxy sdk = new RemoteProxyRepository(http, login, null!);
        var sub = await sdk.ReviewSubscriptionUninstallAsync(plan.SubscriptionId);
        var profile = await sdk.ReviewProfileUninstallAsync(draft.ProfileId);
        var first = await sdk.AuthorizeSubscriptionUninstallAsync(sub.SubscriptionId, new(sub, sub.SubscriptionId));
        var second = await sdk.AuthorizeProfileUninstallAsync(profile.ProfileId, new(profile, profile.ProfileId));
        await sdk.RevokeUninstallAuthorizationAsync(first.AuthorizationId);
        await sdk.RevokeUninstallAuthorizationAsync(second.AuthorizationId);
        if (handler.Count != 6) throw new InvalidOperationException("Incorrect proxy uninstall call count.");
        Console.WriteLine("PASS proxy uninstall typed HTTP reviews, exact confirmations and both revocations.");
    }

    private sealed class UninstallHandler(SubscriptionRemovalReview sub, ProfileRemovalReview profile) : HttpMessageHandler
    {
        public int Count { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.PathAndQuery;
            var route = "/api/v1.0/proxy/";
            var a = $"sub-{sub.SubscriptionId:N}-" + new string('a', 64);
            var b = $"prf-{profile.ProfileId:N}-" + new string('b', 64);
            static HttpResponseMessage Protect(HttpResponseMessage response)
            {
                response.Headers.CacheControl = new() { NoStore = true };
                response.Headers.Add("Referrer-Policy", "no-referrer");
                return response;
            }
            if (request.Headers.Authorization?.Scheme != "Bearer") throw new InvalidOperationException();
            if (request.Method == HttpMethod.Post && path == route + "uninstall/revoke" && Count is 4 or 5)
            {
                var body = await request.Content!.ReadFromJsonAsync<RevokeUninstallRequest>(ct);
                if (body?.AuthorizationId != (Count == 4 ? a : b)) throw new InvalidOperationException();
                Count++;
                return Protect(new(HttpStatusCode.NoContent));
            }
            if (request.Method != HttpMethod.Post) throw new InvalidOperationException();
            var s = route + $"subscriptions/{sub.SubscriptionId}/uninstall/";
            var p = route + $"profiles/{profile.ProfileId}/uninstall/";
            static HttpResponseMessage Ok<T>(T body) => Protect(new(HttpStatusCode.OK) { Content = JsonContent.Create(body) });
            switch (Count++)
            {
                case 0 when path == s + "review": return Ok(sub);
                case 1 when path == p + "review": return Ok(profile);
                case 2 when path == s + "authorize" &&
                    await request.Content!.ReadFromJsonAsync<SubscriptionRemovalRequest>(ct) == new SubscriptionRemovalRequest(sub, sub.SubscriptionId):
                    return Ok(new ProxyUninstallAuthorization(sub.PlanId, "proxy.subscriptions", sub.SubscriptionId, a, sub.ExpiresAt));
                case 3 when path == p + "authorize" &&
                    await request.Content!.ReadFromJsonAsync<ProfileRemovalRequest>(ct) == new ProfileRemovalRequest(profile, profile.ProfileId):
                    return Ok(new ProxyUninstallAuthorization(profile.PlanId, "proxy.profiles", profile.ProfileId, b, profile.ExpiresAt));
                default: throw new InvalidOperationException("Unexpected proxy uninstall request.");
            }
        }
    }

    private static async Task DeniedAsync(Func<Task> operation)
    {
        try { await operation(); }
        catch (ProxyRequestException exception) when (exception.StatusCode == HttpStatusCode.Forbidden) { return; }
        throw new InvalidOperationException("The scoped Proxy request was not denied.");
    }
}

public class ProxyScopeTransport : DispatchProxy
{
    public string OperationKind { get; set; } = "tun.disable";

    protected override object Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
    {
        nameof(IServerProxy.GetSubscriptionContentAsync) =>
            Task.FromResult(new ProxySubscriptionContentDto((Guid)args![0]!, "fixture", DateTimeOffset.UtcNow)),
        nameof(IServerProxy.DisableTunAsync) => Task.FromResult(new ProxyOperationAcceptedDto(Guid.NewGuid())),
        nameof(IServerProxy.GetOperationAsync) => Task.FromResult<ProxyOperationDto?>(
            new((Guid)args![0]!, OperationKind, ProxyOperationState.Succeeded, "", "", null, null)),
        nameof(IServerProxy.GetTrafficAsync) => WaitAsync((CancellationToken)args![0]!),
        _ => throw new NotSupportedException(method?.Name),
    };

    private static async Task<ProxyTrafficDto> WaitAsync(CancellationToken cancellationToken)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        throw new InvalidOperationException("The old request must be cancelled.");
    }
}
