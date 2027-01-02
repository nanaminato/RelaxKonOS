using System.Security.Claims;
using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using RelaxKonOS.Server.Storage;

namespace RelaxKonOS.Server.Identity;

public sealed class SessionValidityService(IServiceScopeFactory scopes)
{
    internal event Action<Guid>? LoginExpired;

    /// <summary>Logout expires the authenticated session so TaskPlan policy cannot reuse its live authority.</summary>
    public void ExpireSession(ClaimsPrincipal principal)
    {
        if (principal.Identity?.IsAuthenticated != true
            || !Guid.TryParse(principal.FindFirst("sub")?.Value ?? principal.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId)
            || !Guid.TryParse(principal.FindFirst("sid")?.Value, out var sessionId)) return;
        using var scope = scopes.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<ISessionRepository>();
        if (repository.FindById(sessionId) is not { } session || session.UserId != userId) return;
        session.Status = RelaxKonOS.Protocol.Workspace.SessionStatus.Expired;
        repository.Update(session);
        LoginExpired?.Invoke(sessionId);
    }

    public bool IsValid(Guid userId, long version)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var user = scope.ServiceProvider.GetRequiredService<IUserRepository>().FindById(userId);
            return user is { IdentityReviewRequired: false } && user.SecurityVersion == version;
        }
        catch { return false; }
    }

    // Claim lookup is case-insensitive and returns the first match. Do not allow
    // two components to select different identities or roles for one request.
    private static bool Consistent(ClaimsPrincipal principal, Guid subject)
    {
        if (subject == Guid.Empty || principal.Identities.Skip(1).Any()) return false;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var claim in principal.Claims)
        {
            var type = claim.Type;
            if (type.Equals("sub", StringComparison.OrdinalIgnoreCase) ||
                type.Equals(ClaimTypes.NameIdentifier, StringComparison.OrdinalIgnoreCase))
            {
                if (!Guid.TryParse(claim.Value, out var id) || id != subject) return false;
                continue;
            }
            if (type.Equals(ClaimTypes.Role, StringComparison.OrdinalIgnoreCase)) type = "role";
            if (LoginClaims.Contains(type) && !seen.Add(type)) return false;
        }
        return true;
    }

    private static readonly HashSet<string> LoginClaims = new(StringComparer.OrdinalIgnoreCase)
    {
        "sid", "workspace_id", "device_id", "security_version", "amr", "auth_time", "role", "app_id",
        RelaxKonOsAuthSchemes.TokenTypeClaim
    };

    public bool IsValid(ClaimsPrincipal? principal)
    {
        if (principal?.Identity?.IsAuthenticated != true
            || !Guid.TryParse(principal.FindFirst("sub")?.Value ?? principal.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId)
            || !Consistent(principal, userId)
            || !long.TryParse(principal.FindFirst("security_version")?.Value, out var version) || version < 0)
            return false;
        if (!Guid.TryParse(principal.FindFirstValue("sid"), out var login) || login == Guid.Empty
            || principal.FindFirstValue("amr") is not ("system" or "alias" or "owner-device-key")) return false;
        if (principal.HasClaim(RelaxKonOsAuthSchemes.TokenTypeClaim, RelaxKonOsAuthSchemes.FileCapabilityTokenType))
            return !string.IsNullOrWhiteSpace(principal.FindFirstValue("app_id"))
                && Guid.TryParse(principal.FindFirstValue("workspace_id"), out var workspace)
                && Guid.TryParse(principal.FindFirstValue("device_id"), out var device)
                && IsActiveSession(userId, login, workspace, device, principal.FindFirstValue("amr")!, version);
        if (!long.TryParse(principal.FindFirstValue("auth_time"), out _)) return false;
        if (principal.FindFirst("amr")?.Value == "owner-device-key"
            && (!Guid.TryParse(principal.FindFirst("device_id")?.Value, out var deviceId) || !IsOwnerDeviceValid(userId, deviceId)))
            return false;
        return IsValid(userId, version);
    }

    /// <summary>User access requires the original live login in this Server process.</summary>
    public bool IsLiveSession(ClaimsPrincipal? principal, bool requireActive = false)
    {
        if (principal is null || !IsValid(principal)
            || principal.HasClaim(RelaxKonOsAuthSchemes.TokenTypeClaim, RelaxKonOsAuthSchemes.FileCapabilityTokenType)
            || !Guid.TryParse(principal.FindFirstValue("workspace_id"), out var workspace) || workspace == Guid.Empty
            || !Guid.TryParse(principal.FindFirstValue("device_id"), out var device) || device == Guid.Empty
            || !Guid.TryParse(principal.FindFirstValue("sub") ?? principal.FindFirstValue(ClaimTypes.NameIdentifier), out var userId)
            || !Guid.TryParse(principal.FindFirstValue("sid"), out var sessionId) || sessionId == Guid.Empty) return false;
        try
        {
            using var scope = scopes.CreateScope();
            var session = scope.ServiceProvider.GetRequiredService<ISessionRepository>().FindById(sessionId);
            return session is not null && session.UserId == userId
                && session.WorkspaceId == workspace && session.DeviceId == device
                && (session.Status == RelaxKonOS.Protocol.Workspace.SessionStatus.Active ||
                    !requireActive && session.Status == RelaxKonOS.Protocol.Workspace.SessionStatus.Disconnected)
                && session.AuthenticationMethod == principal.FindFirstValue("amr");
        }
        catch { return false; }
    }

    // JWT role claims can outlive a controller handover. Use the persisted grant, including
    // its original login time so an old session on the same device cannot regain authority.
    internal bool HasWorkspaceAccess(ClaimsPrincipal principal, bool control) =>
        !principal.HasClaim(RelaxKonOsAuthSchemes.TokenTypeClaim, RelaxKonOsAuthSchemes.FileCapabilityTokenType) &&
        HasRegisteredGrant(principal, control);

    // Only for file routes after their own operation-specific scope checks.
    internal bool HasFileControl(ClaimsPrincipal principal) =>
        IsValid(principal) && HasRegisteredGrant(principal, control: true);

    private bool HasRegisteredGrant(ClaimsPrincipal principal, bool control)
    {
        if (principal.Identity?.IsAuthenticated != true
            || !Guid.TryParse(principal.FindFirstValue("sub") ?? principal.FindFirstValue(ClaimTypes.NameIdentifier), out var user)
            || !Consistent(principal, user)
            || !Guid.TryParse(principal.FindFirstValue("sid"), out var sessionId)
            || !Guid.TryParse(principal.FindFirstValue("workspace_id"), out var workspaceId)
            || !Guid.TryParse(principal.FindFirstValue("device_id"), out var device)
            || !long.TryParse(principal.FindFirstValue("security_version"), out var version)
            || !IsActiveSession(user, sessionId, workspaceId, device, principal.FindFirstValue("amr") ?? "", version))
            return false;
        try
        {
            using var scope = scopes.CreateScope();
            var workspace = scope.ServiceProvider.GetRequiredService<IWorkspaceRepository>().FindById(workspaceId);
            if (workspace == null || workspace.UserId != user) return false;
            if (!control) return true;
            var now = DateTimeOffset.UtcNow;
            var session = scope.ServiceProvider.GetRequiredService<ISessionRepository>().FindById(sessionId);
            return session is { Status: RelaxKonOS.Protocol.Workspace.SessionStatus.Active }
                && session.DeviceId == device && session.UserId == user && session.WorkspaceId == workspaceId
                && workspace.ControllerDeviceId == device && workspace.ControllerGrantedAt == session.AuthenticatedAt
                && session.AuthenticatedAt <= now && workspace.ControllerLeaseExpiresAt > now;
        }
        catch { return false; }
    }

    internal bool IsActiveSession(Guid userId, Guid sessionId, Guid workspaceId, Guid deviceId,
        string method, long securityVersion)
    {
        if (userId == Guid.Empty || sessionId == Guid.Empty || workspaceId == Guid.Empty || deviceId == Guid.Empty
            || method is not ("system" or "alias" or "owner-device-key") || !IsValid(userId, securityVersion))
            return false;
        try
        {
            using var scope = scopes.CreateScope();
            var session = scope.ServiceProvider.GetRequiredService<ISessionRepository>().FindById(sessionId);
            return session is { Status: RelaxKonOS.Protocol.Workspace.SessionStatus.Active }
                && session.UserId == userId && session.WorkspaceId == workspaceId && session.DeviceId == deviceId
                && session.AuthenticationMethod == method && (method != "owner-device-key" || IsOwnerDeviceValid(userId, deviceId));
        }
        catch { return false; }
    }

    public bool IsOwnerDeviceValid(Guid userId, Guid deviceId)
    {
        using var scope = scopes.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IOwnerDeviceKeyRepository>().FindActive(deviceId)?.UserId == userId;
    }
}

