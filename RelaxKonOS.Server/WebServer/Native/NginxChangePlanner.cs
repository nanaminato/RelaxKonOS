using System.Security.Cryptography;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.WebServer.Native;

internal sealed class NginxChangePlanner(NginxSiteObservation presenter, TimeProvider clock)
{
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);

    internal Task<NginxPlannedChange> PlanAsync(ObservationScope scope, NginxInstance instance,
        INginxSource source, NginxEditGrant grant, SiteChangeIntent intent, string? reviewId, CancellationToken ct) =>
        new NginxPlanBuilder(new NginxSiteWriter(presenter.Session(scope), clock), clock, _key)
            .PlanAsync(instance, source, grant, intent, reviewId, ct);
}
