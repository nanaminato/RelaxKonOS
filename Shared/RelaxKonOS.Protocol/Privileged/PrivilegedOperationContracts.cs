using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Settings;
using RelaxKonOS.Protocol.Observability;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Protocol.SystemMonitor;
using RelaxKonOS.Protocol.GatewayProxy;

namespace RelaxKonOS.Protocol.Privileged;

/// <summary>Versioning and size limits for the local Helper protocol.</summary>
public static class PrivilegedOperationProtocol
{
    public const string Version = "1.2";
    public const int MaximumRequestBytes = 16 * 1024 * 1024;
    public const int MaximumFileContentBytes = 12 * 1024 * 1024;
}

/// <summary>
/// Closed set of operations understood by the local Helper. Do not add a command, executable,
/// shell, argument list, working directory, or privileged process environment fields.
/// Dedicated structured host configuration operations are permitted; execution environment injection is not.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<PrivilegedOperationKind>))]
public enum PrivilegedOperationKind
{
    TailscaleInstallerQuery,
    TailscaleInstallerExecute,
    TailscaleInstallerRecover,
    RuntimeSources,
    RuntimeCatalogGet,
    RuntimeCatalogRefresh,
    SingBoxRuntimeQuery,
    SingBoxRuntimePlan,
    SingBoxRuntimeExecute,
    SingBoxRuntimeRecover,
    /// <summary>Records a cancellation request for one running transaction. It only writes the request
    /// marker, so it never blocks behind the instance lock the transaction itself holds; the running
    /// transaction decides whether it is still before the switch checkpoint.</summary>
    SingBoxRuntimeCancel,
    /// <summary>Reads the unfinished transaction and the fixed host's live service observation.</summary>
    SingBoxRuntimeRecoveryQuery,
    /// <summary>Stops the managed service and disables its start-on-boot registration. The ledger is not touched.</summary>
    SingBoxRuntimeRecoveryStop,
    /// <summary>Closes an unrecoverable transaction after the host proves nothing is running.</summary>
    SingBoxRuntimeRecoveryClose,
    /// <summary>Reads Mihomo ownership and original operation evidence without probing installation prerequisites.</summary>
    MihomoRuntimeQuery,
    MihomoRuntimePlan,
    MihomoRuntimeExecute,
    MihomoRuntimeRecover,
    MihomoRuntimeCancel,
    MihomoRuntimeRecoveryQuery,
    MihomoRuntimeRecoveryStop,
    MihomoRuntimeRecoveryClose,
    MihomoRuntimeConfigure,
    /// <summary>Places the declared GEO resource set from the installed package into the managed data directory.</summary>
    MihomoRuntimeResources,
    MihomoRuntimeResourceQuery,
    /// <summary>Stops the active committed TUN with a distinct stop operation ID and its original publication ID.</summary>
    MihomoRuntimeTunStop,
    MihomoRuntimeTunStart,
    MihomoRuntimeTunRestart,
    ProxyServerStatus,
    ProxyServerAction,
    ProxyServerValidate,
    ProxyServerApply,
    ProxyServerGenerateKeys,
    ManagedRuntime,
    FileRead,
    FileListDirectory,
    FileWrite,
    FileDelete,
    FileRename,
    FileMove,
    FileCopy,
    FileUpload,
    /// <summary>Appends one chunk of an upload session's staging file at an explicit offset. The Helper
    /// re-validates the staging name shape, so this can never address an arbitrary file.</summary>
    FileUploadChunk,
    /// <summary>Publishes a staging file as its destination inside the same directory. The destination
    /// is named by a single file-name component, never by a full path.</summary>
    FileUploadCommit,
    FileCreateDirectory,
    FileGetSpecialLocations,
    FileGetInfo,
    FileGetProperties,
    FileSetUnixPermissions,
    FileSetUnixOwnership,
    FileGetStagingLength,
    FileDeleteStaging,
    FileCreateStaging,
    NativeServiceAction,
    NginxSystemServiceAction,
    NginxTrackedReload,
    NginxTrackedLifecycle,
    NginxReloadReceipt,
    NginxRetireReloadReceipt,
    NginxServiceIdle,
    NginxFirstWebsiteCheck,
    NginxPackageInstall,
    /// <summary>
    /// Installs the exact Debian package identity a caller froze. The Helper re-resolves the package
    /// itself and refuses when the version, repository or digest moved, so a stale freeze can never
    /// install something else. A package transaction has no supported rollback.
    /// </summary>
    NginxPackageUninstall,
    /// <summary>
    /// Read-only resolution of the Nginx package the host's own package manager would install.
    /// It reads signed repository metadata and never downloads, installs, or changes a source.
    /// </summary>
    MySqlQuery,
    MySqlExecute,
    PostgreSqlQuery,
    PostgreSqlInstallPlan,
    PostgreSqlMaintenancePlan,
    PostgreSqlMigrationPlan,
    PostgreSqlBackupScheduleQuery,
    PostgreSqlExecute,
    PostgreSqlRecover,
    ComponentPackageQuery,
    ComponentPackageInstall,
    ComponentPackageChange,
    ComponentPackageRecover,
    /// <summary>Read-only resolution of one module-declared package against the Helper's own approved
    /// source policy. It never downloads, installs or changes a package.</summary>
    ModulePackageQuery,
    /// <summary>Applies one frozen module package transaction after the Helper re-resolves and matches
    /// the exact frozen identity. Never a free-form package manager invocation.</summary>
    ModulePackageApply,
    /// <summary>Read-only observation of one path inside a Host-approved module file root.</summary>
    ModuleFileQuery,
    /// <summary>Publishes or deletes one configuration file after matching the frozen observation.</summary>
    ModuleFileApply,
    /// <summary>Read-only structural digest of one Host-approved module data root.</summary>
    ModuleDataQuery,
    /// <summary>Preserves, backs up or deletes one data root after matching the frozen observation.</summary>
    ModuleDataApply,
    /// <summary>Read-only observation of one Host-approved database-management instance.</summary>
    ModuleApplicationQuery,
    /// <summary>Runs one typed application-management action through the Helper's own credential store.</summary>
    ModuleApplicationApply,
    NginxArchiveQuery,
    NginxArchiveInstall,
    FrpArchiveCatalog,
    NginxConfigurationTest,
    NginxRuntimeStatus,
    NginxWriteManagedFile,
    NginxMoveManagedFile,
    NginxDeleteManagedFile,
    NginxGrantStaticSiteReadAccess,
    ProxyMihomoServiceAction,
    ProxyMihomoInstallSystemService,
    ProxyMihomoRemoveSystemService,
    LinuxSystemProxyRead,
    LinuxSystemProxyApply,
    GitPackageInstall,
    DockerEngineInstall,
    HostTimeRead,
    TailscaleStatus,
    TailscaleControlRead,
    TailscaleControlExecute,
    TailscaleControlReceipt,
    TailscaleRecoveryRead,
    TailscaleRecoveryClose,
    TailscaleRecoveryReceipt,
    /// <summary>Publishes the confirmed first-login intent before the fixed native login command.</summary>
    TailscaleLoginBegin,
    /// <summary>Reads the URL-free login baseline so Server can prepare a confirmed plan.</summary>
    TailscaleLoginObserve,
    /// <summary>Reads the original login receipt. Missing evidence stays unknown, never success.</summary>
    TailscaleLoginReceipt,
    /// <summary>Re-reads the original challenge through the dedicated short-lived delivery path.</summary>
    TailscaleLoginChallenge,
    /// <summary>Reads a stable login observation for manual recovery preview.</summary>
    TailscaleLoginRecoveryRead,
    /// <summary>Closes one unresolved login attempt after explicit confirmation and revision agreement.</summary>
    TailscaleLoginClose,
    /// <summary>Reads the original login closure evidence.</summary>
    TailscaleLoginRecoveryReceipt,
    HostNetworkRead,
    HostNetworkApply,
    HostNetworkConfirm,
    HostTimeApply,
    HostIdentityRead,
    HostIdentityApply,
    HostEnvironmentRead,
    HostEnvironmentApply,
    // Retired COM and direct UFW mutation slots are never reassigned.
    FirewallUfwStatus = HostEnvironmentApply + 8,
    SmbDetect = FirewallUfwStatus + 6,
    SmbPackageInstall,
    SmbServiceAction,
    // Retired private configuration read.
    SmbReadUsers = SmbServiceAction + 2,
    // Retired creation, full write, removal and global policy slots stay unused.
    SmbSetUserEnabled = SmbReadUsers + 5,
    SmbSetUserPassword,
    AuthenticateSystemUser,
    /// <summary>Checks the current host sudo policy for a canonical Linux account. This is a
    /// classification query, never an authorization grant.</summary>
    CheckHostAdministrator,
    /// <summary>Writes the fixed Linux docker.service proxy drop-in and restarts the daemon.</summary>
    DockerEngineConfigureProxy,
    /// <summary>Starts, stops, or restarts the fixed Linux <c>docker.service</c> unit.</summary>
    DockerEngineServiceAction,
    /// <summary>Returns bounded raw process measurements from the privileged host context.</summary>
    ProcessSnapshot,
    /// <summary>Terminates one host process instance after validating its PID and creation time.</summary>
    ProcessTerminate,
    /// <summary>Returns a PNG or SVG icon for one verified host process instance.</summary>
    ProcessIcon,
    SquidStatus,
    SquidValidateConfiguration = SquidStatus + 2,
    SquidAccountsRead,
    SquidAccountMutate,
    SquidConfigurationReceipt,
    ProxyServerPublicationReceipt,
    ProxyServerRecoverPublication,
    LinuxSystemProxyApplyTracked,
    LinuxSystemProxyReceipt,
    SquidLifecycleReceipt,
    SquidTrackedLifecycle,
    SquidAccountReceipt,
    MihomoProbeWitnessRegister,
    MihomoProbeWitnessRead,
    MihomoProbeHostStart,
    MihomoProbeHostComplete,
    MihomoProbeHostConfirmUndispatched,
    /// <summary>Reads the Mihomo installation inventory with the current Host prerequisite report.</summary>
    MihomoRuntimeInventoryQuery,
    MihomoRuntimeResponsibilityQuery,
    SingBoxComponentObservation,
    MihomoComponentObservation,
    SmbObserveWindowsShares,
    SmbObserveLinuxShares,
    SmbPreviewLinuxPatch,
    SmbPreviewWindowsRemark,
    SmbApplyWindowsRemark,
    SmbPreviewWindowsPermissions,
    SmbApplyWindowsPermissions,
    SmbCreateWindowsShare,
    SmbPreviewWindowsCreation,
    FirewallObserveWindowsRules,
    TailscaleObserveNode,
    SquidObserveConfiguration,
    SquidObserveRuntime,
    SquidValidateListener,
    FrpcObserveService,
    FrpcPreviewService,
    FrpcPublishService,
    FrpcPublicationStatus,
    SquidPublishListener,
    SquidListenerReceipt,
    NginxObserveSites,
    NginxReviewSite,
    NginxPublishSite,
    NginxSiteReceipt,
    SmbPublishLinuxPatch,
    DockerEngineServiceObservation,
    DockerEngineProxyObservation,
    FirewallUfwGuard,
    DockerEngineAvailability,
    FirewallWindowsGuard,
    InspectPersonalNginxRetention,
    NginxSealPublicationReload,
}

