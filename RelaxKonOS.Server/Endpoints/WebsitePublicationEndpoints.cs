using RelaxKonOS.Server.Startup;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Protocol.WebsitePublishing;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.WebsitePublishing;
using RelaxKonOS.ServerModule.WebServer.Contracts;

namespace RelaxKonOS.Server.Endpoints;

/// <summary>One endpoint surface owns publication intent and durable publication history; it never exposes certificate material.</summary>
public static class WebsitePublicationEndpoints
{
    public static IEndpointRouteBuilder MapWebsitePublicationEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(WebsitePublicationApiRoutes.Root).RequireAuthorization().WithTags("WebsitePublishing")
            .RequireHostFeature(ServerHostFeature.WebServer);
        group.AddEndpointFilter(ObservationRequestAccess.PublicationFilterAsync);

        group.MapPost(WebsitePublicationApiRoutes.CollectionPattern, (PublishWebsiteRequest request, HttpContext context,
            IHostElevationSessionStore elevations, WebsitePublicationCoordinator coordinator, CancellationToken ct) => HandleAsync(async () =>
        {
            if (!elevations.IsGranted(context.User, HostElevationCapability.NginxConfigurationWrite, request.WebServerId))
                return ElevationRequired();
            if (request.CertificateId is null && !elevations.IsGranted(context.User, HostElevationCapability.CertificateIssue, "certificates/issue"))
                return ElevationRequired("website.certificate_elevation_required");
            var access = ObservationRequestAccess.For(context);
            var operation = await coordinator.StartAsync(request, new(access.Actor, async () =>
                await access.CurrentAsync()
                && elevations.IsGranted(context.User, HostElevationCapability.NginxConfigurationWrite, request.WebServerId.Trim())
                && (request.CertificateId != null || elevations.IsGranted(context.User, HostElevationCapability.CertificateIssue, "certificates/issue"))),
                Key(context), ct);
            return new ResidentOperationResult(RelaxKonOS.Server.Startup.ServerModules.WebServerId, Results.Accepted(WebsitePublicationApiRoutes.Operation.Replace("{operationId}", operation.OperationId.ToString("D")), operation));
        })).RequireAuthorization(ApplicationDeploymentEndpoints.ManagePolicy);

        group.MapGet(WebsitePublicationApiRoutes.ByApplicationPattern, (Guid applicationId, int? limit, HttpContext context, WebsitePublicationCoordinator coordinator) =>
            Handle(() => Results.Ok(coordinator.History(applicationId, limit ?? 20, ObservationRequestAccess.For(context).Actor))))
            .RequireAuthorization(ApplicationDeploymentEndpoints.ReadPolicy);

        group.MapGet(WebsitePublicationApiRoutes.OperationPattern, (Guid operationId, HttpContext context, WebsitePublicationCoordinator coordinator) =>
            Handle(() => coordinator.Get(operationId, ObservationRequestAccess.For(context).Actor) is { } operation ? Results.Ok(operation) : Results.NotFound()))
            .RequireAuthorization(ApplicationDeploymentEndpoints.ReadPolicy);
        group.MapPost(WebsitePublicationApiRoutes.CleanupBootstrapPattern, (Guid operationId, HttpContext context,
            IHostElevationSessionStore elevations, WebsitePublicationCoordinator coordinator, CancellationToken ct) => HandleAsync(async () =>
                await RecoverBootstrapAsync(operationId, context, elevations, coordinator, resume: false, ct)))
            .RequireAuthorization(ApplicationDeploymentEndpoints.ManagePolicy);
        group.MapPost(WebsitePublicationApiRoutes.ResumeBootstrapPattern, (Guid operationId, HttpContext context,
            IHostElevationSessionStore elevations, WebsitePublicationCoordinator coordinator, CancellationToken ct) => HandleAsync(async () =>
                await RecoverBootstrapAsync(operationId, context, elevations, coordinator, resume: true, ct)))
            .RequireAuthorization(ApplicationDeploymentEndpoints.ManagePolicy);
        return app;
    }

    private static async Task<IResult> RecoverBootstrapAsync(Guid operationId, HttpContext context,
        IHostElevationSessionStore elevations, WebsitePublicationCoordinator coordinator, bool resume, CancellationToken ct)
    {
        if (coordinator.Get(operationId, ObservationRequestAccess.For(context).Actor) is not { } operation) return Results.NotFound();
        if (!elevations.IsGranted(context.User, HostElevationCapability.NginxConfigurationWrite, operation.WebServerId))
            return ElevationRequired();
        var access = ObservationRequestAccess.For(context);
        var receipt = await coordinator.RecoverBootstrapAsync(operationId, resume, new(access.Actor, async () =>
            await access.CurrentAsync() && elevations.IsGranted(context.User, HostElevationCapability.NginxConfigurationWrite, operation.WebServerId)), ct);
        return new ResidentOperationResult(RelaxKonOS.Server.Startup.ServerModules.WebServerId, Results.Ok(receipt));
    }

    private static string Key(HttpContext context) => context.Request.Headers["Idempotency-Key"].ToString();
    private static IResult ElevationRequired(string code = "elevation-required") => Results.Problem(statusCode: StatusCodes.Status403Forbidden, title: code,
        type: "https://relaxkonos.app/problems/" + code, extensions: new Dictionary<string, object?> { ["problemCode"] = code });
    private static IResult Handle(Func<IResult> action)
    {
        try { return action(); }
        catch (WebsitePublicationException error)
        {
            return Results.Problem(statusCode: error.StatusCode, title: error.ProblemCode,
                type: "https://relaxkonos.app/problems/" + error.ProblemCode, extensions: new Dictionary<string, object?> { ["problemCode"] = error.ProblemCode });
        }
        catch (UnauthorizedAccessException) { return Results.Unauthorized(); }
    }
    private static async Task<IResult> HandleAsync(Func<Task<IResult>> action)
    {
        try { return await action(); }
        catch (WebsitePublicationException error)
        { return Results.Problem(statusCode: error.StatusCode, title: error.ProblemCode, type: "https://relaxkonos.app/problems/" + error.ProblemCode,
            extensions: new Dictionary<string, object?> { ["problemCode"] = error.ProblemCode }); }
        catch (UnauthorizedAccessException) { return Results.Unauthorized(); }
    }
}
