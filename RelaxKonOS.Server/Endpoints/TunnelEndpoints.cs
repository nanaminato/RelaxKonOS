using RelaxKonOS.ServerModule.Tunnels;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Protocol.Tunnels;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Stateless;
using RelaxKonOS.Server.Runtimes;
using RelaxKonOS.Server.Secrets;
using RelaxKonOS.Server.Tunnels;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.ServerModule.Tunnels.Contracts;

namespace RelaxKonOS.Server.Endpoints;

/// <summary>Tunnel API. All mutations are server-authorized and all error payloads carry only stable problem codes.</summary>
public static class TunnelEndpoints
{
    private static readonly object AccessKey = new();
    private static WorkspaceRequestAccess Access(HttpContext http) => (WorkspaceRequestAccess)http.Items[AccessKey]!;

    private static async Task<bool> CanOperateFrpsAsync(HttpContext http, IHostElevationSessionStore grants) =>
        await Access(http).CurrentAsync() && (!OperatingSystem.IsWindows() ||
            grants.IsGranted(http.User, HostElevationCapability.FrpLifecycle, "frps"));

    public static IEndpointRouteBuilder MapTunnelEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup(TunnelApiRoutes.Tunnels).RequireAuthorization().WithTags("Tunnels").RequireHostFeature(ServerHostFeature.Tunnels);
        group.AddEndpointFilter(async (invocation, next) =>
        {
            var http = invocation.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            var principal = http.User;
            if (BusinessRemovalScope.From(principal) is not { } login) return Results.Unauthorized();
            var policy = http.GetEndpoint()?.Metadata.GetOrderedMetadata<IAuthorizeData>()
                .Select(item => item.Policy).SingleOrDefault(p => p is "TunnelsRead" or "TunnelsManage");
            if (policy is null) return Results.Forbid();
            var access = new WorkspaceRequestAccess(http, principal, login, policy);
            http.Items[AccessKey] = access;
            if (!await access.CurrentAsync()) return Results.Forbid();
            object? result;
            try { result = await next(invocation); }
            catch (TunnelAccessDeniedException) { return Results.Forbid(); }
            catch (SecretValidationException ex) when (ex.ProblemCode == "tunnel.secret_unavailable")
            {
                result = Problem(ex.ProblemCode, StatusCodes.Status503ServiceUnavailable);
            }
            if (!await access.CurrentAsync()) return Results.Forbid();
            // Control can change during an OS service query or while loading a list.
            var value = result is IValueHttpResult wrapped ? wrapped.Value : result;
            if (value is TunnelServerProfileDto { Token: not null }
                or ManagedFrpsConfigurationDto { Token: not null } or ManagedFrpsConfigurationDto { DashboardPassword: not null }
                || value is IEnumerable<TunnelServerProfileDto> profiles && profiles.Any(p => p.Token is not null))
            {
                if (!await CanReadSecretsAsync(http) || !access.Matches()) return Results.Forbid();
            }
            return result;
        });
        group.MapGet(TunnelApiRoutes.ProfilesPattern, async (HttpContext http, ITunnelService service, CancellationToken ct) =>
            await service.ListProfilesAsync(UserId(http.User), await CanReadSecretsAsync(http), ct)).RequireAuthorization("TunnelsRead");
        group.MapGet(TunnelApiRoutes.ProfilePattern, async (Guid profileId, ClaimsPrincipal user, ITunnelService service, CancellationToken ct) =>
            await service.GetProfileAsync(profileId, UserId(user), ct) is { } value ? Results.Ok(value) : Results.NotFound()).RequireAuthorization("TunnelsManage");
        group.MapPost(TunnelApiRoutes.ProfilesPattern, async (UpsertTunnelServerProfileRequest request, HttpContext http, ITunnelService service, CancellationToken ct) =>
            await HandleAsync(() => service.UpsertProfileAsync(null, request, UserId(http.User), Access(http).CurrentAsync, ct), created: true)).RequireAuthorization("TunnelsManage");
        group.MapPut(TunnelApiRoutes.ProfilePattern, async (Guid profileId, UpsertTunnelServerProfileRequest request, HttpContext http, ITunnelService service, CancellationToken ct) =>
            await HandleAsync(() => service.UpsertProfileAsync(profileId, request, UserId(http.User), Access(http).CurrentAsync, ct))).RequireAuthorization("TunnelsManage");
        // This dedicated write-only endpoint is the sole credential ingress. Its response never reflects the request body.
        group.MapPut(TunnelApiRoutes.ProfileSecretPattern, async (Guid profileId, SetTunnelProfileTokenRequest request, HttpContext http, ITunnelService service, CancellationToken ct) =>
        {
            try { await service.SetProfileTokenAsync(profileId, request, UserId(http.User), Access(http).CurrentAsync, ct); return Results.NoContent(); }
            catch (TunnelNotFoundException) { return Results.NotFound(); }
            catch (TunnelRevisionConflictException) { return Problem("tunnel.revision_conflict", StatusCodes.Status409Conflict); }
            catch (SecretValidationException ex) { return Problem(ex.ProblemCode, StatusCodes.Status400BadRequest); }
            catch (TunnelValidationException ex) { return Problem(ex.ProblemCode, StatusCodes.Status400BadRequest); }
        }).RequireAuthorization("TunnelsManage");
        group.MapGet(TunnelApiRoutes.ProfileLogsPattern, async (Guid profileId, ClaimsPrincipal user, ITunnelProvider provider, CancellationToken ct) =>
            await provider.GetLogsAsync(profileId, UserId(user), ct) is { } logs ? Results.Ok(logs) : Results.NotFound()).RequireAuthorization("TunnelsRead");

