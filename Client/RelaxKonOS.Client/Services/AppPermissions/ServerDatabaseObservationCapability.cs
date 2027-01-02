using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Databases;
using Permissions = RelaxKonOS.Core.Applications.AppPermissions;

namespace RelaxKonOS.Client.Services.AppPermissions;

internal sealed class ServerDatabaseObservationCapability(AppId appId, IAppPermissionManager permissions,
    ExternalServerConnection connection, HttpClient http, CancellationToken lifetime) : IServerDatabaseObservation
{
    private static readonly JsonSerializerOptions Wire = new(RelaxKonOsJsonOptions.Default)
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        PropertyNameCaseInsensitive = false,
        NumberHandling = JsonNumberHandling.Strict
    };

    private sealed record Scope(string Url, Guid Session, Guid User, Guid Workspace, Guid Device, bool Controller,
        bool Manage, long ReadRevision, long ManageRevision);
    private sealed record Selection(long Attempt, Scope Scope, DatabaseObservationWorkspace Value);
    private sealed record VerifiedLink(long Attempt, DatabaseObservationWorkspace Workspace, DatabaseInstanceItem Instance,
        DatabaseConnectionTestResult Result, Guid CredentialRef);

    private readonly object gate = new();
    private long generation;
    private Selection? selected;
    private VerifiedLink? activeLink;

    private Scope? Capture()
    {
        var session = connection.Session;
        if (!connection.IsCurrent || lifetime.IsCancellationRequested || session.EffectiveBaseUrl is not { } url ||
            session.CurrentSession is not { } login || login.Id == Guid.Empty || login.UserId == Guid.Empty ||
            login.WorkspaceId == Guid.Empty || login.DeviceId == Guid.Empty || login.UserId != session.CurrentUser?.Id ||
            login.WorkspaceId != session.CurrentWorkspace?.Id ||
            session.CurrentDevice is { } device && device.Id != login.DeviceId ||
            !permissions.IsGranted(appId, Permissions.ServerDatabasesRead)) return null;
        return new(url, login.Id, login.UserId, login.WorkspaceId, login.DeviceId, connection.IsController,
            permissions.IsGranted(appId, Permissions.ServerDatabasesManage),
            permissions.GetRevision(appId, Permissions.ServerDatabasesRead),
            permissions.GetRevision(appId, Permissions.ServerDatabasesManage));
    }

    public bool IsCurrent(DatabaseObservationWorkspace workspace)
    {
        Selection? current;
        lock (gate) current = selected;
        return current != null && ReferenceEquals(current.Value, workspace) &&
            Capture() == current.Scope && Interlocked.Read(ref generation) == current.Attempt;
    }

    private void Check(Scope scope, long attempt, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Interlocked.Read(ref generation) != attempt || scope != Capture())
            throw new InvalidOperationException("database.scope_changed");
    }

    private async Task<T?> SendAsync<T>(Scope scope, long attempt, string route, object? body, CancellationToken token)
        where T : class
    {
        Check(scope, attempt, token);
        var bearer = await connection.Session.GetAccessTokenAsync(TimeSpan.FromSeconds(30), ct: token);
        Check(scope, attempt, token);
        if (string.IsNullOrWhiteSpace(bearer)) throw new UnauthorizedAccessException();
        using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post,
            new Uri(new Uri(scope.Url), route.TrimStart('/')));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        if (body != null) request.Content = JsonContent.Create(body, options: Wire);
        using var response = await http.SendAsync(request, token);
        Check(scope, attempt, token);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
            throw new UnauthorizedAccessException();
        if (response.StatusCode is HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout) return null;
        response.EnsureSuccessStatusCode();
        if (response.Headers.CacheControl?.NoStore != true) throw new JsonException("Cacheable database response");
        var value = await response.Content.ReadFromJsonAsync<T>(Wire, token) ?? throw new JsonException("Missing database response");
        Check(scope, attempt, token);
        return value;
    }

    public async Task<DatabaseObservationWorkspace> ObserveAsync(DatabaseEngineKind engine, CancellationToken ct)
    {
        if (!Enum.IsDefined(engine)) throw new ArgumentOutOfRangeException(nameof(engine));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime);
        using var watch = connection.ObserveInvalidation(linked.Cancel);
        long attempt;
        lock (gate) { selected = null; activeLink = null; attempt = ++generation; }
        var scope = Capture() ?? throw new UnauthorizedAccessException();
        var route = DatabaseObservationRoutes.Instances.Replace("{engine}", DatabaseObservationRoutes.EngineSegment(engine));
        var instances = await SendAsync<Observation<DatabaseInstanceItem>>(scope, attempt, route, null, linked.Token);
        if (instances != null)
        {
            var sourceId = "database." + DatabaseObservationRoutes.EngineSegment(engine);
            var sources = instances.Summary.Sources;
            var containers = sources.Count == 2 && sources[1].SourceId == sourceId + ".containers";
            if (sources[0].SourceId != sourceId || sources.Count != 1 && !containers ||
                instances.Items.Count > 64 ||
                instances.Items.Any(i => i.Engine != engine || i.Source == DatabaseInstanceSource.Container &&
                    (!containers || sources[1].Status != ObservationSourceStatus.Succeeded)) ||
                instances.Items.DistinctBy(i => i.InstanceRef).Count() != instances.Items.Count)
                throw new JsonException();
            instances = instances with { Items = Array.AsReadOnly(instances.Items.ToArray()) };
        }
        var workspace = new DatabaseObservationWorkspace(engine, instances);
        Check(scope, attempt, linked.Token);
        lock (gate)
        {
            if (generation != attempt) throw new InvalidOperationException("database.scope_changed");
            selected = new(attempt, scope, workspace);
        }
        return workspace;
    }

    private Selection? Find(DatabaseObservationWorkspace workspace, DatabaseInstanceItem instance)
    {
        if (!IsCurrent(workspace) || workspace.Instances?.Items.Any(i => ReferenceEquals(i, instance)) != true) return null;
        lock (gate) return ReferenceEquals(selected?.Value, workspace) ? selected : null;
    }

    public bool CanTestConnection(DatabaseObservationWorkspace workspace, DatabaseInstanceItem instance) =>
        Find(workspace, instance) != null &&
        instance.CredentialRef.HasValue && instance.TestConnection.Availability is ActionAvailability.Allowed or ActionAvailability.RequiresConfirmation;

    public async Task<DatabaseConnectionTestResult> TestConnectionAsync(DatabaseObservationWorkspace workspace,
        DatabaseInstanceItem instance, Guid credentialRef, CancellationToken ct)
    {
        if (credentialRef == Guid.Empty || credentialRef != instance.CredentialRef || !CanTestConnection(workspace, instance))
            throw new UnauthorizedAccessException();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime);
        using var watch = connection.ObserveInvalidation(linked.Cancel);
        var selection = Find(workspace, instance) ?? throw new UnauthorizedAccessException();
        lock (gate) activeLink = null;
        var route = DatabaseObservationRoutes.TestConnection.Replace("{engine}", DatabaseObservationRoutes.EngineSegment(workspace.Engine));
        var result = await SendAsync<DatabaseConnectionTestResult>(selection.Scope, selection.Attempt, route,
            new TestDatabaseConnectionRequest(instance.InstanceRef, credentialRef), linked.Token)
            ?? throw new HttpRequestException("database.unavailable");
        if (result.InstanceRef != instance.InstanceRef) throw new JsonException();
        Check(selection.Scope, selection.Attempt, linked.Token);
        if (result.State == DatabaseConnectionState.Verified && result.ConnectionRef != null)
        {
            lock (gate)
            {
                if (!ReferenceEquals(selected, selection)) throw new InvalidOperationException("database.scope_changed");
                activeLink = new(selection.Attempt, workspace, instance, result, credentialRef);
            }
        }
        return result;
    }

    public async Task<DatabaseObjectObservation> ObserveObjectsAsync(DatabaseObservationWorkspace workspace,
        DatabaseInstanceItem instance, DatabaseConnectionTestResult conn, Guid credentialRef, string? parentRef,
        CancellationToken ct)
    {
        VerifiedLink? link;
        Selection? selection;
        lock (gate)
        {
            selection = selected;
            link = activeLink;
        }
        if (selection == null || link == null ||
            !ReferenceEquals(selection.Value, workspace) || !ReferenceEquals(link.Workspace, workspace) ||
            !ReferenceEquals(link.Instance, instance) || !ReferenceEquals(link.Result, conn) ||
            link.CredentialRef != credentialRef || conn.ConnectionRef == null || !IsCurrent(workspace))
            throw new UnauthorizedAccessException();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime);
        using var watch = connection.ObserveInvalidation(linked.Cancel);
        var route = DatabaseObservationRoutes.Objects.Replace("{engine}", DatabaseObservationRoutes.EngineSegment(workspace.Engine));
        var result = await SendAsync<DatabaseObjectObservation>(selection.Scope, selection.Attempt, route,
            new ObserveDatabaseObjectsRequest(instance.InstanceRef, conn.ConnectionRef, credentialRef, parentRef), linked.Token)
            ?? throw new HttpRequestException("database.unavailable");
        if (result.InstanceRef != instance.InstanceRef || result.ConnectionRef != conn.ConnectionRef)
            throw new JsonException();
        return result with { Objects = result.Objects with { Items = Array.AsReadOnly(result.Objects.Items.ToArray()) } };
    }
}
