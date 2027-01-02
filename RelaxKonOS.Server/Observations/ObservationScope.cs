using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Server.Endpoints;
using RelaxKonOS.Server.Files;
using RelaxKonOS.Server.HostMode;
using RelaxKonOS.Server.Identity;
using RelaxKonOS.Server.UserExecution;

namespace RelaxKonOS.Server.Observations;

// Only server-owned policies may select a read boundary. No caller-supplied policy names.
internal sealed record ObservationPolicy
{
    private ObservationPolicy(string readPolicy, ServerHostFeature? feature, bool effectiveUser)
        => (ReadPolicy, Feature, EffectiveUser) = (readPolicy, feature, effectiveUser);

    public string ReadPolicy { get; }
    public ServerHostFeature? Feature { get; }
    public bool EffectiveUser { get; }

    public static ObservationPolicy Installation { get; } =
        new(RuntimeCatalogEndpoints.ReadPolicy, ServerHostFeature.AgentInstallation, false);
    public static ObservationPolicy Components { get; } =
        new(RuntimeCatalogEndpoints.ReadPolicy, ServerHostFeature.PrivilegedOperations, false);
    public static ObservationPolicy ListFiles { get; } = new(FileAuthorizationPolicies.List, null, true);
    public static ObservationPolicy ReadFile { get; } = new(FileAuthorizationPolicies.Read, null, true);
    public static ObservationPolicy Tunnels { get; } = new("TunnelsRead", ServerHostFeature.Tunnels, false);
    public static ObservationPolicy Databases { get; } = new("DatabasesRead", null, false);
    public static ObservationPolicy Squid { get; } = new("ProxyRead", ServerHostFeature.Proxy, false);
    public static ObservationPolicy Tailscale { get; } = new("TailscaleRead", ServerHostFeature.PrivilegedOperations, false);
    public static ObservationPolicy Firewall { get; } = new("FirewallRead", ServerHostFeature.Firewall, false);
    public static ObservationPolicy Guardian { get; } = new(ProcessGuardianEndpoints.ReadPolicy, null, false);
    public static ObservationPolicy Deployment { get; } =
        new(ApplicationDeploymentEndpoints.ReadPolicy, ServerHostFeature.ApplicationDeployments, false);
    public static ObservationPolicy Publication { get; } =
        new(ApplicationDeploymentEndpoints.ReadPolicy, ServerHostFeature.WebServer, false);
    public static ObservationPolicy Docker { get; } = new("DockerRead", ServerHostFeature.Docker, false);
    public static ObservationPolicy Smb { get; } = new("FileServicesRead", ServerHostFeature.FileServices, false);
    public static ObservationPolicy WebServers { get; } = new(WebServerEndpoints.ReadPolicy, ServerHostFeature.WebServer, false);
    public static ObservationPolicy Nginx { get; } = new(FileAuthorizationPolicies.Read, ServerHostFeature.WebServer, true);
}

internal sealed record ObservationScope(string HostId, Guid SubjectId, Guid WorkspaceId, Guid DeviceId,
    Guid? SessionId, string? AppId, ObservationPolicy Policy, UserExecutionContext? Execution);

internal interface IResourceObserver<TQuery, TItem>
{
    Task<Observation<TItem>> ObserveAsync(ObservationScope scope, TQuery query, CancellationToken ct);
}

internal sealed class ObservationScopeFactory(IAuthorizationService authorization, IServerModeResolver mode,
    SessionValidityService validity, IUserExecutionContextResolver users)
{
    // An endpoint still applies its own authentication scheme and policy before calling this method.
    public async Task<ObservationScope?> CreateAsync(ClaimsPrincipal principal, ObservationPolicy policy, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (principal.Identity?.IsAuthenticated != true
            || policy.Feature is { } feature && !mode.Supports(feature)
            || !Guid.TryParse(principal.FindFirstValue("sub") ?? principal.FindFirstValue(ClaimTypes.NameIdentifier), out var user)
            || !Guid.TryParse(principal.FindFirstValue("workspace_id"), out var workspace)
            || !Guid.TryParse(principal.FindFirstValue("device_id"), out var device))
            return null;

        var capability = principal.HasClaim(RelaxKonOsAuthSchemes.TokenTypeClaim, RelaxKonOsAuthSchemes.FileCapabilityTokenType);
        var app = principal.FindFirstValue("app_id");
        if (capability && (policy == ObservationPolicy.Nginx || !policy.EffectiveUser || string.IsNullOrWhiteSpace(app))) return null;
        if (!(await authorization.AuthorizeAsync(principal, null, policy.ReadPolicy)).Succeeded) return null;
        ct.ThrowIfCancellationRequested();
        Guid? session = Guid.TryParse(principal.FindFirstValue("sid"), out var sid) ? sid : null;
        if (policy == ObservationPolicy.Guardian || policy == ObservationPolicy.Installation || policy == ObservationPolicy.Deployment || policy == ObservationPolicy.Publication || policy == ObservationPolicy.WebServers)
        {
            if (user == Guid.Empty || workspace == Guid.Empty || device == Guid.Empty || session == null
                || session == Guid.Empty || !validity.IsLiveSession(principal)) return null;
        }
        else if (!validity.IsValid(principal)) return null;
        if (policy == ObservationPolicy.Guardian && principal.Claims
            .Where(c => c.Type is "sub" or ClaimTypes.NameIdentifier)
            .Any(c => !Guid.TryParse(c.Value, out var id) || id != user)) return null;
        var execution = policy.EffectiveUser ? users.Resolve(principal) : null;
        if (execution is not null && execution.RelaxKonOsUserId != user) return null;
        return new(Environment.MachineName, user, workspace, device, session, app, policy, execution);
    }

    // Revalidate after potentially slow provider I/O, before disclosing any data.
    public async Task<IResult> ReadAsync(HttpContext http, ObservationPolicy policy,
        Func<ClaimsPrincipal, ObservationScope, CancellationToken, Task<IResult>> read, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        var principal = http.User;
        if (principal.Identity?.IsAuthenticated != true) return Results.Unauthorized();
        var scope = await CreateAsync(principal, policy, ct);
        if (scope is null || !ReferenceEquals(principal, http.User)) return Results.Forbid();
        var result = await read(principal, scope, ct);
        ct.ThrowIfCancellationRequested();
        if (!ReferenceEquals(principal, http.User) || await CreateAsync(principal, policy, ct) != scope ||
            !ReferenceEquals(principal, http.User)) return Results.Forbid();
        ct.ThrowIfCancellationRequested();
        return result;
    }
}
