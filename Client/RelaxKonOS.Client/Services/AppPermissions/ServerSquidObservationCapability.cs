using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.GatewayProxy;
using Permissions = RelaxKonOS.Core.Applications.AppPermissions;

namespace RelaxKonOS.Client.Services.AppPermissions;

internal sealed class ServerSquidObservationCapability(AppId appId, IAppPermissionManager permissions,
    ExternalServerConnection connection, HttpClient http, CancellationToken lifetime) : IServerSquidObservation
{
    private static readonly JsonSerializerOptions Wire = new(RelaxKonOsJsonOptions.Default)
    {
        AllowDuplicateProperties = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true, PropertyNameCaseInsensitive = false,
        NumberHandling = JsonNumberHandling.Strict
    };
    private sealed record Scope(string Url, Guid Session, Guid User, Guid Workspace, Guid Device, bool Controller,
        long ReadRevision, long ManageRevision);
    private sealed record Selection(long Attempt, Scope Scope, SquidWorkspaceObservation Value);
    private readonly object gate = new();
    private long generation;
    private Selection? selected;

    private Scope? Capture()
    {
        var session = connection.Session;
        if (!connection.IsCurrent || lifetime.IsCancellationRequested || session.EffectiveBaseUrl is not { } url ||
            session.CurrentSession is not { } login || login.Id == Guid.Empty || login.UserId == Guid.Empty ||
            login.WorkspaceId == Guid.Empty || login.DeviceId == Guid.Empty || login.UserId != session.CurrentUser?.Id ||
            login.WorkspaceId != session.CurrentWorkspace?.Id ||
            session.CurrentDevice is { } device && device.Id != login.DeviceId ||
            !permissions.IsGranted(appId, Permissions.ServerSquidRead)) return null;
        return new(url, login.Id, login.UserId, login.WorkspaceId, login.DeviceId, connection.IsController,
            permissions.GetRevision(appId, Permissions.ServerSquidRead),
            permissions.GetRevision(appId, Permissions.ServerSquidManage));
    }

    public bool IsCurrent(SquidWorkspaceObservation observation)
    {
        Selection? selection;
        lock (gate) selection = selected;
        return selection != null && ReferenceEquals(selection.Value, observation) &&
            Capture() == selection.Scope && Interlocked.Read(ref generation) == selection.Attempt;
    }

    public async Task<SquidWorkspaceObservation> ObserveAsync(CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime);
        using var subscription = connection.ObserveInvalidation(linked.Cancel);
        var token = linked.Token;
        token.ThrowIfCancellationRequested();
        long attempt;
        lock (gate)
        {
            selected = null;
            attempt = Interlocked.Increment(ref generation);
        }
        var scope = Capture() ?? throw new UnauthorizedAccessException();
        void Check()
        {
            token.ThrowIfCancellationRequested();
            if (Interlocked.Read(ref generation) != attempt || scope != Capture())
                throw new InvalidOperationException("squid.scope_changed");
        }

        async Task<T?> ReadAsync<T>(string route) where T : class
        {
            Check();
            var bearer = await connection.Session.GetAccessTokenAsync(TimeSpan.FromSeconds(30), ct: token);
            Check();
            if (string.IsNullOrWhiteSpace(bearer)) throw new UnauthorizedAccessException();
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(scope.Url), route.TrimStart('/')));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            using var response = await http.SendAsync(request, token);
            Check();
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
                throw new UnauthorizedAccessException();
            if (response.StatusCode is HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout) return null;
            response.EnsureSuccessStatusCode();
            if (response.Headers.CacheControl?.NoStore != true) throw new JsonException("Cacheable Squid response");
            var value = await response.Content.ReadFromJsonAsync<T>(Wire, token) ?? throw new JsonException("Missing Squid response");
            Check();
            return value;
        }

        var configuration = await ReadAsync<SquidConfigurationObservation>(GatewayProxyRoutes.Configuration);
        var runtime = await ReadAsync<SquidRuntimeObservation>(GatewayProxyRoutes.Status);
        Check();
        if (configuration != null && runtime != null && configuration.Service != SquidServiceState.Unknown &&
            runtime.Service != SquidServiceState.Unknown &&
            (configuration.Service != runtime.Service || configuration.InstanceRef != runtime.InstanceRef))
            throw new InvalidOperationException("squid.instance_changed");
        var observation = new SquidWorkspaceObservation(configuration, runtime);
        lock (gate)
        {
            if (generation != attempt) throw new InvalidOperationException("squid.scope_changed");
            selected = new(attempt, scope, observation);
        }
        return observation;
    }
}
