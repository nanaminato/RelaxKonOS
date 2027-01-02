using RelaxKonOS.Protocol.Common;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Tailscale;
using CoreAppPermissions = RelaxKonOS.Core.Applications.AppPermissions;

namespace RelaxKonOS.Client.Services.AppPermissions;

internal sealed class ServerTailscaleCapability(AppId appId, IAppPermissionManager permissions,
    ExternalServerConnection connection, IServerTailscale? controlClient,
    IHostElevationBroker? elevation, CancellationToken lifetime, ITailscaleOperationReferences? operationReferences = null,
    ITailscaleOperationReferences? loginReferences = null) : IExternalTailscale
{
    private IServerTailscale Control => controlClient ?? throw new InvalidOperationException("Tailscale is unavailable.");
    private IHostElevationBroker Elevation => elevation ?? throw Problem(503, "tailscale.authorization_unavailable");

    public ITailscaleOperationReferences OperationReferences => new ScopedReferences(this, operationReferences);
    public ITailscaleOperationReferences LoginReferences => new ScopedReferences(this, loginReferences);

    private sealed class ScopedReferences(ServerTailscaleCapability scope, ITailscaleOperationReferences? store) : ITailscaleOperationReferences
    {
        private ITailscaleOperationReferences Store => store ?? throw new InvalidOperationException("Tailscale operation storage is unavailable.");

        public IReadOnlyList<Guid> Read(HostSettingsConnection connection)
        {
            scope.CheckAccess(connection, manage: false, default);
            return Store.Read(connection);
        }

        public void Remember(HostSettingsConnection connection, Guid operationId)
        {
            scope.CheckAccess(connection, manage: true, default);
            Store.Remember(connection, operationId);
        }
    }

    public event EventHandler? SessionChanged
    {
        add { if (controlClient is not null) controlClient.SessionChanged += value; }
        remove { if (controlClient is not null) controlClient.SessionChanged -= value; }
    }

    public HostSettingsConnection CaptureConnection()
    {
        lifetime.ThrowIfCancellationRequested();
        if (!connection.IsCurrent || connection.Session.ServiceId is not { } host
            || connection.Session.CurrentSession is not { } login || connection.Session.CurrentUser is not { } user)
            throw Problem(409, "tailscale.session_changed");
        var target = new HostSettingsConnection(host, login.Id, user.Id);
        CheckAccess(target, manage: false, lifetime);
        return target;
    }

    public bool IsCurrent(HostSettingsConnection target) =>
        !lifetime.IsCancellationRequested && connection.IsCurrent
        && connection.Session.ServiceId == target.ServiceId
        && connection.Session.CurrentSession?.Id == target.SessionId
        && connection.Session.CurrentUser?.Id == target.UserId;

    public async Task<Observation<TailscaleNodeItem>> GetStatusAsync(HostSettingsConnection target, CancellationToken ct)
    {
        var result = await InvokeAsync(target, token => Control.GetStatusAsync(target, token), false, ct);
        if (result.Items.Count > 1) throw new System.Text.Json.JsonException("Multiple local nodes");
        if (CanManage || result.Items.SingleOrDefault() is not { IdentitiesRestricted: false } item) return result;
        var sources = result.Summary.Sources.Where(s => s.SourceId != "tailscale.peers").ToArray();
        return new(ObservationSummary.Create(result.Summary.ObservedAtUtc, sources),
            [item with { ScopeRef = null, IdentitiesRestricted = true, Self = null, Peers = null, Account = null, Network = null }]);
    }

    public Task<bool> RequestPeerAccessAsync(HostSettingsConnection target, CancellationToken ct) =>
        InvokeAsync(target, token => Elevation.RequestGrantAsync(HostElevationCapability.HostNetworkChange, TailscaleAccess.Resource, token),
            manage: true, ct);

    private bool CanManage => permissions.IsGranted(appId, CoreAppPermissions.ServerTailscaleManage) && connection.IsController;

    private async Task<T> InvokeAsync<T>(HostSettingsConnection target, Func<CancellationToken, Task<T>> request,
        bool manage, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime);
        var token = linked.Token;
        var readRevision = permissions.GetRevision(appId, CoreAppPermissions.ServerTailscaleRead);
        var manageRevision = permissions.GetRevision(appId, CoreAppPermissions.ServerTailscaleManage);
        var privileged = CanManage;
        void Check()
        {
            CheckAccess(target, manage, token);
            if (readRevision != permissions.GetRevision(appId, CoreAppPermissions.ServerTailscaleRead) ||
                manageRevision != permissions.GetRevision(appId, CoreAppPermissions.ServerTailscaleManage) ||
                privileged != CanManage)
                throw Problem(403, "tailscale.permission_denied");
        }
        using var observation = connection.ObserveInvalidation(linked.Cancel);
        try
        {
            return await WorkspaceRequest.WithAccessCheckAsync(Check, () => request(token));
        }
        catch (RelaxKonOsAuthException problem)
        {
            Check();
            throw new TailscaleRequestException(problem.Title, problem.Status);
        }
    }

    private void CheckAccess(HostSettingsConnection target, bool manage, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!IsCurrent(target)) throw Problem(409, "tailscale.session_changed");
        if (!permissions.IsGranted(appId, CoreAppPermissions.ServerTailscaleRead) || manage && !CanManage)
            throw Problem(403, "tailscale.permission_denied");
    }

    private static TailscaleRequestException Problem(int status, string code) => new(code, status);
}
