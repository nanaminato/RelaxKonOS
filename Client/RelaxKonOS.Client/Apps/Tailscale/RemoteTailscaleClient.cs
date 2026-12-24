using RelaxKonOS.Protocol.Common;
using HostSettingsConnection = RelaxKonOS.AppSDK.HostSettingsConnection;
using IServerTailscale = RelaxKonOS.AppSDK.IServerTailscale;
using RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Client.Services.HostSettings;
using RelaxKonOS.Protocol.Tailscale;

namespace RelaxKonOS.Client.Apps.Tailscale;



/// <summary>Every request and response is bound to the original host, user and login session.</summary>
public sealed class RemoteTailscaleClient(HttpClient http, IAuthSession session) : HostSettingsService(http, session), IServerTailscale
{
    public Task<Observation<TailscaleNodeItem>> GetStatusAsync(HostSettingsConnection connection, CancellationToken ct)
        => SendAsync<Observation<TailscaleNodeItem>>(connection, HttpMethod.Get, TailscaleEndpoints.Status, null, ct);
}
