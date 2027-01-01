using System.Text.Json.Serialization;

namespace RelaxKonOS.Protocol.Privileged;

/// <summary>Capabilities which may receive a short-lived host-administrator grant.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<HostElevationCapability>))]
public enum HostElevationCapability
{
    FileRead,
    FileWrite,
    FileCreateDirectory,
    FileDelete,
    FileRename,
    FileMove,
    FileCopy,
    FileUpload,
    NativeServiceAction,
    DatabaseAccountsManage,
    DatabaseAdminRecovery,
    DatabaseRemoteAccess,
    DatabaseMaintenance,
    DatabaseBackupAutomation,
    NginxInstall,
    NginxLifecycle,
    NginxConfigurationWrite,
    CertificateIssue,
    CertificateRenew,
    CertificateRevoke,
    CertificateDelete,
    CertificateCreateSelfSigned,
    CertificateReplaceServerHttps,
    ProxyServiceAction,
    GitPackageInstall,
    SmbManage,
    SmbInstall,
    FrpInstall,
    FrpLifecycle,
    MihomoInstall,
    SingBoxInstall,
    DockerInstall,
    HostTimeChange,
    HostNetworkChange,
    HostIdentityChange,
    HostEnvironmentRead,
    HostEnvironmentChange,
    ProcessManage,
    RegistryManage,
    ServerRuntimeConfigure,
    DockerComposeDeploy,
    FirewallRuleApply,
    FirewallSetEnabled,
    FirewallSetDefaults,
    FrpcInstanceAccess,
    CriticalAlertSuppress,
}

/// <summary>Verifies a non-file capability/resource. Server sessionValid policy can remember successful
/// administrator verification for this access token; requests still validate their capability and resource.</summary>
public sealed record HostElevationRequest(
    [property: JsonPropertyName("capability")] HostElevationCapability Capability,
    [property: JsonPropertyName("target")] string Target,
    [property: JsonPropertyName("password")] string? Password = null,
    [property: JsonPropertyName("administratorUsername")] string? AdministratorUsername = null,
    [property: JsonPropertyName("includeDescendants")] bool IncludeDescendants = false);

public sealed record HostElevationResult(
    [property: JsonPropertyName("elevated")] bool Elevated,
    [property: JsonPropertyName("expiresAt")] DateTimeOffset? ExpiresAt = null);

public static class PrivilegedApiRoutes
{
    public const string Elevation = $"/{RelaxKonOS.Protocol.Common.RelaxKonOsEndpoints.ApiVersionPrefix}/privileged/elevation";
}
