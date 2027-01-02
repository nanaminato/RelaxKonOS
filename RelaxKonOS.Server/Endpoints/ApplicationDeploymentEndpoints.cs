using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;
using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Server.ApplicationDeployments;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Observations;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.ServerModule.Docker.Contracts;

namespace RelaxKonOS.Server.Endpoints;

/// <summary>
/// The containerised-application deployment surface. Every long action answers <c>202 Accepted</c> with
/// a durable operation, and every mutating action requires an idempotency key, so a retried request can
/// never publish a second revision or start a second container. The observed state reported by a read
/// is reconciled against real Docker resources rather than the ledger alone.
/// </summary>
public static class ApplicationDeploymentEndpoints
{
    public const string ReadPolicy = "ApplicationDeploymentsRead";
    public const string ManagePolicy = "ApplicationDeploymentsManage";

    public static IEndpointRouteBuilder MapApplicationDeploymentEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(ApplicationDeploymentApiRoutes.Root)
            .RequireAuthorization()
            .WithTags("ApplicationDeployments")
            .RequireHostFeature(ServerHostFeature.ApplicationDeployments)
            .AddEndpointFilter(ObservationRequestAccess.DeploymentFilterAsync);

        // --- Templates and application records ------------------------------------------------
        group.MapGet(ApplicationDeploymentApiRoutes.TemplatesPattern,
            (ApplicationDeploymentManager manager) => Handle(() => Results.Ok(manager.Templates())))
            .RequireAuthorization(ReadPolicy);

        group.MapGet(ApplicationDeploymentApiRoutes.CatalogPattern,
            () => Results.Ok(ApplicationCatalog.DescribeAll()))
            .RequireAuthorization(ReadPolicy);

        group.MapGet(ApplicationDeploymentApiRoutes.CatalogTemplatePattern,
            (string templateId, string templateVersion) =>
                Handle(() => Results.Ok(ApplicationCatalog.Require(templateId, templateVersion).Describe())))
            .RequireAuthorization(ReadPolicy);

        group.MapGet(ApplicationDeploymentApiRoutes.CatalogTopologyPattern,
            (string templateId, string templateVersion, int hostPort, HttpContext http) =>
                ResidentScopedResponse.ExecuteAsync(http, http.RequestServices.GetRequiredService<IResidentModuleWorkLeaseSource>(),
                    RelaxKonOS.Server.Startup.ServerModules.DockerId, (services, ct) => HandleAsync(async () =>
                    {
                        var release = ApplicationCatalog.Require(templateId, templateVersion);
                        var plan = release.CompileTopology(Guid.NewGuid(), hostPort);
                        try { await services.GetRequiredService<IDockerComposeService>().PreviewManagedAsync(plan, ct); }
                        catch (DockerStackException error) { return Problem(error.ProblemCode, error.StatusCode); }
                        return Results.Ok(new CatalogApplicationTopologyDto(release.Id, release.Version, "127.0.0.1", hostPort,
                            release.WebService, release.HealthPath, [.. release.Services.Select(service => new CatalogApplicationServiceDto(
                                service.Id, service.ImageReference, service.ContainerPort, service.DependsOn, service.Volumes))]));
                    }), static error => error is DockerComposeCleanupException))
            .RequireAuthorization(ReadPolicy);

