using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Firewall;
using RelaxKonOS.Server.Firewall;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.ServerModule.Firewall.Contracts;

namespace RelaxKonOS.Server.Endpoints;

// The host must supply independent reachability and conditional-write evidence.
// A successful service status check alone cannot prove a safe route back to Core.
internal interface IFirewallSafetyAuthority
{
    Task<FirewallInspection?> InspectAsync(FirewallReadGrant grant, FirewallRuleChange change, CancellationToken ct);
    Task<FirewallPolicyEvidence?> InspectPolicyAsync(FirewallReadGrant grant, FirewallPolicyIntent change, CancellationToken ct);
}

internal static class FirewallEndpoints
{
    internal static void MapFirewallEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("").WithTags("Firewall").RequireHostFeature(ServerHostFeature.Firewall);
        group.MapGet(FirewallApiRoutes.Status, (IHostFirewallService firewall, CancellationToken ct) =>
            firewall.GetStatusAsync(ct)).RequireAuthorization();

        var platform = OperatingSystem.IsLinux() ? HostPlatformKind.Linux : HostPlatformKind.Windows;
        var safety = app.ServiceProvider.GetService<IFirewallSafetyAuthority>();
        group.MapFirewallObservation((scope, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<FirewallReadGrant?>(scope.SessionId is Guid generation && generation != Guid.Empty
                ? new(scope, generation, platform) : null);
        }, app.ServiceProvider.GetRequiredService<FirewallReferenceLedger>(),
            (grant, intent, ct) => safety?.InspectAsync(grant, intent, ct) ?? Task.FromResult<FirewallInspection?>(null),
            (grant, intent, ct) => safety?.InspectPolicyAsync(grant, intent, ct) ?? Task.FromResult<FirewallPolicyEvidence?>(null));
    }
}
