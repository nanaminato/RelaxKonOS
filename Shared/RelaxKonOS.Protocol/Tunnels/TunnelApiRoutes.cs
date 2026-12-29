using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.Tunnels;

/// <summary>Stable, host-side tunnel-management routes. Clients must use these constants.</summary>
public static class TunnelApiRoutes
{
    private const string V1 = RelaxKonOsEndpoints.ApiVersionPrefix;
    public const string Tunnels = $"/{V1}/tunnels";
    public const string GrantAccess = $"{Tunnels}/instance-access/grant";
    public const string RevokeAccess = $"{Tunnels}/instance-access/revoke";
    public const string ReviewUninstall = $"{Tunnels}/uninstall/review";
    public const string AuthorizeUninstall = $"{Tunnels}/uninstall/authorize";
    public const string RevokeUninstall = $"{Tunnels}/uninstall/revoke";
    public static bool IsUninstallAuthorizationId(string? id) => id is { Length: 101 } && id[36] == '-' &&
        (id.StartsWith("tpf-", StringComparison.Ordinal) || id.StartsWith("tdf-", StringComparison.Ordinal)) &&
        id[4..36].All(char.IsAsciiHexDigitLower) && id[37..].All(char.IsAsciiHexDigitLower);

    public const string ReviewRemoval = $"{Tunnels}/removals/review";
    public const string ApplyRemoval = $"{Tunnels}/removals/apply";
    public const string RemovalReceipt = $"{Tunnels}/removals/{{operationId:guid}}";
    public static string ReceiptForRemoval(Guid operationId) => $"{Tunnels}/removals/{operationId:D}";
    public const string Drafts = $"{Tunnels}/drafts";
    public const string Instances = $"{Tunnels}/instances";
    public const string InstanceProxies = $"{Instances}/{{instanceRef}}/proxies";
    public const string Bind = $"{Tunnels}/bindings";
    public const string Unbind = $"{Bind}/remove";
    public const string PublishPreview = $"{Tunnels}/publications/preview";
    public const string PublishApply = $"{Tunnels}/publications/apply";
    public const string PublicationStatus = $"{Tunnels}/publications/{{operationId:guid}}";
    public const string Profiles = $"{Tunnels}/profiles";
    public const string ProfilePattern = "/profiles/{profileId:guid}";
    public const string ProfilesPattern = "/profiles";
    public const string TunnelPattern = "/{tunnelId:guid}";
    public const string CollectionPattern = "";
    public const string ApplyProfile = $"{Profiles}/{{profileId}}/apply";
    public const string ApplyProfilePattern = "/profiles/{profileId:guid}/apply";
    public const string StopProfile = $"{Profiles}/{{profileId}}/stop";
    public const string StopProfilePattern = "/profiles/{profileId:guid}/stop";
    public const string ProfileSecret = $"{Profiles}/{{profileId}}/secret";
    public const string ProfileSecretPattern = "/profiles/{profileId:guid}/secret";
    public const string ProfileLogs = $"{Profiles}/{{profileId}}/logs";
    public const string ProfileLogsPattern = "/profiles/{profileId:guid}/logs";
    public const string Runtime = $"{Tunnels}/runtime";
    public const string RuntimePattern = "/runtime";
    public const string RuntimeDetectExternal = $"{Runtime}/external/detect";
    public const string RuntimeDetectExternalPattern = "/runtime/external/detect";
    public const string RuntimeDownload = $"{Runtime}/download";
    public const string RuntimeDownloadPattern = "/runtime/download";
    public const string ManagedFrps = $"{Tunnels}/frps";
    public const string ManagedFrpsPattern = "/frps";
    public const string ManagedFrpsEditor = $"{ManagedFrps}/editor";
    public const string ManagedFrpsEditorPattern = "/frps/editor";
    public const string ManagedFrpsStart = $"{ManagedFrps}/start";
    public const string ManagedFrpsStartPattern = "/frps/start";
    public const string ManagedFrpsStop = $"{ManagedFrps}/stop";
    public const string ManagedFrpsStopPattern = "/frps/stop";
    public const string ManagedFrpsLogs = $"{ManagedFrps}/logs";
    public const string ManagedFrpsLogsPattern = "/frps/logs";
    public const string ManagedFrpsAudit = $"{ManagedFrps}/audit";
    public const string ManagedFrpsAuditPattern = "/frps/audit";
}
