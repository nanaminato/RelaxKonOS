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

    public async Task<FirewallRuleSet> ObserveRulesAsync(CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(lifetime, cancellationToken);
        var ct = linked.Token;
        const string read = CoreAppPermissions.ServerFirewallRead;
        var revision = permissions.GetRevision(appId, read);
        var session = connection.Session;
        var url = session.EffectiveBaseUrl;
        void Check()
        {
            ct.ThrowIfCancellationRequested();
            if (!connection.IsCurrent || url == null || session.EffectiveBaseUrl != url)
                throw new InvalidOperationException("Firewall connection changed.");
            if (!permissions.IsGranted(appId, read) || permissions.GetRevision(appId, read) != revision)
                throw new UnauthorizedAccessException();
        }

        Check();
        var token = session.Tokens?.AccessToken;
        if (string.IsNullOrWhiteSpace(token)) throw new UnauthorizedAccessException();
        using var request = new HttpRequestMessage(HttpMethod.Get,
            new Uri(new Uri(url!), FirewallApiRoutes.Rules.TrimStart('/')));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        Check();
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        Check();
        response.EnsureSuccessStatusCode();
        var snapshot = await response.Content.ReadFromJsonAsync<FirewallRuleSet>(Wire, ct).ConfigureAwait(false)
            ?? throw new JsonException("Missing firewall observation.");
        Check();
        return snapshot;
    }
}
