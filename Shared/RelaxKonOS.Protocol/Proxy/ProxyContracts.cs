using System.Text.Json.Serialization;

namespace RelaxKonOS.Protocol.Proxy;

public enum ProxyOperatingMode { Tun, ListenerOnly, RelaxKonOSOnly }
public enum ProxyRuntimeMode { None, Managed, External }
public enum ProxyRuntimeState { NotInstalled, Installing, Stopped, Starting, Running, Reloading, Stopping, Updating, Recovering, Degraded, Failed }
public enum ProxyTunState { Disabled, Enabling, Enabled, Disabling, Recovering, Failed }
public enum ProxyHealthState { Unknown, Healthy, Degraded, Failed, RecoveryRequired }
public enum ProxyOperationState { Queued, Running, Succeeded, Failed, Cancelled, Interrupted }
public enum ProxyLifecycleAction { Start, Stop, Restart }
public enum ProxySubscriptionDownloadRoute { Direct, SystemProxy }
public enum ProxyRoutingMode { Rule, Global, Direct }

/// <summary>All public Proxy failures use this lower-case dotted contract.</summary>
public static class ProxyProblemCodes
{
    public const string RuntimeNotInstalled = "proxy.runtime_not_installed";
    /// <summary>The Host could not measure the managed installation; this is not an absent one.</summary>
    public const string RuntimeStateUnknown = "proxy.runtime_state_unknown";
    public const string RuntimeUnsupportedPlatform = "proxy.runtime_unsupported_platform";
    public const string RuntimeVersionUnsupported = "proxy.runtime_version_unsupported";
    public const string RuntimeArchiveUnavailable = "proxy.runtime_archive_unavailable";
    public const string RuntimeIntegrityFailed = "proxy.runtime_integrity_failed";
    public const string RuntimeHealthCheckFailed = "proxy.runtime_health_check_failed";
    public const string ExternalRuntimeInvalid = "proxy.external_runtime_invalid";
    public const string ServiceUnavailable = "proxy.service_unavailable";
    public const string PrivilegedOperationUnavailable = "proxy.privileged_operation_unavailable";
    public const string ConfigInvalid = "proxy.config_invalid";
    public const string ConfigApplyFailed = "proxy.config_apply_failed";
    public const string ControllerUnavailable = "proxy.controller_unavailable";
    public const string ControllerAuthenticationFailed = "proxy.controller_authentication_failed";
    public const string ControllerResponseInvalid = "proxy.controller_response_invalid";
    public const string ControllerTimeout = "proxy.controller_timeout";
    public const string PortInUse = "proxy.port_in_use";
    public const string ManagementRouteUnsafe = "proxy.management_route_unsafe";
    public const string PlatformCapabilityUnavailable = "proxy.platform_capability_unavailable";
    public const string TunPermissionRequired = "proxy.tun_permission_required";
    public const string TunActivationFailed = "proxy.tun_activation_failed";
    public const string RecoveryRequired = "proxy.recovery_required";
    public const string RecoveryFailed = "proxy.recovery_failed";
    public const string OperationInterrupted = "proxy.operation_interrupted";
    public const string IdempotencyKeyRequired = "proxy.idempotency_key_required";
    public const string ProfileRevisionConflict = "proxy.profile_revision_conflict";
    public const string IdempotencyConflict = "proxy.idempotency_conflict";
    public const string PermissionDenied = "proxy.permission_denied";
    public const string NotSupported = "proxy.not_supported";
    public const string SystemProxyConflict = "proxy.system_proxy_conflict";
    public const string SubscriptionAuditUnavailable = "proxy.subscription_audit_unavailable";
    public const string SubscriptionRestoreAuditIncomplete = "proxy.subscription_restore_audit_incomplete";
    public const string ProfileRemovalBlocked = "proxy.profile_removal_blocked";
    public const string ProfileRemovalUnavailable = "proxy.profile_removal_unavailable";
    public const string ProfileAuditUnavailable = "proxy.profile_audit_unavailable";
    public const string ProfileRemovalAuditIncomplete = "proxy.profile_removal_audit_incomplete";
    public const string SubscriptionRemovalBlocked = "proxy.subscription_removal_blocked";
    public const string SubscriptionRemovalUnavailable = "proxy.subscription_removal_unavailable";
    public const string SubscriptionRemovalAuditIncomplete = "proxy.subscription_removal_audit_incomplete";
    public const string SubscriptionRecoveryUnavailable = "proxy.subscription_recovery_unavailable";
    public const string SubscriptionRecoveryConflict = "proxy.subscription_recovery_conflict";
    public const string SubscriptionInvalid = "proxy.subscription_invalid";
    public const string SubscriptionFetchFailed = "proxy.subscription_fetch_failed";
    public const string SubscriptionSystemProxyUnavailable = "proxy.subscription_system_proxy_unavailable";
    public const string GeodataUnavailable = "proxy.geodata_unavailable";
    public const string GeodataInvalid = "proxy.geodata_invalid";
}

