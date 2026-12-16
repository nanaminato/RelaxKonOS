using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Tailscale;
using Permissions = RelaxKonOS.Core.Applications.AppPermissions;

namespace RelaxKonOS.Client.Services.AppPermissions;

internal sealed class ServerTailscaleObservationCapability(AppId appId, IAppPermissionManager permissions,
    ExternalServerConnection connection, HttpClient http, IHostElevationBroker elevation, CancellationToken lifetime)
    : IServerTailscaleObservation
{
    private static readonly JsonSerializerOptions Wire = new(RelaxKonOsJsonOptions.Default)
    {
        AllowDuplicateProperties = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true
    };

    private sealed record Scope(string Url, Guid Session, Guid User, Guid Workspace, Guid Device,
        long ReadRevision, long ManageRevision, bool Manage);
    private sealed record Selection(long Generation, TailscaleWorkspaceObservation Observation, Scope Scope, HashSet<string> Actions);
    private readonly object selectionGate = new();
    private Selection? selected;
    private TailscaleScopedPlan? pending;
    private sealed record RecoverySelection(long Generation, Scope Scope, TailscaleScopedRecovery Preview);
    private RecoverySelection? recovery;
    private long generation;

    private long BeginObservation()
    {
        lock (selectionGate)
        {
            selected = null;
            pending = null;
            recovery = null;
            return Interlocked.Increment(ref generation);
        }
    }

    private Scope Capture()
    {
        var session = connection.Session;
        if (!connection.IsCurrent || session.EffectiveBaseUrl is not { } url || session.CurrentSession is not { } login ||
            session.CurrentWorkspace is not { } workspace || session.CurrentUser is not { } user ||
            login.Id == Guid.Empty || login.DeviceId == Guid.Empty || login.UserId == Guid.Empty || login.WorkspaceId == Guid.Empty ||
            login.UserId != user.Id || login.WorkspaceId != workspace.Id ||
            session.CurrentDevice is { } device && device.Id != login.DeviceId ||
            !permissions.IsGranted(appId, Permissions.ServerTailscaleRead)) throw new UnauthorizedAccessException();
        return new(url, login.Id, user.Id, workspace.Id, login.DeviceId,
            permissions.GetRevision(appId, Permissions.ServerTailscaleRead),
            permissions.GetRevision(appId, Permissions.ServerTailscaleManage),
            connection.IsController && permissions.IsGranted(appId, Permissions.ServerTailscaleManage));
    }

    private void Check(Scope scope, long attempt, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (attempt != Interlocked.Read(ref generation) || Capture() != scope)
            throw new InvalidOperationException("tailscale.session_changed");
    }

    public async Task<bool> RequestAccessAsync(CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime);
        using var subscription = connection.ObserveInvalidation(linked.Cancel);
        var attempt = BeginObservation();
        var scope = Capture();
        Check(scope, attempt, linked.Token);
        if (!scope.Manage) throw new UnauthorizedAccessException();
        var granted = await elevation.RequestGrantAsync(HostElevationCapability.HostNetworkChange,
            TailscaleAccess.Resource, linked.Token);
        Check(scope, attempt, linked.Token);
        return granted;
    }

    public async Task<TailscaleWorkspaceObservation> ObserveAsync(CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime);
        using var subscription = connection.ObserveInvalidation(linked.Cancel);
        var attempt = BeginObservation();
        var scope = Capture();
        var status = await SendAsync<Observation<TailscaleNodeItem>>(scope, attempt, TailscaleEndpoints.Status, null, linked.Token);
        if (status.Items.Count > 1) throw new JsonException("Multiple local nodes");
        var item = status.Items.SingleOrDefault();
        if (!scope.Manage && item is { IdentitiesRestricted: false })
        {
            var sources = status.Summary.Sources.Where(s => s.SourceId != "tailscale.peers").ToArray();
            status = new(ObservationSummary.Create(status.Summary.ObservedAtUtc, sources),
                [item with { ScopeRef = null, IdentitiesRestricted = true, Account = null, Self = null, Network = null, Peers = null }]);
        }
        if (!scope.Manage || item?.ScopeRef == null) return new(status, null);
        var view = await SendAsync<TailscaleControlView>(scope, attempt, TailscaleEndpoints.Control, null, linked.Token);
        if (view.State != item.State || view.ScopeRef != null && view.ScopeRef != item.ScopeRef)
            throw new InvalidOperationException("tailscale.observation_changed");
        var result = new TailscaleWorkspaceObservation(status, view);
        var next = new Selection(attempt, result, scope, view.Actions.Where(a => a.Availability == ActionAvailability.RequiresConfirmation)
            .Select(a => a.Action).ToHashSet(StringComparer.Ordinal));
        Check(scope, attempt, linked.Token);
        lock (selectionGate)
        {
            if (attempt != generation) throw new InvalidOperationException("tailscale.observation_changed");
            selected = next;
        }
        return result;
    }

    public async Task<TailscaleScopedPlan> PrepareAsync(TailscaleWorkspaceObservation observation, Guid operationId,
        string action, TailscalePreferences? preferences, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime);
        using var subscription = connection.ObserveInvalidation(linked.Cancel);
        Selection? selection;
        lock (selectionGate) selection = selected;
        if (selection == null || !ReferenceEquals(selection.Observation, observation) || !selection.Scope.Manage ||
            !selection.Actions.Contains(action) || operationId == Guid.Empty || (action == "preferences") != (preferences != null) ||
            observation.Control is not { ScopeRef: { } reference, Revision: { } revision } view)
            throw new UnauthorizedAccessException();
        lock (selectionGate)
        {
            if (!ReferenceEquals(selected, selection)) throw new InvalidOperationException("tailscale.observation_changed");
            // Replace the attempt before I/O so a late response cannot restore a superseded review.
            selected = selection = selection with { };
            pending = null;
        }
        var request = new TailscaleScopedPrepare(operationId, reference, revision, action, preferences);
        var path = action == "login" ? TailscaleEndpoints.LoginOperations : TailscaleEndpoints.Operations;
        var plan = await SendAsync<TailscaleScopedPlan>(selection.Scope, selection.Generation, path, request, linked.Token);
        if (plan.Request != request || plan.Before != view.State || plan.ExpiresAt <= DateTimeOffset.UtcNow ||
            action == "preferences" && plan.PreviousPreferences != view.Preferences)
            throw new JsonException("Mismatched or expired Tailscale plan");
        lock (selectionGate)
        {
            if (!ReferenceEquals(selected, selection)) throw new InvalidOperationException("tailscale.observation_changed");
            pending = plan;
        }
        return plan;
    }

    public Task<TailscaleScopedReceipt> ExecuteAsync(TailscaleScopedExecution execution, CancellationToken ct) =>
        SubmitAsync<TailscaleScopedReceipt>(execution, false, ct);

    public Task<TailscaleScopedLoginReceipt> ExecuteLoginAsync(TailscaleScopedExecution execution, CancellationToken ct) =>
        SubmitAsync<TailscaleScopedLoginReceipt>(execution, true, ct);

    public Task<TailscaleScopedReceipt> GetReceiptAsync(Guid operationId, CancellationToken ct) =>
        ReceiptAsync<TailscaleScopedReceipt>(operationId, false, null, null, ct);

    public Task<TailscaleScopedLoginReceipt> GetLoginReceiptAsync(Guid operationId, CancellationToken ct) =>
        ReceiptAsync<TailscaleScopedLoginReceipt>(operationId, true, null, null, ct);

    public async Task<TailscaleLoginChallengeResponse> ReadLoginChallengeAsync(Guid operationId, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime);
        using var subscription = connection.ObserveInvalidation(linked.Cancel);
        var attempt = Interlocked.Read(ref generation);
        var scope = Capture();
        if (!scope.Manage || operationId == Guid.Empty) throw new UnauthorizedAccessException();
        var route = TailscaleEndpoints.LoginOperations + "/" + operationId.ToString("D") + "/challenge";
        TailscaleLoginChallengeResponse challenge;
        try
        {
            challenge = await SendAsync<TailscaleLoginChallengeResponse>(scope, attempt, route, null, linked.Token);
        }
        catch (JsonException)
        {
            // A malformed response may contain the challenge in a property name or parser diagnostic.
            throw new JsonException("Invalid Tailscale challenge");
        }
        if (challenge.OperationId != operationId || !TailscaleLoginUrl.IsOfficial(challenge.AuthenticationUrl) ||
            challenge.ExpiresAt <= DateTimeOffset.UtcNow)
            throw new JsonException("Invalid Tailscale challenge");
        return challenge;
    }

    private static string OperationPath(Guid id, bool login) =>
        (login ? TailscaleEndpoints.LoginOperations : TailscaleEndpoints.Operations) + "/" + id.ToString("D");

    public async Task<TailscaleScopedRecovery> ReadRecoveryAsync(Guid operationId, bool login, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime);
        using var subscription = connection.ObserveInvalidation(linked.Cancel);
        var attempt = BeginObservation();
        var scope = Capture();
        if (!scope.Manage || operationId == Guid.Empty) throw new UnauthorizedAccessException();
        var preview = await SendAsync<TailscaleScopedRecovery>(scope, attempt,
            OperationPath(operationId, login) + "/recovery", null, linked.Token);
        if (preview.OperationId != operationId || preview.Login != login || preview.ExpiresAt <= DateTimeOffset.UtcNow)
            throw new JsonException("Invalid Tailscale recovery preview");
        lock (selectionGate)
        {
            if (attempt != generation) throw new InvalidOperationException("tailscale.observation_changed");
            if (preview.ReviewId != null) recovery = new(attempt, scope, preview);
        }
        return preview;
    }

    public Task<TailscaleScopedReceipt> CloseAsync(TailscaleScopedRecovery preview, bool confirmed, CancellationToken ct) =>
        CloseCoreAsync<TailscaleScopedReceipt>(preview, false, confirmed, ct);

    public Task<TailscaleScopedLoginReceipt> CloseLoginAsync(TailscaleScopedRecovery preview, bool confirmed, CancellationToken ct) =>
        CloseCoreAsync<TailscaleScopedLoginReceipt>(preview, true, confirmed, ct);

    private async Task<T> CloseCoreAsync<T>(TailscaleScopedRecovery preview, bool login, bool confirmed,
        CancellationToken ct) where T : class
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime);
        using var subscription = connection.ObserveInvalidation(linked.Cancel);
        RecoverySelection selection;
        lock (selectionGate)
        {
            if (!confirmed || recovery == null || !ReferenceEquals(preview, recovery.Preview) || preview.Login != login ||
                preview.Closed || preview.ReviewId == null || !(preview.ExpiresAt > DateTimeOffset.UtcNow))
                throw new UnauthorizedAccessException();
            selection = recovery;
            recovery = null;
        }
        var id = preview.OperationId;
        var receipt = await SendAsync<T>(selection.Scope, selection.Generation, OperationPath(id, login) + "/recovery/close",
            new TailscaleScopedClose(id, preview.ReviewId, true), linked.Token);
        return ValidateReceipt(receipt, id, login, null, requireClosed: true);
    }

    private Task<T> SubmitAsync<T>(TailscaleScopedExecution execution, bool login, CancellationToken ct) where T : class
    {
        Selection selection;
        lock (selectionGate)
        {
            if (execution is not { Confirmed: true, Plan: { } plan } || !ReferenceEquals(plan, pending) ||
                selected == null || (plan.Request.Action == "login") != login || plan.ExpiresAt <= DateTimeOffset.UtcNow)
                throw new UnauthorizedAccessException();
            selection = selected;
            // Even a transport failure may follow dispatch. Only receipt reads are safe on this selection.
            selected = null;
            pending = null;
        }
        return ReceiptAsync<T>(execution.Plan.Request.OperationId, login, execution, selection, ct);
    }

    private async Task<T> ReceiptAsync<T>(Guid id, bool login, TailscaleScopedExecution? execution,
        Selection? selection, CancellationToken ct) where T : class
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime);
        using var subscription = connection.ObserveInvalidation(linked.Cancel);
        var attempt = selection?.Generation ?? Interlocked.Read(ref generation);
        var scope = selection?.Scope ?? Capture();
        if (!scope.Manage || id == Guid.Empty) throw new UnauthorizedAccessException();
        var route = OperationPath(id, login);
        if (execution != null) route += "/execute";
        var receipt = await SendAsync<T>(scope, attempt, route, execution, linked.Token);
        return ValidateReceipt(receipt, id, login, execution, requireClosed: false);
    }

    private static T ValidateReceipt<T>(T receipt, Guid id, bool login, TailscaleScopedExecution? execution,
        bool requireClosed) where T : class
    {
        var valid = receipt switch
        {
            TailscaleScopedLoginReceipt value => login && value.OperationId == id && value.State != TailscaleLoginState.Prepared &&
                (!requireClosed || value.Closed) && (!value.Closed || value.State is TailscaleLoginState.Unknown or
                    TailscaleLoginState.Issued or TailscaleLoginState.ApprovalRequired),
            TailscaleScopedReceipt value => !login && value.OperationId == id && value.State != TailscaleOperationState.Prepared &&
                (!requireClosed || value.Closed) && (!value.Closed || value.State == TailscaleOperationState.Unknown) &&
                value.Action switch
                {
                    TailscaleAction.Connect => execution == null || execution.Plan.Request.Action == "connect",
                    TailscaleAction.Disconnect => execution == null || execution.Plan.Request.Action == "disconnect",
                    TailscaleAction.ConfigurePreferences => execution == null || execution.Plan.Request.Action == "preferences",
                    TailscaleAction.Logout => execution == null || execution.Plan.Request.Action == "logout",
                    _ => false
                },
            _ => false
        };
        if (!valid) throw new JsonException("Mismatched Tailscale receipt");
        return receipt;
    }

    private async Task<T> SendAsync<T>(Scope scope, long attempt, string route, object? body,
        CancellationToken ct) where T : class
    {
        Check(scope, attempt, ct);
        var token = await connection.Session.GetAccessTokenAsync(TimeSpan.FromSeconds(30), ct: ct);
        Check(scope, attempt, ct);
        if (string.IsNullOrWhiteSpace(token)) throw new UnauthorizedAccessException();
        using var message = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post,
            new Uri(new Uri(scope.Url), route.TrimStart('/')));
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body != null) message.Content = JsonContent.Create(body, options: Wire);
        using var response = await http.SendAsync(message, ct);
        Check(scope, attempt, ct);
        response.EnsureSuccessStatusCode();
        if (typeof(T) == typeof(TailscaleLoginChallengeResponse) && response.Headers.CacheControl?.NoStore != true)
            throw new JsonException("Cacheable Tailscale challenge");
        var result = await response.Content.ReadFromJsonAsync<T>(Wire, ct) ?? throw new JsonException("Missing Tailscale response");
        Check(scope, attempt, ct);
        return result;
    }
}
