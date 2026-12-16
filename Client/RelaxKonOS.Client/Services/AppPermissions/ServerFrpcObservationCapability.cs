using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Tunnels;
using Permissions = RelaxKonOS.Core.Applications.AppPermissions;

namespace RelaxKonOS.Client.Services.AppPermissions;

internal sealed class ServerFrpcObservationCapability(AppId appId, IAppPermissionManager permissions,
    ExternalServerConnection connection, HttpClient http, CancellationToken lifetime) : IServerFrpcObservation
{
    private static readonly JsonSerializerOptions Wire = new(RelaxKonOsJsonOptions.Default)
    {
        AllowDuplicateProperties = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true, PropertyNameCaseInsensitive = false,
        NumberHandling = JsonNumberHandling.Strict
    };
    private sealed record Scope(string Url, Guid Session, Guid User, Guid Workspace, Guid Device, bool Controller,
        bool Manage, long ReadRevision, long ManageRevision);
    private sealed record Selection(long Attempt, Scope Scope, FrpcWorkspace Value);
    private sealed record PendingReview(long Attempt, Scope Scope, FrpcWorkspace Workspace, FrpcPublishReviewDto Value);
    private readonly object gate = new();
    private long generation;
    private Selection? selected;
    private PendingReview? activeReview;

    private Scope? Capture()
    {
        var session = connection.Session;
        if (!connection.IsCurrent || lifetime.IsCancellationRequested || session.EffectiveBaseUrl is not { } url ||
            session.CurrentSession is not { } login || login.Id == Guid.Empty || login.UserId == Guid.Empty ||
            login.WorkspaceId == Guid.Empty || login.DeviceId == Guid.Empty || login.UserId != session.CurrentUser?.Id ||
            login.WorkspaceId != session.CurrentWorkspace?.Id ||
            session.CurrentDevice is { } device && device.Id != login.DeviceId ||
            !permissions.IsGranted(appId, Permissions.ServerTunnelsRead)) return null;
        return new(url, login.Id, login.UserId, login.WorkspaceId, login.DeviceId, connection.IsController,
            permissions.IsGranted(appId, Permissions.ServerTunnelsManage),
            permissions.GetRevision(appId, Permissions.ServerTunnelsRead),
            permissions.GetRevision(appId, Permissions.ServerTunnelsManage));
    }

    public bool IsCurrent(FrpcWorkspace observation)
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
            throw new InvalidOperationException("frpc.scope_changed");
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
        if (response.Headers.CacheControl?.NoStore != true) throw new JsonException("Cacheable frpc response");
        var value = await response.Content.ReadFromJsonAsync<T>(Wire, token) ?? throw new JsonException("Missing frpc response");
        Check(scope, attempt, token);
        return value;
    }

    public async Task<FrpcWorkspace> ObserveAsync(CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime);
        using var watch = connection.ObserveInvalidation(linked.Cancel);
        long attempt;
        lock (gate) { selected = null; activeReview = null; attempt = ++generation; }
        var scope = Capture() ?? throw new UnauthorizedAccessException();
        var instances = await SendAsync<Observation<FrpcInstanceDto>>(scope, attempt, TunnelApiRoutes.Instances, null, linked.Token);
        var drafts = await SendAsync<FrpcDraftDto[]>(scope, attempt, TunnelApiRoutes.Drafts, null, linked.Token);
        if (instances != null)
        {
            if (instances.Items.Count > 64 || instances.Items.DistinctBy(i => i.InstanceRef).Count() != instances.Items.Count ||
                instances.Summary.Sources is not [{ SourceId: "frpc.instances" }]) throw new JsonException();
            instances = instances with { Items = Array.AsReadOnly(instances.Items.ToArray()) };
        }
        if (drafts != null && (drafts.Any(d => d == null || d.Id == Guid.Empty || d.Revision <= 0 ||
            !Enum.IsDefined(d.Authentication) || string.IsNullOrWhiteSpace(d.Name) || d.Name.Length > 128 || d.Name.Any(char.IsControl)) ||
            drafts.DistinctBy(d => d.Id).Count() != drafts.Length)) throw new JsonException();
        var workspace = new FrpcWorkspace(instances, drafts == null ? null : Array.AsReadOnly(drafts));
        Check(scope, attempt, linked.Token);
        lock (gate)
        {
            if (generation != attempt) throw new InvalidOperationException("frpc.scope_changed");
            selected = new(attempt, scope, workspace);
        }
        return workspace;
    }

    private Selection? Find(FrpcWorkspace workspace, FrpcInstanceDto instance)
    {
        if (!IsCurrent(workspace) || workspace.Instances?.Items.Any(i => ReferenceEquals(i, instance)) != true) return null;
        lock (gate) return ReferenceEquals(selected?.Value, workspace) ? selected : null;
    }

    public bool CanBind(FrpcWorkspace workspace, FrpcInstanceDto instance, FrpcDraftDto draft) =>
        Find(workspace, instance)?.Scope is { Controller: true, Manage: true } &&
        instance.Binding == null && instance.Bind.Availability == ActionAvailability.RequiresConfirmation &&
        workspace.Drafts?.Any(d => ReferenceEquals(draft, d)) == true &&
        !workspace.Instances!.Items.Any(i => i.Binding?.ProfileId == draft.Id);

    public bool CanUnbind(FrpcWorkspace workspace, FrpcInstanceDto instance) =>
        Find(workspace, instance)?.Scope is { Controller: true, Manage: true } &&
        instance.Binding != null && instance.Unbind.Availability == ActionAvailability.RequiresConfirmation;

    public bool CanPublish(FrpcWorkspace workspace, FrpcInstanceDto instance, FrpcDraftDto draft) =>
        Find(workspace, instance)?.Scope is { Controller: true, Manage: true } &&
        instance.Binding is { } link && !instance.ConfigurationGap &&
        instance.Publish.Availability == ActionAvailability.RequiresConfirmation &&
        workspace.Drafts?.Any(d => ReferenceEquals(draft, d)) == true &&
        link.ProfileId == draft.Id && link.ProfileRevision == draft.Revision;

    public async Task<FrpcProxyView> DetailsAsync(FrpcWorkspace workspace, FrpcInstanceDto instance, CancellationToken ct)
    {
        var selection = Find(workspace, instance) ?? throw new UnauthorizedAccessException();
        try { return await ReadDetailsAsync(selection, instance, ct); }
        catch
        {
            lock (gate)
            {
                if (ReferenceEquals(selected, selection))
                {
                    selected = null;
                    activeReview = null;
                    ++generation;
                }
            }
            throw;
        }
    }

    private async Task<FrpcProxyView> ReadDetailsAsync(Selection selection, FrpcInstanceDto instance, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime);
        using var watch = connection.ObserveInvalidation(linked.Cancel);
        var route = TunnelApiRoutes.InstanceProxies.Replace("{instanceRef}", instance.InstanceRef);
        var view = await SendAsync<FrpcProxyView>(selection.Scope, selection.Attempt, route, null, linked.Token)
            ?? throw new HttpRequestException("frpc.unavailable");
        if (view.InstanceRef != instance.InstanceRef || view.Revision != instance.Revision ||
            view.ServerRef is not { Length: 64 } || !view.ServerRef.All(char.IsAsciiHexDigitUpper) ||
            view.ServerPort is < 1 or > 65535 || view.Proxies is not { Count: <= 512 }) throw new JsonException();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var proxy in view.Proxies)
            if (proxy?.Name is not { Length: > 0 and <= 128 } || !names.Add(proxy.Name) ||
                !proxy.Name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') ||
                !Enum.IsDefined(proxy.Protocol) || proxy.LocalPort is < 1 or > 65535 ||
                (proxy.Protocol is TunnelProtocol.Tcp or TunnelProtocol.Udp
                    ? proxy.RemotePort is not (>= 1 and <= 65535) : proxy.RemotePort != null))
                throw new JsonException();
        return view with { Proxies = Array.AsReadOnly(view.Proxies.ToArray()) };
    }

    public Task<FrpcBindingReceipt> BindAsync(FrpcWorkspace workspace, FrpcInstanceDto instance, FrpcDraftDto draft,
        CancellationToken ct) => CanBind(workspace, instance, draft)
            ? ChangeAsync(workspace, instance, draft, ct) : throw new UnauthorizedAccessException();

    public Task<FrpcBindingReceipt> UnbindAsync(FrpcWorkspace workspace, FrpcInstanceDto instance, CancellationToken ct) =>
        CanUnbind(workspace, instance) ? ChangeAsync(workspace, instance, null, ct) : throw new UnauthorizedAccessException();

    private async Task<FrpcBindingReceipt> ChangeAsync(FrpcWorkspace workspace, FrpcInstanceDto instance,
        FrpcDraftDto? draft, CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime);
        using var watch = connection.ObserveInvalidation(linked.Cancel);
        var selection = Find(workspace, instance) ?? throw new UnauthorizedAccessException();
        long attempt;
        lock (gate)
        {
            if (!ReferenceEquals(selected, selection)) throw new UnauthorizedAccessException();
            selected = null;
            activeReview = null;
            attempt = ++generation;
        }
        var remove = draft == null;
        object request = draft == null ? new UnbindFrpcProfileRequest(instance.InstanceRef, instance.Binding!.Id)
            : new BindFrpcProfileRequest(instance.InstanceRef, instance.Revision, draft.Id, draft.Revision);
        var receipt = await SendAsync<FrpcBindingReceipt>(selection.Scope, attempt,
            remove ? TunnelApiRoutes.Unbind : TunnelApiRoutes.Bind, request, linked.Token)
            ?? throw new HttpRequestException("frpc.unavailable");
        if (receipt.InstanceRef != instance.InstanceRef || receipt.Removed != remove || receipt.BindingId == Guid.Empty ||
            remove && receipt.BindingId != instance.Binding!.Id || receipt.ProfileId != draft?.Id ||
            receipt.ProfileRevision != draft?.Revision) throw new JsonException();
        return receipt;
    }

    public async Task<FrpcPublishReviewDto> PreviewPublishAsync(FrpcWorkspace workspace, FrpcInstanceDto instance,
        FrpcDraftDto draft, CancellationToken ct)
    {
        if (!CanPublish(workspace, instance, draft)) throw new UnauthorizedAccessException();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime);
        using var watch = connection.ObserveInvalidation(linked.Cancel);
        var selection = Find(workspace, instance) ?? throw new UnauthorizedAccessException();
        lock (gate) activeReview = null;
        var request = new PreviewFrpcPublishRequest(instance.InstanceRef, instance.Revision, instance.Binding!.Id, draft.Revision);
        var review = await SendAsync<FrpcPublishReviewDto>(selection.Scope, selection.Attempt, TunnelApiRoutes.PublishPreview,
            request, linked.Token) ?? throw new HttpRequestException("frpc.unavailable");
        if (review.InstanceRef != instance.InstanceRef || review.Revision != instance.Revision ||
            review.BindingId != instance.Binding.Id || review.ProfileRevision != draft.Revision ||
            review.ExpiresAt <= DateTimeOffset.UtcNow)
            throw new JsonException();
        Check(selection.Scope, selection.Attempt, linked.Token);
        lock (gate)
        {
            if (!ReferenceEquals(selected, selection)) throw new InvalidOperationException("frpc.scope_changed");
            activeReview = new(selection.Attempt, selection.Scope, workspace, review);
        }
        return review;
    }

    public async Task<FrpcPublishReceiptDto> ApplyPublishAsync(FrpcWorkspace workspace, FrpcPublishReviewDto review,
        CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime);
        using var watch = connection.ObserveInvalidation(linked.Cancel);
        PendingReview? pending;
        long attempt;
        lock (gate)
        {
            pending = activeReview;
            if (pending == null || !ReferenceEquals(pending.Workspace, workspace) || !ReferenceEquals(pending.Value, review) ||
                !ReferenceEquals(selected?.Value, workspace))
                throw new UnauthorizedAccessException();
            activeReview = null;
            selected = null;
            attempt = ++generation;
        }
        Check(pending.Scope, attempt, linked.Token);
        if (review.ExpiresAt <= DateTimeOffset.UtcNow) throw new InvalidOperationException("frpc.review_expired");
        var receipt = await SendAsync<FrpcPublishReceiptDto>(pending.Scope, attempt, TunnelApiRoutes.PublishApply,
            new ApplyFrpcPublishRequest(review, true), linked.Token) ?? throw new HttpRequestException("frpc.unavailable");
        if (receipt.OperationId != review.OperationId) throw new JsonException();
        return receipt;
    }

    public async Task<FrpcPublishReceiptDto> QueryPublicationAsync(Guid operationId, CancellationToken ct)
    {
        if (operationId == Guid.Empty) throw new ArgumentException(nameof(operationId));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, lifetime);
        using var watch = connection.ObserveInvalidation(linked.Cancel);
        var scope = Capture();
        if (scope is not { Controller: true, Manage: true }) throw new UnauthorizedAccessException();
        var attempt = Interlocked.Read(ref generation);
        var route = TunnelApiRoutes.PublicationStatus.Replace("{operationId:guid}", operationId.ToString("D"));
        var receipt = await SendAsync<FrpcPublishReceiptDto>(scope, attempt, route, null, linked.Token)
            ?? throw new HttpRequestException("frpc.unavailable");
        if (receipt.OperationId != operationId) throw new JsonException();
        return receipt;
    }
}
