using RelaxKonOS.Protocol.EventAlerts;

namespace RelaxKonOS.Server.EventAlerts;

/// <summary>Closed source contract. Event producers select one of these definitions, never free text.</summary>
internal static class EventAlertCatalog
{
    internal sealed record Definition(string Type, OperationalEventSource Source, EventAlertSeverity DefaultSeverity,
        string ResourceType, RemediationTargetKind TargetKind, bool AllowsManualResolution);

    internal static readonly Definition DeploymentOperationFailed = new("deployment.operation_failed", OperationalEventSource.Deployment,
        EventAlertSeverity.Error, "deployment-application", RemediationTargetKind.ApplicationDeployment, true);
    internal static readonly Definition CertificateRenewalFailed = new("certificate.renewal_failed", OperationalEventSource.Certificate,
        EventAlertSeverity.Error, "certificate", RemediationTargetKind.Certificate, false);
    internal static readonly Definition CertificateRenewalExhausted = new("certificate.renewal_exhausted", OperationalEventSource.Certificate,
        EventAlertSeverity.Critical, "certificate", RemediationTargetKind.Certificate, false);
    internal static readonly Definition CertificateExpiringSoon = new("certificate.expiring_soon", OperationalEventSource.Certificate,
        EventAlertSeverity.Warning, "certificate", RemediationTargetKind.Certificate, false);
    internal static readonly Definition GuardianAgentUnavailable = new("guardian.agent_unavailable", OperationalEventSource.Guardian,
        EventAlertSeverity.Critical, "guardian-agent", RemediationTargetKind.GuardianOverview, false);
    internal static readonly Definition GuardianWorkloadFailed = new("guardian.workload_failed", OperationalEventSource.Guardian,
        EventAlertSeverity.Error, "guardian-workload", RemediationTargetKind.GuardianWorkload, false);
    internal static readonly Definition GuardianServerRestartFailed = new("guardian.server_restart_failed", OperationalEventSource.Guardian,
        EventAlertSeverity.Critical, "guardian-server", RemediationTargetKind.GuardianOverview, false);
    internal static readonly Definition DockerEngineUnavailable = new("docker.engine_unavailable", OperationalEventSource.Docker,
        EventAlertSeverity.Error, "docker-engine", RemediationTargetKind.DockerOverview, true);
    internal static readonly Definition DockerApiTimeout = new("docker.api_timeout", OperationalEventSource.Docker,
        EventAlertSeverity.Error, "docker-api", RemediationTargetKind.DockerOverview, true);
    internal static readonly Definition DockerInventoryTimeout = new("docker.inventory_timeout", OperationalEventSource.Docker,
        EventAlertSeverity.Error, "docker-inventory", RemediationTargetKind.DockerOverview, true);
    internal static readonly Definition DockerPingTimeout = new("docker.ping_timeout", OperationalEventSource.Docker,
        EventAlertSeverity.Error, "docker-ping", RemediationTargetKind.DockerOverview, true);
    internal static readonly Definition DockerVersionTimeout = new("docker.version_timeout", OperationalEventSource.Docker,
        EventAlertSeverity.Error, "docker-version", RemediationTargetKind.DockerOverview, true);
    internal static readonly Definition DockerContainerListTimeout = new("docker.container_list_timeout", OperationalEventSource.Docker,
        EventAlertSeverity.Error, "docker-container-list", RemediationTargetKind.DockerOverview, true);
    internal static readonly Definition DockerImageListTimeout = new("docker.image_list_timeout", OperationalEventSource.Docker,
        EventAlertSeverity.Error, "docker-image-list", RemediationTargetKind.DockerOverview, true);
    internal static readonly Definition DockerNetworkListTimeout = new("docker.network_list_timeout", OperationalEventSource.Docker,
        EventAlertSeverity.Error, "docker-network-list", RemediationTargetKind.DockerOverview, true);
    internal static readonly Definition DockerVolumeListTimeout = new("docker.volume_list_timeout", OperationalEventSource.Docker,
        EventAlertSeverity.Error, "docker-volume-list", RemediationTargetKind.DockerOverview, true);
    internal static readonly Definition DockerNetworkInspectTimeout = new("docker.network_inspect_timeout", OperationalEventSource.Docker,
        EventAlertSeverity.Error, "docker-network-inspect", RemediationTargetKind.DockerOverview, true);
    internal static readonly Definition DockerContainerInspectTimeout = new("docker.container_inspect_timeout", OperationalEventSource.Docker,
        EventAlertSeverity.Error, "docker-container-inspect", RemediationTargetKind.DockerOverview, true);
    internal static readonly Definition DockerContainerStatsTimeout = new("docker.container_stats_timeout", OperationalEventSource.Docker,
        EventAlertSeverity.Error, "docker-container-stats", RemediationTargetKind.DockerOverview, true);
    internal static readonly Definition DockerContainerLogsTimeout = new("docker.container_logs_timeout", OperationalEventSource.Docker,
        EventAlertSeverity.Error, "docker-container-logs", RemediationTargetKind.DockerOverview, true);
    internal static readonly Definition DockerImageInspectTimeout = new("docker.image_inspect_timeout", OperationalEventSource.Docker,
        EventAlertSeverity.Error, "docker-image-inspect", RemediationTargetKind.DockerOverview, true);
    internal static readonly Definition DockerTargetNetworkInspectTimeout = new("docker.target_network_inspect_timeout", OperationalEventSource.Docker,
        EventAlertSeverity.Error, "docker-target-network-inspect", RemediationTargetKind.DockerOverview, true);
    internal static readonly Definition DockerVolumeInspectTimeout = new("docker.volume_inspect_timeout", OperationalEventSource.Docker,
        EventAlertSeverity.Error, "docker-volume-inspect", RemediationTargetKind.DockerOverview, true);
    internal static readonly Definition DockerOperationFailed = new("docker.operation_failed", OperationalEventSource.Docker,
        EventAlertSeverity.Error, "docker-operation", RemediationTargetKind.DockerOverview, true);
    internal static readonly Definition BackupDefinitionFailed = new("backup.definition_failed", OperationalEventSource.Deployment,
        EventAlertSeverity.Error, "backup-application", RemediationTargetKind.ApplicationDeployment, true);
    internal static readonly Definition TunnelDisconnected = new("tunnel.disconnected", OperationalEventSource.Tunnel,
        EventAlertSeverity.Warning, "tunnel", RemediationTargetKind.TunnelDefinition, true);
    internal static readonly Definition SourceDegraded = new("event-center.source_degraded", OperationalEventSource.EventCenter,
        EventAlertSeverity.Critical, "event-center-source", RemediationTargetKind.EventAlertDetail, true);

    internal static IReadOnlyList<Definition> All { get; } = [
        DeploymentOperationFailed, CertificateRenewalFailed, CertificateRenewalExhausted, CertificateExpiringSoon,
        GuardianAgentUnavailable, GuardianWorkloadFailed, GuardianServerRestartFailed, DockerEngineUnavailable, DockerApiTimeout,
        DockerInventoryTimeout, DockerPingTimeout, DockerVersionTimeout, DockerNetworkInspectTimeout,
        DockerContainerListTimeout, DockerImageListTimeout, DockerNetworkListTimeout, DockerVolumeListTimeout,
        DockerContainerInspectTimeout, DockerContainerStatsTimeout, DockerContainerLogsTimeout, DockerImageInspectTimeout, DockerTargetNetworkInspectTimeout, DockerVolumeInspectTimeout,
        DockerOperationFailed, BackupDefinitionFailed, TunnelDisconnected, SourceDegraded];

    internal static bool TryGet(string type, out Definition definition)
    {
        definition = All.FirstOrDefault(item => item.Type == type)!;
        return definition is not null;
    }
}
