using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ServerCenter;

namespace RelaxKonOS.Client.Services.ServerCenter.UninstallPreview;

internal sealed record PreviewTargetBinding(PreviewEntry Entry, string HostRef, long ConnectionGeneration,
    string AccountRef, string TrustRevision, ServerInstallMode Mode, string? InstallationId,
    string? ProgramRoot = null, string? DataRoot = null, string? Version = null);

internal sealed record UninstallPreviewRequest(PreviewTargetBinding Target, UninstallSelection Selection, long Generation);

internal enum RootRole { Program, Data, Config, State, Cache, UserServer, UserBin, UserGuardian, UserGuardianProgram }
internal enum ResourceKind
{
    PostgreSql, DatabaseBackup, MySql, PlatformDatabase, Credentials, HostConfiguration, Certificate, Share, Site,
    Container, Deployment, Frp, Nginx, Proxy, Job, Audit, Index, Helper, ProxyExpiry, Guardian, Startup, Program, Server, Other, NestedMount, Cache,
    GuardianConfiguration, HelperConfiguration, HelperTools, SudoPolicy, PamPolicy, RetainedEnvironment,
    CertificateRenewal, PostgreSqlSchedule, SubscriptionRefresh, CertificateRenewalService, SubscriptionRefreshService, DockerWatch, GuardianWatch, TunnelWatch
}
internal enum UsePhase { Current, Reload, Restart, Schedule, Recovery }
internal enum Finding { Unknown, Present, Absent }
internal enum LinkState { Unknown, Expected, Foreign, Broken, None }
internal enum ImpactKind { Delete, Retain, Stop, LostReference, PartialTree, Unlink, SharedBackupRoot, CopyToData, Replace, Unknown }
internal enum Severity { Critical, High, Medium, Information, Unknown }
internal enum Basis { Observed, Rule, History, Unverified }
internal enum Disposition { ExpectedRefusal, Conditional, Indeterminate }
internal enum Reach { Applicable, Conditional, Blocked, Skipped }
internal enum ActionStep { Preflight, StopPlatform, Smb, Nginx, Frp, Mihomo, Integration, Data }
internal enum Failure
{
    None, InvalidSelection, IdentityChanged, NotInstalled, NoEngine, ScopeRejected, NoCleanupProgram,
    GuardianBusy, ProxyServerRegistered, OfflineJobBlocked, DataBlocked,
    ShareConflict, ShareReferencesUnknown, MissingOwnership, ForeignLink, UnrecognizedPayload, PersonalIdentity
}

internal sealed record IntegrationFact(ResourceKind Kind, Finding Installed, Finding Associated, Finding Running);
internal sealed record WindowsConfigurationFacts(bool? Source, bool? Retained);
internal sealed record LinuxDeploymentFacts(bool? Server, bool? Guardian, bool? Helper, bool? Tools, bool? Policy,
    bool? Pam, bool? PamManaged, bool? Retained);
internal sealed record RootEvidence(RootRole Role, PathFact Path);
internal sealed record ResourceReference(ResourceKind Resource, PathFact Target, ResourceKind? Consumer = null,
    UsePhase Phase = UsePhase.Current, Basis Basis = Basis.Observed, bool PlatformExecutor = false,
    Removal ManagedComponent = Removal.None);

// Unknown is distinct from verified absence. No defaults here assert an installation is safe to remove.
internal sealed record UninstallEvidence(PreviewTargetBinding Target, ObservationSummary Observation,
    ServerInstallMode? Mode, string? InstallationId, Finding Installed,
    IReadOnlyList<RootEvidence> Roots, IReadOnlyList<ResourceReference> Resources,
    string? LauncherHash = null, string? EngineHash = null, EngineSource Source = EngineSource.Unknown,
    Finding Engine = Finding.Unknown, Finding Payload = Finding.Unknown, Finding CleanupProgram = Finding.Unknown,
    Finding ProgramShareConflict = Finding.Unknown, Finding MihomoRemnants = Finding.Unknown,
    Finding ManifestInScope = Finding.Unknown, LinkState Junction = LinkState.Unknown,
    Finding PersonalIdentityMatches = Finding.Unknown, bool ReferenceInventoryComplete = false,
    IReadOnlyList<IntegrationFact>? Integrations = null, IReadOnlySet<RootRole>? MountedScopes = null,
    LinuxDeploymentFacts? Deployment = null, WindowsConfigurationFacts? WindowsConfiguration = null,
    IReadOnlySet<ResourceKind>? UnverifiedResources = null, bool ReferencesTruncated = false,
    Finding GuardianWorkloads = Finding.Unknown, Finding GuardianScriptsBusy = Finding.Unknown, Finding DataBlocked = Finding.Unknown, Finding NestedMihomo = Finding.Unknown,
    Finding ProxyServerRegistered = Finding.Unknown, Finding OfflineJobBlocked = Finding.Unknown, Finding CleanupPending = Finding.Unknown,
    Finding DataShareConflict = Finding.Unknown);

internal interface IUninstallEvidenceReader
{
    Task<UninstallEvidence> ReadAsync(PreviewTargetBinding target, CancellationToken cancellationToken);
}

internal sealed record PreviewStep(ActionStep Action, Reach Reach, Failure Failure);
internal sealed record ResourceImpact(ResourceKind Resource, ResourceKind? Consumer, RootRole? Location,
    ImpactKind Effect, Severity Severity, ActionStep Step, UsePhase Phase, Basis Basis);
internal sealed record UninstallReport(RemovalPlan Selection, ObservationOutcome Coverage, Disposition Disposition,
    IReadOnlyList<PreviewStep> Steps, IReadOnlyList<ResourceImpact> Impacts, IReadOnlyList<ObservationIssue> Issues);
