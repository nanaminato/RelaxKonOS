using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using RelaxKonOS.Protocol.WebServers;
using RelaxKonOS.Server.HostMode;

namespace RelaxKonOS.Server.WebServer.Native;

internal static class NginxNativeRoutes
{
    internal static RouteGroupBuilder MapNativeNginxReads(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(WebServerApiRoutes.Native).RequireAuthorization()
            .RequireHostFeature(ServerHostFeature.WebServer).WithTags("WebServers")
            .AddEndpointFilter(async (context, next) =>
            {
                context.HttpContext.Response.Headers.CacheControl = "no-store";
                return context.HttpContext.Request.Query.Count == 0 ? await next(context) : Results.BadRequest();
            });
        group.MapGet(WebServerApiRoutes.CollectionPattern,
            ([FromServices] NginxReadSession api, ClaimsPrincipal user, CancellationToken ct) => api.ListAsync(user, ct));
        group.MapPost(WebServerApiRoutes.DiscoverPattern,
            ([FromServices] NginxReadSession api, ClaimsPrincipal user, CancellationToken ct) => api.ListAsync(user, ct));
        group.MapGet(WebServerApiRoutes.ByIdPattern,
            (string id, [FromServices] NginxReadSession api, ClaimsPrincipal user, CancellationToken ct) => api.ListAsync(user, ct, id));
        group.MapGet(WebServerApiRoutes.SitesPattern,
            (string id, [FromServices] NginxReadSession api, ClaimsPrincipal user, CancellationToken ct) => api.SitesAsync(id, user, ct));
        return group;
    }

    internal static void MapSystemNginx(this IEndpointRouteBuilder app)
    {
        NginxPublicationApi.Map(app);
        var group = app.MapNativeNginxReads();
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows()) return;
        group.MapPost(WebServerApiRoutes.SitePreviewPattern, (string id, SiteChangeIntent request,
            [FromServices] NginxSystemChanges api, ClaimsPrincipal user, CancellationToken ct) =>
            api.SubmitAsync(id, request, null, user, ct));
        group.MapPost(WebServerApiRoutes.SitesPattern, (string id, ApplySiteChangeRequest request,
            [FromServices] NginxSystemChanges api, ClaimsPrincipal user, CancellationToken ct) =>
            api.SubmitAsync(id, request.Intent, request, user, ct));
        group.MapGet(WebServerApiRoutes.OperationsPattern, (Guid operationId,
            [FromServices] NginxSystemChanges api, ClaimsPrincipal user, CancellationToken ct) =>
            api.ReadAsync(operationId, user, ct));
    }

    internal static void MapNativeNginx(this IEndpointRouteBuilder app)
    {
        NginxPublicationApi.Map(app);
        var group = app.MapNativeNginxReads();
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
    }
}
