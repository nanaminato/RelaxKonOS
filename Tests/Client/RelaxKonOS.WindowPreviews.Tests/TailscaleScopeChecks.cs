using RelaxKonOS.Protocol.Common;
using System.Reflection;
using RelaxKonOS.Protocol.Identity;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services;
using RelaxKonOS.Client.Services.AppPermissions;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Tailscale;
using RelaxKonOS.Protocol.Workspace;

internal static class TailscaleScopeChecks
{
    public static async Task RunAsync()
    {
        var id = new AppId("relaxkonos.tailscale");
        var permissions = new CertificateCapabilityChecks.Permission(id.Value);
        var session = DispatchProxy.Create<IAuthSession, TailscaleScopeAuthFixture>();
        var auth = (TailscaleScopeAuthFixture)(object)session;
        var memory = new UsageMemoryStore(Path.Combine(System.AppContext.BaseDirectory, "preview-qa", "tailscale-sdk-memory.json"));
        var control = DispatchProxy.Create<IServerTailscale, TailscaleScopeTransport>();
        var broker = new Broker();
        using var lifetime = new CancellationTokenSource();
        var scoped = new ServerTailscaleCapability(id, permissions, new ExternalServerConnection(memory.Capture(session)),
            control, broker, lifetime.Token, new References(), new References());
        await RejectAsync<TailscaleRequestException>(() => Task.FromResult(scoped.CaptureConnection()));

        permissions.Granted.Add(AppPermissions.ServerTailscaleRead);
        var identity = scoped.CaptureConnection();
        var login = WorkspaceRecoveryChecks.Login();
        var fixture = (WorkspaceLoginFixture)(object)login;
        using var http = new HttpClient(new AuthenticatedHttpHandler(login) { InnerHandler = new UnexpectedDispatch() });
        var remote = new ServerTailscaleCapability(id, permissions, new ExternalServerConnection(memory.Capture(login)),
            new RelaxKonOS.Client.Apps.Tailscale.RemoteTailscaleClient(http, login), broker, lifetime.Token);
        var bound = remote.CaptureConnection();
        fixture.OnToken = () => permissions.Revision++;
        await RejectAsync<TailscaleRequestException>(() => remote.GetStatusAsync(bound, default));
        if (fixture.OnToken != null) throw new InvalidOperationException("Bearer check was not reached.");
        var rebound = false;
        using var delayed = new HttpClient(new BeforeBearer(() => fixture.OnToken = () =>
        {
            rebound = true;
            permissions.Revision++;
        }) { InnerHandler = new AuthenticatedHttpHandler(login) { InnerHandler = new UnexpectedDispatch() } });
        var delayedRemote = new ServerTailscaleCapability(id, permissions, new ExternalServerConnection(memory.Capture(login)),
            new RelaxKonOS.Client.Apps.Tailscale.RemoteTailscaleClient(delayed, login), broker, lifetime.Token);
        await RejectAsync<TailscaleRequestException>(() => delayedRemote.GetStatusAsync(bound, default));
        if (!rebound) throw new InvalidOperationException("Authentication handler was not reached.");
        Console.WriteLine("PASS Tailscale grant changed at service and handler bearer checks, no HTTP dispatch.");
        var receipt = Guid.NewGuid();
        await RejectAsync<TailscaleRequestException>(() => { scoped.OperationReferences.Remember(identity, receipt); return Task.CompletedTask; });
        var status = (await scoped.GetStatusAsync(identity, default)).Items.Single();
        if (status.Account is not null || status.Network is not null || status.Self is not null || !status.IdentitiesRestricted)
            throw new InvalidOperationException("Tailscale read-only scope returned restricted account or tailnet details.");
        await RejectAsync<TailscaleRequestException>(() => scoped.RequestPeerAccessAsync(identity, default));

        permissions.Granted.Add(AppPermissions.ServerTailscaleManage);
        scoped.OperationReferences.Remember(identity, receipt);
        if (!scoped.OperationReferences.Read(identity).SequenceEqual([receipt]) || scoped.LoginReferences.Read(identity).Count != 0)
            throw new InvalidOperationException("Tailscale control and login must retain separate references.");
        if (broker.Elevations != 0 || !await scoped.RequestPeerAccessAsync(identity, default) || broker.PeerGrants != 1)
            throw new InvalidOperationException("Peer access must be explicitly granted.");
        await TailscaleObservationCapabilityChecks.RunAsync(new Broker());

        broker.BeforeOperation = () =>
        {
            auth.ServiceId = "https://replacement.invalid";
            auth.NotifyStateChanged();
        };
        await RejectAsync<OperationCanceledException>(() => scoped.RequestPeerAccessAsync(identity, default));
        await RejectAsync<TailscaleRequestException>(() => Task.FromResult(scoped.OperationReferences.Read(identity)));
        Console.WriteLine("Tailscale scoped reads, peer authorization, challenge access, and grant-time host switching passed.");
    }

