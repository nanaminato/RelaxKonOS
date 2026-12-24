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
        bool Manage, long ReadRevision, long ManageRevision);
    private sealed record Target(string Key, int Port);
    private sealed record Selection(long Attempt, Scope Scope, SquidWorkspaceObservation Value, Target? Listener);
    private SquidListenerReview? pending;
    private SquidListenerReport? approved;
    private long reviewAttempt;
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
            permissions.IsGranted(appId, Permissions.ServerSquidManage),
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

    private void Check(Scope scope, long attempt, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Interlocked.Read(ref generation) != attempt || scope != Capture())
            throw new InvalidOperationException("squid.scope_changed");
    }

    private async Task<T?> SendAsync<T>(Scope scope, long attempt, string route, object? body, CancellationToken token)
        where T : class
    {
        Check(scope, attempt, token);
        var bearer = await connection.Session.GetAccessTokenAsync(TimeSpan.FromSeconds(30), ct: token);
        Check(scope, attempt, token);
        if (string.IsNullOrWhiteSpace(bearer)) throw new UnauthorizedAccessException();
        using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, new Uri(new Uri(scope.Url), route.TrimStart('/')));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        if (body != null) request.Content = JsonContent.Create(body, options: Wire);
        using var response = await http.SendAsync(request, token);
        Check(scope, attempt, token);
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
            throw new UnauthorizedAccessException();
        if (response.StatusCode is HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout) return null;
        response.EnsureSuccessStatusCode();
        if (response.Headers.CacheControl?.NoStore != true) throw new JsonException("Cacheable Squid response");
        var value = await response.Content.ReadFromJsonAsync<T>(Wire, token) ?? throw new JsonException("Missing Squid response");
        Check(scope, attempt, token);
        return value;
    }

    public bool CanPreview(SquidWorkspaceObservation observation)
    {
        if (!IsCurrent(observation)) return false;
        lock (gate) return selected?.Listener != null && ReferenceEquals(selected.Value, observation);
    }

    public async Task<SquidListenerReview> PreviewAsync(SquidWorkspaceObservation observation, int desiredPort, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime);
        using var subscription = connection.ObserveInvalidation(linked.Cancel);
        Selection selection;
        long attempt;
        lock (gate)
        {
            if (selected?.Listener == null || !ReferenceEquals(observation, selected.Value)) throw new UnauthorizedAccessException();
            pending = null;
            approved = null;
            attempt = ++reviewAttempt;
            selection = selected;
        }
        if (desiredPort is < 1024 or > 65535 || desiredPort == selection.Listener.Port)
            throw new ArgumentOutOfRangeException(nameof(desiredPort));
        var configuration = observation.Configuration!;
        var intent = new SquidListenerIntent(configuration.InstanceRef!, selection.Listener.Key, configuration.Revision!, desiredPort);
        var review = await SendAsync<SquidListenerReview>(selection.Scope, selection.Attempt, GatewayProxyRoutes.ListenerPreview,
            intent, linked.Token) ?? throw new HttpRequestException("squid.unavailable");
        if (review.Intent != intent || review.PreviousPort != selection.Listener.Port ||
            review.Running != (configuration.Service == SquidServiceState.Running) || review.ExpiresAt <= DateTimeOffset.UtcNow)
            throw new JsonException("Invalid Squid preview");
        lock (gate)
        {
            if (reviewAttempt != attempt || selected != selection) throw new InvalidOperationException("squid.scope_changed");
            pending = review;
        }
        return review;
    }

    public async Task<SquidListenerReport> ValidateAsync(SquidListenerReview review, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime);
        using var subscription = connection.ObserveInvalidation(linked.Cancel);
        Selection selection;
        long attempt;
        lock (gate)
        {
            if (selected?.Listener == null || pending == null || !ReferenceEquals(pending, review) ||
                review.ExpiresAt <= DateTimeOffset.UtcNow) throw new UnauthorizedAccessException();
            selection = selected;
            pending = null;
            approved = null;
            attempt = ++reviewAttempt;
        }
        var report = await SendAsync<SquidListenerReport>(selection.Scope, selection.Attempt, GatewayProxyRoutes.ListenerValidate,
            review, linked.Token) ?? throw new HttpRequestException("squid.unavailable");
        if (report.Review != review || review.ExpiresAt <= DateTimeOffset.UtcNow) throw new JsonException("Invalid Squid validation");
        lock (gate)
        {
            if (reviewAttempt != attempt || selected != selection) throw new InvalidOperationException("squid.scope_changed");
            if (report.Outcome == SquidParseOutcome.Accepted) approved = report;
        }
        return report;
    }

    public async Task<SquidListenerReceipt> PublishAsync(SquidListenerSubmission submission, CancellationToken ct)
    {
        submission.OnDeserialized();
        Selection selection;
        lock (gate)
        {
            if (selected?.Listener == null || !ReferenceEquals(approved, submission.Report) ||
                approved.Review.ExpiresAt <= DateTimeOffset.UtcNow) throw new UnauthorizedAccessException();
            selection = selected;
            approved = null;
        }
        return await RequestReceiptAsync(selection, submission.OperationId, GatewayProxyRoutes.ListenerApply, submission, ct);
    }

    public Task<SquidListenerReceipt> ReceiptAsync(Guid operationId, CancellationToken ct)
    {
        var query = new SquidListenerQuery(operationId);
        query.OnDeserialized();
        Selection selection;
        lock (gate) selection = selected ?? throw new UnauthorizedAccessException();
        return RequestReceiptAsync(selection, operationId, GatewayProxyRoutes.ListenerReceipt, query, ct);
    }

    private async Task<SquidListenerReceipt> RequestReceiptAsync(Selection selection, Guid id, string route,
        object payload, CancellationToken ct)
    {
        if (!selection.Scope.Controller || !selection.Scope.Manage) throw new UnauthorizedAccessException();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime);
        using var subscription = connection.ObserveInvalidation(linked.Cancel);
        var receipt = await SendAsync<SquidListenerReceipt>(selection.Scope, selection.Attempt, route, payload, linked.Token)
            ?? throw new HttpRequestException("squid.unavailable");
        if (receipt.OperationId != id) throw new JsonException("Mismatched Squid listener receipt");
        return receipt;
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
            pending = null;
            approved = null;
            attempt = Interlocked.Increment(ref generation);
        }
        var scope = Capture() ?? throw new UnauthorizedAccessException();
        var configuration = await SendAsync<SquidConfigurationObservation>(scope, attempt, GatewayProxyRoutes.NativeConfiguration, null, token);
        var runtime = await SendAsync<SquidRuntimeObservation>(scope, attempt, GatewayProxyRoutes.NativeStatus, null, token);
        Check(scope, attempt, token);
        if (configuration != null && runtime != null && configuration.Service != SquidServiceState.Unknown &&
            runtime.Service != SquidServiceState.Unknown &&
            (configuration.Service != runtime.Service || configuration.InstanceRef != runtime.InstanceRef))
            throw new InvalidOperationException("squid.instance_changed");
        Target? listener = null;
        if (configuration != null)
        {
            if (!scope.Controller || !scope.Manage)
                configuration = configuration with { Directives = configuration.Directives with {
                    Items = configuration.Directives.Items.Select(item => item with {
                        Actions = item.Actions.Where(a => a.Action != "preview").ToArray()
                    }).ToArray()
                } };
            else if (configuration.Directives.Items.SingleOrDefault(item =>
                item.Actions.Any(a => a.Action == "preview" && a.Availability == ActionAvailability.Allowed))
                is { Value.Port: int port } target)
                listener = new(target.ResourceKey, port);
        }
        var observation = new SquidWorkspaceObservation(configuration, runtime);
        lock (gate)
        {
            if (generation != attempt) throw new InvalidOperationException("squid.scope_changed");
            selected = new(attempt, scope, observation, listener);
        }
        return observation;
    }
}
