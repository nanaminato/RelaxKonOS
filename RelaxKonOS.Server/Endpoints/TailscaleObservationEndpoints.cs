using System.Security.Claims;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.Tailscale;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Startup.Modules;
using RelaxKonOS.ServerModule.Tailscale.Contracts;
using static RelaxKonOS.Protocol.Tailscale.TailscaleNodeState;

namespace RelaxKonOS.Server.Endpoints;

// The observation-only host maps this instead of the production status and control group.
internal static class TailscaleObservationEndpoints
{
    internal static void AddTailscaleObservation(this IServiceCollection services) =>
        services.AddSingleton(sp => ModuleServiceProxy<ITailscaleNodeReader>.Create(
            sp.GetRequiredService<ModuleResidencyCoordinator>(), TailscaleModule.ModuleId));

    internal static void MapTailscaleObservation(this IEndpointRouteBuilder routes,
        Func<ObservationScope, CancellationToken, Task<Guid?>> currentGeneration)
    {
        var policy = ObservationPolicy.Tailscale;
        routes.MapGet(TailscaleEndpoints.Status, async Task<IResult> (HttpContext http, ObservationScopeFactory scopes,
            ITailscaleNodeReader reader, IHostElevationSessionStore grants, TimeProvider clock, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (http.Request.Query.Count != 0) return Results.BadRequest();
            var scope = await scopes.CreateAsync(http.User, policy, ct);
            if (scope == null || scope.SubjectId == Guid.Empty || scope.DeviceId == Guid.Empty || scope.WorkspaceId == Guid.Empty)
                return Results.Forbid();
            var generation = await currentGeneration(scope, ct);
            if (generation == null || generation == Guid.Empty) return Results.Forbid();
            bool MaySeeIdentities() => http.User.Claims.Any(c => c.Type is "role" or ClaimTypes.Role && c.Value == "controller")
                && grants.IsGranted(http.User, HostElevationCapability.HostNetworkChange, TailscaleAccess.Resource);
            var details = MaySeeIdentities();
            var sample = await reader.ReadAsync(ct);
            ct.ThrowIfCancellationRequested();
            if (await scopes.CreateAsync(http.User, policy, ct) != scope ||
                await currentGeneration(scope, ct) != generation || details && !MaySeeIdentities())
                return Results.Forbid();
            ct.ThrowIfCancellationRequested();
            return Results.Ok(Project(sample, details, clock.GetUtcNow()));
        }).RequireAuthorization(policy.ReadPolicy);
    }

    internal static Observation<TailscaleNodeItem> Project(TailscaleNodeSample sample, bool details, DateTimeOffset now)
    {
        sample.OnDeserialized();
        static ObservationSource Gap(string source, string code, bool unsupported = false) =>
            new(source, unsupported ? ObservationSourceStatus.Unsupported : ObservationSourceStatus.Failed,
                [new(source, code, !unsupported)]);
        static ObservationSource Ok(string source) => new(source, ObservationSourceStatus.Succeeded, []);
        const string service = "tailscale.service", status = "tailscale.status", peers = "tailscale.peers";
        if (sample.State == Unsupported)
            return new(ObservationSummary.Create(now, [Gap(service, "unsupported", true)]), []);

        var sources = new List<ObservationSource>
        {
            sample.Service == TailscaleServiceState.Unknown ? Gap(service, "service_unknown") : Ok(service)
        };
        var problem = sample.State switch
        {
            TimedOut => "timeout",
            Changed => "observation_changed",
            Unreachable => "unreachable",
            InvalidResponse => "invalid_response",
            _ => null
        };
        if (problem != null) sources.Add(Gap(status, problem));
        else if (sample.Status != null) sources.Add(Ok(status));
        if (details && sample.Status?.Self != null)
            sources.Add(sample.PeersComplete ? Ok(peers) : Gap(peers, "peer_coverage_unknown"));

        var summary = ObservationSummary.Create(now, sources);
        if (summary.Outcome == ObservationOutcome.Unavailable) return new(summary, []);
        var visible = details ? sample.Status : null;
        var item = new TailscaleNodeItem(sample.State, sample.Service, !details, sample.Status?.Version,
            visible?.Self, visible?.TailnetName, visible?.Account, visible?.Peers);
        item.OnDeserialized();
        return new(summary, [item]);
    }
}
