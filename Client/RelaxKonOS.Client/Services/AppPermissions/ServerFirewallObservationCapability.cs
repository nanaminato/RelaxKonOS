using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using RelaxKonOS.AppSDK;
using RelaxKonOS.Core.Applications;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Firewall;
using CoreAppPermissions = RelaxKonOS.Core.Applications.AppPermissions;

namespace RelaxKonOS.Client.Services.AppPermissions;

// Bound to one application lifetime and an observation host. Never retries or requests elevation.
internal sealed class ServerFirewallObservationCapability(AppId appId, IAppPermissionManager permissions,
    ExternalServerConnection connection, HttpClient http, CancellationToken lifetime) : IServerFirewallObservation
{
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

    private async Task<T> SendAsync<T>(FirewallRuleChange? change, CancellationToken cancellationToken) where T : class
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime, cancellationToken);
        var ct = linked.Token;
        const string read = CoreAppPermissions.ServerFirewallRead;
        const string manage = CoreAppPermissions.ServerFirewallManage;
        var revision = permissions.GetRevision(appId, read);
        var management = change == null ? 0 : permissions.GetRevision(appId, manage);
        var session = connection.Session;
        var url = session.EffectiveBaseUrl;
        void Check()
        {
            ct.ThrowIfCancellationRequested();
            if (!connection.IsCurrent || url == null || session.EffectiveBaseUrl != url)
                throw new InvalidOperationException("Firewall connection changed.");
            if (!permissions.IsGranted(appId, read) || permissions.GetRevision(appId, read) != revision ||
                change != null && (!permissions.IsGranted(appId, manage) || permissions.GetRevision(appId, manage) != management))
                throw new UnauthorizedAccessException();
        }

        Check();
        var token = session.Tokens?.AccessToken;
        if (string.IsNullOrWhiteSpace(token)) throw new UnauthorizedAccessException();
        var route = change == null ? FirewallApiRoutes.Rules : FirewallApiRoutes.RulePreview;
        using var request = new HttpRequestMessage(change == null ? HttpMethod.Get : HttpMethod.Post,
            new Uri(new Uri(url!), route.TrimStart('/')));
        if (change != null) request.Content = JsonContent.Create(change, options: Wire);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Check();
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        Check();
        response.EnsureSuccessStatusCode();
        var snapshot = await response.Content.ReadFromJsonAsync<T>(Wire, ct).ConfigureAwait(false)
            ?? throw new JsonException("Missing firewall observation.");
        Check();
        return snapshot;
    }
}
