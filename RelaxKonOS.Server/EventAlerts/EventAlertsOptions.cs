using RelaxKonOS.Server.Docker;

namespace RelaxKonOS.Server.EventAlerts;

/// <summary>Bounded local storage policy for the Event & Alert Center.</summary>
public sealed class EventAlertsOptions
{
    public const string SectionName = "EventAlerts";
    public bool Enabled { get; set; } = true;
    public string DatabasePath { get; set; } = "data/event-alerts.db";
    public int EventRetentionDays { get; set; } = 90;
    public int ResolvedAlertRetentionDays { get; set; } = 365;
    public int MaximumPageSize { get; set; } = 100;
    public int MaximumEvidenceLength { get; set; } = 512;
    public int MaximumSuppressionHours { get; set; } = 168;

    public Guid? TunnelServiceId { get; set; }
    public Guid? TunnelDefinitionId { get; set; }
    public int TunnelSampleSeconds { get; set; } = 15;

    public bool DockerServiceProbeEnabled { get; set; }
    public bool DockerApiProbeEnabled { get; set; }
    public bool DockerInventoryProbeEnabled { get; set; }
    public bool DockerPingProbeEnabled { get; set; }
    public bool DockerVersionProbeEnabled { get; set; }
    public bool DockerNetworkInspectProbeEnabled { get; set; }
    public bool DockerContainerListProbeEnabled { get; set; }
    public bool DockerImageListProbeEnabled { get; set; }
    public bool DockerNetworkListProbeEnabled { get; set; }
    public bool DockerVolumeListProbeEnabled { get; set; }
    public string? DockerContainerInspectId { get; set; }
    public string? DockerContainerStatsId { get; set; }
    public string? DockerContainerLogsId { get; set; }
    public string? DockerImageInspectId { get; set; }
    public string? DockerTargetNetworkInspectId { get; set; }
    public string? DockerVolumeInspectName { get; set; }
    public int DockerSampleSeconds { get; set; } = 15;
    public int DockerStoppedSamples { get; set; } = 3;

    internal bool HasDockerProbes => DockerServiceProbeEnabled || DockerApiProbeEnabled || DockerInventoryProbeEnabled || DockerPingProbeEnabled ||
        DockerVersionProbeEnabled || DockerNetworkInspectProbeEnabled ||
        DockerContainerListProbeEnabled || DockerImageListProbeEnabled || DockerNetworkListProbeEnabled || DockerVolumeListProbeEnabled ||
        !string.IsNullOrEmpty(DockerContainerInspectId) ||
        !string.IsNullOrEmpty(DockerContainerStatsId) || !string.IsNullOrEmpty(DockerContainerLogsId) ||
        !string.IsNullOrEmpty(DockerImageInspectId) || !string.IsNullOrEmpty(DockerTargetNetworkInspectId) ||
        !string.IsNullOrEmpty(DockerVolumeInspectName);

    public void Validate()
    {
        _ = DockerResourceProbe.ContainerInspect(DockerContainerInspectId);
        _ = DockerResourceProbe.ContainerStats(DockerContainerStatsId);
        _ = DockerResourceProbe.ContainerLogs(DockerContainerLogsId);
        _ = DockerResourceProbe.ImageInspect(DockerImageInspectId);
        _ = DockerResourceProbe.TargetNetworkInspect(DockerTargetNetworkInspectId);
        _ = DockerResourceProbe.VolumeInspect(DockerVolumeInspectName);
        if (TunnelDefinitionId.HasValue != TunnelServiceId.HasValue || TunnelServiceId == Guid.Empty ||
            TunnelDefinitionId == Guid.Empty || TunnelSampleSeconds is < 5 or > 60
            || DockerSampleSeconds is < 5 or > 60 || DockerStoppedSamples is < 2 or > 10
            || string.IsNullOrWhiteSpace(DatabasePath) || Path.IsPathFullyQualified(DatabasePath)
            || EventRetentionDays < 90 || ResolvedAlertRetentionDays < 365 || MaximumPageSize is < 1 or > 200
            || MaximumEvidenceLength is < 1 or > 1024 || MaximumSuppressionHours is < 1 or > 720)
            throw new InvalidOperationException("EventAlerts configuration is invalid.");
    }
}