/// <summary>
/// Non-secret outcome of the fixed Linux system-account authentication operation. This is
/// deliberately separate from transport success: callers can distinguish a rejected password
/// from an unavailable Helper without receiving PAM diagnostics or account secrets.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<SystemAuthenticationResult>))]
public enum SystemAuthenticationResult
{
    Success,
    InvalidCredentials,
    AccountLocked,
    PasswordExpired,
    AccountUnavailable,
    PermissionDenied,
    PamError,
    InternalError,
}

[JsonConverter(typeof(JsonStringEnumConverter<PrivilegedFileAuthorizationSource>))]
public enum PrivilegedFileAuthorizationSource { ManualGrant, HostAdministrator, HostRoot }

[JsonConverter(typeof(JsonStringEnumConverter<PrivilegedServiceAction>))]
public enum PrivilegedServiceAction
{
    Start,
    Stop,
    Restart,
}

[JsonConverter(typeof(JsonStringEnumConverter<NginxSystemServiceAction>))]
public enum NginxSystemServiceAction
{
    Start,
    Stop,
    Restart,
    Reload,
    Enable,
    Disable,
    EnableAndStart,
    DisableAndStop,
}

[JsonConverter(typeof(JsonStringEnumConverter<ProxyMihomoServiceAction>))]
public enum ProxyMihomoServiceAction
{
    DaemonReload,
    Enable,
    Disable,
    Start,
    Stop,
    Restart,
    TryRestart,
}

