using RelaxKonOS.Protocol.Browser;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.ServerModule.Docker.Contracts;
using System.Globalization;
using System.Text.Json;

namespace RelaxKonOS.Server.Endpoints;

public static partial class DockerEndpoints
{
    private static void MapSourceUninstall(RouteGroupBuilder control)
    {
        const string root = "/compose/sources";
        control.MapPost(root + "/{name}/uninstall/review", (string name, HttpContext http) =>
            ComposeReadAsync(http, (service, ct) => SourceUninstallAsync(name, http, service, null, ct)));
        control.MapPost(root + "/{name}/uninstall/authorize",
            (string name, DockerSourceUninstallRequest request, HttpContext http) =>
                ComposeReadAsync(http, (service, ct) => SourceUninstallAsync(name, http, service, request, ct)))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(4096));
        control.MapPost(root + "/uninstall/revoke", (DockerSourceUninstallRevoke request, HttpContext http) =>
        {
            ProtectGrant(http);
            if (ComposeBusiness(http) is not { } business || BusinessRemovalScope.From(http.User) is not { } scope)
                return Results.Forbid();
            return DockerApiRoutes.IsSourceAuthorization(request.AuthorizationId) &&
                business.Revoke(scope, http.User, request.AuthorizationId) ? Results.NoContent() : Results.NotFound();
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(1024));
    }

    // The Docker route group already enforces host capability and control policy.
    private static BusinessUninstall? ComposeBusiness(HttpContext http) =>
        OperatingSystem.IsLinux() || OperatingSystem.IsWindows() ? http.RequestServices.GetService<BusinessUninstall>() : null;

    private static void ProtectGrant(HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
    }

    private static async Task<IResult> SourceUninstallAsync(string name, HttpContext http, IDockerComposeService service,
        DockerSourceUninstallRequest? request, CancellationToken ct)
    {
        ProtectGrant(http);
        if (ComposeBusiness(http) is not { } business || BusinessRemovalScope.From(http.User) == null ||
            service is not DockerComposeService compose) return Results.Forbid();
        DockerApplicationResourcePolicy.RequireUnmanagedProject(name);
        var reviews = http.RequestServices.GetRequiredService<DockerProjectReviews>();
        reviews.RequireLive(http.User);
        if (request is { Review: null }) return Problem(DockerStackProblem.DefinitionChanged, 400);
        var plan = request == null ? $"uplan-{Guid.NewGuid():N}" : request.Review.PlanId;
        if (request is { Confirmed: false } || !BrowserApiRoutes.IsRemovalPlanId(plan))
            return Problem(DockerStackProblem.ConfirmationRequired, 400);
        var purpose = "uninstall/" + plan;
        if (request != null)
        {
            var review = request.Review;
            if (review.ProjectName != name || !DockerStackValidation.IsValidReference(review.Revision))
                return Problem(DockerStackProblem.DefinitionChanged, 409);
            reviews.Verify(http.User, name, purpose, new(review.Revision, review.ReviewId, true));
            if (review.ExpiresAt != Expiry(review.ReviewId)) return Problem(DockerStackProblem.DefinitionChanged, 409);
        }

        DockerProjectImpact impact;
        if (OperatingSystem.IsWindows())
        {
            try
            {
                if (http.RequestServices.GetService<IDockerEngineService>() is not DockerCliEngineService cli ||
                    await cli.SelectedLocalEndpointAsync(ct) != LocalDockerInventoryReader.WindowsEngine)
                    return Problem(DockerStackProblem.EngineUnavailable, 503);
                impact = await ComposeUninstallSelection.InspectWindowsAsync(compose.SourceDirectory, name, ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is DockerReadException or IOException or
                UnauthorizedAccessException or TimeoutException or JsonException or OperationCanceledException or ArgumentException)
            {
                return Problem(DockerStackProblem.EngineUnavailable, 503);
            }
        }
        else impact = await compose.InspectDiscardAsync(name, ct);
        if (!await ObservationRequestAccess.For(http).CurrentAsync()) return Results.Forbid();
        try
        {
            var selected = ComposeUninstallSelection.Capture(compose.SourceDirectory, name, plan!,
                request?.Review.ExpiresAt ?? default, impact.Revision);
            if (request == null)
            {
                var proof = reviews.Issue(http.User, name, purpose, impact with { Revision = selected.Revision });
                return Results.Ok(new DockerSourceUninstallReview(name, plan!, selected.Revision, proof.ReviewId, Expiry(proof.ReviewId)));
            }
            reviews.Verify(http.User, name, purpose, new(selected.Revision, request.Review.ReviewId, true));
            if (!await ObservationRequestAccess.For(http).CurrentAsync()) return Results.Forbid();
            var result = business.AuthorizeCompose(http.User, selected, ct);
            return result == null ? Results.Conflict() : Results.Ok(result);
        }
        catch (Exception e) when (e is InvalidDataException or IOException or JsonException)
        {
            return Problem(DockerStackProblem.DefinitionChanged, 409);
        }
    }

    private static DateTimeOffset Expiry(string verified) =>
        DateTimeOffset.FromUnixTimeSeconds(long.Parse(verified.AsSpan(0, 10), CultureInfo.InvariantCulture));
}
