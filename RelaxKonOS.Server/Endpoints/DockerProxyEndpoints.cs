using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.HostMode;

namespace RelaxKonOS.Server.Endpoints;

/// <summary>
/// Proxy configuration for the local Docker daemon and for the Server's own docker child
/// processes. Both layers are host-wide, so this is one preference for the whole machine rather
/// than a per-user setting; the actor is recorded for auditability only.
/// </summary>
public static class DockerProxyEndpoints
{
    public static IEndpointRouteBuilder MapDockerProxyEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(DockerProxyApiRoutes.Proxy)
            .RequireAuthorization(Observations.ObservationPolicy.Docker.ReadPolicy, DockerInventoryEndpoints.ManagePolicy)
            .AddEndpointFilter(async (context, next) =>
            {
                context.HttpContext.Response.Headers.CacheControl = "no-store";
                return await next(context);
            })
            .WithTags("Docker")
            .RequireHostFeature(ServerHostFeature.Docker);

        group.MapGet("", (IDockerProxyService service, CancellationToken ct) => service.GetStatusAsync(ct));

        return app;
    }
}