        group.MapPost(ApplicationDeploymentApiRoutes.CatalogInstallPattern,
            (InstallCatalogApplicationRequest request, HttpContext http, ApplicationDeploymentManager manager,
                ApplicationDeploymentCoordinator coordinator, ApplicationDeploymentDefinitionMutationStore mutations,
                ApplicationDeploymentOptions options, ApplicationManagedComposeDispatch dispatch, CancellationToken ct) =>
                HandleAsync(async () =>
                {
                    if (!request.Confirmed) return Problem(ApplicationDeploymentProblemCodes.ConfirmationRequired, 400);
                    var actor = Actor(http);
                    Guid? waitingForReceipt = null;
                    CatalogApplicationInstallDto installed;
                    try
                    {
                        installed = await mutations.InstallAsync(actor, Key(http), RequestReference(http, request),
                            () => RequireControlAsync(http), async write =>
                        {
                            var template = ApplicationCatalog.Require(request.TemplateId, request.TemplateVersion);
                            var bound = template.Bind(request, options.EnableManagedComposePreview && dispatch.Available);
                            await manager.PreflightCatalogInstallAsync(bound.Definition, ct, template.IsMultiService);
                            if (template.IsMultiService)
                            {
                                var fields = (bound.Definition.Configuration ?? []).Select(field => field.Name).ToHashSet(StringComparer.Ordinal);
                                await dispatch.PreflightAsync(template.CompileTopology(Guid.NewGuid(), request.HostPort, fields), ct);
                            }
                            await RequireControlAsync(http);
                            // Refuse before committing a definition. Start takes its own
                            // overlapping permit for the worker after this handoff.
                            using var admission = ApplicationDeploymentCoordinator.RequireEngine();
                            var application = await manager.CreateAsync(bound.Definition, actor, ct, template, write);
                            var operation = coordinator.Start(new DeploymentRequest(application.Id, DeploymentOperationKind.Deploy,
                                bound.Source, ExpectedUpdatedAt: application.UpdatedAt, ManagedComposeInstall: template.IsMultiService,
                                RequestOwner: ObservationRequestAccess.For(http).Actor), actor, Key(http), awaitInstallReceipt: true);
                            waitingForReceipt = operation.OperationId;
                            return new CatalogApplicationInstallDto(application, operation, template.Id, template.Version);
                        }, application =>
                        {
                            // A crash may have left the definition and operation in separate commits.
                            // Only an exact, existing deployment may complete the install receipt.
                            var template = ApplicationCatalog.Require(request.TemplateId, request.TemplateVersion);
                            var bound = template.Bind(request, options.EnableManagedComposePreview && dispatch.Available);
                            return coordinator.FindCatalogInstall(new DeploymentRequest(application.Id, DeploymentOperationKind.Deploy,
                                bound.Source, ExpectedUpdatedAt: application.UpdatedAt, ManagedComposeInstall: template.IsMultiService,
                                RequestOwner: ObservationRequestAccess.For(http).Actor), actor, Key(http));
                        }, ct);
                    }
                    catch
                    {
                        if (waitingForReceipt is { } id) coordinator.AbortCatalogInstall(id);
                        throw;
                    }
                    coordinator.ReleaseCatalogInstall(installed.Operation.OperationId);
                    await RequireControlAsync(http);
                    return Results.Accepted(ApplicationDeploymentApiRoutes.Operation(installed.Operation.OperationId), installed);
                }))
            .RequireAuthorization(ManagePolicy);

        group.MapGet(ApplicationDeploymentApiRoutes.ImageTagsPattern,
            (string repository, ApplicationDeploymentManager manager, CancellationToken ct) =>
                HandleAsync(async () => Results.Ok(await manager.ImageTagsAsync(repository, ct))))
            .RequireAuthorization(ReadPolicy);

        group.MapGet(ApplicationDeploymentApiRoutes.ApplicationsPattern,
            (HttpContext http, ApplicationDeploymentManager manager, CancellationToken ct) =>
                HandleAsync(async () =>
                {
                    var applications = await manager.ListAsync(() => RequireObservationAsync(http), ct);
                    return Results.Ok(await CanManageAsync(http) ? applications.Select(manager.ReadReceipt).ToArray() : applications);
                }))
            .RequireAuthorization(ReadPolicy);

        group.MapPost(ApplicationDeploymentApiRoutes.ApplicationsPattern,
            (CreateApplicationRequest request, HttpContext http, ApplicationDeploymentManager manager,
                ApplicationDeploymentDefinitionMutationStore mutations, CancellationToken ct) =>
                HandleAsync(async () =>
                {
                    var receipt = await mutations.ExecuteAsync(Actor(http), Key(http), "create", RequestReference(http, request),
                        () => RequireControlAsync(http), write => manager.CreateAsync(request, Actor(http), ct, write: write), ct);
                    await RequireControlAsync(http);
                    return Results.Ok(manager.ReadReceipt(receipt));
                }))
            .RequireAuthorization(ManagePolicy);

        group.MapGet(ApplicationDeploymentApiRoutes.ApplicationPattern,
            (Guid applicationId, HttpContext http, ApplicationDeploymentManager manager, CancellationToken ct) =>
                HandleAsync(async () =>
                {
                    var snapshot = await manager.SnapshotAsync(applicationId, () => RequireObservationAsync(http), ct);
                    return Results.Ok(await CanManageAsync(http) ? snapshot with
                    {
                        Application = manager.ReadReceipt(snapshot.Application),
                        Revisions = [.. snapshot.Revisions.Select(manager.ReadRevisionValues)]
                    } : snapshot);
                }))
            .RequireAuthorization(ReadPolicy);