public sealed class SessionValidityHubFilter(SessionValidityService validity, AuthSessionStore sessions) : IHubFilter
{
    // A valid access token is checked by JwtBearer when the connection is established. Afterwards
    // revocation is pushed by AuthSessionStore and token expiry is enforced by
    // CloseOnAuthenticationExpiration. Polling the database here used one users query per hub
    // connection every two seconds without improving either guarantee.
    private readonly ConcurrentDictionary<string, (Action<Guid> User, Action<Guid, Guid> Device, Action<Guid>? Login)> _revocationHandlers = new();

    public async ValueTask<object?> InvokeMethodAsync(HubInvocationContext context, Func<HubInvocationContext, ValueTask<object?>> next)
    {
        if (!validity.IsLiveSession(context.Context.User)) { context.Context.Abort(); throw new HubException("Session expired."); }
        return await next(context);
    }
    public async Task OnConnectedAsync(HubLifetimeContext context, Func<HubLifetimeContext, Task> next)
    {
        if (!validity.IsLiveSession(context.Context.User)) { context.Context.Abort(); return; }
        var userId = Guid.Parse(context.Context.User!.FindFirst("sub")?.Value ?? context.Context.User.FindFirst(ClaimTypes.NameIdentifier)!.Value);
        void Revoke(Guid id) { if (id == userId) context.Context.Abort(); }
        void RevokeDevice(Guid id, Guid device)
        {
            if (id == userId && context.Context.User?.FindFirst("amr")?.Value == "owner-device-key"
                && context.Context.User.FindFirst("device_id")?.Value == device.ToString()) context.Context.Abort();
        }
        sessions.UserRevoked += Revoke;
        sessions.DeviceRevoked += RevokeDevice;
        Action<Guid>? login = null;
        if (Guid.TryParse(context.Context.User.FindFirstValue("sid"), out var sid))
        {
            login = expired => { if (expired == sid) context.Context.Abort(); };
            validity.LoginExpired += login;
        }
        if (!_revocationHandlers.TryAdd(context.Context.ConnectionId, (Revoke, RevokeDevice, login)))
        {
            sessions.UserRevoked -= Revoke;
            sessions.DeviceRevoked -= RevokeDevice;
            validity.LoginExpired -= login;
            context.Context.Abort();
            return;
        }
        // Recheck after subscribing to close the gap between authentication and attachment.
        if (login is null || !validity.IsLiveSession(context.Context.User))
        {
            RemoveRevocationHandler(context.Context.ConnectionId);
            context.Context.Abort();
            return;
        }
        try { await next(context); }
        catch
        {
            RemoveRevocationHandler(context.Context.ConnectionId);
            context.Context.Abort();
            throw;
        }
    }

    public async Task OnDisconnectedAsync(HubLifetimeContext context, Exception? exception, Func<HubLifetimeContext, Exception?, Task> next)
    {
        RemoveRevocationHandler(context.Context.ConnectionId);
        await next(context, exception);
    }

    private void RemoveRevocationHandler(string connectionId)
    {
        if (_revocationHandlers.TryRemove(connectionId, out var handler))
        {
            sessions.UserRevoked -= handler.User;
            sessions.DeviceRevoked -= handler.Device;
            validity.LoginExpired -= handler.Login;
        }
    }
}
