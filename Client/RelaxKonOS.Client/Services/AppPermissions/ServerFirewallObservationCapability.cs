using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using RelaxKonOS.Client.Services.Privileged;
using RelaxKonOS.Protocol.Privileged;
using System.Net.Http.Json;
using System.Text.Json;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Firewall;
using CoreAppPermissions = RelaxKonOS.Core.Applications.AppPermissions;

namespace RelaxKonOS.Client.Services.AppPermissions;

// One approval is valid for one captured connection and permission revision pair. No mutation retries.
internal sealed class ServerFirewallObservationCapability(AppId appId, IAppPermissionManager permissions,
    ExternalServerConnection connection, HttpClient http, IHostElevationBroker elevation, CancellationToken lifetime) : IServerFirewallObservation
{
    public bool CanManage => !lifetime.IsCancellationRequested && connection.IsCurrent && connection.IsController &&
        permissions.IsGranted(appId, CoreAppPermissions.ServerFirewallRead) &&
        permissions.IsGranted(appId, CoreAppPermissions.ServerFirewallManage);

    private sealed record Approval(long Read, long Manage);
    private readonly ConditionalWeakTable<FirewallRulePreview, Approval> approvals = new();
    private static readonly JsonSerializerOptions Wire = new(RelaxKonOsJsonOptions.Default)
    {
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true
    };

    public Task<FirewallRuleSet> ObserveRulesAsync(CancellationToken cancellationToken = default) =>
        SendAsync<FirewallRuleSet>(null, cancellationToken);

    public async Task<FirewallRulePreview> PreviewRuleChangeAsync(FirewallRuleChange change, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        var preview = await SendAsync<FirewallRulePreview>(change, cancellationToken).ConfigureAwait(false);
        if (preview.Change != change || preview.ExpiresAt <= DateTimeOffset.UtcNow)
            throw new JsonException("Mismatched or expired firewall preview.");
        return preview;
    }

    public async Task<FirewallReceipt> ApplyRuleChangeAsync(Guid operationId, FirewallRulePreview preview,
        CancellationToken cancellationToken = default)
    {
        if (operationId == Guid.Empty || preview?.ReviewId == null || !approvals.TryGetValue(preview, out var approval) ||
            !approvals.Remove(preview)) throw new FirewallNotSubmittedException(new InvalidOperationException("Review required."));
        var request = new FirewallOperationRequest(operationId, preview.Change, preview.ReviewId);
        return await SendAsync<FirewallReceipt>(null, cancellationToken, operationId, request,
            approval, preview.ExpiresAt).ConfigureAwait(false);
    }

    public Task<FirewallReceipt> GetOperationAsync(Guid operationId, CancellationToken cancellationToken = default) =>
        operationId != Guid.Empty ? SendAsync<FirewallReceipt>(null, cancellationToken, operationId)
            : throw new ArgumentException("Missing operation ID.", nameof(operationId));

    private async Task<T> SendAsync<T>(FirewallRuleChange? change, CancellationToken cancellationToken,
        Guid? operationId = null, FirewallOperationRequest? apply = null, Approval? approval = null,
        DateTimeOffset? expiry = null) where T : class
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime, cancellationToken);
        var ct = linked.Token;
        const string read = CoreAppPermissions.ServerFirewallRead;
        const string manage = CoreAppPermissions.ServerFirewallManage;
        var revision = permissions.GetRevision(appId, read);
        var needsManage = change != null || operationId != null;
        var management = needsManage ? permissions.GetRevision(appId, manage) : 0;
        var session = connection.Session;
        var url = session.EffectiveBaseUrl;
        void Check()
        {
            ct.ThrowIfCancellationRequested();
            if (!connection.IsCurrent || url == null || session.EffectiveBaseUrl != url)
                throw new InvalidOperationException("Firewall connection changed.");
            if (!permissions.IsGranted(appId, read) || permissions.GetRevision(appId, read) != revision ||
                needsManage && (!permissions.IsGranted(appId, manage) || permissions.GetRevision(appId, manage) != management))
                throw new UnauthorizedAccessException();
        }

        using var request = new HttpRequestMessage();
        try
        {
            Check();
            if (apply != null)
            {
                if (approval != new Approval(revision, management) || expiry == null || expiry <= DateTimeOffset.UtcNow ||
                    !await elevation.RequestGrantAsync(HostElevationCapability.FirewallRuleApply, apply.ElevationTarget(), ct))
                    throw new UnauthorizedAccessException();
                Check();
            }
            var token = session.Tokens?.AccessToken;
            if (string.IsNullOrWhiteSpace(token)) throw new UnauthorizedAccessException();
            var route = apply != null ? FirewallApiRoutes.RuleApply :
                operationId is { } id ? FirewallApiRoutes.Operation.Replace("{operationId:guid}", id.ToString("D")) :
                change != null ? FirewallApiRoutes.RulePreview : FirewallApiRoutes.Rules;
            request.RequestUri = new Uri(new Uri(url!), route.TrimStart('/'));
            request.Method = change != null || apply != null ? HttpMethod.Post : HttpMethod.Get;
            if (change != null) request.Content = JsonContent.Create(change, options: Wire);
            if (apply != null) request.Content = JsonContent.Create(apply, options: Wire);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            Check();
            if (expiry <= DateTimeOffset.UtcNow) throw new UnauthorizedAccessException();
        }
        catch (Exception error) when (apply != null)
        {
            throw new FirewallNotSubmittedException(error);
        }
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        Check();
        response.EnsureSuccessStatusCode();
        var snapshot = await response.Content.ReadFromJsonAsync<T>(Wire, ct).ConfigureAwait(false)
            ?? throw new JsonException("Missing firewall observation.");
        Check();
        if (snapshot is FirewallReceipt receipt && receipt.OperationId != operationId)
            throw new JsonException("Mismatched firewall operation.");
        if (snapshot is FirewallRulePreview { ReviewId: not null } preview)
            approvals.Add(preview, new(revision, management));
        return snapshot;
    }
}
