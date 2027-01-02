using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.Docker;

namespace RelaxKonOS.Server.ApplicationDeployments;

/// <summary>
/// Projects ledger records onto protocol DTOs. It is the single place that decides what a client may
/// see. Operator views resolve saved values; backup projections omit secret bodies.
/// </summary>
internal static class ApplicationDeploymentMapper
{
    public static ApplicationDto Describe(
        ApplicationRecord application,
        RevisionRecord? currentRevision,
        DockerContainerDto? container,
        bool engineAvailable,
        bool ownedByUs, ApplicationDeploymentSecretStore? secrets)
        => new(
            application.Id,
            application.Name,
            application.OwnerReference,
            application.SourceKind,
            application.WorkloadKind,
            application.DesiredState,
            ActualState(application, new(container, engineAvailable, ownedByUs)),
            application.ReadinessLevel,
            application.HealthCheckPath,
            application.ContainerPort,
            application.HostPort,
            application.BindAddress,
            application.HostPort is { } hostPort && application.WorkloadKind == ApplicationWorkloadKind.Web
                && application.DesiredState != ApplicationDesiredState.Retained
                ? new ApplicationEndpointDto("http", application.ContainerPort, hostPort, application.BindAddress)
                : null,
            application.Limits,
            [.. application.Volumes.Select(Volume)],
            [.. application.Configuration.Select(entry => Config(entry, application.Id, secrets))],
            application.CurrentRevisionId,
            currentRevision?.Number,
            application.ContainerName,
            application.ContainerId,
            application.SiteId,
            application.Domain,
            application.CreatedAt,
            application.UpdatedAt,
            application.LastDeployedAt,
            ApplicationDeploymentRuntime.DescribeDrift(application, container, engineAvailable, ownedByUs),
            application.CatalogTemplateId, application.CatalogTemplateVersion);

    public static ApplicationRevisionDto Revision(RevisionRecord revision, Guid? currentRevisionId, ApplicationDeploymentSecretStore? secrets) => new(
        revision.Id,
        revision.ApplicationId,
        revision.Number,
        revision.SourceKind,
        revision.TemplateVersion,
        revision.InputReference,
        revision.ImageReference,
        revision.ImageId,
        revision.Platform,
        revision.BaseImage,
        revision.WorkloadKind,
        revision.ReadinessLevel,
        revision.HealthCheckPath,
        revision.EntryPoint,
        revision.Arguments,
        revision.ContainerPort,
        revision.HostPort,
        revision.BindAddress,
        revision.Limits,
        [.. revision.Volumes.Select(Volume)],
        [.. revision.Configuration.Select(entry => Config(entry, revision.ApplicationId, secrets))],
        revision.SiteId,
        revision.Id == currentRevisionId,
        revision.CreatedByReference,
        revision.CreatedAt, null, revision.CatalogTemplateId, revision.CatalogTemplateVersion,
        revision.GitBuildId, revision.GitRepositoryUrl, revision.GitReference, revision.GitCommitSha,
        revision.GitContextDirectory, revision.GitDockerfile);

    public static ApplicationVolumeDto Volume(ApplicationVolumeRecord volume) =>
        new(volume.Name, volume.ContainerPath, volume.ReadOnly);

    /// <summary>Resolve operator-visible values from the protected store; backup callers explicitly omit the store.</summary>
    public static ApplicationConfigEntryDto Config(ApplicationConfigRecord entry, Guid applicationId, ApplicationDeploymentSecretStore? secrets) =>
        new(entry.Name, entry.IsSecret ? secrets?.Reveal(applicationId, entry.Name, entry.SecretVersion) : entry.Value, entry.IsSecret, entry.IsSecret ? entry.SecretVersion : null);

    /// <summary>
    /// The observed state is derived from real containers, never from the ledger alone, so a failed or
    /// externally removed instance is never presented as running.
    /// </summary>
    internal static ApplicationActualState ActualState(ApplicationRecord application, ApplicationContainerObservation.RuntimeView view)
    {
        var container = view.Container;
        if (!view.EngineAvailable || container != null && !view.Owned) return ApplicationActualState.Unknown;
        if (container is null)
            return application.CurrentRevisionId is null
                ? ApplicationActualState.Unknown
                : application.DesiredState == ApplicationDesiredState.Running
                    ? ApplicationActualState.Missing
                    : ApplicationActualState.Stopped;

        return container.State.ToLowerInvariant() switch
        {
            "running" => ApplicationActualState.Running,
            "restarting" => ApplicationActualState.Starting,
            "created" or "paused" => ApplicationActualState.Stopped,
            "exited" => application.DesiredState == ApplicationDesiredState.Running
                ? ApplicationActualState.Failed
                : ApplicationActualState.Stopped,
            "dead" or "removing" => ApplicationActualState.Failed,
            _ => ApplicationActualState.Unknown,
        };
    }
}