public static class ProxyApiRoutes
{
    public const string Proxy = $"/{RelaxKonOS.Protocol.Common.RelaxKonOsEndpoints.ApiVersionPrefix}/proxy";
    public const string Overview = Proxy;
    public const string Runtime = Proxy + "/runtime";
    public const string LifecyclePattern = "/lifecycle/{action}";
    public const string Tun = Proxy + "/tun";
    public const string Profiles = Proxy + "/profiles";
    public const string Subscriptions = Proxy + "/subscriptions";
    public const string SubscriptionPattern = "/subscriptions/{subscriptionId:guid}";
    public const string SubscriptionBackupPattern = "/subscriptions/{subscriptionId:guid}/backup";
    public const string SubscriptionRestore = Subscriptions + "/restore";
    public const string SubscriptionOrphans = Subscriptions + "/removal/orphans";
    public const string SubscriptionUninstallReviewPattern = SubscriptionPattern + "/uninstall/review";
    public const string SubscriptionUninstallAuthorizePattern = SubscriptionPattern + "/uninstall/authorize";
    public const string ProfileUninstallReviewPattern = ProfilePattern + "/uninstall/review";
    public const string ProfileUninstallAuthorizePattern = ProfilePattern + "/uninstall/authorize";
    public const string UninstallRevokePattern = "/uninstall/revoke";
    public static bool IsUninstallAuthorizationId(string? id) => id is { Length: 101 } && id[36] == '-' &&
        (id.StartsWith("prf-", StringComparison.Ordinal) || id.StartsWith("sub-", StringComparison.Ordinal)) &&
        id[4..36].All(char.IsAsciiHexDigitLower) && id[37..].All(char.IsAsciiHexDigitLower);
    public const string SubscriptionRemovalReviewPattern = SubscriptionPattern + "/removal/review";
    public const string SubscriptionRemovalApplyPattern = SubscriptionPattern + "/removal/apply";
    public const string SubscriptionRemovalReceipts = Subscriptions + "/removal/receipts";
    public const string SubscriptionRefreshPattern = "/subscriptions/{subscriptionId:guid}/refresh";
    public const string SubscriptionContentPattern = "/subscriptions/{subscriptionId:guid}/content";
    public const string SubscriptionActivatePattern = "/subscriptions/{subscriptionId:guid}/activate";
    public const string ProfilePattern = "/profiles/{profileId:guid}";
    public const string ProfileRemovalReviewPattern = ProfilePattern + "/removal/review";
    public const string ProfileRemovalApplyPattern = ProfilePattern + "/removal/apply";
    public const string ProfileRemovalReceipts = Profiles + "/removal/receipts";
    public const string ProfileConfigurationPattern = "/profiles/{profileId:guid}/configuration";
    public const string Groups = Proxy + "/groups";
    public const string GroupSelectionPattern = "/groups/{groupName}/selection";
    public const string Connections = Proxy + "/connections";
    public const string Traffic = Proxy + "/traffic";
    public const string ConnectionPattern = "/connections/{connectionId}";
    public const string Logs = Proxy + "/logs";
    public const string ControllerConfiguration = Proxy + "/controller-config";
    public const string Settings = Proxy + "/settings";
    public const string Recovery = Proxy + "/recovery";
    public const string OperationsPattern = "/operations/{operationId:guid}";
    public const string RuntimeExternalDetection = Runtime + "/detect-external";
    public const string RuntimeReleases = Runtime + "/releases";
    public const string Lifecycle = Proxy + "/lifecycle/{action}";
    public const string TunEnable = Tun + "/enable";
    public const string TunDisable = Tun + "/disable";
    public const string TunEmergencyDisable = Tun + "/emergency-disable";
    public const string ProfileActivatePattern = "/profiles/{profileId:guid}/activate";
    public const string ProfileConfigurationApplyPattern = "/profiles/{profileId:guid}/configuration/apply";
    public const string SubscriptionsRefresh = Subscriptions + "/refresh";
    public const string SubscriptionDownloadOptions = Subscriptions + "/download-options";
    public const string Routing = Proxy + "/routing";
    public const string GroupProxyDelayPattern = "/groups/{groupName}/proxies/{proxyName}/delay";
}

