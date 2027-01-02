using RelaxKonOS.Server.Startup;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Storage;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.Proxy.Mihomo;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.ServerModule.Proxy.Contracts;

namespace RelaxKonOS.Server.Endpoints;

/// <summary>Proxy API: all controller interaction remains Server-side and dangerous work is queued in the host ledger.</summary>
public static partial class ProxyEndpoints
{
    public static IEndpointRouteBuilder MapProxyEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapProxyObservationEndpoints();
        app.MapProxyRuntimeReads();
        app.MapProxySettingsUpdateEndpoint();
        app.MapProxyLifecycleEndpoint();
        app.MapTunOperationEndpoints();
        app.MapProxyRecordEndpoints();
        app.MapSubscriptionRecoveryEndpoints();
        app.MapSubscriptionRemovalEndpoints();
        app.MapSubscriptionOperationEndpoints();
        app.MapProxyProfileRemovalEndpoints();
        app.MapProxyProfilePublicationEndpoints();

        app.MapProxyControllerCommands();
        return app;
    }

    internal static void MapProxyControllerCommands(this IEndpointRouteBuilder app)
    {
        app.MapPut(Route(ProxyApiRoutes.GroupSelectionPattern), (string groupName, SelectProxyGroupRequest request, HttpContext context,
            ModuleResidencyCoordinator coordinator) => ExecuteControllerMutationAsync(context, coordinator, "group.select",
                (controller, check, ct) => controller.SelectGroupAsync(groupName, request.Proxy, check, ct)))
            .RequireAuthorization("ProxyManage").WithTags("Proxy");
        app.MapPut(ProxyApiRoutes.Routing, (ProxyRoutingModeDto request, HttpContext context, ModuleResidencyCoordinator coordinator) =>
            ExecuteControllerMutationAsync(context, coordinator, "routing.mode.set", (controller, check, ct) => controller.SetRoutingModeAsync(request.Mode, check, ct)))
            .RequireAuthorization("ProxyManage").WithTags("Proxy");
        app.MapPost(Route(ProxyApiRoutes.GroupProxyDelayPattern), (string proxyName, TestProxyDelayRequest request, HttpContext context,
            ModuleResidencyCoordinator coordinator) => WithVerifiedProxyAccessAsync(context, coordinator, async (access, services, ct) =>
            {
                var controller = services.GetRequiredService<IMihomoControllerClient>();
                var delay = await controller.TestProxyDelayAsync(proxyName, request.Url, request.TimeoutMilliseconds, access.CurrentAsync, ct);
                await services.GetRequiredService<ProxyAuditStore>().RecordAsync(access.Login.UserId.ToString("D"), "group.proxy.delay",
                    string.IsNullOrEmpty(delay.ProblemCode) ? "succeeded" : "failed", delay.ProblemCode, CancellationToken.None);
                if (delay.ProblemCode == ProxyProblemCodes.PermissionDenied) return Results.Forbid();
                return string.IsNullOrEmpty(delay.ProblemCode) ? Results.Ok(delay) : Problem(delay.ProblemCode, StatusCodes.Status400BadRequest);
            }, manage: true)).RequireAuthorization("ProxyManage").WithTags("Proxy");
        app.MapDelete(Route(ProxyApiRoutes.ConnectionPattern), (string connectionId, HttpContext context, ModuleResidencyCoordinator coordinator) =>
            ExecuteControllerMutationAsync(context, coordinator, "connection.close", (controller, check, ct) => controller.CloseConnectionAsync(connectionId, check, ct)))
            .RequireAuthorization("ProxyManage").WithTags("Proxy");
    }

    private static Task ExecuteControllerMutationAsync(HttpContext context, ModuleResidencyCoordinator coordinator, string action,
        Func<IMihomoControllerClient, Func<Task<bool>>, CancellationToken, Task<string?>> mutate) =>
        WithVerifiedProxyAccessAsync(context, coordinator, async (access, services, ct) =>
        {
            var problem = await mutate(services.GetRequiredService<IMihomoControllerClient>(), access.CurrentAsync, ct);
            await services.GetRequiredService<ProxyAuditStore>().RecordAsync(access.Login.UserId.ToString("D"), action,
                string.IsNullOrEmpty(problem) ? "succeeded" : "failed", problem, CancellationToken.None);
            if (problem == ProxyProblemCodes.PermissionDenied) return Results.Forbid();
            return string.IsNullOrEmpty(problem) ? Results.NoContent() : Problem(problem, StatusCodes.Status400BadRequest);
        }, manage: true);

    internal static void MapProxyLifecycleEndpoint(this IEndpointRouteBuilder app)
    {
        app.MapPost(ProxyApiRoutes.Lifecycle, (string action, HttpContext context, ProxyLifecycleOperations operations, CancellationToken ct) =>
        {
            if (!Enum.TryParse<ProxyLifecycleAction>(action, true, out var parsed) || !Enum.IsDefined(parsed))
                return Task.FromResult<IResult>(Problem(ProxyProblemCodes.NotSupported, StatusCodes.Status400BadRequest));
            return QueueValueAsync(context, "ProxyManage", (key, login, check, token) =>
                operations.EnqueueLifecycleAsync(key, parsed, login.UserId, login.WorkspaceId, check, token), ct);
        }).RequireAuthorization("ProxyManage").WithTags("Proxy");
    }

    internal static void MapTunOperationEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapProxyTunStatus();
        app.MapTunQueueEndpoints();
        app.MapProxyOperationReadEndpoint();
    }

    internal static void MapProxyTunStatus(this IEndpointRouteBuilder app)
    {
        app.MapGet(ProxyApiRoutes.Tun, (HttpContext context, ModuleResidencyCoordinator coordinator) =>
            WithVerifiedProxyAccessAsync(context, coordinator, static async (_, services, ct) =>
                Results.Ok(await services.GetRequiredService<IProxyTunSafetyService>().GetStatusAsync(ct))))
            .RequireAuthorization("ProxyRead").WithTags("Proxy").Produces<ProxyRecoveryStatusDto>();
    }

    internal static void MapTunQueueEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost(ProxyApiRoutes.TunEnable, (ProxyTunRequest request, HttpContext context, ProxyLifecycleOperations operations, CancellationToken ct) =>
        {
            var address = context.Connection.RemoteIpAddress;
            return QueueValueAsync(context, "ProxyDangerous", (key, login, check, token) =>
                operations.EnqueueTunAsync(key, ProxyTunOperation.Enable, request.ProfileId, address, login.UserId, login.WorkspaceId, check, token), ct);
        }).RequireAuthorization("ProxyDangerous").WithTags("Proxy");
        app.MapPost(ProxyApiRoutes.TunDisable, (HttpContext context, ProxyLifecycleOperations operations, CancellationToken ct) =>
            QueueValueAsync(context, "ProxyDangerous", (key, login, check, token) =>
                operations.EnqueueTunAsync(key, ProxyTunOperation.Disable, Guid.Empty, null, login.UserId, login.WorkspaceId, check, token), ct))
            .RequireAuthorization("ProxyDangerous").WithTags("Proxy");
        app.MapPost(ProxyApiRoutes.TunEmergencyDisable, (HttpContext context, ProxyLifecycleOperations operations, CancellationToken ct) =>
            QueueValueAsync(context, "ProxyDangerous", (key, login, check, token) =>
                operations.EnqueueTunAsync(key, ProxyTunOperation.EmergencyDisable, Guid.Empty, null, login.UserId, login.WorkspaceId, check, token), ct))
            .RequireAuthorization("ProxyDangerous").WithTags("Proxy");
    }

    internal static void MapProxyOperationReadEndpoint(this IEndpointRouteBuilder app)
    {
        app.MapGet(Route(ProxyApiRoutes.OperationsPattern), (Guid operationId, HttpContext context, IResidentModuleWorkLeaseSource leases) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var principal = context.User;
            if (BusinessRemovalScope.From(principal) is not { } login)
                return Results.Unauthorized().ExecuteAsync(context);
            var access = new WorkspaceRequestAccess(context, principal, login, "ProxyRead");
            return ExecuteScopedAsync(context, leases, async (services, ct) =>
            {
                if (!await access.CurrentAsync()) return Results.Forbid();
                var item = await services.GetRequiredService<ProxyOperationStore>().GetAsync(operationId, ct);
                return await access.CurrentAsync() ? Results.Json(item) : Results.Forbid();
            });
        })
            .RequireAuthorization("ProxyRead").WithTags("Proxy").Produces<ProxyOperationDto>();
    }

    internal static void MapProxySettingsUpdateEndpoint(this IEndpointRouteBuilder app)
    {
        app.MapPut(ProxyApiRoutes.Settings, (UpdateProxySettingsRequest request, HttpContext context, ModuleResidencyCoordinator coordinator) =>
            WithProxyControlAsync(context, coordinator, async (access, services, ct) =>
            {
                var problem = await services.GetRequiredService<IProxySettingsWriter>().UpdateAsync(request, access.CurrentAsync, ct);
                await services.GetRequiredService<ProxyAuditStore>().RecordAsync(access.Login.UserId.ToString("D"), "settings.update",
                    string.IsNullOrEmpty(problem) ? "succeeded" : "failed", problem, CancellationToken.None);
                if (problem == ProxyProblemCodes.PermissionDenied || !await access.CurrentAsync()) return Results.Forbid();
                return string.IsNullOrEmpty(problem) ? Results.NoContent() : Problem(problem, StatusCodes.Status400BadRequest);
            })).RequireAuthorization("ProxyManage").WithTags("Proxy");
    }

    internal static void MapProxyRuntimeReads(this IEndpointRouteBuilder app)
    {
        app.MapGet(ProxyApiRoutes.Settings, (HttpContext context, IProxySettingsReader settings) =>
            ReadCoreProxyDataAsync(context, async ct => Results.Ok(await settings.GetAsync(ct))))
            .RequireAuthorization("ProxyRead").WithTags("Proxy");
        app.MapPost(ProxyApiRoutes.RuntimeExternalDetection, (ProxyRuntimeRequest request, HttpContext context, ModuleResidencyCoordinator coordinator) =>
            WithVerifiedProxyAccessAsync(context, coordinator, async (_, services, ct) =>
            {
                if (string.IsNullOrWhiteSpace(request.ExternalPath))
                    return Problem(ProxyProblemCodes.ExternalRuntimeInvalid, StatusCodes.Status400BadRequest);
                var result = await services.GetRequiredService<MihomoExternalVersionProbe>().DetectAsync(request.EngineId, request.ExternalPath, ct);
                return result.ProblemCode == ProxyProblemCodes.RecoveryRequired
                    ? Problem(result.ProblemCode, StatusCodes.Status503ServiceUnavailable) : Results.Ok(result);
            }, manage: true))
            .RequireAuthorization("ProxyManage").WithTags("Proxy");
        app.MapGet(ProxyApiRoutes.RuntimeReleases, (HttpContext context, MihomoRuntimeManifest manifest) =>
            ReadCoreProxyDataAsync(context, _ => Task.FromResult<IResult>(Results.Ok(manifest.Available()))))
            .RequireAuthorization("ProxyRead").WithTags("Proxy");

        app.MapGet(ProxyApiRoutes.Recovery, (HttpContext context, ModuleResidencyCoordinator coordinator) =>
            WithVerifiedProxyAccessAsync(context, coordinator, static async (_, services, ct) =>
                Results.Ok(await services.GetRequiredService<IProxyRecoveryService>().GetStatusAsync(ct))))
            .RequireAuthorization("ProxyRead").WithTags("Proxy").Produces<ProxyRecoveryStatusDto>();
    }

    // Settings and the release manifest remain readable without loading the Proxy module.
    private static async Task<IResult> ReadCoreProxyDataAsync(HttpContext context,
        Func<CancellationToken, Task<IResult>> read)
    {
        context.Response.Headers.CacheControl = "no-store";
        var principal = context.User;
        if (BusinessRemovalScope.From(principal) is not { } login) return Results.Unauthorized();
        var access = new WorkspaceRequestAccess(context, principal, login, "ProxyRead");
        if (!await access.CurrentAsync()) return Results.Forbid();
        var result = await read(context.RequestAborted);
        return await access.CurrentAsync() ? result : Results.Forbid();
    }

    internal static void MapProxyRecordEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(ProxyApiRoutes.Profiles, (HttpContext context, ModuleResidencyCoordinator coordinator) =>
            WithVerifiedProxyAccessAsync(context, coordinator, async (_, services, ct) =>
                Results.Ok(await services.GetRequiredService<IProxyProfileService>().ListAsync(ct))))
            .RequireAuthorization("ProxyRead").WithTags("Proxy");
        app.MapGet(ProxyApiRoutes.Subscriptions, (HttpContext context, ModuleResidencyCoordinator coordinator) =>
            WithVerifiedProxyAccessAsync(context, coordinator, async (_, services, ct) =>
                Results.Ok(await services.GetRequiredService<IProxySubscriptionService>().ListAsync(ct))))
            .RequireAuthorization("ProxyRead").WithTags("Proxy");
        app.MapGet(ProxyApiRoutes.SubscriptionDownloadOptions, (HttpContext context, ModuleResidencyCoordinator coordinator) =>
            WithVerifiedProxyAccessAsync(context, coordinator, async (_, services, ct) =>
                Results.Ok(await services.GetRequiredService<IProxySubscriptionService>().GetDownloadOptionsAsync(ct)), manage: true))
            .RequireAuthorization("ProxyManage").WithTags("Proxy");
        app.MapPost(ProxyApiRoutes.Subscriptions, (ImportProxySubscriptionRequest request, HttpContext context, ModuleResidencyCoordinator coordinator) =>
            WithVerifiedProxyAccessAsync(context, coordinator, async (access, services, ct) =>
            {
                var service = services.GetRequiredService<IProxySubscriptionService>();
                var audit = services.GetRequiredService<ProxyAuditStore>();
                var actor = access.Login.UserId.ToString("D");
                try
                {
                    var subscription = await service.ImportAsync(request, access.CurrentAsync, ct);
                    await audit.RecordAsync(actor, "subscription.import", "succeeded", null, CancellationToken.None);
                    return Results.Created(ProxyApiRoutes.Subscriptions + "/" + subscription.Id, subscription);
                }
                catch (ProxySubscriptionException error)
                {
                    await audit.RecordAsync(actor, "subscription.import", "failed", error.ProblemCode, ct);
                    if (error.ProblemCode == ProxyProblemCodes.PermissionDenied) return Results.Forbid();
                    return Problem(error.ProblemCode, StatusCodes.Status400BadRequest);
                }
            }, manage: true)).RequireAuthorization("ProxyManage").WithTags("Proxy");
        app.MapGet(Route(ProxyApiRoutes.SubscriptionContentPattern), (Guid subscriptionId, HttpContext context, ModuleResidencyCoordinator coordinator) =>
            WithVerifiedProxyAccessAsync(context, coordinator, async (access, services, ct) =>
            {
                var service = services.GetRequiredService<IProxySubscriptionService>();
                var audit = services.GetRequiredService<ProxyAuditStore>();
                var actor = access.Login.UserId.ToString("D");
                try
                {
                    var content = await service.GetContentAsync(subscriptionId, ct);
                    await audit.RecordAsync(actor, "subscription.content.read", content is null ? "failed" : "succeeded",
                        content is null ? ProxyProblemCodes.SubscriptionInvalid : null, ct);
                    return content is null ? Problem(ProxyProblemCodes.SubscriptionInvalid, StatusCodes.Status404NotFound) : Results.Ok(content);
                }
                catch (ProxySubscriptionException error)
                {
                    await audit.RecordAsync(actor, "subscription.content.read", "failed", error.ProblemCode, ct);
                    if (error.ProblemCode == ProxyProblemCodes.PermissionDenied) return Results.Forbid();
                    return Problem(error.ProblemCode, StatusCodes.Status400BadRequest);
                }
            }, manage: true)).RequireAuthorization("ProxyManage").WithTags("Proxy");
        app.MapGet(Route(ProxyApiRoutes.ProfilePattern), (Guid profileId, HttpContext context, ModuleResidencyCoordinator coordinator) =>
            WithVerifiedProxyAccessAsync(context, coordinator, async (access, services, ct) =>
                await services.GetRequiredService<IProxyProfileService>().GetAsync(profileId, ct) is { } profile
                    ? Results.Ok(profile) : Results.NotFound()))
            .RequireAuthorization("ProxyRead").WithTags("Proxy");
        app.MapPost(ProxyApiRoutes.Profiles, (UpsertProxyProfileRequest request, HttpContext context, ModuleResidencyCoordinator coordinator) =>
            SaveProfileAsync(context, coordinator, null, request))
            .RequireAuthorization("ProxyManage").WithTags("Proxy");
        app.MapPut(Route(ProxyApiRoutes.ProfilePattern), (Guid profileId, UpsertProxyProfileRequest request, HttpContext context,
            ModuleResidencyCoordinator coordinator) => SaveProfileAsync(context, coordinator, profileId, request))
            .RequireAuthorization("ProxyManage").WithTags("Proxy");
    }

    internal static void MapProxyProfilePublicationEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost(Route(ProxyApiRoutes.ProfileActivatePattern), (Guid profileId, HttpContext context, ModuleResidencyCoordinator coordinator) =>
            WithProxyControlAsync(context, coordinator, async (access, services, ct) =>
            {
                var problem = await services.GetRequiredService<IProxyConfigurationTransactionService>().ActivateStoredAsync(profileId, access.CurrentAsync, ct);
                await services.GetRequiredService<ProxyAuditStore>().RecordAsync(access.Login.UserId.ToString("D"), "profile.activate",
                    string.IsNullOrEmpty(problem) ? "succeeded" : "failed", problem, CancellationToken.None);
                if (problem == ProxyProblemCodes.PermissionDenied || !await access.CurrentAsync()) return Results.Forbid();
                if (!string.IsNullOrEmpty(problem)) return Problem(problem, StatusCodes.Status400BadRequest);
                var profile = await services.GetRequiredService<IProxyProfileRepository>().GetAsync(profileId, ct);
                return await access.CurrentAsync() ? Results.Ok(profile) : Results.Forbid();
            })).RequireAuthorization("ProxyManage").WithTags("Proxy");
        app.MapPost(Route(ProxyApiRoutes.ProfileConfigurationApplyPattern), (Guid profileId, ApplyProxyConfigurationRequest request,
            HttpContext context, ModuleResidencyCoordinator coordinator) => WithProxyControlAsync(context, coordinator, async (access, services, ct) =>
            {
                var problem = await services.GetRequiredService<IProxyConfigurationTransactionService>().ApplyAsync(profileId, request.Yaml, access.CurrentAsync, ct);
                await services.GetRequiredService<ProxyAuditStore>().RecordAsync(access.Login.UserId.ToString("D"), "profile.configuration.apply",
                    string.IsNullOrEmpty(problem) ? "succeeded" : "failed", problem, CancellationToken.None);
                if (problem == ProxyProblemCodes.PermissionDenied || !await access.CurrentAsync()) return Results.Forbid();
                return string.IsNullOrEmpty(problem) ? Results.NoContent() : Problem(problem, StatusCodes.Status400BadRequest);
            })).RequireAuthorization("ProxyManage").WithTags("Proxy");
    }

    internal static void MapProxyObservationEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(ProxyApiRoutes.Runtime, (HttpContext context, ModuleResidencyCoordinator coordinator) => WithVerifiedProxyAccessAsync(context, coordinator,
            static async (_, services, ct) => Results.Ok((await ProxyReadSampler<MihomoRuntimeObservation>.ReadAsync(services, ct)).Runtime)))
            .RequireAuthorization("ProxyRead").WithTags("Proxy").Produces<ProxyRuntimeDto>();
        app.MapGet(ProxyApiRoutes.Groups, (HttpContext context, ModuleResidencyCoordinator coordinator) => WithVerifiedProxyAccessAsync(context, coordinator,
            static async (_, services, ct) => Results.Ok(await MihomoProxyGroupOrder.ReadGroupsAsync(
                services.GetRequiredService<IMihomoControllerClient>(), services.GetRequiredService<IProxyPlatformPaths>(), ct))))
            .RequireAuthorization("ProxyRead").WithTags("Proxy").Produces<ProxyGroupDto[]>();
        app.MapGet(ProxyApiRoutes.ControllerConfiguration, (HttpContext context, ModuleResidencyCoordinator coordinator) => WithVerifiedProxyAccessAsync(context, coordinator,
            static async (_, services, ct) => Results.Ok(await services.GetRequiredService<IMihomoControllerClient>().GetControllerConfigurationAsync(ct))))
            .RequireAuthorization("ProxyRead").WithTags("Proxy").Produces<ProxyControllerConfigurationDto>();
        app.MapGet(ProxyApiRoutes.Overview, (HttpContext context, ModuleResidencyCoordinator coordinator) => WithVerifiedProxyAccessAsync(context, coordinator,
            static async (_, services, ct) => Results.Ok(await ProxyReadSampler<ProxyOverviewDto>.ReadAsync(services, ct))))
            .RequireAuthorization("ProxyRead").WithTags("Proxy").Produces<ProxyOverviewDto>();
        app.MapGet(ProxyApiRoutes.Connections, (HttpContext context, ModuleResidencyCoordinator coordinator) => WithVerifiedProxyAccessAsync(context, coordinator, static async (_, services, ct) =>
        {
            var result = await ProxyReadSampler<ControllerResult<IReadOnlyList<ProxyConnectionDto>>>.ReadAsync(services, ct);
            return result.Succeeded ? Results.Ok(result.Value) : Problem(result.ProblemCode, StatusCodes.Status503ServiceUnavailable);
        })).RequireAuthorization("ProxyRead").WithTags("Proxy");
        app.MapGet(ProxyApiRoutes.Traffic, (HttpContext context, ModuleResidencyCoordinator coordinator) =>
            WithVerifiedProxyAccessAsync(context, coordinator, static async (_, services, ct) =>
                Results.Ok(await ProxyReadSampler<ProxyTrafficDto>.ReadAsync(services, ct))))
            .RequireAuthorization("ProxyRead").WithTags("Proxy").Produces<ProxyTrafficDto>();
        app.MapGet(ProxyApiRoutes.Logs, (int? limit, HttpContext context, ModuleResidencyCoordinator coordinator) =>
            WithVerifiedProxyAccessAsync(context, coordinator, async (_, services, ct) =>
                Results.Ok(await MihomoLogReader.ReadAsync(services.GetRequiredService<IMihomoControllerClient>(),
                    services.GetRequiredService<IProxyDiagnosticLogStore>(), limit ?? 100, ct))))
            .RequireAuthorization("ProxyRead").WithTags("Proxy").Produces<ProxyLogEntryDto[]>();
    }

    private static Task ExecuteScopedAsync(HttpContext context, IResidentModuleWorkLeaseSource leases,
        Func<IServiceProvider, CancellationToken, Task<IResult>> observe) =>
        ResidentScopedResponse.ExecuteAsync(context, leases, RelaxKonOS.Server.Startup.ServerModules.ProxyId, observe);

    private static async Task<IResult> QueueValueAsync(HttpContext context, string policy,
        Func<string, BusinessRemovalScope, Func<Task<bool>>, CancellationToken, Task<ProxyOperationDto>> enqueue,
        CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        var principal = context.User;
        if (BusinessRemovalScope.From(principal) is not { } login) return Results.Unauthorized();
        var access = new WorkspaceRequestAccess(context, principal, login, policy);
        if (!access.Matches()) return Results.Forbid();
        var key = context.Request.Headers["Idempotency-Key"].ToString();
        try
        {
            var item = await enqueue(key, login, access.CurrentAsync, ct);
            return new ResidentOperationResult(RelaxKonOS.Server.Startup.ServerModules.ProxyId, Results.Accepted(
                ProxyApiRoutes.Proxy + "/operations/" + item.OperationId, new ProxyOperationAcceptedDto(item.OperationId)),
                access.CurrentAsync);
        }
        catch (ProxyOperationValidationException error)
        {
            if (error.ProblemCode == ProxyProblemCodes.PermissionDenied) return Results.Forbid();
            return Problem(error.ProblemCode, error.ProblemCode == ProxyProblemCodes.IdempotencyConflict ? 409 : 400);
        }
    }

    internal static void MapSubscriptionRecoveryEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost(Route(ProxyApiRoutes.SubscriptionBackupPattern), (Guid subscriptionId, HttpContext context,
            ModuleResidencyCoordinator coordinator) => SubscriptionRecoveryAsync(context, coordinator, subscriptionId, null))
            .RequireAuthorization("ProxyManage").WithTags("Proxy");
        app.MapPost(ProxyApiRoutes.SubscriptionRestore, (RestoreProxySubscriptionRequest request, HttpContext context,
            ModuleResidencyCoordinator coordinator) => SubscriptionRecoveryAsync(context, coordinator, null, request))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(65536))
            .RequireAuthorization("ProxyManage").WithTags("Proxy");
    }

    private static Task WithProxyControlAsync(HttpContext context, ModuleResidencyCoordinator coordinator,
        Func<WorkspaceRequestAccess, IServiceProvider, CancellationToken, Task<IResult>> execute) =>
        ProxyRequestAccess.RunAsync(context, coordinator, "ProxyManage", execute);

    private static Task SubscriptionRecoveryAsync(HttpContext context, ModuleResidencyCoordinator coordinator,
        Guid? subscriptionId, RestoreProxySubscriptionRequest? request) =>
        WithProxyControlAsync(context, coordinator, async (access, services, ct) =>
        {
            var userId = access.Login.UserId;
            var actor = userId.ToString("D");
            var action = subscriptionId.HasValue ? "subscription.backup" : "subscription.restore";
            var audit = services.GetRequiredService<ProxyAuditStore>();
            async Task<bool> Record(string result, string? problem, CancellationToken token)
            {
                try
                {
                    await audit.RecordAsync(actor, action, result, problem, token);
                    return true;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    return false;
                }
            }
            // Never commit an import when the audit sink is already unavailable.
            // A later audit failure cannot turn a committed subscription into a retryable import.
            if (!await Record("started", null, ct))
                return Problem(ProxyProblemCodes.SubscriptionAuditUnavailable, 503);
            try
            {
                using var scope = BusinessRecovery.Open(context.RequestServices.GetRequiredService<IConfiguration>(),
                    context.RequestServices.GetRequiredService<IUserRepository>().FindById(userId));
                var recovery = services.GetService<ProxySubscriptionRecovery>();
                if (scope is null || recovery is null)
                    throw new ProxySubscriptionException(ProxyProblemCodes.SubscriptionRecoveryUnavailable);
                async Task RequireCurrent()
                {
                    if (!await access.CurrentAsync())
                        throw new ProxySubscriptionException(ProxyProblemCodes.PermissionDenied);
                    if (!scope.StillBound(context.RequestServices.GetRequiredService<IConfiguration>(),
                            context.RequestServices.GetRequiredService<IUserRepository>().FindById(userId)))
                        throw new ProxySubscriptionException(ProxyProblemCodes.SubscriptionRecoveryUnavailable);
                    ct.ThrowIfCancellationRequested();
                    if (!access.Matches()) throw new ProxySubscriptionException(ProxyProblemCodes.PermissionDenied);
                }
                IResult result;
                if (subscriptionId is { } id)
                {
                    var backup = await recovery.ExportAsync(id, scope, ct);
                    if (backup is null)
                    {
                        if (!await Record("failed", ProxyProblemCodes.SubscriptionInvalid, ct))
                            return Problem(ProxyProblemCodes.SubscriptionAuditUnavailable, 503);
                        return Results.NotFound();
                    }
                    await RequireCurrent();
                    result = Results.Ok(backup);
                }
                else
                {
                    var subscription = await recovery.RestoreAsync(request!, scope, RequireCurrent, ct);
                    result = Results.Created(ProxyApiRoutes.Subscriptions + "/" + subscription.Id, subscription);
                }
                if (!await Record("succeeded", null, CancellationToken.None))
                    return Problem(subscriptionId.HasValue
                        ? ProxyProblemCodes.SubscriptionAuditUnavailable
                        : ProxyProblemCodes.SubscriptionRestoreAuditIncomplete, 503);
                // Audit I/O can outlive control. Never send a bundle or a committed
                // subscription DTO to a replacement caller, or retry a committed import.
                if (!await access.CurrentAsync()) return Results.Forbid();
                if (subscriptionId.HasValue && !scope.StillBound(context.RequestServices.GetRequiredService<IConfiguration>(),
                        context.RequestServices.GetRequiredService<IUserRepository>().FindById(userId)))
                    return Problem(ProxyProblemCodes.SubscriptionRecoveryUnavailable, 409);
                ct.ThrowIfCancellationRequested();
                return access.Matches() ? result : Results.Forbid();
            }
            catch (ProxySubscriptionException error)
            {
                if (!await Record("failed", error.ProblemCode, ct))
                    return Problem(ProxyProblemCodes.SubscriptionAuditUnavailable, 503);
                if (error.ProblemCode == ProxyProblemCodes.PermissionDenied) return Results.Forbid();
                return Problem(error.ProblemCode, error.ProblemCode == ProxyProblemCodes.SubscriptionInvalid ? 400 : 409);
            }
        });

    internal static void MapSubscriptionOperationEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost(ProxyApiRoutes.SubscriptionsRefresh, (HttpContext context, ProxySubscriptionOperations operations, CancellationToken ct) =>
            QueueSubscriptionAsync(context, operations, ProxySubscriptionOperation.RefreshAll, Guid.Empty, ct))
            .RequireAuthorization("ProxyManage").WithTags("Proxy");
        app.MapPost(Route(ProxyApiRoutes.SubscriptionRefreshPattern), (Guid subscriptionId, HttpContext context, ProxySubscriptionOperations operations, CancellationToken ct) =>
            QueueSubscriptionAsync(context, operations, ProxySubscriptionOperation.Refresh, subscriptionId, ct))
            .RequireAuthorization("ProxyManage").WithTags("Proxy");
        app.MapPost(Route(ProxyApiRoutes.SubscriptionActivatePattern), (Guid subscriptionId, HttpContext context, ProxySubscriptionOperations operations, CancellationToken ct) =>
            QueueSubscriptionAsync(context, operations, ProxySubscriptionOperation.Activate, subscriptionId, ct))
            .RequireAuthorization("ProxyManage").WithTags("Proxy");
    }

    private static Task<IResult> QueueSubscriptionAsync(HttpContext context, ProxySubscriptionOperations operations,
        ProxySubscriptionOperation operation, Guid id, CancellationToken ct) =>
        QueueValueAsync(context, "ProxyManage", (key, login, check, token) =>
            operations.EnqueueAsync(key, operation, id, login.UserId, login.WorkspaceId, check, token), ct);

    private static string Route(string pattern) => ProxyApiRoutes.Proxy + pattern;
    private static Task SaveProfileAsync(HttpContext context, ModuleResidencyCoordinator coordinator, Guid? id,
        UpsertProxyProfileRequest request) =>
        WithVerifiedProxyAccessAsync(context, coordinator, async (access, services, ct) =>
        {
            var audit = services.GetRequiredService<ProxyAuditStore>();
            var actor = access.Login.UserId.ToString("D");
            var action = id.HasValue ? "profile.update" : "profile.create";
            try
            {
                var profile = await services.GetRequiredService<IProxyProfileRepository>().UpsertAsync(id,
                    request.Name, request.EngineId, request.ExpectedRevision, access.CurrentAsync, ct);
                await audit.RecordAsync(actor, action, "succeeded", null, CancellationToken.None);
                return id.HasValue ? Results.Ok(profile) : Results.Created(ProxyApiRoutes.Profiles + "/" + profile.Id, profile);
            }
            catch (ProxyProfileValidationException error)
            {
                await audit.RecordAsync(actor, action, "failed", error.ProblemCode, CancellationToken.None);
                if (error.ProblemCode == ProxyProblemCodes.PermissionDenied) return Results.Forbid();
                return Problem(error.ProblemCode, error.ProblemCode == ProxyProblemCodes.ProfileRevisionConflict ? 409 : 400);
            }
        }, manage: true);

    private static Task WithVerifiedProxyAccessAsync(HttpContext context, ModuleResidencyCoordinator coordinator,
        Func<WorkspaceRequestAccess, IServiceProvider, CancellationToken, Task<IResult>> execute, bool manage = false) =>
        ProxyRequestAccess.RunVerifiedAsync(context, coordinator, manage ? "ProxyManage" : "ProxyRead", execute);

    private static IResult Problem(string code, int status) => Results.Problem(statusCode: status, title: code, detail: code,
        type: "https://relaxkonos.app/problems/" + code, extensions: new Dictionary<string, object?> { ["problemCode"] = code });
}
