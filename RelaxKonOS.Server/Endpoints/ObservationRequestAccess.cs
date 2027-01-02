using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Server.Observations;

namespace RelaxKonOS.Server.Endpoints;

internal sealed class ObservationRequestAccess(HttpContext http, ClaimsPrincipal user, ObservationScope scope,
    ObservationScopeFactory scopes, string controlPolicy, bool requiresControl)
{
    // A receipt survives reconnects and control handoffs by its owner. A display
    // name, login ID or device ID must never become a durable account identity.
    internal static string Owner(ObservationScope scope) => Owner(scope.HostId, scope.SubjectId, scope.WorkspaceId, scope.AppId);

    internal static string Owner(string host, Guid subject, Guid workspace, string? app) => Convert.ToHexStringLower(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new { HostId = host, SubjectId = subject, WorkspaceId = workspace, AppId = app })));

    internal Guid SubjectId => scope.SubjectId;
    internal string Actor { get; } = Owner(scope);

    internal static ObservationRequestAccess For(HttpContext context) =>
        context.Features.Get<ObservationRequestAccess>() ?? throw new InvalidOperationException("Missing request observation scope.");

    internal async Task<bool> DiscloseConfigurationAsync()
    {
        if (!await CurrentAsync()) return false;
        if (!requiresControl && !await ControlsAsync()) return false;
        requiresControl = true;
        return ReferenceEquals(user, http.User);
    }

    private async Task<bool> ControlsAsync() =>
        (await http.RequestServices.GetRequiredService<IAuthorizationService>()
            .AuthorizeAsync(user, http, controlPolicy)).Succeeded;

    internal Task<bool> CurrentAsync() => CurrentAsync(http.RequestAborted);

    internal async Task<bool> CurrentAsync(CancellationToken cancellationToken)
    {
        if (!ReferenceEquals(user, http.User)) return false;
        if (requiresControl && !await ControlsAsync()) return false;
        return await scopes.CreateAsync(user, scope.Policy, cancellationToken) == scope
            && ReferenceEquals(user, http.User);
    }

    internal static ValueTask<object?> FilterAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next) =>
        FilterAsync(invocation, next, ObservationPolicy.WebServers, WebServerEndpoints.ManagePolicy);

    internal static ValueTask<object?> GuardianFilterAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next) =>
        FilterAsync(invocation, next, ObservationPolicy.Guardian, ProcessGuardianEndpoints.ManagePolicy);

    internal static ValueTask<object?> DockerFilterAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next) =>
        FilterAsync(invocation, next, ObservationPolicy.Docker, DockerInventoryEndpoints.ManagePolicy);

    internal static ValueTask<object?> PublicationFilterAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next) =>
        FilterAsync(invocation, next, ObservationPolicy.Publication, ApplicationDeploymentEndpoints.ManagePolicy);

    internal static ValueTask<object?> InstallationFilterAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next) =>
        FilterAsync(invocation, next, ObservationPolicy.Installation, RuntimeCatalogEndpoints.ManagePolicy);

    internal static ValueTask<object?> DeploymentFilterAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next) =>
        FilterAsync(invocation, next, ObservationPolicy.Deployment, ApplicationDeploymentEndpoints.ManagePolicy);

    private static async ValueTask<object?> FilterAsync(EndpointFilterInvocationContext invocation, EndpointFilterDelegate next,
        ObservationPolicy policy, string controlPolicy)
    {
        var context = invocation.HttpContext;
        context.Response.Headers.CacheControl = "no-store";
        var principal = context.User;
        var scopes = context.RequestServices.GetRequiredService<ObservationScopeFactory>();
        var captured = await scopes.CreateAsync(principal, policy, context.RequestAborted);
        if (captured == null || !ReferenceEquals(principal, context.User))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if ((policy == ObservationPolicy.Docker || policy == ObservationPolicy.Installation) &&
            (captured.SubjectId == Guid.Empty || captured.WorkspaceId == Guid.Empty || captured.DeviceId == Guid.Empty ||
             captured.SessionId is not Guid login || login == Guid.Empty ||
             principal.Claims.Where(c => c.Type is "sub" or ClaimTypes.NameIdentifier)
                .Any(c => !Guid.TryParse(c.Value, out var id) || id != captured.SubjectId)))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        var endpoint = context.GetEndpoint() ?? throw new InvalidOperationException("Missing observation endpoint.");
        var manage = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>()
            .Any(data => data.Policy == controlPolicy);
        var access = new ObservationRequestAccess(context, principal, captured, scopes, controlPolicy, manage);
        if (manage && !await access.ControlsAsync() || !ReferenceEquals(principal, context.User))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        context.Features.Set(access);
        var result = await next(invocation);
        // Scoped responses authorize immediately before serializing within the module lease.
        if (context.Response.HasStarted) return result;
        return await access.CurrentAsync() ? result : Results.StatusCode(StatusCodes.Status403Forbidden);
    }
}