        // Provider list augments Desired State with the host-local frpc snapshot. Reading via
        // ITunnelService here would incorrectly label every running tunnel SavedNotApplied.
        group.MapGet(TunnelApiRoutes.CollectionPattern, (ClaimsPrincipal user, ITunnelProvider provider, CancellationToken ct) => provider.ListAsync(UserId(user), ct)).RequireAuthorization("TunnelsRead");
        group.MapGet(TunnelApiRoutes.TunnelPattern, async (Guid tunnelId, ClaimsPrincipal user, ITunnelService service, CancellationToken ct) =>
            await service.GetTunnelAsync(tunnelId, UserId(user), ct) is { } value ? Results.Ok(value) : Results.NotFound()).RequireAuthorization("TunnelsRead");
        group.MapPost(TunnelApiRoutes.CollectionPattern, async (UpsertTunnelDefinitionRequest request, HttpContext http, ITunnelService service, CancellationToken ct) =>
            await HandleAsync(() => service.UpsertTunnelAsync(null, request, UserId(http.User), Access(http).CurrentAsync, ct), created: true)).RequireAuthorization("TunnelsManage");
        group.MapPut(TunnelApiRoutes.TunnelPattern, async (Guid tunnelId, UpsertTunnelDefinitionRequest request, HttpContext http, ITunnelService service, CancellationToken ct) =>
            await HandleAsync(() => service.UpsertTunnelAsync(tunnelId, request, UserId(http.User), Access(http).CurrentAsync, ct))).RequireAuthorization("TunnelsManage");
        group.MapPost(TunnelApiRoutes.ApplyProfilePattern, (Guid profileId, HttpContext http, ITunnelProvider provider, ITunnelService service,
            IHostElevationSessionStore grants, CancellationToken ct) => ProfileLifecycleAsync(profileId, http, service, grants,
                authorize => provider.ApplyAsync(profileId, UserId(http.User), authorize, ct), Access(http).CurrentAsync, ct)).RequireAuthorization("TunnelsManage");
        group.MapPost(TunnelApiRoutes.StopProfilePattern, (Guid profileId, HttpContext http, ITunnelProvider provider, ITunnelService service,
            IHostElevationSessionStore grants, CancellationToken ct) => ProfileLifecycleAsync(profileId, http, service, grants,
                authorize => provider.StopAsync(profileId, UserId(http.User), authorize, ct), Access(http).CurrentAsync, ct)).RequireAuthorization("TunnelsManage");
        group.MapGet(TunnelApiRoutes.ManagedFrpsPattern, async (HttpContext http, IManagedFrpsService frps, CancellationToken ct) =>
            await frps.GetAsync(await CanReadSecretsAsync(http), ct)).RequireAuthorization("TunnelsRead");
        group.MapGet(TunnelApiRoutes.ManagedFrpsEditorPattern, (ClaimsPrincipal user, IManagedFrpsService frps, CancellationToken ct) => frps.GetForEditingAsync(UserId(user), ct)).RequireAuthorization("TunnelsManage");
        group.MapPut(TunnelApiRoutes.ManagedFrpsPattern, async (UpdateManagedFrpsConfigurationRequest request, HttpContext http, IManagedFrpsService frps, CancellationToken ct) =>
        {
            try { return Results.Ok(await frps.UpdateAsync(request, UserId(http.User), Access(http).CurrentAsync, ct)); }
            catch (ManagedFrpsValidationException ex) { return Problem(ex.ProblemCode, StatusCodes.Status400BadRequest); }
            catch (ManagedFrpsRevisionConflictException) { return Problem("tunnel.revision_conflict", StatusCodes.Status409Conflict); }
        }).RequireAuthorization("TunnelsManage");
        group.MapPost(TunnelApiRoutes.ManagedFrpsStartPattern, (HttpContext http, IManagedFrpsService frps, IHostElevationSessionStore grants, CancellationToken ct) =>
            FrpsLifecycleAsync(http, grants, () => frps.StartAsync(UserId(http.User), () => CanOperateFrpsAsync(http, grants), ct))).RequireAuthorization("TunnelsManage");
        group.MapPost(TunnelApiRoutes.ManagedFrpsStopPattern, (HttpContext http, IManagedFrpsService frps, IHostElevationSessionStore grants, CancellationToken ct) =>
            FrpsLifecycleAsync(http, grants, () => frps.StopAsync(UserId(http.User), () => CanOperateFrpsAsync(http, grants), ct))).RequireAuthorization("TunnelsManage");
        group.MapGet(TunnelApiRoutes.ManagedFrpsLogsPattern, (IManagedFrpsService frps, CancellationToken ct) => frps.GetLogsAsync(ct)).RequireAuthorization("TunnelsRead");
        group.MapGet(TunnelApiRoutes.ManagedFrpsAuditPattern, (ITunnelAudit audit, CancellationToken ct) => audit.ListFrpsAsync(ct)).RequireAuthorization("TunnelsRead");
        // Patterns registered on a route group must be relative to that group.  Using the
        // public, absolute client route here would duplicate the API prefix inside this group.
        // and make the advertised runtime API return 404.
        group.MapGet(TunnelApiRoutes.RuntimePattern, (IRuntimeManager runtime, CancellationToken ct) => runtime.GetManagedFrpcStatusAsync(ct)).RequireAuthorization("TunnelsRead");
        group.MapGet(TunnelApiRoutes.RuntimeDownloadPattern, async (string version, IRuntimeManager runtime, CancellationToken ct) =>
            await runtime.GetManagedFrpcDownloadAsync(version, ct) is { } download ? Results.Ok(download) : Results.NotFound()).RequireAuthorization("TunnelsRead");
        group.MapPost(TunnelApiRoutes.RuntimeDetectExternalPattern, (DetectExternalTunnelRuntimeRequest request, IRuntimeManager runtime, CancellationToken ct) => runtime.DetectExternalFrpcAsync(request.ExecutablePath, ct)).RequireAuthorization("TunnelsManage");
        return app;
    }

    private static async Task<bool> CanReadSecretsAsync(HttpContext http) =>
        (await http.RequestServices.GetRequiredService<IAuthorizationService>()
            .AuthorizeAsync(http.User, http, "TunnelsManage")).Succeeded;

    private static async Task<IResult> ProfileLifecycleAsync(Guid id, HttpContext http, ITunnelService service,
        IHostElevationSessionStore grants, Func<Func<TunnelRuntimeMode, Task<bool>>, Task<TunnelOperationResultDto>> operation,
        Func<Task<bool>> canOperate, CancellationToken ct)
    {
        var mode = await service.GetRuntimeModeAsync(id, UserId(http.User), ct);
        if (!await canOperate()) return Results.Forbid();
        if (mode is null) return Results.NotFound();
        bool Granted() => !OperatingSystem.IsWindows() || mode != TunnelRuntimeMode.Managed ||
            grants.IsGranted(http.User, HostElevationCapability.FrpLifecycle, id.ToString("D"));
        if (!Granted()) return Problem("elevation-required", 403);
        // A queued edit can change the owner-selected runtime before the provider gets its lock.
        async Task<bool> Authorize(TunnelRuntimeMode actual) => actual == mode && await canOperate() && Granted();
        try { return Results.Ok(await operation(Authorize)); }
        catch (TunnelRevisionConflictException) { return Problem("tunnel.revision_conflict", StatusCodes.Status409Conflict); }
    }

    private static async Task<IResult> FrpsLifecycleAsync(HttpContext http, IHostElevationSessionStore grants,
        Func<Task<TunnelOperationResultDto>> operation)
    {
        if (OperatingSystem.IsWindows() && !grants.IsGranted(http.User, HostElevationCapability.FrpLifecycle, "frps")) return Problem("elevation-required", 403);
        return Results.Ok(await operation());
    }

    private static async Task<IResult> HandleAsync<T>(Func<Task<T>> operation, bool created = false)
    {
        try { return created ? Results.Created("", await operation()) : Results.Ok(await operation()); }
        catch (TunnelNotFoundException) { return Results.NotFound(); }
        catch (TunnelRevisionConflictException) { return Problem("tunnel.revision_conflict", StatusCodes.Status409Conflict); }
        catch (TunnelValidationException ex) { return Problem(ex.ProblemCode, StatusCodes.Status400BadRequest); }
    }
    private static IResult Problem(string code, int status) => Results.Problem(statusCode: status, title: code, type: $"https://relaxkonos.app/problems/{code}", extensions: new Dictionary<string, object?> { ["problemCode"] = code });
    private static string UserId(ClaimsPrincipal user) => user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub") ?? throw new UnauthorizedAccessException();
}
