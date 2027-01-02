using System.Text.Json;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.BackupRecovery;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.Server.BackupRecovery;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Storage;

namespace RelaxKonOS.Server.Endpoints;

/// <summary>Encrypted definition backup, read-only preflight, and explicitly confirmed new-instance restore endpoints.</summary>
public static class BackupRecoveryEndpoints
{
    public static IEndpointRouteBuilder MapBackupRecoveryEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(BackupRecoveryApiRoutes.Root)
            .RequireAuthorization()
            .WithTags("BackupRecovery")
            .AddEndpointFilter(ObservationRequestAccess.DeploymentFilterAsync)
            .RequireHostFeature(ServerHostFeature.ApplicationDeployments);
        group.MapPost(BackupRecoveryApiRoutes.ExportDeploymentPattern, (Guid applicationId, HttpContext http,
            DeploymentCatalogRecovery recovery, CancellationToken ct) => HandleAsync(async () =>
            {
                using var scope = OpenScope(http, out var actor);
                var descriptor = await recovery.ExportAsync(applicationId, scope, ct);
                await ApplicationDeploymentEndpoints.RequireControlAsync(http);
                RequireBinding(http, actor, scope);
                return Results.Ok(descriptor);
            })).RequireAuthorization(ApplicationDeploymentEndpoints.ManagePolicy);
        group.MapPost(BackupRecoveryApiRoutes.RestoreDeploymentPattern, (Guid applicationId, HttpContext http,
            RestoreDeploymentDescriptorRequest request, DeploymentCatalogRecovery recovery,
            ApplicationDeploymentDefinitionMutationStore mutations,
            CancellationToken ct) => HandleAsync(async () =>
            {
                if (!request.Confirmed) return Problem(BackupRecoveryProblemCodes.RestoreConfirmationRequired, 400);
                if (request.Data is not { Length: > 0 and <= DeploymentDescriptorBackup.MaximumBytes })
                    return Problem(BackupRecoveryProblemCodes.BackupCorrupt, 400);
                using var scope = OpenScope(http, out var actor);
                var fingerprint = ApplicationDeploymentValidation.Reference(JsonSerializer.Serialize(new
                {
                    applicationId, scope.HostId, scope.SubjectId, Key = EncryptedBusinessStateVault.KeyFingerprint(scope.Key),
                    Digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(request.Data)),
                }));
                async Task RequireControl()
                {
                    await ApplicationDeploymentEndpoints.RequireControlAsync(http);
                    RequireBinding(http, actor, scope);
                }
                var restored = await mutations.ExecuteAsync(ObservationRequestAccess.For(http).Actor, http.Request.Headers["Idempotency-Key"].ToString(),
                    "rebind", fingerprint, RequireControl, write => recovery.RestoreAsync(applicationId, request.Data, actor, scope, RequireControl, write, ct), ct);
                await RequireControl();
                return Results.Created(ApplicationDeploymentApiRoutes.Application(restored.Id), restored);
            })).RequireAuthorization(ApplicationDeploymentEndpoints.ManagePolicy)
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(3 * 1024 * 1024));
        group.MapGet(BackupRecoveryApiRoutes.AvailabilityPattern, (IBackupRecoveryKeyProvider keys) => Results.Ok(keys.Availability))
            .RequireAuthorization(ApplicationDeploymentEndpoints.ReadPolicy);
        group.MapPost(BackupRecoveryApiRoutes.CreateDefinitionPattern, async (Guid applicationId, HttpContext http,
            ApplicationDefinitionBackupService backups, CancellationToken ct) => await HandleAsync(async () =>
            {
                var key = http.Request.Headers["Idempotency-Key"].ToString();
                if (string.IsNullOrWhiteSpace(key) || key.Length > 256)
                    return Problem("backup-recovery.idempotency_key_required", 400);
                var actor = ObservationRequestAccess.For(http).Actor;
                async Task RequireControl(CancellationToken token)
                {
                    if (!await ObservationRequestAccess.For(http).CurrentAsync(token))
                        throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.PermissionDenied, 403);
                }
                var manifest = await backups.CreateAsync(applicationId, actor, key, RequireControl, ct);
                return Results.Accepted(BackupRecoveryApiRoutes.Backup(manifest.BackupId), manifest);
            }))
            .RequireAuthorization(ApplicationDeploymentEndpoints.ManagePolicy);
        group.MapGet(BackupRecoveryApiRoutes.DefinitionBackupRequestPattern, (Guid applicationId, HttpContext http,
            ApplicationDefinitionBackupService backups) => HandleAsync(() =>
            {
                var key = http.Request.Headers["Idempotency-Key"].ToString();
                if (string.IsNullOrWhiteSpace(key) || key.Length > 256)
                    return Task.FromResult(Problem("backup-recovery.idempotency_key_required", 400));
                var actor = ObservationRequestAccess.For(http).Actor;
                return Task.FromResult(backups.Find(applicationId, actor, key) is { } manifest
                    ? Results.Ok(manifest) : Results.NotFound());
            }))
            .RequireAuthorization(ApplicationDeploymentEndpoints.ManagePolicy);
        group.MapGet(BackupRecoveryApiRoutes.ApplicationBackupsPattern, (Guid applicationId, ApplicationDefinitionBackupService backups) =>
            HandleAsync(() => Task.FromResult(Results.Ok(backups.List(applicationId))))).RequireAuthorization(ApplicationDeploymentEndpoints.ReadPolicy);
        group.MapGet(BackupRecoveryApiRoutes.BackupPattern, (Guid backupId, ApplicationDefinitionBackupService backups) =>
            HandleAsync(() => Task.FromResult(backups.Get(backupId) is { } manifest ? Results.Ok(manifest) : Results.NotFound())))
            .RequireAuthorization(ApplicationDeploymentEndpoints.ReadPolicy);
        group.MapPost(BackupRecoveryApiRoutes.UninstallReviewPattern, (Guid backupId, HttpContext http,
            BackupRecoveryManifestStore manifests, BackupRecoveryObjectStore objects) => HandleAsync(async () =>
            {
                http.Response.Headers.CacheControl = "no-store";
                http.Response.Headers["Referrer-Policy"] = "no-referrer";
                if (http.Request.QueryString.HasValue) return Results.BadRequest();
                if (BusinessRemovalScope.From(http.User) is not { } scope) return Results.Forbid();
                if (http.RequestServices.GetService<BusinessUninstall>() == null) return Results.Conflict();
                var review = manifests.ReviewRemoval(backupId, scope, objects, uninstall: true);
                await ApplicationDeploymentEndpoints.RequireControlAsync(http);
                return Results.Ok(review);
            })).RequireAuthorization(ApplicationDeploymentEndpoints.ManagePolicy);
        group.MapPost(BackupRecoveryApiRoutes.UninstallAuthorizePattern, (Guid backupId, HttpContext http,
            DefinitionBackupRemovalRequest request, BackupRecoveryManifestStore manifests, BackupRecoveryObjectStore objects) =>
            HandleAsync(async () =>
            {
                http.Response.Headers.CacheControl = "no-store";
                http.Response.Headers["Referrer-Policy"] = "no-referrer";
                if (http.Request.QueryString.HasValue) return Results.BadRequest();
                if (BusinessRemovalScope.From(http.User) is not { } scope) return Results.Forbid();
                var selected = manifests.UninstallSelection(backupId, scope, request, objects);
                await ApplicationDeploymentEndpoints.RequireControlAsync(http);
                var approved = http.RequestServices.GetService<BusinessUninstall>()?
                    .AuthorizeBackup(http.User, selected, http.RequestAborted);
                return approved == null ? Results.Conflict() : Results.Ok(approved);
            })).RequireAuthorization(ApplicationDeploymentEndpoints.ManagePolicy)
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(8192));
        group.MapPost(BackupRecoveryApiRoutes.UninstallRevokePattern, (RelaxKonOS.Protocol.Common.RevokeUninstallRequest request, HttpContext http) =>
            {
                http.Response.Headers.CacheControl = "no-store";
                http.Response.Headers["Referrer-Policy"] = "no-referrer";
                if (http.Request.QueryString.HasValue) return Results.BadRequest();
                if (BusinessRemovalScope.From(http.User) is not { } scope) return Results.Forbid();
                if (!BackupRecoveryApiRoutes.IsUninstallAuthorizationId(request.AuthorizationId)) return Results.BadRequest();
                return http.RequestServices.GetService<BusinessUninstall>()?.Revoke(scope, http.User, request.AuthorizationId) == true
                    ? Results.NoContent() : Results.NotFound();
            }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(1024)).RequireAuthorization(ApplicationDeploymentEndpoints.ManagePolicy);
        group.MapPost(BackupRecoveryApiRoutes.RemovalReviewPattern, (Guid backupId, HttpContext http,
            BackupRecoveryManifestStore manifests, BackupRecoveryObjectStore objects) => HandleAsync(async () =>
            {
                http.Response.Headers.CacheControl = "no-store";
                if (BusinessRemovalScope.From(http.User) is not { } scope) return Results.Forbid();
                var review = manifests.ReviewRemoval(backupId, scope, objects);
                await ApplicationDeploymentEndpoints.RequireControlAsync(http);
                return Results.Ok(review);
            })).RequireAuthorization(ApplicationDeploymentEndpoints.ManagePolicy);
        group.MapPost(BackupRecoveryApiRoutes.RemovalApplyPattern, (Guid backupId, HttpContext http,
            DefinitionBackupRemovalRequest request, BackupRecoveryManifestStore manifests, BackupRecoveryObjectStore objects) => HandleAsync(async () =>
            {
                http.Response.Headers.CacheControl = "no-store";
                if (BusinessRemovalScope.From(http.User) is not { } scope) return Results.Forbid();
                bool Current() => ObservationRequestAccess.For(http).CurrentAsync().GetAwaiter().GetResult()
                    && BusinessRemovalScope.From(http.User) == scope;
                var receipt = await manifests.ApplyRemovalAsync(backupId, scope, request, objects, Current, http.RequestAborted);
                await ApplicationDeploymentEndpoints.RequireControlAsync(http);
                return receipt.CleanupPending
                    ? Results.Accepted(BackupRecoveryApiRoutes.RemovalReceipt(backupId, receipt.PlanId), receipt)
                    : Results.Ok(receipt);
            })).RequireAuthorization(ApplicationDeploymentEndpoints.ManagePolicy)
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(8192));
        group.MapGet(BackupRecoveryApiRoutes.RemovalReceiptPattern, (Guid backupId, string planId, HttpContext http,
            BackupRecoveryManifestStore manifests) => HandleAsync(async () =>
            {
                http.Response.Headers.CacheControl = "no-store";
                if (BusinessRemovalScope.From(http.User) is not { } scope) return Results.Forbid();
                var receipt = manifests.RemovalReceipt(backupId, planId, scope);
                await ApplicationDeploymentEndpoints.RequireControlAsync(http);
                return receipt == null ? Results.NotFound() : Results.Ok(receipt);
            })).RequireAuthorization(ApplicationDeploymentEndpoints.ManagePolicy);
        group.MapGet(BackupRecoveryApiRoutes.PreflightPattern, (Guid backupId, HttpContext http, ApplicationDefinitionBackupService backups, CancellationToken ct) =>
            HandleAsync(async () =>
            {
                http.Response.Headers.CacheControl = "no-store";
                if (http.Request.QueryString.HasValue) return Results.BadRequest();
                if (BusinessRemovalScope.From(http.User) is not { } scope) return Results.Forbid();
                return Results.Ok(await backups.PreflightAsync(backupId, scope, ct));
            }))
            .RequireAuthorization(ApplicationDeploymentEndpoints.ReadPolicy);
        group.MapPost(BackupRecoveryApiRoutes.RestoreDefinitionPattern, async (Guid backupId, RestoreApplicationDefinitionRequest request,
            HttpContext http, ApplicationDefinitionBackupService backups, ApplicationDeploymentDefinitionMutationStore mutations, CancellationToken ct) =>
            await HandleAsync(async () =>
            {
                if (string.IsNullOrWhiteSpace(http.Request.Headers["Idempotency-Key"]))
                    return Problem("backup-recovery.idempotency_key_required", 400);
                if (http.Request.QueryString.HasValue || request.RestoreProof is not { Length: > 0 and <= 4096 })
                    return Results.BadRequest();
                if (BusinessRemovalScope.From(http.User) is not { } scope) return Results.Forbid();
                if (!request.Confirmed) return Problem(BackupRecoveryProblemCodes.RestoreConfirmationRequired, 400);
                var actor = ObservationRequestAccess.For(http).SubjectId.ToString("D");
                Task RequireControl() => ApplicationDeploymentEndpoints.RequireControlAsync(http);
                var restored = await mutations.ExecuteAsync(ObservationRequestAccess.For(http).Actor, http.Request.Headers["Idempotency-Key"].ToString(), "restore",
                    ApplicationDeploymentValidation.Reference(JsonSerializer.Serialize(new { backupId, request })),
                    RequireControl, write => backups.RestoreDefinitionAsync(backupId, request, scope, actor, RequireControl, write, ct), ct);
                await RequireControl();
                return Results.Created(ApplicationDeploymentApiRoutes.Application(restored.Id), restored);
            }))
            .RequireAuthorization(ApplicationDeploymentEndpoints.ManagePolicy)
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(8192));
        return app;
    }

    private static void RequireBinding(HttpContext http, string actor, BusinessRecovery scope)
    {
        if (BusinessRemovalScope.From(http.User)?.UserId != Guid.Parse(actor) ||
            !scope.StillBound(http.RequestServices.GetRequiredService<IConfiguration>(),
            http.RequestServices.GetRequiredService<IUserRepository>().FindById(Guid.Parse(actor))))
            throw new BackupRecoveryException(BackupRecoveryProblemCodes.RecoveryKeyUnavailable);
        http.RequestAborted.ThrowIfCancellationRequested();
    }

    private static BusinessRecovery OpenScope(HttpContext http, out string actor)
    {
        http.Response.Headers.CacheControl = "no-store";
        var id = ObservationRequestAccess.For(http).SubjectId;
        actor = id.ToString("D");
        return BusinessRecovery.Open(http.RequestServices.GetRequiredService<IConfiguration>(),
            http.RequestServices.GetRequiredService<IUserRepository>().FindById(id))
            ?? throw new BackupRecoveryException(BackupRecoveryProblemCodes.RecoveryKeyUnavailable);
    }

    private static async Task<IResult> HandleAsync(Func<Task<IResult>> action)
    {
        try { return await action(); }
        catch (BackupRecoveryException error) { return Problem(error.ProblemCode,
            error.ProblemCode is BackupRecoveryProblemCodes.BackupNotFound ? 404 : 409); }
        catch (ApplicationDeploymentException error) { return Problem(error.ProblemCode, error.StatusCode); }
        catch (UnauthorizedAccessException) { return Results.Unauthorized(); }
    }

    private static IResult Problem(string code, int status) => Results.Problem(statusCode: status, title: code,
        type: "https://relaxkonos.app/problems/" + code,
        extensions: new Dictionary<string, object?> { ["problemCode"] = code });
}
