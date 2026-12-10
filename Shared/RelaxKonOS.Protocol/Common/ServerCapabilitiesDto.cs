using System.Text.Json.Serialization;

namespace RelaxKonOS.Protocol.Common;

/// <summary>Authenticated deployment facts. These are host capabilities, not app permissions.</summary>
public sealed record ServerCapabilitiesDto(
    [property: JsonPropertyName("mode")] ServerMode Mode,
    [property: JsonPropertyName("executionIdentity")] ServerExecutionIdentityDto ExecutionIdentity,
    [property: JsonPropertyName("listener")] ServerListenerDto Listener,
    [property: JsonPropertyName("authentication")] ServerAuthenticationDto Authentication,
    [property: JsonPropertyName("capabilities")] ServerHostCapabilitiesDto Capabilities,
    [property: JsonPropertyName("limitations")] IReadOnlyList<string> Limitations);

[JsonConverter(typeof(JsonStringEnumConverter<ServerMode>))]
public enum ServerMode { User, System }

public sealed record ServerExecutionIdentityDto(int Uid, string Username, string HomeDirectory);
public sealed record ServerListenerDto(string Scope);
public sealed record ServerAuthenticationDto(string Kind, string PamTransport);

/// <summary>
/// Whether this Server may execute ordinary operations (files, terminal, Git) as the authenticated
/// identity. It is a per-login fact, not a deployment fact: the same Server answers differently for
/// root than for a regular account. A false <see cref="Available"/> does not close the file UI when
/// <see cref="PrivilegedFilesAvailable"/> is true. <see cref="Reason"/> is a stable kebab-case
/// code, never a description: text belongs to the client's localization packs.
/// </summary>
/// <remarks>
/// <para>
/// <c>PrivilegedFilesAvailable</c> — Root System Mode uses closed privileged file operations without entering the
/// ordinary user-execution worker. This is false for alias and User Mode sessions.
/// </para>
/// </remarks>
public sealed record ServerExecutionEligibilityDto(
    [property: JsonPropertyName("available")] bool Available,
    [property: JsonPropertyName("reason")] string? Reason,
    [property: JsonPropertyName("privilegedFilesAvailable")] bool PrivilegedFilesAvailable);

/// <summary>
/// Stable reason codes for <see cref="ServerExecutionEligibilityDto"/>. A client localizes from these
/// names and never from the text the Server happens to send, so both sides must share them instead of
/// matching string literals on their own.
/// </summary>
public static class ServerExecutionEligibilityReasons
{
    public const string ReservedIdentity = "reserved-identity";
    public const string SystemAccount = "system-account";
    public const string UnverifiedHomeDirectory = "unverified-home-directory";
    public const string ServerAccountRequired = "server-account-required";
    public const string WindowsProfileRequired = "windows-profile-required";
    public const string UnsupportedPlatform = "unsupported-platform";
}

/// <summary>Frozen booleans allow clients to remove unsafe entry points before they are opened.</summary>
/// <remarks>
/// <para>
/// <c>ApplicationDeployments</c> — Containerized application deployment depends on host Docker access, so it
/// follows the same boundary instead of introducing a second privileged path.
/// </para>
/// </remarks>
public sealed record ServerHostCapabilitiesDto(
    bool Files,
    bool Terminal,
    bool Git,
    bool Metrics,
    bool Processes,
    bool Guardian,
    bool Docker,
    bool Firewall,
    bool FileServices,
    bool WebServer,
    bool Certificates,
    bool Tunnels,
    bool Proxy,
    bool PrivilegedOperations,
    bool ApplicationDeployments = false);

public static class ServerApiRoutes
{
    public const string Capabilities = $"/{RelaxKonOsEndpoints.ApiVersionPrefix}/server/capabilities";

    /// <summary>
    /// 本进程实际启用的官方模块清单，以及「现在能不能停用它」的两个依据。
    ///
    /// 只读：模块的启停仍然只能通过配置 + 重启决定，这条路由绝不改变运行状态。它存在的理由是让操作者
    /// 在改配置之前就能看到会被拒绝的原因（未收尾的持久操作、依赖它的启用模块），而不是改完重启才发现。
    /// </summary>
    public const string Modules = $"/{RelaxKonOsEndpoints.ApiVersionPrefix}/server/modules";

    /// <summary>
    /// 宿主系统类别（<see cref="HostOperatingSystemDto"/>）。
    ///
    /// 本路由是**唯一一个不需要凭据的 Server 信息面**，存在理由只有一个：连接管理要在用户尚未登录、
    /// 手上也还没有可用密码时，为一条保存的连接选出正确的平台标记。因此它只回答系统类别，不含账号、
    /// 版本、配置、路径或主机身份；任何新字段都必须先通过这条标准，否则请放到
    /// <see cref="Capabilities"/> 后面。
    /// </summary>
    public const string HostOperatingSystem = $"/{RelaxKonOsEndpoints.ApiVersionPrefix}/server/host-operating-system";
}
