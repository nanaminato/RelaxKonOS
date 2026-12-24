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
    ExternalServerConnection connection, HttpClient http, IHostElevationBroker? elevation, CancellationToken lifetime) : IServerFirewallObservation
{
    public bool CanManage => elevation != null && !lifetime.IsCancellationRequested && connection.IsCurrent && connection.IsController &&
        permissions.IsGranted(appId, CoreAppPermissions.ServerFirewallRead) &&
        permissions.IsGranted(appId, CoreAppPermissions.ServerFirewallManage);

    private sealed record Approval(long Read, long Manage);
    private readonly ConditionalWeakTable<object, Approval> approvals = new();
    private static readonly JsonSerializerOptions Wire = new(RelaxKonOsJsonOptions.Default)
    {
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true
    };

    public Task<FirewallPolicyObservation> ObservePolicyAsync(CancellationToken cancellationToken = default) =>
        SendAsync<FirewallPolicyObservation>(FirewallApiRoutes.Policy, cancellationToken);

    public async Task<FirewallPolicyReviewResult> PreviewPolicyAsync(FirewallPolicyIntent intent,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(intent);
        var result = await SendAsync<FirewallPolicyReviewResult>(FirewallApiRoutes.PolicyPreview, cancellationToken, intent)
            .ConfigureAwait(false);
        if (result.Change != intent || result.ExpiresAt <= DateTimeOffset.UtcNow)
            throw new JsonException("Mismatched or expired firewall policy preview.");
        return result;
    }

    public Task<FirewallReceipt> ApplyPolicyAsync(Guid operationId, FirewallPolicyReviewResult preview,
        CancellationToken cancellationToken = default)
    {
        var approval = Consume(operationId, preview, preview?.ReviewId);
        var request = new FirewallPolicyRequest(operationId, preview!.Change, preview.ReviewId!);
        return SendAsync<FirewallReceipt>(FirewallApiRoutes.PolicyApply, cancellationToken, request, operationId,
            approval, preview.ExpiresAt);
    }

    public Task<FirewallReceipt> GetPolicyOperationAsync(Guid operationId, CancellationToken cancellationToken = default) =>
        QueryAsync(FirewallApiRoutes.PolicyOperation, operationId, cancellationToken);

    public Task<FirewallRuleSet> ObserveRulesAsync(CancellationToken cancellationToken = default) =>
        SendAsync<FirewallRuleSet>(FirewallApiRoutes.Rules, cancellationToken);

    public async Task<FirewallRulePreview> PreviewRuleChangeAsync(FirewallRuleChange change, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        var preview = await SendAsync<FirewallRulePreview>(FirewallApiRoutes.RulePreview, cancellationToken, change).ConfigureAwait(false);
        if (preview.Change != change || preview.ExpiresAt <= DateTimeOffset.UtcNow)
            throw new JsonException("Mismatched or expired firewall preview.");
        return preview;
    }

    public async Task<FirewallReceipt> ApplyRuleChangeAsync(Guid operationId, FirewallRulePreview preview,
        CancellationToken cancellationToken = default)
    {
        var approval = Consume(operationId, preview, preview?.ReviewId);
        var request = new FirewallOperationRequest(operationId, preview!.Change, preview.ReviewId!);
        return await SendAsync<FirewallReceipt>(FirewallApiRoutes.RuleApply, cancellationToken, request, operationId,
            approval, preview.ExpiresAt).ConfigureAwait(false);
    }

    public Task<FirewallReceipt> GetOperationAsync(Guid operationId, CancellationToken cancellationToken = default) =>
        QueryAsync(FirewallApiRoutes.Operation, operationId, cancellationToken);

    private Approval Consume(Guid id, object? preview, string? reviewId)
    {
        if (id == Guid.Empty || preview == null || reviewId == null || !approvals.TryGetValue(preview, out var approval) ||
            !approvals.Remove(preview)) throw new FirewallNotSubmittedException(new InvalidOperationException("Review required."));
        return approval;
    }

    private Task<FirewallReceipt> QueryAsync(string route, Guid operationId, CancellationToken cancellationToken) =>
        operationId != Guid.Empty ? SendAsync<FirewallReceipt>(route.Replace("{operationId:guid}", operationId.ToString("D")),
            cancellationToken, operationId: operationId)
            : throw new ArgumentException("Missing operation ID.", nameof(operationId));

    private async Task<T> SendAsync<T>(string route, CancellationToken cancellationToken,
        object? body = null, Guid? operationId = null, Approval? approval = null,
        DateTimeOffset? expiry = null) where T : class
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime, cancellationToken);
        var ct = linked.Token;
        const string read = CoreAppPermissions.ServerFirewallRead;
        const string manage = CoreAppPermissions.ServerFirewallManage;
        var revision = permissions.GetRevision(appId, read);
        var needsManage = body != null || operationId != null;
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
            if (body is IFirewallOperationRequest apply)
            {
                var (capability, target) = apply switch
                {
                    FirewallPolicyRequest policy => (policy.Capability(), policy.ElevationTarget()),
                    FirewallOperationRequest rule => (HostElevationCapability.FirewallRuleApply, rule.ElevationTarget()),
                    _ => throw new InvalidOperationException()
                };
                if (approval != new Approval(revision, management) || expiry == null || expiry <= DateTimeOffset.UtcNow ||
                    elevation == null || !await elevation.RequestGrantAsync(capability, target, ct))
                    throw new UnauthorizedAccessException();
                Check();
            }
            var token = session.Tokens?.AccessToken;
            if (string.IsNullOrWhiteSpace(token)) throw new UnauthorizedAccessException();
            request.RequestUri = new Uri(new Uri(url!), route.TrimStart('/'));
            request.Method = body == null ? HttpMethod.Get : HttpMethod.Post;
            if (body != null) request.Content = JsonContent.Create(body, body.GetType(), options: Wire);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            Check();
            if (expiry <= DateTimeOffset.UtcNow) throw new UnauthorizedAccessException();
        }
        catch (Exception error) when (body is IFirewallOperationRequest)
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
        if (snapshot is FirewallRulePreview { ReviewId: not null } or FirewallPolicyReviewResult { ReviewId: not null })
            approvals.Add(snapshot, new(revision, management));
        return snapshot;
    }
}
