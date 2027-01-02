using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Protocol.Certificates;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Certificate;
using RelaxKonOS.ServerModule.Certificates.Contracts;

namespace RelaxKonOS.Server.Endpoints;

public static partial class CertificateEndpoints
{
    internal const string ManagePolicy = "CertificatesManage";
    internal const string ReadPolicy = "CertificatesRead";

    public static IEndpointRouteBuilder MapCertificateEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(CertificateApiRoutes.Certificates).RequireAuthorization(ReadPolicy).WithTags("Certificates").RequireHostFeature(ServerHostFeature.Certificates);
        var manage = group.MapGroup("").RequireAuthorization(ManagePolicy);
        MapCertificateUninstall(manage);
        group.MapGet(CertificateApiRoutes.RenewalRunsPattern, async (CertificateRenewalRunRepository runs,
            CertificateOperationStore operations, CancellationToken ct) =>
        {
            try { return Results.Ok(await runs.ListAsync(operations, ct)); }
            catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException
                or System.Text.Json.JsonException)
            {
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        });
        group.MapGet(CertificateApiRoutes.RenewalHistoryPattern, (Guid id, RelaxKonOS.Server.Certificate.CertificateOperationStore operations, CancellationToken ct) => operations.GetRenewalHistoryAsync(id, ct));
        group.MapGet(CertificateApiRoutes.CollectionPattern, (RelaxKonOS.Server.Certificate.ICertificateManager manager, CancellationToken ct) => manager.ListAsync(ct));
        group.MapGet(CertificateApiRoutes.ByIdPattern, async (Guid id, HttpContext context, RelaxKonOS.Server.Certificate.ICertificateManager manager, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return await manager.GetAsync(id, ct) is { } certificate ? Results.Ok(certificate) : Results.NotFound();
        });
        manage.MapPost(CertificateApiRoutes.PreflightPattern, (CertificatePreflightRequest request, RelaxKonOS.Server.Certificate.ICertificateManager manager, CancellationToken ct) => manager.PreflightAsync(request, ct));
        manage.MapPost(CertificateApiRoutes.CollectionPattern, async (RequestCertificateRequest request, HttpContext context, IHostElevationSessionStore elevations, RelaxKonOS.Server.Certificate.ICertificateManager manager, CancellationToken ct) =>
            await StartAuthorizedAsync(context, elevations, HostElevationCapability.CertificateIssue, "certificates/issue", key => manager.RequestAsync(key, request, Actor(context), ct)));
        manage.MapPost(CertificateApiRoutes.SelfSignedPattern, async (CreateSelfSignedCertificateRequest request, HttpContext context,
            IHostElevationSessionStore elevations, RelaxKonOS.Server.Certificate.ICertificateManager manager, CancellationToken ct) =>
        {
            if (!elevations.IsGranted(context.User, HostElevationCapability.CertificateCreateSelfSigned, "certificates/self-signed"))
                return Results.Problem(statusCode: StatusCodes.Status403Forbidden,
                    type: "https://relaxkonos.app/problems/elevation-required",
                    extensions: new Dictionary<string, object?> { ["problemCode"] = "elevation-required" });
            return await StartAsync(context, key => manager.CreateSelfSignedAsync(key, request, Actor(context), ct));
        });
        group.MapGet(CertificateApiRoutes.DeployPattern, (Guid id, RelaxKonOS.Server.Certificate.ICertificateManager manager, CancellationToken ct) =>
            manager.GetKestrelDeploymentAsync(id, ct));
        manage.MapPost(CertificateApiRoutes.DeployPattern, async (Guid id, HttpContext context, IHostElevationSessionStore elevations,
            RelaxKonOS.Server.Certificate.ICertificateManager manager, CancellationToken ct) =>
        {
            if (!elevations.IsGranted(context.User, HostElevationCapability.CertificateReplaceServerHttps, $"certificates/{id:D}/server-https"))
                return Results.Problem(statusCode: StatusCodes.Status403Forbidden,
                    type: "https://relaxkonos.app/problems/elevation-required",
                    extensions: new Dictionary<string, object?> { ["problemCode"] = "elevation-required" });
            return await StartAsync(context, key => manager.DeployKestrelAsync(id, key, Actor(context), ct));
        });
        manage.MapPost(CertificateApiRoutes.RenewPattern, async (Guid id, HttpContext context, IHostElevationSessionStore elevations, RelaxKonOS.Server.Certificate.ICertificateManager manager, CancellationToken ct) =>
            await StartAuthorizedAsync(context, elevations, HostElevationCapability.CertificateRenew, $"certificates/{id:D}/renew", key => manager.RenewAsync(id, key, Actor(context), ct)));
        manage.MapDelete(CertificateApiRoutes.DeletePattern, async (Guid id, [Microsoft.AspNetCore.Mvc.FromBody] DeleteCertificateRequest request, HttpContext context, IHostElevationSessionStore elevations, RelaxKonOS.Server.Certificate.ICertificateManager manager, CancellationToken ct) =>
        {
            var target = request.ElevationTarget(id);
            if (!DeleteCertificateRequest.ValidElevationTarget(target)) return Results.BadRequest(new { problemCode = "certificate.removal_changed" });
            return await StartAuthorizedAsync(context, elevations, HostElevationCapability.CertificateDelete, target,
                key => manager.DeleteAsync(id, key, request, Actor(context), ct));
        });
        manage.MapPost(CertificateApiRoutes.RevokePattern, async (Guid id, RevokeCertificateRequest request, HttpContext context, IHostElevationSessionStore elevations, RelaxKonOS.Server.Certificate.ICertificateManager manager, CancellationToken ct) =>
            await StartAuthorizedAsync(context, elevations, HostElevationCapability.CertificateRevoke, $"certificates/{id:D}/revoke", key => manager.RevokeAsync(id, key, request, Actor(context), ct)));
        group.MapGet(CertificateApiRoutes.OperationsPattern, async (Guid operationId, RelaxKonOS.Server.Certificate.CertificateOperationStore operations, CancellationToken ct) =>
            await operations.GetAsync(operationId, ct) is { } operation ? Results.Ok(operation) : Results.NotFound());
        group.MapGet(CertificateApiRoutes.ObserveOrderPattern, (Guid operationId, CertificateOperationStore operations, HttpContext context) =>
            ResidentScopedResponse.ExecuteAsync(context, operations.AdmitOrderObservationAsync, async (services, ct) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return await operations.ObserveOrderUnderLeaseAsync(operationId, services.GetRequiredService<IAcmeService>, ct) is { } observation
                    ? Results.Ok(observation) : Results.NotFound();
            }));
        group.MapGet(CertificateApiRoutes.VerifyOrderCertificatePattern, (Guid operationId, CertificateOperationStore operations, HttpContext context) =>
            ResidentScopedResponse.ExecuteAsync(context, operations.AdmitOrderObservationAsync, async (services, ct) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                return await operations.VerifyOrderCertificateUnderLeaseAsync(operationId, services.GetRequiredService<IAcmeService>, ct) is { } proof
                    ? Results.Ok(proof) : Results.NotFound();
            }));
        manage.MapGet(CertificateApiRoutes.PlanKestrelRecoveryPattern, (Guid operationId, CertificateOperationStore operations,
            HttpContext context, IHostElevationSessionStore elevations) =>
            ResidentScopedResponse.ExecuteAsync(context, operations.AdmitOrderObservationAsync, async (services, ct) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                if (await operations.GetAsync(operationId, ct) is not { } receipt) return Results.NotFound();
                if (!elevations.IsGranted(context.User, HostElevationCapability.CertificateReplaceServerHttps,
                    $"certificates/{receipt.CertificateId:D}/server-https"))
                    return Results.Problem(statusCode: StatusCodes.Status403Forbidden,
                        extensions: new Dictionary<string, object?> { ["problemCode"] = "elevation-required" });
                var subject = context.User.FindFirst(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Sub)?.Value
                    ?? context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
                if (string.IsNullOrEmpty(subject)) return Results.Forbid();
                return await operations.PlanKestrelRecoveryUnderLeaseAsync(operationId, subject,
                    services.GetRequiredService<IAcmeService>, ct) is { } plan ? Results.Ok(plan) : Results.NotFound();
            }));
        manage.MapPost(CertificateApiRoutes.ApplyKestrelRecoveryPattern, (Guid operationId, ApplyCertificateOrderRecoveryRequest request,
            CertificateOperationStore operations, HttpContext context, IHostElevationSessionStore elevations) =>
            ResidentScopedResponse.ExecuteAsync(context, operations.AdmitOrderObservationAsync, async (services, ct) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                if (await operations.GetAsync(operationId, ct) is not { } receipt) return Results.NotFound();
                if (!elevations.IsGranted(context.User, HostElevationCapability.CertificateReplaceServerHttps,
                    $"certificates/{receipt.CertificateId:D}/server-https"))
                    return Results.Problem(statusCode: StatusCodes.Status403Forbidden,
                        extensions: new Dictionary<string, object?> { ["problemCode"] = "elevation-required" });
                if (!request.Confirmed) return Results.BadRequest(new { problemCode = "certificate.confirmation_required" });
                var subject = context.User.FindFirst(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Sub)?.Value
                    ?? context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
                if (string.IsNullOrEmpty(subject)) return Results.Forbid();
                var result = await operations.ApplyKestrelRecoveryUnderLeaseAsync(operationId, subject, request.PlanToken,
                    services.GetRequiredService<IAcmeService>, ct);
                return result is null ? Results.NotFound() : result.Status == "applied" ? Results.Ok(result) : Results.Conflict(result);
            }));
        manage.MapPost(CertificateApiRoutes.CancelOperationPattern, async (Guid operationId, CertificateOperationStore operations,
            HttpContext context, IAuthorizationService authorization, CancellationToken ct) =>
        {
            async Task<bool> CanCancel() => (await authorization.AuthorizeAsync(context.User, context, ManagePolicy)).Succeeded;
            try
            {
                return await operations.CancelAsync(operationId, CanCancel, ct) is { } operation ? Results.Ok(operation) : Results.NotFound();
            }
            catch (UnauthorizedAccessException) { return Results.Forbid(); }
        });
        return app;
    }

    private static Task<IResult> StartAuthorizedAsync(HttpContext context, IHostElevationSessionStore elevations,
        HostElevationCapability capability, string target, Func<string, Task<CertificateOperationDto>> start) =>
        elevations.IsGranted(context.User, capability, target) ? StartAsync(context, start) : Task.FromResult<IResult>(
            Results.Problem(statusCode: StatusCodes.Status403Forbidden, type: "https://relaxkonos.app/problems/elevation-required",
                extensions: new Dictionary<string, object?> { ["problemCode"] = "elevation-required" }));

    private static async Task<IResult> StartAsync(HttpContext context, Func<string, Task<CertificateOperationDto>> start)
    {
        var key = context.Request.Headers["Idempotency-Key"].ToString();
        if (string.IsNullOrWhiteSpace(key) || key.Length > 128)
            return Results.BadRequest(new { problemCode = "certificate.idempotency_key_required" });
        var operation = await start(key);
        if (operation.OperationId == Guid.Empty)
        {
            var status = operation.ProblemCode.EndsWith("elevation_required", StringComparison.Ordinal)
                ? StatusCodes.Status403Forbidden
                : StatusCodes.Status409Conflict;
            return Results.Problem(statusCode: status, extensions: new Dictionary<string, object?> { ["problemCode"] = operation.ProblemCode });
        }
        return new ResidentOperationResult(RelaxKonOS.Server.Startup.ServerModules.CertificatesId, Results.Accepted($"{CertificateApiRoutes.Certificates}/operations/{operation.OperationId}", operation));
    }

    private static string? Actor(HttpContext context) => context.User.FindFirst(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Name)?.Value
        ?? context.User.Identity?.Name;
}