/// <summary>Closed SMB service verbs. The SMB Helper never accepts a service identifier.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SmbServiceAction>))]
public enum SmbServiceAction { Start, Stop, Restart, Reload }

/// <summary>Helper-side permission shape. It is not an HTTP contract and contains no native config text.</summary>
public sealed record SmbSharePermissionRequest(string Principal, string Access);

/// <summary>Helper-side share shape. Serialization is generated by the Server; arbitrary Samba syntax is impossible.</summary>
public sealed record SmbManagedShareRequest(string Id, string Name, string Path, string? Description, bool ReadOnly, bool Enabled,
    bool GuestAllowed, IReadOnlyList<SmbSharePermissionRequest> Permissions);

/// <summary>
/// Non-secret result of the fixed Windows SMB Server security baseline. The snapshot is a hash;
/// raw server configuration (including any administrator-owned null-session entries) never leaves
/// the LocalSystem Helper.
/// </summary>
public sealed record SmbWindowsServerSecuritySnapshot(string SnapshotHash, bool Smb1Enabled, bool Smb2Enabled,
    bool AuthenticatedUserSharingEnabled, bool NullSessionsDisabled, bool Compliant);

public enum SmbDaclState { Unreadable, Absent, Empty, Present }
public sealed record SmbWindowsItem(FileServices.FileShareDto Share, SmbDaclState Dacl,
    string? DescriptorHash, bool HasDeny, bool HasInherited, [property: JsonRequired] uint MaxUses,
    [property: JsonRequired] uint NativePermissions, [property: JsonRequired] bool PermissionProjectionLossless,
    [property: JsonRequired] string? DirectoryIdentity)
{
    // Includes the whole self-relative descriptor via its digest, not an allow-only projection.
    // CurrentUses varies with clients connecting and is deliberately excluded.
    public string? Fingerprint()
    {
        if (Dacl == SmbDaclState.Unreadable || !Enum.IsDefined(Dacl) ||
            DirectoryIdentity is not { Length: 64 } || !DirectoryIdentity.All(Uri.IsHexDigit) ||
            DescriptorHash is not { Length: 64 } || !DescriptorHash.All(Uri.IsHexDigit)) return null;
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new object?[]
        {
            "windows-smb-502-directory", Share.Name, Share.Path, DirectoryIdentity, Share.Description, Share.ReadOnly, Share.Enabled,
            Share.GuestAllowed, MaxUses, NativePermissions, Dacl, DescriptorHash, HasDeny, HasInherited
        });
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SmbLinuxPatchQuery(string TargetId, string ExpectedRevision, string? Description, bool? ReadOnly,
    [property: JsonRequired] bool RemoveDefinition)
{
    public bool IsValid() => TargetId is { Length: 69 } && TargetId.StartsWith("disk-", StringComparison.Ordinal)
        && TargetId[5..].All(Uri.IsHexDigit) && ExpectedRevision is { Length: 64 } && ExpectedRevision.All(Uri.IsHexDigit)
        && (RemoveDefinition ? Description == null && ReadOnly == null : Description != null || ReadOnly != null)
        && (Description == null ||
            Description.Length <= 255 && !Description.Any(char.IsControl));
}

public sealed record SmbLinuxPatchEvidence(string? BeforeHash, string? AfterHash, bool? ReloadRequired, string? Blocker,
    bool CandidateValidated = false, string? AccessPolicyRevision = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SmbLinuxPatchCommand(SmbLinuxPatchQuery Query, SmbLinuxPatchEvidence Evidence)
{
    public bool IsValid() => Query is not null && Query.IsValid()
        && (Query is { Description.Length: > 0, ReadOnly: null } && Evidence is { AccessPolicyRevision: null }
            || Query is { Description: null, ReadOnly: not null } or { RemoveDefinition: true }
                && Evidence is { ReloadRequired: true } && Evidence.AccessPolicyRevision is { Length: 64 } revision && revision.All(Uri.IsHexDigit))
        && Evidence is { BeforeHash.Length: 64, AfterHash.Length: 64, ReloadRequired: not null, Blocker: null, CandidateValidated: true }
        && Evidence.BeforeHash != Evidence.AfterHash && Evidence.BeforeHash.All(Uri.IsHexDigit) && Evidence.AfterHash.All(Uri.IsHexDigit);
}

public enum SambaPatchOutcome { Conflict, Rejected, ConfigurationOnly, Reloaded, Compensated, ReconciliationRequired }
public sealed record SmbLinuxPatchReceipt(Guid OperationId, SambaPatchOutcome Outcome, string? PublishedRevision);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SmbWindowsRemarkQuery(string Name, string ExpectedRevision, string Description)
{
    public bool IsValid() => Name is { Length: > 0 and <= 80 } && !Name.EndsWith('$') &&
        Name.Trim() == Name && !Name.Any(c => char.IsControl(c) || c is '\\' or '/' or '[' or ']' or '=') &&
        ExpectedRevision is { Length: 64 } && ExpectedRevision.All(Uri.IsHexDigit) &&
        Description is { Length: > 0 and <= 255 } && Description.Trim() == Description &&
        !Description.Any(char.IsControl);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SmbWindowsRemarkEvidence(string ExpectedAfterRevision, string Proof);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SmbWindowsRemarkWrite(SmbWindowsRemarkQuery Query, SmbWindowsRemarkEvidence Evidence)
{
    public bool IsValid() => Query != null && Query.IsValid()
        && Evidence is { ExpectedAfterRevision.Length: 64, Proof.Length: 64 }
        && Evidence.ExpectedAfterRevision.All(Uri.IsHexDigit) && Evidence.Proof.All(Uri.IsHexDigit)
        && Query.ExpectedRevision != Evidence.ExpectedAfterRevision;
}

public enum RemarkOutcome { Conflict = 1, Committed, Compensated, ReconciliationRequired, Unknown }

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SmbWindowsRemarkReceipt([property: JsonRequired] Guid OperationId,
    [property: JsonRequired] SmbWindowsRemarkEvidence Evidence, [property: JsonRequired] RemarkOutcome Outcome);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SmbWindowsCreationEvidence([property: JsonRequired] string Fingerprint,
    [property: JsonRequired] string Proof, [property: JsonRequired] string DirectoryIdentity)
{
    public bool IsValid() => Fingerprint is { Length: 64 } && Fingerprint.All(Uri.IsHexDigit)
        && Proof is { Length: 64 } && Proof.All(Uri.IsHexDigit)
        && DirectoryIdentity is { Length: 64 } && DirectoryIdentity.All(Uri.IsHexDigit);
}
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SmbWindowsWriteReceipt([property: JsonRequired] Guid OperationId,
    [property: JsonRequired] SmbWindowsCreationEvidence Evidence);
public sealed record SmbWindowsInventory([property: JsonRequired] bool Complete,
    [property: JsonRequired] IReadOnlyList<SmbWindowsItem> Items);

/// <summary>
/// Structured Linux Docker daemon proxy. The Helper validates every value again and can only write
/// it into its own fixed <c>docker.service</c> drop-in; no path, unit name, or command is accepted.
/// User information is forbidden in the unit environment.
/// </summary>
public sealed record DockerProxyConfiguration(string HttpProxy, string HttpsProxy, string NoProxy,
    [property: JsonRequired] bool Enabled, [property: JsonRequired] string ExpectedRevision);

public sealed record DockerProxyObservation([property: JsonRequired] string Revision, [property: JsonRequired] bool Configured);

/// <summary>Stable, non-secret failure classifications returned by a local Helper.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<PrivilegedProblemCode>))]
public enum PrivilegedProblemCode
{
    None,
    InvalidProtocol,
    InvalidRequest,
    UnsupportedOperation,
    DependencyMissing,
    InvalidPath,
    ResourceNotAllowed,
    NotFound,
    AccessDenied,
    Conflict,
    /// <summary>A frozen target no longer matches what the Host resolves now. Nothing was executed.</summary>
    PlanChanged,
    /// <summary>The operation may have changed host state but its final evidence could not be committed.
    /// The Host must treat it as unknown and never replay it automatically.</summary>
    RecoveryRequired,
    ContentTooLarge,
    HelperUnavailable,
    TimedOut,
    RestartRequired,
    InternalError,
    FileBlockedByProtection,
}

/// <summary>
/// Local-only, strongly shaped Helper request. This is intentionally not an HTTP contract and
/// contains no host credential or generic process-execution fields.
/// </summary>
/// <remarks>
/// <para>
/// <c>Offset</c> — Byte offset for FileUploadChunk or FileRead; other operations leave it null.
/// </para>
/// <para>
/// <c>PackageExpectation</c> — The frozen package identity an install must honour. Only the frozen install kind reads it.
/// </para>
/// <para>
/// <c>ModulePackageQuery</c> — Read-only module package resolution question. Only the query verb reads it.
/// </para>
/// <para>
/// <c>ModulePackageApply</c> — Frozen module package transaction. Only the apply verb reads it.
/// </para>
/// <para>
/// <c>ModuleFileQuery</c> — Read-only module file question. Only the query verb reads it.
/// </para>
/// <para>
/// <c>ModuleFileApply</c> — Frozen module configuration publication. Only the apply verb reads it.
/// </para>
/// <para>
/// <c>ModuleDataQuery</c> — Read-only module data question. Only the query verb reads it.
/// </para>
/// <para>
/// <c>ModuleDataApply</c> — Frozen module data-lifecycle action. Only the apply verb reads it.
/// </para>
/// <para>
/// <c>ModuleApplicationQuery</c> — Read-only application-management question. Only the query verb reads it.
/// </para>
/// <para>
/// <c>ModuleApplicationApply</c> — Frozen application-management action. Only the apply verb reads it.
/// </para>
/// <para>
/// <c>DockerServiceAction</c> — Lifecycle action for the fixed Docker daemon and its dedicated activation socket.
/// Callers cannot specify unit names.
/// </para>
/// <para>
/// <c>TailscaleLogin</c> — Confirmed first-login plan. Only the begin verb reads it.
/// </para>
/// <para>
/// <c>TailscaleLoginIdentity</c> — Original login identity for receipt, challenge and recovery verbs.
/// </para>
/// <para>
/// <c>TailscaleLoginClose</c> — Confirmed login closure request. Only the close verb reads it.
/// </para>
/// <para>
/// <c>DownloadProxy</c> — Host download route for the operations that fetch bytes (catalog refresh, runtime
/// execution). The Server resolves it from the saved host preference; the Helper validates it again and it is
/// never stored in a frozen plan, a ledger, or the runtime's own outbound proxy configuration.
/// </para>
/// </remarks>
public sealed record PrivilegedOperationRequest(
    [property: JsonPropertyName("operation")] PrivilegedOperationKind Operation,
    [property: JsonPropertyName("path")] string? Path = null,
    [property: JsonPropertyName("destinationPath")] string? DestinationPath = null,
    [property: JsonPropertyName("newName")] string? NewName = null,
    [property: JsonPropertyName("fileName")] string? FileName = null,
    [property: JsonPropertyName("overwrite")] bool Overwrite = false,
    [property: JsonPropertyName("contentBase64")] string? ContentBase64 = null,
    [property: JsonPropertyName("fileAuthorizationSource")] PrivilegedFileAuthorizationSource? FileAuthorizationSource = null,
    [property: JsonPropertyName("unixMode")] int? UnixMode = null,
    [property: JsonPropertyName("recursive")] bool Recursive = false,
    [property: JsonPropertyName("unixOwner")] string? UnixOwner = null,
    [property: JsonPropertyName("unixGroup")] string? UnixGroup = null,
    [property: JsonPropertyName("offset")] long? Offset = null,
    [property: JsonPropertyName("readCount")] int? ReadCount = null,
    [property: JsonPropertyName("serviceId")] string? ServiceId = null,
    [property: JsonPropertyName("serviceAction")] PrivilegedServiceAction? ServiceAction = null,
    [property: JsonPropertyName("nginxServiceAction")] NginxSystemServiceAction? NginxServiceAction = null,
    [property: JsonPropertyName("componentId")] string? ComponentId = null,
    [property: JsonPropertyName("packageChange")] RelaxKonOS.Protocol.ManagedRuntimes.ComponentPackageChange? PackageChange = null,
    [property: JsonPropertyName("packageRecovery")] RelaxKonOS.Protocol.ManagedRuntimes.ComponentRecoveryRequest? PackageRecovery = null,
    [property: JsonPropertyName("archiveExpectation")] RelaxKonOS.Protocol.ManagedRuntimes.ComponentPinnedArchive? ArchiveExpectation = null,
    [property: JsonPropertyName("packageVersion")] string? PackageVersion = null,
    [property: JsonPropertyName("packageExpectation")] RelaxKonOS.Protocol.ManagedRuntimes.ComponentPackageTarget? PackageExpectation = null,
    [property: JsonPropertyName("modulePackageQuery")] ModulePackageQuery? ModulePackageQuery = null,
    [property: JsonPropertyName("modulePackageApply")] ModulePackageTransaction? ModulePackageApply = null,
    [property: JsonPropertyName("moduleFileQuery")] ModuleFileQuery? ModuleFileQuery = null,
    [property: JsonPropertyName("moduleFileApply")] ModuleFileTransaction? ModuleFileApply = null,
    [property: JsonPropertyName("moduleDataQuery")] ModuleDataQuery? ModuleDataQuery = null,
    [property: JsonPropertyName("moduleDataApply")] ModuleDataTransaction? ModuleDataApply = null,
    [property: JsonPropertyName("moduleApplicationQuery")] ModuleApplicationQuery? ModuleApplicationQuery = null,
    [property: JsonPropertyName("moduleApplicationApply")] ModuleApplicationTransaction? ModuleApplicationApply = null,
    [property: JsonPropertyName("proxyMihomoServiceAction")] ProxyMihomoServiceAction? ProxyMihomoServiceAction = null,
    [property: JsonPropertyName("linuxSystemProxy")] LinuxSystemProxyConfiguration? LinuxSystemProxy = null,
    [property: JsonPropertyName("firewallGuard")] FirewallGuardRequest? FirewallGuard = null,
    [property: JsonPropertyName("firewallNumberedStatus")] bool? FirewallNumberedStatus = null,
    [property: JsonPropertyName("dockerProxy")] DockerProxyConfiguration? DockerProxy = null,
    [property: JsonPropertyName("dockerServiceAction")] DockerDaemonCommand? DockerServiceAction = null,
    [property: JsonPropertyName("smbServiceAction")] SmbServiceAction? SmbServiceAction = null,
    [property: JsonPropertyName("smbUsername")] string? SmbUsername = null,
    [property: JsonPropertyName("smbPassword")] string? SmbPassword = null,
    [property: JsonPropertyName("smbUserEnabled")] bool? SmbUserEnabled = null,
    [property: JsonPropertyName("smbWindowsPermissionWrite")] SmbWindowsPermissionWrite? SmbWindowsPermissionWrite = null,
    [property: JsonPropertyName("smbWindowsPermissions")] SmbWindowsPermissionsQuery? SmbWindowsPermissions = null,
    [property: JsonPropertyName("smbWindowsRemarkWrite")] SmbWindowsRemarkWrite? SmbWindowsRemarkWrite = null,
    [property: JsonPropertyName("smbWindowsRemark")] SmbWindowsRemarkQuery? SmbWindowsRemark = null,
    [property: JsonPropertyName("smbLinuxPatch")] SmbLinuxPatchQuery? SmbLinuxPatch = null,
    [property: JsonPropertyName("smbCreationEvidence")] SmbWindowsCreationEvidence? SmbCreationEvidence = null,
    [property: JsonPropertyName("smbShare")] SmbManagedShareRequest? SmbShare = null,
    [property: JsonPropertyName("systemAuthenticationUsername")] string? SystemAuthenticationUsername = null,
    [property: JsonPropertyName("systemAuthenticationPassword")] string? SystemAuthenticationPassword = null,
    [property: JsonPropertyName("hostAdministratorUsername")] string? HostAdministratorUsername = null,
    [property: JsonPropertyName("hostAdministratorUid")] string? HostAdministratorUid = null,
    [property: JsonPropertyName("environmentTarget")] SettingsTarget? EnvironmentTarget = null,
    [property: JsonPropertyName("environmentChange")] EnvironmentChangeSet? EnvironmentChange = null,
    [property: JsonPropertyName("timeZoneId")] string? TimeZoneId = null,
    [property: JsonPropertyName("hostName")] string? HostName = null,
    [property: JsonPropertyName("expectedRevision")] string? ExpectedRevision = null,
    [property: JsonPropertyName("operationId")] Guid? OperationId = null,
    [property: JsonPropertyName("correlation")] CorrelationContext? Correlation = null,
    [property: JsonPropertyName("version")] string Version = PrivilegedOperationProtocol.Version,
    [property: JsonPropertyName("managedRuntime")] ManagedRuntimeRequest? ManagedRuntime = null,
    [property: JsonPropertyName("tailscaleRecovery")] RelaxKonOS.Protocol.Tailscale.TailscaleRecoveryCommand? TailscaleRecovery = null,
    [property: JsonPropertyName("tailscaleChange")] RelaxKonOS.Protocol.Tailscale.TailscalePrepareRequest? TailscaleChange = null,
    [property: JsonPropertyName("tailscaleLogin")] RelaxKonOS.Protocol.Tailscale.TailscaleLoginCommand? TailscaleLogin = null,
    [property: JsonPropertyName("tailscaleLoginIdentity")] RelaxKonOS.Protocol.Tailscale.TailscaleLoginIntent? TailscaleLoginIdentity = null,
    [property: JsonPropertyName("tailscaleLoginClose")] RelaxKonOS.Protocol.Tailscale.TailscaleLoginCloseRequest? TailscaleLoginClose = null,
    [property: JsonPropertyName("tailscaleInstaller")] RelaxKonOS.Protocol.ManagedRuntimes.ComponentExecuteRequest? TailscaleInstaller = null,
    [property: JsonPropertyName("networkChange")] HostNetworkChange? NetworkChange = null,
    [property: JsonPropertyName("networkCheckpoint")] string? NetworkCheckpoint = null,
    [property: JsonPropertyName("processId")] int? ProcessId = null,
    [property: JsonPropertyName("processExpectedStartTime")] DateTimeOffset? ProcessExpectedStartTime = null,
    [property: JsonPropertyName("mySqlTls")] RelaxKonOS.Protocol.Databases.PostgreSqlTlsMaterial? MySqlTls = null,
    [property: JsonPropertyName("mySqlSecrets")] RelaxKonOS.Protocol.Databases.MySqlSecrets? MySqlSecrets = null,
    [property: JsonPropertyName("mySql")] RelaxKonOS.Protocol.Databases.MySqlRequest? MySql = null,
    [property: JsonPropertyName("postgreSqlSecrets")] RelaxKonOS.Protocol.Databases.PostgreSqlSecrets? PostgreSqlSecrets = null,
    [property: JsonPropertyName("postgreSqlTls")] RelaxKonOS.Protocol.Databases.PostgreSqlTlsMaterial? PostgreSqlTls = null,
    [property: JsonPropertyName("postgreSqlInstance")] Guid? PostgreSqlInstance = null,
    [property: JsonPropertyName("postgreSql")] RelaxKonOS.Protocol.Databases.PostgreSqlInstallationRequest? PostgreSql = null,
    [property: JsonPropertyName("nginxChange")] RelaxKonOS.Protocol.WebServers.NginxNativeCommand? NginxChange = null,
    [property: JsonPropertyName("smbPublication")] SmbLinuxPatchCommand? SmbPublication = null,
    [property: JsonPropertyName("nginxScope")] string? NginxScope = null,
    [property: JsonPropertyName("squidPublication")] RelaxKonOS.Protocol.GatewayProxy.SquidListenerCommand? SquidPublication = null,
    [property: JsonPropertyName("squidListener")] RelaxKonOS.Protocol.GatewayProxy.SquidListenerCheck? SquidListener = null,
    [property: JsonPropertyName("squidConfiguration")] RelaxKonOS.Protocol.GatewayProxy.SquidConfiguration? SquidConfiguration = null,
    [property: JsonPropertyName("squidServiceAction")] RelaxKonOS.Protocol.GatewayProxy.SquidServiceAction? SquidServiceAction = null,
    [property: JsonPropertyName("squidAccount")] RelaxKonOS.Protocol.GatewayProxy.SquidAccountMutation? SquidAccount = null,
    [property: JsonPropertyName("squidAccountRequestIdentity")] string? SquidAccountRequestIdentity = null,
    [property: JsonPropertyName("proxyServer")] RelaxKonOS.Protocol.ProxyServer.ProxyServerHelperRequest? ProxyServer = null,
    [property: JsonPropertyName("runtimeSourceId")] string? RuntimeSourceId = null,
    [property: JsonPropertyName("downloadProxy")] RelaxKonOS.Protocol.ManagedRuntimes.RuntimeDownloadProxy? DownloadProxy = null,
    [property: JsonPropertyName("runtimeLifecycle")] RelaxKonOS.Protocol.ManagedRuntimes.RuntimeLifecycleRequest? RuntimeLifecycle = null,
    [property: JsonPropertyName("frpcQuery")] FrpcServiceQuery? FrpcQuery = null,
    [property: JsonPropertyName("frpcPublication")] FrpcPublicationCommand? FrpcPublication = null,
    [property: JsonPropertyName("retainedNginx")] PersonalNginxInspection? RetainedNginx = null,
    [property: JsonPropertyName("nginxManagedStorage")] bool? NginxManagedStorage = null);

/// <summary>Read-only, bounded check against the personal Helper's own protected installation.</summary>
public sealed record PersonalNginxInspection(RelaxKonOS.Protocol.WebServers.NginxRetainedInventory Target, string Owner);

/// <summary>Original fixed Mihomo probe worker exit, sealed before the native unit was released.</summary>
public sealed record MihomoProbeExitWitness(Guid OperationId, Guid BootId, Guid InvocationId, int Pid,
    ulong StartTicks, ulong StartedAt, ulong ExitedAt);
public sealed record MihomoProbeHostIdentity(Guid OperationId, Guid BootId, Guid InvocationId, int Pid, ulong StartTicks);

/// <summary>Versioned structured result returned by the local Helper.</summary>
/// <remarks>
/// <para>
/// <c>Offset</c> — Resulting length of an upload-session staging file after an append. Only
/// <see cref="PrivilegedOperationKind.FileUploadChunk"/> sets it.
/// </para>
/// <para>
/// <c>ModulePackage</c> — Exact frozen artifact identity resolved by a read-only module package query.
/// </para>
/// <para>
/// <c>ModuleFile</c> — Exact frozen configuration-file observation resolved by a read-only module file query.
/// </para>
/// <para>
/// <c>ModuleData</c> — Exact frozen data-root observation resolved by a read-only module data query.
/// </para>
/// <para>
/// <c>ModuleApplication</c> — Exact frozen application instance observation resolved by a read-only query.
/// </para>
/// <para>
/// <c>TailscaleLoginChallenge</c> — Transient browser challenge. The URL is delivered only by the dedicated challenge verb.
/// </para>
/// <para>
/// <c>PinnedArchives</c> — Read-only package facts. Only
/// <see cref="PrivilegedOperationKind.ComponentPackageQuery"/> sets it.
/// </para>
/// </remarks>
public sealed record PrivilegedOperationResult(
    [property: JsonPropertyName("success")] bool Success,
    [property: JsonPropertyName("exitCode")] int ExitCode = 0,
    [property: JsonPropertyName("outputBase64")] string? OutputBase64 = null,
    [property: JsonPropertyName("offset")] long? Offset = null,
    [property: JsonPropertyName("error")] string? Error = null,
    [property: JsonPropertyName("problemCode")] PrivilegedProblemCode ProblemCode = PrivilegedProblemCode.None,
    [property: JsonPropertyName("modulePackage")] ModulePackageResolution? ModulePackage = null,
    [property: JsonPropertyName("moduleFile")] ModuleFileState? ModuleFile = null,
    [property: JsonPropertyName("moduleData")] ModuleDataState? ModuleData = null,
    [property: JsonPropertyName("moduleApplication")] ModuleApplicationState? ModuleApplication = null,
    [property: JsonPropertyName("hostEnvironment")] PrivilegedEnvironmentState? HostEnvironment = null,
    [property: JsonPropertyName("systemProxyCapabilities")] ProxySystemProxyCapabilities? SystemProxyCapabilities = null,
    [property: JsonPropertyName("hostTime")] HostTimeState? HostTime = null,
    [property: JsonPropertyName("tailscaleInstallerSnapshot")] RelaxKonOS.Protocol.Tailscale.TailscaleInstallerSnapshot? TailscaleInstallerSnapshot = null,
    [property: JsonPropertyName("tailscaleRecovery")] RelaxKonOS.Protocol.Tailscale.TailscaleRecoverySnapshot? TailscaleRecovery = null,
    [property: JsonPropertyName("tailscaleClosure")] RelaxKonOS.Protocol.Tailscale.TailscaleRecoveryClosure? TailscaleClosure = null,
    [property: JsonPropertyName("tailscaleControl")] RelaxKonOS.Protocol.Tailscale.TailscaleControlSnapshot? TailscaleControl = null,
    [property: JsonPropertyName("tailscaleResult")] RelaxKonOS.Protocol.Tailscale.TailscaleControlResult? TailscaleResult = null,
    [property: JsonPropertyName("tailscaleLoginReceipt")] RelaxKonOS.Protocol.Tailscale.TailscaleLoginReceipt? TailscaleLoginReceipt = null,
    [property: JsonPropertyName("tailscaleLoginObservation")] RelaxKonOS.Protocol.Tailscale.TailscaleLoginObservation? TailscaleLoginObservation = null,
    [property: JsonPropertyName("tailscaleLoginChallenge")] RelaxKonOS.Protocol.Tailscale.TailscaleLoginChallenge? TailscaleLoginChallenge = null,
    [property: JsonPropertyName("tailscaleLoginRecovery")] RelaxKonOS.Protocol.Tailscale.TailscaleLoginRecoverySnapshot? TailscaleLoginRecovery = null,
    [property: JsonPropertyName("tailscaleLoginClosure")] RelaxKonOS.Protocol.Tailscale.TailscaleLoginClosure? TailscaleLoginClosure = null,
    [property: JsonPropertyName("squidListenerReceipt")] RelaxKonOS.Protocol.GatewayProxy.SquidListenerReceipt? SquidListenerReceipt = null,
    [property: JsonPropertyName("squidListenerResult")] RelaxKonOS.Protocol.GatewayProxy.SquidListenerCheckResult? SquidListenerResult = null,
    [property: JsonPropertyName("squidRuntime")] RelaxKonOS.Protocol.GatewayProxy.SquidRuntimeSample? SquidRuntime = null,
    [property: JsonPropertyName("nginxReview")] RelaxKonOS.Protocol.WebServers.SiteChangePreview? NginxReview = null,
    [property: JsonPropertyName("nginxChangeResult")] RelaxKonOS.Protocol.WebServers.SiteChangeResult? NginxChangeResult = null,
    [property: JsonPropertyName("nginxInventory")] RelaxKonOS.Protocol.WebServers.NginxNativeSample? NginxInventory = null,
    [property: JsonPropertyName("squidNative")] RelaxKonOS.Protocol.GatewayProxy.SquidNativeSample? SquidNative = null,
    [property: JsonPropertyName("tailscaleNode")] RelaxKonOS.Protocol.Tailscale.TailscaleNodeSample? TailscaleNode = null,
    [property: JsonPropertyName("tailscaleStatus")] RelaxKonOS.Protocol.Tailscale.TailscaleStatusDto? TailscaleStatus = null,
    [property: JsonPropertyName("hostNetwork")] HostNetworkSnapshot? HostNetwork = null,
    [property: JsonPropertyName("networkCheckpoint")] string? NetworkCheckpoint = null,
    [property: JsonPropertyName("hostIdentity")] HostIdentityState? HostIdentity = null,
    [property: JsonPropertyName("systemAuthenticationResult")] SystemAuthenticationResult? SystemAuthenticationResult = null,
    [property: JsonPropertyName("hostAdministratorEligible")] bool? HostAdministratorEligible = null,
    [property: JsonPropertyName("nginxRunning")] bool? NginxRunning = null,
    [property: JsonPropertyName("nginxReloadReceipt")] NginxNativeReloadReceipt? NginxReloadReceipt = null,
    [property: JsonPropertyName("pinnedArchives")] IReadOnlyList<RelaxKonOS.Protocol.ManagedRuntimes.ComponentPinnedArchive>? PinnedArchives = null,
    [property: JsonPropertyName("componentArchive")] RelaxKonOS.Protocol.ManagedRuntimes.ComponentArchiveHostSnapshot? ComponentArchive = null,
    [property: JsonPropertyName("componentPackage")] RelaxKonOS.Protocol.ManagedRuntimes.ComponentPackageResolution? ComponentPackage = null,
    [property: JsonPropertyName("componentProcess")] ManagedProcessSnapshot? ComponentProcess = null,
    [property: JsonPropertyName("processSnapshot")] HostProcessSnapshotDto? ProcessSnapshot = null,
    [property: JsonPropertyName("processTermination")] KillProcessResultDto? ProcessTermination = null,
    [property: JsonPropertyName("processIconContentType")] string? ProcessIconContentType = null,
    [property: JsonPropertyName("version")] string Version = PrivilegedOperationProtocol.Version,
    [property: JsonPropertyName("linuxSystemProxyReceipt")] LinuxSystemProxyReceipt? LinuxSystemProxyReceipt = null,
    [property: JsonPropertyName("squidPublicationReceipt")] SquidPublicationReceipt? SquidPublicationReceipt = null,
    [property: JsonPropertyName("mihomoProbeExit")] MihomoProbeExitWitness? MihomoProbeExit = null,
    [property: JsonPropertyName("mihomoProbeHost")] MihomoProbeHostIdentity? MihomoProbeHost = null,
    [property: JsonPropertyName("frpcService")] FrpcServiceReceipt? FrpcService = null,
    [property: JsonPropertyName("frpcPublicationReceipt")] FrpcServicePublicationReceipt? FrpcPublicationReceipt = null,
    [property: JsonPropertyName("dockerDaemon")] DockerDaemonObservation? DockerDaemon = null,
    [property: JsonPropertyName("dockerProxyState")] DockerProxyObservation? DockerProxyState = null,
    [property: JsonPropertyName("dockerAvailability")] DockerServiceSample? DockerAvailability = null,
    [property: JsonPropertyName("smbLinuxRevision")] string? SmbLinuxRevision = null);

/// <summary>Root-owned terminal evidence for a fixed Nginx reload.</summary>
public sealed record NginxNativeReloadReceipt(Guid OperationId, [property: JsonRequired] bool Succeeded);

/// <summary>Fixed Linux proxy writers; no executable, arbitrary variable, path, or target user can be supplied.</summary>
public sealed record LinuxSystemProxyConfiguration(bool Enabled, string Host, int Port, bool UseDefaultBypass, string BypassList, bool Enforce = false)
{
    public static bool IsValidBypassList(string? value) => value is { Length: <= 4096 } && !value.Any(char.IsControl)
        && value.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .All(token => token.Length <= 256 && token.All(character =>
                char.IsAsciiLetterOrDigit(character) || character is '.' or ':' or '/' or '-' or '_'));
}

/// <summary>Historical Helper acknowledgement and a separate readback of the original effect.</summary>
public sealed record LinuxSystemProxyReceipt(Guid OperationId,
    [property: JsonRequired] bool Applied, [property: JsonRequired] bool Current);

public sealed record DockerDaemonCommand(
    [property: JsonRequired] PrivilegedServiceAction Action,
    [property: JsonRequired] bool StopActivationSocket,
    [property: JsonRequired] string ExpectedRevision);

[JsonConverter(typeof(JsonStringEnumConverter<DockerServiceState>))]
public enum DockerServiceState { Inactive = 1, Running, Suspended }

/// <summary>Local systemd service timeline in monotonic microseconds, scoped to a boot and unit definitions.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DockerServiceSample(
    [property: JsonRequired] DockerServiceState State,
    [property: JsonRequired] string Scope,
    [property: JsonRequired] long ActiveEnter,
    [property: JsonRequired] long ActiveExit,
    [property: JsonRequired] long InactiveEnter,
    [property: JsonRequired] long InactiveExit);

public sealed record DockerDaemonObservation(
    [property: JsonRequired] bool Running,
    [property: JsonRequired] bool SocketActive,
    [property: JsonRequired] string Revision);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FirewallGuardRequest(string Phase, Guid? Id = null, string? Recovery = null, long? Deadline = null);