        group.MapPut(ApplicationDeploymentApiRoutes.ApplicationPattern,
            (Guid applicationId, UpdateApplicationRequest request, HttpContext http, ApplicationDeploymentManager manager,
                ApplicationDeploymentDefinitionMutationStore mutations, CancellationToken ct) =>
                HandleAsync(async () =>
                {
                    var receipt = await mutations.ExecuteAsync(Actor(http), Key(http), "update",
                        RequestReference(http, new { applicationId, request }), () => RequireControlAsync(http),
                        write => manager.UpdateAsync(applicationId, request, ct, write), ct);
                    await RequireControlAsync(http);
                    return Results.Ok(manager.ReadReceipt(receipt));
                }))
            .RequireAuthorization(ManagePolicy);

        group.MapGet(ApplicationDeploymentApiRoutes.RevisionsPattern,
            (Guid applicationId, HttpContext http, ApplicationDeploymentManager manager) =>
                HandleAsync(async () =>
                {
                    var revisions = manager.Revisions(applicationId);
                    return Results.Ok(await CanManageAsync(http) ? revisions.Select(manager.ReadRevisionValues).ToArray() : revisions);
                }))
            .RequireAuthorization(ReadPolicy);

        group.MapGet(ApplicationDeploymentApiRoutes.OperationsPattern,
            (Guid applicationId, int? limit, ApplicationDeploymentManager manager) =>
                Handle(() => Results.Ok(manager.Operations(applicationId, limit ?? 50))))
            .RequireAuthorization(ReadPolicy);

        group.MapGet(ApplicationDeploymentApiRoutes.LogsPattern,
            (Guid applicationId, int? tail, HttpContext http, ApplicationDeploymentManager manager, CancellationToken ct) =>
                HandleAsync(async () =>
                {
                    var reader = http.RequestServices.GetRequiredService<DeploymentObservationEngine>();
                    var logs = await reader.ReadAsync(manager, applicationId, tail ?? 200, () => RequireObservationAsync(http), ct);
                    await RequireObservationAsync(http);
                    return Results.Ok(logs);
                }))
            .RequireAuthorization(ReadPolicy);

        // --- Long-running operations ---------------------------------------------------------
        group.MapPost(ApplicationDeploymentApiRoutes.DeployPattern,
            (Guid applicationId, DeployApplicationRequest request, HttpContext http,
                ApplicationDeploymentCoordinator coordinator, ApplicationDeploymentManager manager) => Handle(() =>
            {
                if (!request.Confirmed) return Problem(ApplicationDeploymentProblemCodes.ConfirmationRequired, 400);
                _ = manager.Require(applicationId);
                var operation = coordinator.Start(
                    new DeploymentRequest(applicationId, DeploymentOperationKind.Deploy, request.Source, ExpectedUpdatedAt: request.ExpectedUpdatedAt,
                        RequestOwner: ObservationRequestAccess.For(http).Actor),
                    Actor(http), Key(http));
                return Accepted(operation);
            }))
            .RequireAuthorization(ManagePolicy);

        group.MapGet(ApplicationDeploymentApiRoutes.CatalogUpdatePattern,
            (Guid applicationId, string templateVersion, ApplicationDeploymentManager manager) =>
                Handle(() => Results.Ok(manager.CatalogUpdatePreview(applicationId, templateVersion))))
            .RequireAuthorization(ReadPolicy);

        group.MapPost(ApplicationDeploymentApiRoutes.CatalogUpdatePattern,
            (Guid applicationId, UpdateCatalogApplicationRequest request, HttpContext http,
                ApplicationDeploymentCoordinator coordinator) => Handle(() => Accepted(coordinator.Start(
                    new DeploymentRequest(applicationId, DeploymentOperationKind.Deploy, CatalogUpdate: request,
                        RequestOwner: ObservationRequestAccess.For(http).Actor), Actor(http), Key(http)))))
            .RequireAuthorization(ManagePolicy);