public sealed record ProxyEngineCapabilities(
    [property: JsonPropertyName("supportsConfigurationValidation")] bool SupportsConfigurationValidation,
    [property: JsonPropertyName("supportsReload")] bool SupportsReload,
    [property: JsonPropertyName("supportsGroups")] bool SupportsGroups,
    [property: JsonPropertyName("supportsConnections")] bool SupportsConnections,
    [property: JsonPropertyName("supportsBoundedLogs")] bool SupportsBoundedLogs,
    [property: JsonPropertyName("supportsDnsStatus")] bool SupportsDnsStatus);

public sealed record ProxyPlatformCapabilities(
    [property: JsonPropertyName("supportsTun")] bool SupportsTun,
    [property: JsonPropertyName("supportsAutoRoute")] bool SupportsAutoRoute,
    [property: JsonPropertyName("supportsAutoRedirect")] bool SupportsAutoRedirect,
    [property: JsonPropertyName("supportsDnsHijack")] bool SupportsDnsHijack,
    [property: JsonPropertyName("supportsNamedPipeController")] bool SupportsNamedPipeController,
    [property: JsonPropertyName("supportsUnixSocketController")] bool SupportsUnixSocketController,
    [property: JsonPropertyName("systemProxy"), JsonRequired] ProxySystemProxyCapabilities SystemProxy,
    [property: JsonPropertyName("problemCode")] string ProblemCode = "");

/// <summary>Actual host writers, not an inference from the host's operating-system name.</summary>
public sealed record ProxySystemProxyCapabilities(
    [property: JsonPropertyName("supported"), JsonRequired] bool Supported,
    [property: JsonPropertyName("supportsPac"), JsonRequired] bool SupportsPac,
    [property: JsonPropertyName("loginEnvironment"), JsonRequired] bool LoginEnvironment,
    [property: JsonPropertyName("desktopSession"), JsonRequired] bool DesktopSession);

public sealed record ProxyHealthDto(
    [property: JsonPropertyName("runtimeState")] ProxyRuntimeState RuntimeState,
    [property: JsonPropertyName("tunState")] ProxyTunState TunState,
    [property: JsonPropertyName("state")] ProxyHealthState State,
    [property: JsonPropertyName("controllerReachable")] bool ControllerReachable,
    [property: JsonPropertyName("networkReachable")] bool NetworkReachable,
    [property: JsonPropertyName("managementRouteSafe")] bool ManagementRouteSafe,
    [property: JsonPropertyName("problemCode")] string ProblemCode = "");

public sealed record ProxyRuntimeDto(
    [property: JsonPropertyName("engineId")] string EngineId,
    [property: JsonPropertyName("mode")] ProxyRuntimeMode Mode,
    [property: JsonPropertyName("state")] ProxyRuntimeState State,
    [property: JsonPropertyName("version")] string? Version,
    [property: JsonPropertyName("previousVersion")] string? PreviousVersion,
    [property: JsonPropertyName("integrityVerified")] bool IntegrityVerified,
    [property: JsonPropertyName("externalPathConfigured")] bool ExternalPathConfigured,
    [property: JsonPropertyName("problemCode")] string ProblemCode = "");

