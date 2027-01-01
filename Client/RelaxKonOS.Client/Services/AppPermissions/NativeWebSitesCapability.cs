using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.WebServers;
using Permissions = RelaxKonOS.Core.Applications.AppPermissions;

namespace RelaxKonOS.Client.Services.AppPermissions;

// A failed native read must never fall back to a saved deployment record.
internal sealed class NativeWebSitesCapability(AppId app, IAppPermissionManager permissions,
    ExternalServerConnection connection, HttpClient http, IHostElevationBroker? elevation,
    IServerFiles files, IExternalAppWindowHandle owner) : INativeWebSites
{
    private static readonly JsonSerializerOptions Json = RelaxKonOsJsonOptions.Default;

    private (long Read, long Manage, long Files) Revision(bool manage, bool withFiles) =>
        (permissions.GetRevision(app, Permissions.ServerWebServersRead),
            manage ? permissions.GetRevision(app, Permissions.ServerWebServersManage) : 0,
            withFiles ? permissions.GetRevision(app, Permissions.ServerFilesRead) : 0);

    private static bool NeedsFiles(SiteChangeIntent? intent) =>
        intent?.NewSite != null || intent?.Changes?.Any(field => field.Kind == SiteFieldKind.Root) == true;

    private void Check(bool manage, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        owner.Closed.ThrowIfCancellationRequested();
        if (!connection.IsCurrent || !permissions.IsGranted(app, Permissions.ServerWebServersRead)
            || manage && (!connection.IsController || !permissions.IsGranted(app, Permissions.ServerWebServersManage)))
            throw new UnauthorizedAccessException();
    }

    private static string Route(string pattern, string instance)
    {
        if (instance is not { Length: 67 } || !instance.StartsWith("ni_", StringComparison.Ordinal)
            || instance.AsSpan(3).IndexOfAnyExcept("0123456789abcdef") >= 0) throw new ArgumentException("nginx.instance");
        return pattern.Replace("{id}", instance);
    }

    public async Task<Observation<WebServerInstanceItem>> ListInstancesAsync(CancellationToken ct)
    {
        var inventory = await SendAsync<Observation<WebServerInstanceItem>>(
            HttpMethod.Get, WebServerApiRoutes.Native, null, ct);
        if (inventory.Items.DistinctBy(i => i.InstanceRef).Count() != inventory.Items.Count)
            throw new InvalidDataException("nginx.duplicate_instance");
        return inventory;
    }

    public Task<WebServerSiteObservation> ListSitesAsync(string instanceRef, CancellationToken ct) =>
        SendAsync<WebServerSiteObservation>(HttpMethod.Get, Route(WebServerApiRoutes.NativeSites, instanceRef), null, ct);

    private void CheckFiles(CancellationToken ct)
    {
        Check(true, ct);
        owner.Closed.ThrowIfCancellationRequested();
        if (!permissions.IsGranted(app, Permissions.ServerFilesRead) || files.IsSshSession)
            throw new UnauthorizedAccessException();
    }

    public async Task<SiteDirectoryReference?> ChooseDirectoryAsync(string instanceRef, string title, CancellationToken ct)
    {
        var revision = Revision(true, true);
        CheckFiles(ct);
        var route = Route(WebServerApiRoutes.SiteDirectory, instanceRef);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, owner.Closed);
        var selection = await files.PickAsync(owner, new(title, ServerFilePickerMode.SelectFolder));
        CheckFiles(linked.Token);
        if (revision != Revision(true, true) || selection.Status != AppCapabilityResult.Succeeded) throw new UnauthorizedAccessException();
        if (selection.Path == null) return null;
        var reference = await SendAsync<SiteDirectoryReference>(HttpMethod.Post, route,
            new SiteDirectorySelection(selection.Path), linked.Token);
        CheckFiles(linked.Token);
        if (revision != Revision(true, true)) throw new UnauthorizedAccessException();
        return reference;
    }

    public async Task<SiteChangePreview> PreviewSiteChangeAsync(string instanceRef, SiteChangeIntent intent, CancellationToken ct)
    {
        if (!intent.IsValid()) throw new ArgumentException("nginx.intent");
        var preview = await SendAsync<SiteChangePreview>(HttpMethod.Post,
            Route(WebServerApiRoutes.SitePreview, instanceRef), intent, ct).ConfigureAwait(false);
        if (preview.ExpectedRevision != intent.ExpectedRevision) throw new InvalidDataException("nginx.review_changed");
        return preview;
    }

    public Task<SiteChangeResult> ApplySiteChangeAsync(string instanceRef, ApplySiteChangeRequest request, CancellationToken ct) =>
        SubmitAsync(instanceRef, null, request, ct);

    public Task<SiteChangeResult> DeleteSiteAsync(string instanceRef, string siteRef, ApplySiteChangeRequest request,
        CancellationToken ct) => SubmitAsync(instanceRef, siteRef ?? throw new ArgumentNullException(nameof(siteRef)), request, ct);

    private Task<SiteChangeResult> SubmitAsync(string instance, string? site, ApplySiteChangeRequest request, CancellationToken ct)
    {
        Check(true, ct);
        if (request.OperationId == Guid.Empty || !request.Intent.IsValid()
            || (request.Intent.Kind == SiteChangeKind.Delete) != (site != null)
            || site != null && site != request.Intent.SiteRef) throw new ArgumentException("nginx.intent");
        var route = site == null ? Route(WebServerApiRoutes.NativeSites, instance)
            : Route(WebServerApiRoutes.NativeSiteById, instance).Replace("{siteId}", site);
        var frozen = request with { Intent = request.Intent with { Changes = request.Intent.Changes?.ToArray() } };
        if (elevation == null) throw new UnauthorizedAccessException();
        var withFiles = NeedsFiles(frozen.Intent);
        var revision = Revision(true, withFiles);
        if (withFiles) CheckFiles(ct);
        return elevation.ExecuteAsync(HostElevationCapability.NginxConfigurationWrite, instance, () =>
        {
            if (revision != Revision(true, withFiles)) throw new UnauthorizedAccessException();
            return SendAsync<SiteChangeResult>(site == null ? HttpMethod.Post : HttpMethod.Delete, route,
                frozen, ct, request.OperationId);
        }, ct);
    }

    public Task<SiteChangeResult> GetSiteChangeAsync(Guid operationId, CancellationToken ct) =>
        SendAsync<SiteChangeResult>(HttpMethod.Get, WebServerApiRoutes.NativeOperations.Replace("{operationId}",
            operationId.ToString("D")), null, ct, operationId);

    private async Task<T> SendAsync<T>(HttpMethod method, string route, object? payload, CancellationToken ct,
        Guid? operation = null)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, owner.Closed);
        ct = linked.Token;
        var manage = method != HttpMethod.Get;
        Check(manage, ct);
        var intent = payload as SiteChangeIntent ?? (payload as ApplySiteChangeRequest)?.Intent;
        var needsFiles = payload is SiteDirectorySelection || NeedsFiles(intent);
        var revision = Revision(manage, needsFiles);
        if (needsFiles) CheckFiles(ct);
        var session = connection.Session;
        var address = session.EffectiveBaseUrl ?? throw new UnauthorizedAccessException();
        var tokens = session.Tokens ?? throw new UnauthorizedAccessException();
        using var request = new HttpRequestMessage(method, new Uri(new Uri(address), route.TrimStart('/')));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        if (payload != null) request.Content = JsonContent.Create(payload, options: Json);
        Check(manage, ct);
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        Check(manage, ct);
        if (address != session.EffectiveBaseUrl || tokens.AccessToken != session.Tokens?.AccessToken) throw new UnauthorizedAccessException();
        var status = response.StatusCode;
        if (!response.IsSuccessStatusCode && (operation == null || !manage
            || status is not (HttpStatusCode.Forbidden or HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity)))
            throw new WebServerApiException("nginx.request_failed", status);
        var data = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        Check(manage, ct);
        if (!response.IsSuccessStatusCode)
        {
            if (data.Length == 0) throw new WebServerApiException("nginx.request_failed", status);
            using var body = JsonDocument.Parse(data);
            if (status == HttpStatusCode.Forbidden && body.RootElement.TryGetProperty("problemCode", out var code)
                && code.GetString() == "webserver.elevation_required" && !body.RootElement.TryGetProperty("operationId", out _))
                throw new WebServerApiException("webserver.elevation_required", status);
            if (!body.RootElement.TryGetProperty("operationId", out _))
                throw new WebServerApiException("nginx.request_failed", status);
        }
        var value = JsonSerializer.Deserialize<T>(data, Json) ?? throw new InvalidDataException("nginx.response");
        if (value is SiteChangeResult result && (result.OperationId != operation
            || status == HttpStatusCode.Conflict && result.Outcome != SiteChangeOutcome.Conflict
            || status == HttpStatusCode.UnprocessableEntity && result.Outcome != SiteChangeOutcome.ValidationFailed
            || status == HttpStatusCode.Forbidden && result.Outcome != SiteChangeOutcome.Rejected
            || status == HttpStatusCode.Accepted && result.Outcome != SiteChangeOutcome.InProgress))
            throw new InvalidDataException("nginx.receipt");
        Check(manage, ct);
        if (needsFiles) CheckFiles(ct);
        if (revision != Revision(manage, needsFiles)) throw new UnauthorizedAccessException();
        return value;
    }
}