        group.MapPost(ApplicationDeploymentApiRoutes.RollbackPattern,
            (Guid applicationId, RollbackApplicationRequest request, HttpContext http,
                ApplicationDeploymentCoordinator coordinator, ApplicationDeploymentManager manager) => Handle(() =>
            {
                if (request.RevisionId == Guid.Empty || request.ExpectedUpdatedAt == default)
                    return Problem(ApplicationDeploymentProblemCodes.InvalidRequest, 400);
                if (!request.Confirmed) return Problem(ApplicationDeploymentProblemCodes.ConfirmationRequired, 400);
                _ = manager.Require(applicationId);
                var operation = coordinator.Start(
                    new DeploymentRequest(applicationId, DeploymentOperationKind.Rollback, RequestOwner: ObservationRequestAccess.For(http).Actor,
                        RevisionId: request.RevisionId,
                        ExpectedUpdatedAt: request.ExpectedUpdatedAt),
                    Actor(http), Key(http));
                return Accepted(operation);
            }))
            .RequireAuthorization(ManagePolicy);

        group.MapPost(ApplicationDeploymentApiRoutes.StartPattern,
            (Guid applicationId, ApplicationLifecycleRequest request, HttpContext http,
                ApplicationDeploymentCoordinator coordinator, ApplicationDeploymentManager manager) =>
                Lifecycle(applicationId, DeploymentOperationKind.Start, request, http, coordinator, manager))
            .RequireAuthorization(ManagePolicy);

        group.MapPost(ApplicationDeploymentApiRoutes.StopPattern,
            (Guid applicationId, ApplicationLifecycleRequest request, HttpContext http,
                ApplicationDeploymentCoordinator coordinator, ApplicationDeploymentManager manager) =>
                Lifecycle(applicationId, DeploymentOperationKind.Stop, request, http, coordinator, manager))
            .RequireAuthorization(ManagePolicy);

        group.MapPost(ApplicationDeploymentApiRoutes.RestartPattern,
            (Guid applicationId, ApplicationLifecycleRequest request, HttpContext http,
                ApplicationDeploymentCoordinator coordinator, ApplicationDeploymentManager manager) =>
                Lifecycle(applicationId, DeploymentOperationKind.Restart, request, http, coordinator, manager))
            .RequireAuthorization(ManagePolicy);

        group.MapGet(ApplicationDeploymentApiRoutes.OperationPattern,
            (Guid operationId, ApplicationDeploymentCoordinator coordinator) => Handle(() =>
                coordinator.Get(operationId) is { } operation ? Results.Ok(operation) : Results.NotFound()))
            .RequireAuthorization(ReadPolicy);

        // Why a step failed is a read of the same operation, so it shares the read policy and stays a
        // separate call: listing operations must not carry build output nobody asked to see.
        group.MapGet(ApplicationDeploymentApiRoutes.OperationLogsPattern,
            (Guid operationId, ApplicationDeploymentManager manager) => Handle(() =>
                manager.OperationDiagnostics(operationId) is { } diagnostics ? Results.Ok(diagnostics) : Results.NotFound()))
            .RequireAuthorization(ReadPolicy);

        group.MapGet(ApplicationDeploymentApiRoutes.ActiveOperationPattern,
            (Guid applicationId, ApplicationDeploymentCoordinator coordinator) => Handle(() =>
                coordinator.GetActive(applicationId) is { } operation ? Results.Ok(operation) : Results.NotFound()))
            .RequireAuthorization(ReadPolicy);

        group.MapPost(ApplicationDeploymentApiRoutes.CancelOperationPattern,
            (Guid operationId, HttpContext http, ApplicationDeploymentCoordinator coordinator) => Handle(() =>
            {
                // A cancel is itself retryable, so it carries the same key requirement as the action
                // it is trying to stop.
                return Results.Ok(coordinator.Cancel(operationId, Key(http)));
            }))
            .RequireAuthorization(ManagePolicy);

        static BusinessUninstall? UninstallService(HttpContext http)
        {
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers["Referrer-Policy"] = "no-referrer";
            // ApplicationDeployments already excludes Linux personal installations.
            return OperatingSystem.IsLinux() || OperatingSystem.IsWindows()
                ? http.RequestServices.GetService<BusinessUninstall>() : null;
        }

        group.MapPost(ApplicationDeploymentApiRoutes.CatalogUninstallReviewPattern,
            (Guid applicationId, HttpContext http, ApplicationDeploymentManager manager) => HandleAsync(async () =>
            {
                if (UninstallService(http) == null || BusinessRemovalScope.From(http.User) is not { } scope)
                    return Results.Forbid();
                var review = await manager.ReviewRemovalAsync(applicationId, scope, http.RequestAborted, uninstall: true);
                await RequireRemovalScopeAsync(http, scope);
                return Results.Ok(review);
            })).RequireAuthorization(ManagePolicy);

