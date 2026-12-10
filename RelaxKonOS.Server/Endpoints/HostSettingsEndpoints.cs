using RelaxKonOS.Protocol.Settings;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Server.Settings;
using RelaxKonOS.Protocol.Privileged;

namespace RelaxKonOS.Server.Endpoints;

public static class HostSettingsEndpoints
{
    public static IEndpointRouteBuilder MapHostSettingsEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet(SettingsApiRoutes.Catalog, (HttpContext http, SettingsCatalog catalog) => Results.Ok(catalog.Read(http.User))).RequireAuthorization();
        app.MapGet(SettingsApiRoutes.Network, async (HttpContext http, HostNetworkService network) =>
            await ExecuteAsync(async () => { http.Response.Headers.CacheControl = "no-store"; return Results.Ok(await network.ReadAsync(http.RequestAborted)); })).RequireAuthorization();
        app.MapPost(SettingsApiRoutes.NetworkApply, async (HostNetworkApplyRequest request, HttpContext http, HostNetworkService network) =>
            await ExecuteAsync(async () => Results.Ok(await network.ApplyAsync(http.User, request, http.RequestAborted)))).RequireAuthorization();
        app.MapPost(SettingsApiRoutes.NetworkConfirm, async (HostNetworkConfirmRequest request, HttpContext http, HostNetworkService network) =>
            await ExecuteAsync(async () => Results.Ok(await network.ConfirmAsync(http.User, request.OperationId, http.RequestAborted)))).RequireAuthorization();
        app.MapGet(SettingsApiRoutes.EnvironmentTarget, async (string scope, HttpContext http, IHostEnvironmentService environment) =>
            await ExecuteAsync(() =>
            {
                http.Response.Headers.CacheControl = "no-store";
                return Task.FromResult<IResult>(Results.Ok(environment.ResolveTarget(http.User, ParseEnvironmentScope(scope))));
            })).RequireAuthorization();
        app.MapGet(SettingsApiRoutes.Environment, async (string scope, HttpContext http, IHostEnvironmentService environment) =>
            await ExecuteAsync(async () =>
            {
                http.Response.Headers.CacheControl = "no-store";
                var targetScope = ParseEnvironmentScope(scope);
                return Results.Ok(await environment.ReadAsync(http.User, targetScope, http.RequestAborted));
            })).RequireAuthorization();
        app.MapPost(SettingsApiRoutes.EnvironmentPreview, async (EnvironmentPreviewRequest request, HttpContext http, EnvironmentOperationCoordinator coordinator) =>
            await ExecuteAsync(async () => Results.Ok(await coordinator.PreviewAsync(http.User, request, http.RequestAborted)))).RequireAuthorization();
        app.MapPost(SettingsApiRoutes.EnvironmentApply, async (SettingsApplyRequest request, HttpContext http, EnvironmentOperationCoordinator coordinator) =>
            await ExecuteAsync(async () => Results.Ok(await coordinator.ApplyAsync(http.User, request.PlanId, http.RequestAborted)))).RequireAuthorization();
        app.MapGet(SettingsApiRoutes.Time, async (HttpContext http, IHostTimeService time, IHostElevationSessionStore grants) =>
            await ExecuteAsync(async () => Results.Ok(new HostTimeSnapshot(await time.ReadAsync(http.RequestAborted),
                new SettingsTarget(SettingsOperationCoordinator.TimeResource, SettingsScope.HostMachine),
                new SettingsCapability(grants.IsGranted(http.User, HostElevationCapability.HostTimeChange, SettingsOperationCoordinator.TimeResource)
                    ? SettingsCapabilityState.Available : SettingsCapabilityState.ElevationRequired))))).RequireAuthorization();
        app.MapPost(SettingsApiRoutes.TimePreview, async (TimeZonePreviewRequest request, HttpContext http, SettingsOperationCoordinator coordinator) =>
            await ExecuteAsync(async () => Results.Ok(await coordinator.PreviewTimeAsync(http.User, request, http.RequestAborted)))).RequireAuthorization();
        app.MapPost(SettingsApiRoutes.TimeApply, async (SettingsApplyRequest request, HttpContext http, SettingsOperationCoordinator coordinator) =>
            await ExecuteAsync(async () => Results.Ok(await coordinator.ApplyTimeAsync(http.User, request.PlanId, http.RequestAborted)))).RequireAuthorization();
        app.MapGet(SettingsApiRoutes.Identity, async (HttpContext http, IHostIdentityService identity, IHostElevationSessionStore grants) =>
            await ExecuteAsync(async () => Results.Ok(new HostIdentitySnapshot(await identity.ReadAsync(http.RequestAborted),
                new SettingsTarget(HostIdentityOperationCoordinator.IdentityResource, SettingsScope.HostMachine),
                new SettingsCapability(grants.IsGranted(http.User, HostElevationCapability.HostIdentityChange, HostIdentityOperationCoordinator.IdentityResource)
                    ? SettingsCapabilityState.Available : SettingsCapabilityState.ElevationRequired),
                OperatingSystem.IsWindows() ? SettingsEffectiveState.HostRestart : SettingsEffectiveState.Immediate)))).RequireAuthorization();
        app.MapPost(SettingsApiRoutes.IdentityPreview, async (HostnamePreviewRequest request, HttpContext http, HostIdentityOperationCoordinator coordinator) =>
            await ExecuteAsync(async () => Results.Ok(await coordinator.PreviewAsync(http.User, request, http.RequestAborted)))).RequireAuthorization();
        app.MapPost(SettingsApiRoutes.IdentityApply, async (SettingsApplyRequest request, HttpContext http, HostIdentityOperationCoordinator coordinator) =>
            await ExecuteAsync(async () => Results.Ok(await coordinator.ApplyAsync(http.User, request.PlanId, http.RequestAborted)))).RequireAuthorization();
        app.MapGet(SettingsApiRoutes.Operation, async (Guid id, HttpContext http, SettingsOperationCoordinator coordinator, EnvironmentOperationCoordinator environment, HostIdentityOperationCoordinator identity) =>
            await ExecuteAsync(async () => Results.Ok(await environment.GetIfExistsAsync(http.User, id, http.RequestAborted)
                ?? await identity.GetIfExistsAsync(http.User, id, http.RequestAborted)
                ?? await coordinator.GetAsync(http.User, id, http.RequestAborted)))).RequireAuthorization();
        app.MapPost(SettingsApiRoutes.Rollback, async (Guid id, SettingsRollbackRequest request, HttpContext http, SettingsOperationCoordinator coordinator, EnvironmentOperationCoordinator environment, HostIdentityOperationCoordinator identity) =>
            await ExecuteAsync(async () => Results.Ok(await environment.RollbackIfExistsAsync(http.User, id, request, http.RequestAborted)
                ?? await identity.RollbackIfExistsAsync(http.User, id, request, http.RequestAborted)
                ?? await coordinator.RollbackAsync(http.User, id, request, http.RequestAborted)))).RequireAuthorization();
        return app;
    }

    private static SettingsScope ParseEnvironmentScope(string scope) => scope switch
    {
        "hostUser" => SettingsScope.HostUser,
        "hostMachine" => SettingsScope.HostMachine,
        _ => throw new SettingsException(400, "settings.environment.invalid_scope")
    };

    private static async Task<IResult> ExecuteAsync(Func<Task<IResult>> action)
    {
        try { return await action(); }
        catch (SettingsException error) { return Results.Problem(statusCode: error.StatusCode, title: error.Code, extensions: new Dictionary<string, object?> { ["problemCode"] = error.Code }); }
    }
}
