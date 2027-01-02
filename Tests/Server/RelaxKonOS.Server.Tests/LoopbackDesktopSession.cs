extern alias desktopclient;

using System.Reflection;
using desktopclient::RelaxKonOS.Client.Services.Auth;
using RelaxKonOS.Protocol.Identity;
using RelaxKonOS.Protocol.Workspace;

public class LoopbackDesktopSession : DispatchProxy
{
    public string BaseUrl { get; set; } = "";
    private readonly SessionDto login = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
        DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, SessionStatus.Active, Guid.NewGuid(), "test", DateTimeOffset.UtcNow);

    protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
    {
        "get_AssignedRole" => DeviceRole.Controller,
        "get_State" => AuthSessionState.Authenticated,
        "get_EffectiveBaseUrl" or "get_ServiceId" => BaseUrl,
        "get_CurrentSession" => login,
        "get_CurrentUser" => new UserDto(login.UserId, "test", HostPlatformKind.Windows, "test", DateTimeOffset.UtcNow, null),
        "get_CurrentDevice" => new DeviceDto(login.DeviceId, "test", "windows", "test", null),
        "get_CurrentWorkspace" => new WorkspaceDto(login.WorkspaceId, login.UserId, "test", WorkspaceState.Running, DateTimeOffset.UtcNow, null),
        "GetAccessTokenAsync" => Task.FromResult<string?>("fixture-desktop-access"),
        "get_Tokens" => new AuthTokens("fixture-desktop-access", "fixture-refresh", DateTimeOffset.MaxValue, DateTimeOffset.MaxValue),
        _ => throw new NotSupportedException(method?.Name),
    };
}