public sealed record ProxyProfileDto(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("engineId")] string EngineId,
    [property: JsonPropertyName("isActive")] bool IsActive,
    [property: JsonPropertyName("revision")] long Revision,
    [property: JsonPropertyName("createdAt")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("updatedAt")] DateTimeOffset UpdatedAt);

/// <summary>Safe subscription metadata. The source URL is encrypted server-side and is never returned.</summary>
public sealed record ProxySubscriptionDto(
    [property: JsonPropertyName("id")] Guid Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("profileId")] Guid ProfileId,
    [property: JsonPropertyName("isActive")] bool IsActive,
    [property: JsonPropertyName("lastUpdatedAt")] DateTimeOffset? LastUpdatedAt,
    [property: JsonPropertyName("createdAt")] DateTimeOffset CreatedAt,
    [property: JsonPropertyName("updatedAt")] DateTimeOffset UpdatedAt);

/// <summary>Read-only source content requested by a privileged user. The source URL is never included.</summary>
public sealed record ProxySubscriptionContentDto(Guid SubscriptionId, string Content, DateTimeOffset RetrievedAt);
public sealed record ProxySubscriptionBackup(byte[] Data)
{
    public const int MaximumBytes = 16 * 1024;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RestoreProxySubscriptionRequest(byte[] Data, string SourceUrl, bool Confirmed = false)
{
    public override string ToString() => nameof(RestoreProxySubscriptionRequest);
}
public sealed record OrphanedProxySubscription(Guid SubscriptionId, Guid ProfileId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SubscriptionRemovalReview(string PlanId, Guid SubscriptionId, Guid ProfileId,
    bool ProfileMissing, DateTimeOffset ExpiresAt, string Proof)
{
    public override string ToString() => nameof(SubscriptionRemovalReview);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SubscriptionRemovalRequest(SubscriptionRemovalReview Review, Guid ConfirmedSubscriptionId);

public sealed record SubscriptionRemovalReceipt(string PlanId, Guid SubscriptionId, Guid ProfileId,
    bool ProfileMissing, DateTimeOffset RemovedAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProfileRemovalReview(string PlanId, Guid ProfileId, string Name, long Revision,
    DateTimeOffset ExpiresAt, string Proof)
{
    public override string ToString() => nameof(ProfileRemovalReview);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ProfileRemovalRequest(ProfileRemovalReview Review, Guid ConfirmedProfileId);

public sealed record ProfileRemovalReceipt(string PlanId, Guid ProfileId, long Revision, DateTimeOffset RemovedAt);

public sealed record ProxySubscriptionDownloadOptionsDto(bool SystemProxyAvailable);

public sealed record ProxyGroupDto(string Name, string Type, string? Selected, IReadOnlyList<string> Proxies);
public sealed record ProxyRoutingModeDto(ProxyRoutingMode Mode, string ProblemCode = "");
public sealed record ProxyDelayDto(string ProxyName, int? DelayMilliseconds, bool TimedOut, string ProblemCode = "");
public sealed record TestProxyDelayRequest(string Url, int TimeoutMilliseconds = 5000);
public sealed record ProxyConnectionDto(string Id, string Network, string Source, string Destination, string Rule, string Chains, DateTimeOffset StartedAt);
/// <summary>Bounded, controller-neutral traffic counters sampled from the active proxy engine.</summary>
public sealed record ProxyTrafficDto(long UploadBytesPerSecond, long DownloadBytesPerSecond, long UploadTotalBytes, long DownloadTotalBytes, long MemoryBytes, string ProblemCode = "");
public sealed record ProxyLogEntryDto(DateTimeOffset Timestamp, string Level, string Message);
public sealed record ProxyDnsStatusDto(bool Enabled, bool HijackEnabled, string? Mode, string ProblemCode = "");

public sealed record ProxyControllerConfigurationDto(ProxyRoutingModeDto Routing, ProxyDnsStatusDto Dns);
/// <summary>Managed subset of Mihomo's top-level TUN configuration. Enabling TUN remains a separate protected operation.</summary>
public sealed record ProxyTunSettingsDto(
    string Stack,
    string DeviceName,
    bool AutoRoute,
    bool StrictRoute,
    bool AutoDetectInterface,
    string DnsHijack,
    int Mtu)
{
    public static ProxyTunSettingsDto Default { get; } = new("mixed", "Mihomo", true, false, true, "any:53", 1500);
}
/// <summary>Managed host proxy options. PAC auto-detection is available only when the platform advertises it.</summary>
public sealed record ProxySystemProxyOptionsDto(
    bool UsePac = false,
    bool GuardEnabled = false,
    int GuardIntervalSeconds = 30,
    bool UseDefaultBypass = true,
    string BypassList = "")
{
    public static ProxySystemProxyOptionsDto Default { get; } = new();
}
public sealed record ProxySettingsDto(bool SystemProxyEnabled, bool AllowLan, bool DnsEnabled, bool Ipv6Enabled, bool UnifiedDelay,
    string LogLevel, int MixedPort, bool AllowInsecureSubscriptionSources = false, string SystemProxyHost = "127.0.0.1",
    ProxyTunSettingsDto? Tun = null, ProxySystemProxyOptionsDto? SystemProxy = null);
/// <summary>Metadata for the locally staged GeoIP database. The original Server path is never exposed.</summary>
public sealed record ProxyRecoveryStatusDto(bool RecoveryRequired, bool HasRecoveryMarker, DateTimeOffset? MarkerCreatedAt, string ProblemCode = "");
public sealed record ProxyOperationDto(Guid OperationId, string Kind, ProxyOperationState State, string Stage, string ProblemCode, DateTimeOffset? StartedAt, DateTimeOffset? CompletedAt);

public sealed record ProxyOverviewDto(string EngineId, ProxyEngineCapabilities EngineCapabilities, ProxyPlatformCapabilities PlatformCapabilities,
    ProxyRuntimeDto Runtime, ProxyHealthDto Health, ProxyOperatingMode OperatingMode, ProxyProfileDto? ActiveProfile,
    int ActiveConnections, ProxyRecoveryStatusDto Recovery, string? OperatingSystem = null);

public sealed record UpsertProxyProfileRequest(string Name, string EngineId, long? ExpectedRevision = null);
public sealed record ImportProxySubscriptionRequest(string Url, string? Name = null,
    ProxySubscriptionDownloadRoute DownloadRoute = ProxySubscriptionDownloadRoute.Direct);
public sealed record SelectProxyGroupRequest(string Proxy);
public sealed record ProxyTunRequest(Guid ProfileId);
public sealed record ProxyRuntimeRequest(string EngineId, string? Version = null, string? ExternalPath = null);
public sealed record ProxyRuntimeReleaseDto(string Version, string Url, bool Recommended);
public sealed record ProxyLifecycleRequest(bool Confirmed = false);
public sealed record ApplyProxyConfigurationRequest(string Yaml);
public sealed record UpdateProxySettingsRequest(bool SystemProxyEnabled, bool AllowLan, bool DnsEnabled, bool Ipv6Enabled, bool UnifiedDelay,
    string LogLevel, int MixedPort, bool AllowInsecureSubscriptionSources = false, string SystemProxyHost = "127.0.0.1",
    ProxyTunSettingsDto? Tun = null, ProxySystemProxyOptionsDto? SystemProxy = null);
/// <summary>Selects a GeoIP database already accessible to the RelaxKonOS Server service account.</summary>
public sealed record ProxyOperationAcceptedDto(Guid OperationId);

public sealed record ProxyUninstallAuthorization(string PlanId, string DataId, Guid RecordId,
    string AuthorizationId, DateTimeOffset ExpiresAt)
{
    public override string ToString() => nameof(ProxyUninstallAuthorization);
}
