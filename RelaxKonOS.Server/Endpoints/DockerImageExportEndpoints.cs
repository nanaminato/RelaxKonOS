using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.Endpoints;

internal static class DockerImageExportEndpoints
{
    internal static void MapDockerImageExport(this IEndpointRouteBuilder routes,
        Func<ObservationScope, CancellationToken, Task<DockerReadGrant?>> authorize)
    {
        var policy = ObservationPolicy.Docker;
        routes.MapGet(DockerApiRoutes.ImageExport, HandleAsync)
            .RequireAuthorization(policy.ReadPolicy, DockerInventoryEndpoints.ManagePolicy);

        async Task<IResult> HandleAsync(HttpContext context, string imageId, CancellationToken ct)
        {
            if (!DockerImageRemoval.FullId(imageId)) return DockerEndpoints.Problem("docker.validation_failed", 400);
            var scopes = context.RequestServices.GetRequiredService<ObservationScopeFactory>();
            var scope = await scopes.CreateAsync(context.User, policy, ct);
            if (scope == null) return Results.Forbid();
            var grant = await authorize(scope, ct);
            if (grant == null || grant.Scope != scope) return Results.Forbid();
            var policies = context.RequestServices.GetRequiredService<IAuthorizationService>();
            async Task<bool> Current() =>
                (await policies.AuthorizeAsync(context.User, null, DockerInventoryEndpoints.ManagePolicy)).Succeeded &&
                await scopes.CreateAsync(context.User, policy, ct) == scope && await authorize(scope, ct) == grant;
            try
            {
                using var reader = LocalDockerInventoryReader.Open(grant.Endpoint);
                if (!await Current()) return Results.Forbid();
                var result = await reader.ExportImageAsync(grant, imageId, ct);
                if (!await Current()) return Results.Forbid();
                ct.ThrowIfCancellationRequested();
                return result == null ? Results.NotFound() : Results.Ok(result);
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (DockerReadException error) when (error.ProblemCode is DockerApplicationResourcePolicy.ManagedResource or
                "docker.archive_unsupported" or "docker.resources.facts_changed")
            { return DockerEndpoints.Problem(error.ProblemCode, 409); }
            catch (Exception error) when (error is HttpRequestException or IOException or InvalidDataException or
                TimeoutException or System.Text.Json.JsonException || error is OperationCanceledException && !ct.IsCancellationRequested)
            { return DockerEndpoints.Problem("docker.operation_unavailable", 503); }
        }
    }
}
