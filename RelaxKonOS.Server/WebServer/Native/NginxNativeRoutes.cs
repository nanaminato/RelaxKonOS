using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.HostMode;

namespace RelaxKonOS.Server.WebServer.Native;

// Map as one group in the isolated acceptance host. Production switches together with the
// write contract and package manifest, never alongside a second handler for the same route.
internal static class NginxNativeRoutes
{
    internal static void MapNativeNginx(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(WebServerApiRoutes.WebServers).RequireAuthorization()
            .RequireHostFeature(ServerHostFeature.WebServer).WithTags("WebServers");
        group.MapGet(WebServerApiRoutes.CollectionPattern,
            ([FromServices] NginxReadSession api, ClaimsPrincipal user, CancellationToken ct) => api.ListAsync(user, ct));
        group.MapPost(WebServerApiRoutes.DiscoverPattern,
            ([FromServices] NginxReadSession api, ClaimsPrincipal user, CancellationToken ct) => api.ListAsync(user, ct));
        group.MapGet(WebServerApiRoutes.ByIdPattern,
            (string id, [FromServices] NginxReadSession api, ClaimsPrincipal user, CancellationToken ct) => api.ListAsync(user, ct, id));
        group.MapPost(WebServerApiRoutes.SitesPattern,
            (string id, ApplySiteChangeRequest request, [FromServices] NginxApplySession api, ClaimsPrincipal user,
                CancellationToken ct) => api.ApplyAsync(id, null, request, user, ct));
        group.MapDelete(WebServerApiRoutes.SiteByIdPattern,
            (string id, string siteId, [FromBody] ApplySiteChangeRequest request, [FromServices] NginxApplySession api,
                ClaimsPrincipal user, CancellationToken ct) => api.ApplyAsync(id, siteId, request, user, ct));
        group.MapGet(WebServerApiRoutes.OperationsPattern,
            (Guid operationId, [FromServices] NginxApplySession api, ClaimsPrincipal user,
                CancellationToken ct) => api.GetAsync(operationId, user, ct));
        group.MapPost(WebServerApiRoutes.SiteDirectoryPattern,
            (string id, SiteDirectorySelection selection, [FromServices] NginxSiteDirectories api,
                ClaimsPrincipal user, CancellationToken ct) => api.SelectAsync(id, selection, user, ct));
        group.MapPost(WebServerApiRoutes.SitePreviewPattern,
            (string id, SiteChangeIntent intent, [FromServices] NginxPreviewSession api, ClaimsPrincipal user,
                CancellationToken ct) => api.PreviewAsync(id, intent, user, ct));
        group.MapGet(WebServerApiRoutes.SitesPattern,
            (string id, [FromServices] NginxReadSession api, ClaimsPrincipal user, CancellationToken ct) => api.SitesAsync(id, user, ct));
    }
}