        group.MapPost(ApplicationDeploymentApiRoutes.CatalogUninstallAuthorizePattern,
            (Guid applicationId, CatalogRemovalRequest request, HttpContext http, ApplicationDeploymentManager manager) =>
            HandleAsync(async () =>
            {
                if (UninstallService(http) is not { } business || BusinessRemovalScope.From(http.User) is not { } scope)
                    return Results.Forbid();
                var selected = await manager.ConfirmUninstallAsync(applicationId, scope, request, http.RequestAborted);
                await RequireRemovalScopeAsync(http, scope);
                var result = business.AuthorizeDeployment(http.User, selected, http.RequestAborted);
                return result == null ? Results.Conflict() : Results.Ok(result);
            })).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(8192)).RequireAuthorization(ManagePolicy);

        group.MapPost(ApplicationDeploymentApiRoutes.CatalogUninstallRevokePattern,
            (CatalogUninstallRevoke request, HttpContext http) =>
            {
                if (UninstallService(http) is not { } business || BusinessRemovalScope.From(http.User) is not { } scope)
                    return Results.Forbid();
                return ApplicationDeploymentApiRoutes.IsCatalogUninstallAuthorization(request.AuthorizationId) &&
                    business.Revoke(scope, http.User, request.AuthorizationId) ? Results.NoContent() : Results.NotFound();
            }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(1024)).RequireAuthorization(ManagePolicy);

        group.MapPost(ApplicationDeploymentApiRoutes.CatalogRemovalReviewPattern,
            (Guid applicationId, HttpContext http, ApplicationDeploymentManager manager) => HandleAsync(async () =>
            {
                http.Response.Headers.CacheControl = "no-store";
                http.Response.Headers["Referrer-Policy"] = "no-referrer";
                if (BusinessRemovalScope.From(http.User) is not { } scope) return Results.Forbid();
                var review = await manager.ReviewRemovalAsync(applicationId, scope, http.RequestAborted);
                await RequireRemovalScopeAsync(http, scope);
                return Results.Ok(review);
            })).RequireAuthorization(ManagePolicy);

        group.MapPost(ApplicationDeploymentApiRoutes.CatalogRemovalApplyPattern,
            (Guid applicationId, CatalogRemovalRequest request, HttpContext http,
                ApplicationDeploymentManager manager) => HandleAsync(async () =>
            {
                http.Response.Headers.CacheControl = "no-store";
                http.Response.Headers["Referrer-Policy"] = "no-referrer";
                if (BusinessRemovalScope.From(http.User) is not { } scope) return Results.Forbid();
                bool Current() => CanManageAsync(http).GetAwaiter().GetResult() &&
                    BusinessRemovalScope.From(http.User) == scope;
                var receipt = await manager.ApplyRemovalAsync(applicationId, scope, request, Current, http.RequestAborted);
                await RequireRemovalScopeAsync(http, scope);
                return Results.Ok(receipt);
            })).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(8192)).RequireAuthorization(ManagePolicy);

        group.MapGet(ApplicationDeploymentApiRoutes.CatalogRemovalReceiptPattern,
            (Guid applicationId, string planId, HttpContext http, ApplicationDeploymentCatalogStore catalog) => HandleAsync(async () =>
            {
                http.Response.Headers.CacheControl = "no-store";
                http.Response.Headers["Referrer-Policy"] = "no-referrer";
                if (BusinessRemovalScope.From(http.User) is not { } scope) return Results.Forbid();
                var receipt = catalog.RemovalReceipt(applicationId, planId, scope);
                await RequireRemovalScopeAsync(http, scope);
                return receipt is null ? Results.NotFound() : Results.Ok(receipt);
            })).RequireAuthorization(ManagePolicy);

        group.MapGet(ApplicationDeploymentApiRoutes.RetainedVolumesPattern,
            (HttpContext http, ApplicationDeploymentCatalogStore catalog) => HandleAsync(async () =>
            {
                http.Response.Headers.CacheControl = "no-store";
                http.Response.Headers["Referrer-Policy"] = "no-referrer";
                await RequireControlAsync(http);
                if (BusinessRemovalScope.From(http.User) is not { } scope) return Results.Forbid();
                var volumes = catalog.RetainedVolumes(scope);
                await RequireRemovalScopeAsync(http, scope);
                return Results.Ok(volumes);
            })).RequireAuthorization(ManagePolicy);

        group.MapPost(ApplicationDeploymentApiRoutes.RetainedVolumeReviewPattern,
            (Guid applicationId, string key, HttpContext http, ApplicationDeploymentManager manager) => HandleAsync(async () =>
            {
                http.Response.Headers.CacheControl = "no-store";
                http.Response.Headers["Referrer-Policy"] = "no-referrer";
                await RequireControlAsync(http);
                if (BusinessRemovalScope.From(http.User) is not { } scope) return Results.Forbid();
                var review = await manager.ReviewVolumeAsync(applicationId, key, scope, http.RequestAborted);
                await RequireRemovalScopeAsync(http, scope);
                return Results.Ok(review);
            })).RequireAuthorization(ManagePolicy);

        group.MapPost(ApplicationDeploymentApiRoutes.RetainedVolumeApplyPattern,
            (Guid applicationId, string key, RetainedVolumeRequest request, HttpContext http,
                ApplicationDeploymentManager manager) => HandleAsync(async () =>
            {
                http.Response.Headers.CacheControl = "no-store";
                http.Response.Headers["Referrer-Policy"] = "no-referrer";
                await RequireControlAsync(http);
                if (BusinessRemovalScope.From(http.User) is not { } scope) return Results.Forbid();
                bool Current() => CanManageAsync(http).GetAwaiter().GetResult() &&
                    BusinessRemovalScope.From(http.User) == scope;
                var receipt = await manager.ApplyVolumeAsync(applicationId, key, scope, request, Current, http.RequestAborted);
                await RequireRemovalScopeAsync(http, scope);
                return Results.Ok(receipt);
            })).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(8192)).RequireAuthorization(ManagePolicy);

        group.MapGet(ApplicationDeploymentApiRoutes.RetainedVolumeReceiptPattern,
            (Guid applicationId, string key, string planId, HttpContext http, ApplicationDeploymentCatalogStore catalog) => HandleAsync(async () =>
            {
                http.Response.Headers.CacheControl = "no-store";
                http.Response.Headers["Referrer-Policy"] = "no-referrer";
                await RequireControlAsync(http);
                if (BusinessRemovalScope.From(http.User) is not { } scope) return Results.Forbid();
                var receipt = catalog.VolumeReceipt(applicationId, key, planId, scope);
                await RequireRemovalScopeAsync(http, scope);
                return receipt is null ? Results.NotFound() : Results.Ok(receipt);
            })).RequireAuthorization(ManagePolicy);

        group.MapPost(ApplicationDeploymentApiRoutes.CatalogReinstallPattern,
            (Guid applicationId, ReinstallCatalogApplicationRequest request, HttpContext http,
                ApplicationDeploymentCoordinator coordinator) => Handle(() =>
            {
                if (request.RevisionId == Guid.Empty || request.ExpectedUpdatedAt == default)
                    return Problem(ApplicationDeploymentProblemCodes.InvalidRequest, 400);
                if (!request.Confirmed) return Problem(ApplicationDeploymentProblemCodes.ConfirmationRequired, 400);
                return Accepted(coordinator.Start(new DeploymentRequest(applicationId, DeploymentOperationKind.Reinstall,
                    RequestOwner: ObservationRequestAccess.For(http).Actor, RevisionId: request.RevisionId, ExpectedUpdatedAt: request.ExpectedUpdatedAt), Actor(http), Key(http)));
            }))
            .RequireAuthorization(ManagePolicy);

        // A DELETE request does not infer a complex parameter as a body, so the binding is explicit.
        group.MapDelete(ApplicationDeploymentApiRoutes.ApplicationPattern,
            (Guid applicationId, [Microsoft.AspNetCore.Mvc.FromBody] DeleteApplicationRequest request, HttpContext http,
                ApplicationDeploymentCoordinator coordinator) => Handle(() =>
            {
                if (BusinessRemovalScope.From(http.User) is not { } scope ||
                    ObservationRequestAccess.For(http).SubjectId != scope.UserId) return Results.Forbid();
                var operation = coordinator.Start(
                    new DeploymentRequest(applicationId, DeploymentOperationKind.Delete, DeletionScope: scope,
                        RequestOwner: ObservationRequestAccess.For(http).Actor,
                        DeleteVolumes: request.DeleteVolumes, ExpectedUpdatedAt: request.ExpectedUpdatedAt, DeleteConfirmed: request.Confirmed),
                    Actor(http), Key(http));
                return Accepted(operation);
            }))
            .RequireAuthorization(ManagePolicy);

        // --- Staging input -------------------------------------------------------------------
        group.MapPost(ApplicationDeploymentApiRoutes.UploadPattern,
            async (HttpContext http, ApplicationDeploymentStagingStore staging, ApplicationDeploymentOptions options, ILoggerFactory loggerFactory) => await HandleAsync(async () =>
            {
                var logger = loggerFactory.CreateLogger("ApplicationDeploymentUpload");
                logger.LogInformation("Application deployment archive upload received. ContentType={ContentType}, ContentLength={ContentLength}",
                    http.Request.ContentType, http.Request.ContentLength);
                if (!http.Request.HasFormContentType)
                {
                    logger.LogWarning("Application deployment archive upload rejected because the request is not multipart form data. ContentType={ContentType}",
                        http.Request.ContentType);
                    return Problem(ApplicationDeploymentProblemCodes.InvalidRequest, 415);
                }
                // Stream directly to staging: ReadFormAsync first buffers the entire archive into
                // a separate temp file and imposes unrelated form/Kestrel default size limits.
                var maximumRequestBytes = checked(options.MaximumArchiveBytes + 65536);
                if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
                    limit.MaxRequestBodySize = maximumRequestBytes;
                if (http.Request.ContentLength > maximumRequestBytes)
                    return Problem(ApplicationDeploymentProblemCodes.ArchiveTooLarge, 413);
                if (!MediaTypeHeaderValue.TryParse(http.Request.ContentType, out var mediaType))
                    return Problem(ApplicationDeploymentProblemCodes.InvalidRequest, 400);
                var boundary = HeaderUtilities.RemoveQuotes(mediaType.Boundary).Value;
                if (string.IsNullOrEmpty(boundary) || boundary.Length > 128)
                    return Problem(ApplicationDeploymentProblemCodes.InvalidRequest, 400);
                var reader = new MultipartReader(boundary, http.Request.Body);
                try
                {
                    var section = await reader.ReadNextSectionAsync(http.RequestAborted);
                    if (section is null || !ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition)
                        || HeaderUtilities.RemoveQuotes(disposition.Name).Value != "file")
                        return Problem(ApplicationDeploymentProblemCodes.ArchiveUnavailable, 400);
                    var fileName = HeaderUtilities.RemoveQuotes(disposition.FileNameStar.HasValue
                        ? disposition.FileNameStar : disposition.FileName).Value;
                    if (string.IsNullOrWhiteSpace(fileName)) return Problem(ApplicationDeploymentProblemCodes.ArchiveUnavailable, 400);
                    var staged = await StageAsync(http, staging, fileName, section.Body);
                    logger.LogInformation("Application deployment archive upload staged. ReferenceId={ReferenceId}, Bytes={Bytes}",
                        staged.ReferenceId, staged.Length);
                    return Results.Ok(staged);
                }
                catch (InvalidDataException)
                {
                    logger.LogWarning("Application deployment upload rejected: malformed multipart body.");
                    return Problem(ApplicationDeploymentProblemCodes.InvalidRequest, 400);
                }
                catch (BadHttpRequestException error)
                {
                    logger.LogWarning("Application deployment upload body rejected. Status={Status}", error.StatusCode);
                    return Problem(error.StatusCode == 413 ? ApplicationDeploymentProblemCodes.ArchiveTooLarge
                        : ApplicationDeploymentProblemCodes.InvalidRequest, error.StatusCode);
                }
            }))
            .RequireAuthorization(ManagePolicy)
            .DisableAntiforgery();

        group.MapPost(ApplicationDeploymentApiRoutes.FileReferencePattern,
            async (CreateDeploymentFileReferenceRequest request, HttpContext http, ApplicationDeploymentStagingStore staging, IFileService files) => await HandleAsync(async () =>
            {
                // Read the selected source under the authenticated OS user, then copy it into
                // deployment-owned staging. Background Docker work never retains a handle to a
                // user home or falls back to the Server service account.
                var source = files.OpenRead(request.Path);
                if (source is null) return Problem(ApplicationDeploymentProblemCodes.FileReferenceUnavailable, 404);
                await using var stream = source.Value.Stream;
                var staged = await StageAsync(http, staging, source.Value.FileName, stream);
                return Results.Ok(staged);
            }))
            .RequireAuthorization(ManagePolicy);

        return app;
    }

    private static async Task<DeploymentStagedFileDto> StageAsync(HttpContext http,
        ApplicationDeploymentStagingStore staging, string name, Stream stream)
    {
        var owner = ObservationRequestAccess.For(http).Actor;
        await RequireControlAsync(http);
        var staged = await staging.StageAsync(name, stream, owner, http.RequestAborted);
        try
        {
            await RequireControlAsync(http);
            return staged;
        }
        catch
        {
            staging.Discard(staged.ReferenceId, owner);
            throw;
        }
    }

    private static Task<IResult> Lifecycle(Guid applicationId, DeploymentOperationKind kind, ApplicationLifecycleRequest request,
        HttpContext http, ApplicationDeploymentCoordinator coordinator, ApplicationDeploymentManager manager) => HandleAsync(() =>
    {
        if (request.ExpectedUpdatedAt == default) return Task.FromResult(Problem(ApplicationDeploymentProblemCodes.InvalidRequest, 400));
        if (request.Force && !request.Confirmed) return Task.FromResult(Problem(ApplicationDeploymentProblemCodes.ConfirmationRequired, 400));
        _ = manager.Require(applicationId);
        var operation = coordinator.Start(new DeploymentRequest(applicationId, kind, Force: request.Force,
            RequestOwner: ObservationRequestAccess.For(http).Actor,
            ExpectedUpdatedAt: request.ExpectedUpdatedAt),
            Actor(http), Key(http));
        return Task.FromResult(Accepted(operation));
    });

    /// <summary>An idempotency key is mandatory for every action that can create a resource.</summary>
    private static string Key(HttpContext http) => http.Request.Headers["Idempotency-Key"].ToString();

    // Keep the account identity for build ownership and audit. A key reused outside
    // the original workspace must conflict, never allocate a second mutation.
    private static string RequestReference<T>(HttpContext http, T request) =>
        ApplicationDeploymentValidation.Reference(System.Text.Json.JsonSerializer.Serialize(
            new { Owner = ObservationRequestAccess.For(http).Actor, Request = request },
            RelaxKonOS.Protocol.Common.RelaxKonOsJsonOptions.Default));

    private static string Actor(HttpContext http) => ObservationRequestAccess.For(http).SubjectId.ToString("D");

    private static async Task RequireObservationAsync(HttpContext http)
    {
        if (!await ObservationRequestAccess.For(http).CurrentAsync())
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.PermissionDenied, 403);
    }

    // Check current control after any slow Engine inspection. A stale controller token can
    // retain read access, but must not cause a secret to be unprotected.
    private static Task<bool> CanManageAsync(HttpContext http) =>
        ObservationRequestAccess.For(http).DiscloseConfigurationAsync();

    private static async Task RequireRemovalScopeAsync(HttpContext http, BusinessRemovalScope scope)
    {
        await RequireControlAsync(http);
        if (BusinessRemovalScope.From(http.User) != scope)
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.PermissionDenied, 403);
    }

    internal static async Task RequireControlAsync(HttpContext http)
    {
        if (!await CanManageAsync(http))
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.PermissionDenied, 403);
        http.RequestAborted.ThrowIfCancellationRequested();
    }

    private static IResult Accepted(DeploymentOperationDto operation) =>
        Results.Accepted(ApplicationDeploymentApiRoutes.Operation(operation.OperationId), operation);

    private static IResult Handle(Func<IResult> action)
    {
        try { return action(); }
        catch (ApplicationDeploymentException error) { return Problem(error.ProblemCode, error.StatusCode); }
        catch (UnauthorizedAccessException) { return Results.Unauthorized(); }
    }

    private static async Task<IResult> HandleAsync(Func<Task<IResult>> action)
    {
        try { return await action(); }
        catch (ApplicationDeploymentException error) { return Problem(error.ProblemCode, error.StatusCode); }
        catch (UnauthorizedAccessException) { return Results.Unauthorized(); }
    }

    private static IResult Problem(string code, int status) => Results.Problem(statusCode: status, title: code,
        type: "https://relaxkonos.app/problems/" + code, extensions: new Dictionary<string, object?> { ["problemCode"] = code });
}
