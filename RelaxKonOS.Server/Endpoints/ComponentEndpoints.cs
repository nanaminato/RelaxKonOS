using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RelaxKonOS.Protocol.Installations;
using RelaxKonOS.Protocol.ManagedRuntimes;
using RelaxKonOS.Server.Components;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.ManagedRuntimes;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.Endpoints;

/// <summary>
/// One route pair for every component the host registers. The path names the component; which
/// product answers, and whether it is a ledgered archive or a distribution package, is decided by
/// the adapter registry and never by the caller.
/// </summary>
public static class ComponentEndpoints
{
    public static IEndpointRouteBuilder MapComponentEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("").RequireHostFeature(ServerHostFeature.PrivilegedOperations).WithTags("Components");
        group.MapGet(ComponentRoutes.ReleasesPattern, (string componentId, bool? refresh,
            IRuntimeDownloadProxyProvider downloadProxy, HttpContext http, [FromServices] ObservationScopeFactory scopes, CancellationToken ct) =>
            scopes.ReadAsync(http, ObservationPolicy.Components, (_, _, token) =>
                ReleasesAsync(componentId, refresh, downloadProxy, token), ct))
            .RequireAuthorization(RuntimeCatalogEndpoints.ReadPolicy);
        group.MapGet(ComponentRoutes.StatePattern, (string componentId, [FromServices] ComponentObservationService observations,
            HttpContext http, [FromServices] ObservationScopeFactory scopes, CancellationToken ct) =>
            ObserveAsync(http, scopes, componentId, false, async (actor, scope, manage) =>
                Results.Ok(await observations.ReadAsync(componentId, actor, scope, manage, ct)), ct))
            .RequireAuthorization(RuntimeCatalogEndpoints.ReadPolicy);
        group.MapPost(ComponentRoutes.PlanPattern, (string componentId, ComponentPlanRequest request, HttpContext http,
            ComponentLifecycleRegistry registry, [FromServices] ObservationScopeFactory scopes, CancellationToken ct) =>
            ObserveAsync(http, scopes, componentId, true, async (_, _, _) =>
            {
                if (!string.Equals(request.ComponentId, componentId, StringComparison.Ordinal))
                    return Problem(ComponentProblemCodes.RequestInvalid, 400);
                return Results.Ok(await registry.PlanAsync(request, ct));
            }, ct)).RequireAuthorization(RuntimeCatalogEndpoints.ManagePolicy);
        return app;
    }

    private static Task<IResult> ObserveAsync(HttpContext http, ObservationScopeFactory scopes, string componentId,
        bool requireControl, Func<ClaimsPrincipal, ObservationScope, bool, Task<IResult>> read, CancellationToken ct) =>
        scopes.ReadAsync(http, ObservationPolicy.Components, async (actor, scope, token) =>
        {
            var authorization = http.RequestServices.GetRequiredService<IAuthorizationService>();
            async Task<bool> Control() => CanManage(actor, componentId) &&
                (await authorization.AuthorizeAsync(actor, null, RuntimeCatalogEndpoints.ManagePolicy)).Succeeded;

            var manage = await Control();
            token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(actor, http.User) || requireControl && !manage) return Results.Forbid();
            var result = await RespondAsync(() => read(actor, scope, manage));
            return await Control() == manage ? result : Results.Forbid();
        }, ct);

    private static async Task<IResult> ReleasesAsync(string componentId, bool? refresh,
        IRuntimeDownloadProxyProvider downloadProxy, CancellationToken ct)
    {
        try
        {
            var architecture = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture switch
            {
                System.Runtime.InteropServices.Architecture.X64 => "x64",
                System.Runtime.InteropServices.Architecture.Arm64 => "arm64",
                _ => null
            };
            if (architecture is null || !OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
                return Problem(ComponentProblemCodes.PlatformUnsupported,409);
            var rid = (OperatingSystem.IsWindows() ? "win-" : "linux-") + architecture;
            var proxy = componentId == ComponentIds.Tailscale ? await downloadProxy.ResolveAsync(ct) : null;
            return Results.Ok(await new RelaxKonOS.ManagedRuntimes.ComponentPackages.OfficialComponentReleases().ListAsync(componentId, rid, refresh == true, ct, proxy));
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException or System.Text.Json.JsonException)
        { return Problem(ComponentProblemCodes.PackageIndexUnavailable, 503); }
        catch (RelaxKonOS.ManagedRuntimes.RuntimePolicyException ex)
        { return ex.ProblemCode.StartsWith("runtime.", StringComparison.Ordinal) ? Problem(ComponentProblemCodes.PackageIndexUnavailable,503) : Problem(ex.ProblemCode,400); }
        catch (RuntimeLifecycleException ex) { return Problem(ex.ProblemCode,503); }
    }

    /// <summary>
    /// Manage rights stay per product even though the route is shared: a component names the
    /// installation service whose <c>installation:install</c> claim decides it.
    /// Every component the lifecycle registry answers for must appear here. A missing entry is not
    /// "no rights needed" — it is a permanent 403 for every account, including the controller, and
    /// the client can only report it as "this account may not install the component". That failure
    /// is invisible until somebody tries to install, so <c>ComponentLifecycleChecks</c> asserts this
    /// table covers every known component id.
    /// </summary>
    public static IReadOnlyDictionary<string, InstallationServiceId> ManageRights { get; } =
        new Dictionary<string, InstallationServiceId>(StringComparer.Ordinal)
        {
            [ComponentIds.SingBox] = InstallationServiceId.SingBox,
            [ComponentIds.Mihomo] = InstallationServiceId.Mihomo,
            [ComponentIds.Nginx] = InstallationServiceId.Nginx,
            [ComponentIds.Squid] = InstallationServiceId.Squid,
            [ComponentIds.PostgreSql] = InstallationServiceId.PostgreSql,
            [ComponentIds.Samba] = InstallationServiceId.Smb,
            [ComponentIds.Docker] = InstallationServiceId.Docker,
            [ComponentIds.Tailscale] = InstallationServiceId.Tailscale,
            [ComponentIds.Frpc] = InstallationServiceId.Frp,
            [ComponentIds.Frps] = InstallationServiceId.Frp,
            [ComponentIds.Git] = InstallationServiceId.Git
        };

    internal static bool CanManage(ClaimsPrincipal user, string componentId) =>
        ManageRights.TryGetValue(componentId, out var service) && InstallationEndpoints.CanInstall(user, service);

    private static async Task<IResult> RespondAsync(Func<Task<IResult>> action)
    {
        try { return await action(); }
        catch (ComponentLifecycleException ex)
        {
            return Problem(ex.ProblemCode, ex.ProblemCode switch
            {
                ComponentProblemCodes.UnknownComponent => 404,
                ComponentProblemCodes.RequestInvalid => 400,
                ComponentProblemCodes.PlatformUnsupported or ComponentProblemCodes.PackageIndexUnavailable => 409,
                _ => 503
            });
        }
        catch (RuntimeLifecycleException) { return Problem(ComponentProblemCodes.StateUnavailable, 503); }
        catch (RuntimeCatalogException) { return Problem(ComponentProblemCodes.StateUnavailable, 503); }
        catch (IOException) { return Problem(ComponentProblemCodes.StateUnavailable, 503); }
        catch (InvalidDataException) { return Problem(ComponentProblemCodes.StateUnavailable, 503); }
        catch (System.Text.Json.JsonException) { return Problem(ComponentProblemCodes.StateUnavailable, 503); }
    }

    private static IResult Problem(string code, int status) => Results.Problem(statusCode: status,
        extensions: new Dictionary<string, object?> { ["code"] = code });
}
