using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.UserExecution;

namespace RelaxKonOS.Server.Endpoints;

// A receipt query never enters the execution path or reads project files.
internal static class ReviewedComposeEndpoints
{
    internal static void MapReviewedCompose(this IEndpointRouteBuilder routes,
        Func<ObservationScope, CancellationToken, Task<DockerReadGrant?>> authorize,
        DockerInventoryEndpoints.Read<DockerInventorySnapshot> observe)
    {
        var policy = DockerInventoryEndpoints.ManagePolicy;
        routes.MapGet(DockerApiRoutes.ComposeOperation, (Guid operationId, HttpContext context, CancellationToken ct) =>
            Handle(context, operationId, null, ct)).RequireAuthorization(ObservationPolicy.Docker.ReadPolicy, policy);
        routes.MapPost(DockerApiRoutes.ComposeApply, (ApplyReviewedCompose request, HttpContext context, CancellationToken ct) =>
            Handle(context, request.OperationId, request, ct)).RequireAuthorization(ObservationPolicy.Docker.ReadPolicy, policy);

        async Task<IResult> Handle(HttpContext context, Guid id, ApplyReviewedCompose? request, CancellationToken ct)
        {
            context.Response.Headers.CacheControl = "no-store";
            if (id == Guid.Empty) return DockerEndpoints.Problem("docker.invalid_operation", 400);
            if (request != null)
            {
                if (request.Intent is not { Target.ProjectRef: { Length: 64 } project,
                        SourceRef.Length: > 0 and <= 131072, ReviewId.Length: > 0 and <= 4096 } ||
                    !project.All(char.IsAsciiHexDigitUpper)) return DockerEndpoints.Problem("docker.source_invalid", 400);
                if (string.IsNullOrWhiteSpace(request.Intent.Target.ExpectedRevision))
                    return DockerEndpoints.Problem("docker.revision_required", 428);
                if (request.Intent.Target.ExpectedRevision is not { Length: 64 } revision ||
                    !revision.All(char.IsAsciiHexDigitUpper)) return DockerEndpoints.Problem("docker.source_invalid", 400);
            }

            var services = context.RequestServices;
            var scopes = services.GetRequiredService<ObservationScopeFactory>();
            var principal = context.User;
            var scope = await scopes.CreateAsync(principal, ObservationPolicy.Docker, ct);
            if (scope == null) return Results.Forbid();
            var grant = await DockerInventoryEndpoints.ResolveGrantAsync(context, scopes, scope, authorize, ct);
            if (grant == null) return Results.Forbid();
            var journal = services.GetRequiredService<ComposeDeploymentJournal>();

            async Task<bool> Current(CancellationToken token) =>
                await DockerInventoryEndpoints.ResolveGrantAsync(context, scopes, scope, authorize, token) == grant;

            try
            {
                var existing = await journal.FindAsync(grant, id, request?.Intent, ct);
                if (!await Current(ct)) return Results.Forbid();
                if (existing != null)
                {
                    if (request != null || !existing.Pending) return Results.Ok(existing.Receipt);
                    var recovered = await ReviewedComposeDeployment.ReconcilePendingAsync(journal,
                        services.GetRequiredService<IReviewedComposeHost>().OpenInventory, grant, existing, Current,
                        token => DockerInventoryEndpoints.AllowedAsync(context, scopes, scope, token, true, null), ct);
                    if (!await Current(ct)) return Results.Forbid();
                    return recovered == null ? DockerEndpoints.Problem("docker.receipt_unknown", 404) : Results.Ok(recovered);
                }
                if (request == null) return DockerEndpoints.Problem("docker.receipt_unknown", 404);

                var read = await scopes.CreateAsync(principal, ObservationPolicy.ReadFile, ct);
                if (read?.Execution == null || read with { Policy = scope.Policy, Execution = null } != scope)
                    return Results.Forbid();
                var elevations = services.GetRequiredService<IHostElevationSessionStore>();
                var target = request.ElevationTarget();
                bool Elevated() => elevations.IsGranted(principal, HostElevationCapability.DockerComposeDeploy, target);
                if (!Elevated()) return DockerEndpoints.Problem("elevation-required", 403);
                async Task<bool> Execute(DockerReadGrant expected, CancellationToken token) =>
                    expected == grant && await Current(token) &&
                    await scopes.CreateAsync(principal, ObservationPolicy.ReadFile, token) == read && Elevated();

                async Task<bool> CanObserve(CancellationToken token) =>
                    await DockerInventoryEndpoints.AllowedAsync(context, scopes, scope, token, true, read) && Elevated();

                var clock = services.GetRequiredService<TimeProvider>();
                var sources = new DockerComposeSources(new ComposeUserSourceAccess(principal, scopes,
                    services.GetRequiredService<IUserExecutionTransport>()),
                    (expected, token) => observe(expected, CanObserve, token), clock);
                var coordinator = new ReviewedComposeDeployment(journal, sources,
                    services.GetRequiredService<IComposePreviewRenderer>(), services.GetRequiredService<IReviewedComposeHost>(),
                    clock, Execute, CanObserve);
                var receipt = await coordinator.ApplyAsync(grant, id, request.Intent, ct);
                return await Current(ct) ? Results.Ok(receipt) : Results.Forbid();
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
            catch (DockerReadException error)
            {
                return error.ProblemCode switch
                {
                    "docker.source_conflict" or "docker.operation_conflict" or "docker.engine_busy" =>
                        DockerEndpoints.Problem(error.ProblemCode, 409),
                    _ => DockerEndpoints.Problem("docker.operation_unavailable", 503)
                };
            }
            catch (Exception e) when (e is SqliteException or CryptographicException or JsonException or
                InvalidDataException or IOException or TimeoutException or UserExecutionException)
            {
                ct.ThrowIfCancellationRequested();
                return DockerEndpoints.Problem("docker.operation_unavailable", 503);
            }
        }
    }
}