    private sealed class BeforeBearer(Action before) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            before();
            return base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class UnexpectedDispatch : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Revoked Tailscale read dispatched.");
    }

    private static async Task RejectAsync<T>(Func<Task> operation) where T : Exception
    {
        try { await operation(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private sealed class References : ITailscaleOperationReferences
    {
        private readonly List<Guid> _ids = [];
        public IReadOnlyList<Guid> Read(HostSettingsConnection connection) => _ids;
        public void Remember(HostSettingsConnection connection, Guid operationId) => _ids.Add(operationId);
    }

    private sealed class Broker : IHostElevationBroker
    {
        public int Elevations { get; private set; }
        public int PeerGrants { get; private set; }
        public Action? BeforeOperation { get; set; }

        public Task<T> ExecuteAsync<T>(HostElevationCapability capability, string target, Func<Task<T>> operation,
            CancellationToken cancellationToken = default)
        {
            CheckScope(capability, target);
            Elevations++;
            BeforeOperation?.Invoke();
            return operation();
        }

        public Task<bool> RequestGrantAsync(HostElevationCapability capability, string target, CancellationToken cancellationToken = default)
        {
            CheckScope(capability, target);
            PeerGrants++;
            BeforeOperation?.Invoke();
            return Task.FromResult(true);
        }

        private static void CheckScope(HostElevationCapability capability, string target)
        {
            if (capability != HostElevationCapability.HostNetworkChange || target != TailscaleAccess.Resource)
                throw new InvalidOperationException("Tailscale passed an unrelated grant to the native broker.");
        }
    }
}

public class TailscaleScopeAuthFixture : ProxyServerScopeAuthFixture
{
    // AuthenticatedHttpHandler binds requests to the user object for the lifetime of a login.
    private readonly UserDto _user;
    public TailscaleScopeAuthFixture() => _user = new UserDto(_login.UserId, "fixture",
        RelaxKonOS.Protocol.Common.HostPlatformKind.Windows, "fixture", DateTimeOffset.UtcNow, null);

    private readonly SessionDto _login = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
        DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, default, Guid.NewGuid(), "test", DateTimeOffset.UtcNow);

    protected override object? Invoke(MethodInfo? method, object?[]? args) =>
        method?.Name switch
        {
            "get_CurrentSession" => _login,
            "get_CurrentUser" => _user,
            "get_CurrentWorkspace" => new WorkspaceDto(_login.WorkspaceId, _login.UserId, "fixture", WorkspaceState.Running,
                DateTimeOffset.UtcNow, null),
            "GetAccessTokenAsync" => Task.FromResult<string?>("fixture-token"),
            _ => base.Invoke(method, args)
        };
}

public class TailscaleScopeTransport : DispatchProxy
{
    protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
    {
        "add_SessionChanged" or "remove_SessionChanged" => null,
        nameof(IServerTailscale.GetStatusAsync) => Task.FromResult(new Observation<TailscaleNodeItem>(
            ObservationSummary.Create(DateTimeOffset.UtcNow, [new("tailscale.status", ObservationSourceStatus.Succeeded, [])]),
            [new(TailscaleNodeState.Connected, TailscaleServiceState.Running, false, null, "1.0",
                new("self", "host", "host.test", [], true, false), "tailnet-fixture", new("account", "Account"), [])])),
        _ => throw new NotSupportedException(method?.Name),
    };
}
