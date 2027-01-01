using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.Docker;

namespace RelaxKonOS.Server.ApplicationDeployments;

/// <summary>Reads the canonical container without creating or changing a workload.</summary>
internal sealed class ApplicationContainerObservation(IDockerEngineService engine)
{
    internal Task<IReadOnlyList<DockerContainerDto>> ListAsync(CancellationToken cancellationToken) => ListAsync(engine, cancellationToken);

    internal static async Task<IReadOnlyList<DockerContainerDto>> ListAsync(IDockerEngineService engine, CancellationToken cancellationToken)
    {
        try { return await engine.ListContainersAsync(cancellationToken); }
        catch (DockerReadException exception)
        {
            throw new ApplicationDeploymentException(exception.ProblemCode == "docker.not_installed"
                ? ApplicationDeploymentProblemCodes.EngineNotInstalled : ApplicationDeploymentProblemCodes.EngineUnavailable, 409);
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        {
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.EngineUnavailable, 409);
        }
    }

    internal static bool MatchesInspection(DockerContainerDto candidate, DockerContainerDetailsDto details, string name) =>
        details.Name == name && DockerResourceCatalog.IsFullId(candidate.Id) && details.Id == candidate.Id;

    internal static bool Owns(ApplicationRecord application, DockerContainerDetailsDto details) =>
        DockerResourceCatalog.IsFullId(details.Id) && details.Id == application.ContainerId &&
        application.ContainerName is { } name && details.Name == name &&
        (application.ManagedCompose || name == ApplicationDeploymentValidation.ContainerName(application.Id)) &&
        ApplicationDeploymentValidation.IsOwnedBy(details.Labels, application.Id) &&
        (application.ManagedCompose || application.CurrentRevisionId is { } revision &&
            ApplicationDeploymentValidation.Label(details.Labels, ApplicationDeploymentValidation.RevisionIdLabel) == revision.ToString("D") &&
            ApplicationDeploymentValidation.Label(details.Labels, ApplicationDeploymentValidation.RoleLabel) == ApplicationDeploymentValidation.RoleCandidate);

    /// <summary>The observed canonical container plus whether the observation itself succeeded.</summary>
    internal async Task<RuntimeView> ObserveAsync(ApplicationRecord application, CancellationToken cancellationToken)
    {
        IReadOnlyList<DockerContainerDto> containers;
        try { containers = await ListAsync(engine, cancellationToken); }
        catch (ApplicationDeploymentException) { return new RuntimeView(null, false, true); }

        return await InspectAsync(application, containers, cancellationToken);
    }

    internal async Task<RuntimeView> InspectAsync(ApplicationRecord application,
        IReadOnlyList<DockerContainerDto> containers, CancellationToken cancellationToken)
    {
        var container = Match(containers, application);
        if (container is null) return new RuntimeView(null, true, true);
        try
        {
            var details = await engine.GetContainerAsync(container.Id, cancellationToken);
            var owned = details is not null && container.Id == details.Id && Owns(application, details);
            return new RuntimeView(owned ? container with { Id = details!.Id } : container, true, owned);
        }
        catch (Exception error) when (error is ApplicationDeploymentException or DockerReadException or IOException or InvalidOperationException)
        {
            return new RuntimeView(container, false, false);
        }
    }

    internal static DockerContainerDto? Match(IReadOnlyList<DockerContainerDto> containers, ApplicationRecord application)
    {
        var name = application.ManagedCompose ? application.ContainerName : ApplicationDeploymentValidation.ContainerName(application.Id);
        return containers.FirstOrDefault(container => container.Names
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(candidate => string.Equals(candidate, name, StringComparison.Ordinal)));
    }

    internal readonly record struct RuntimeView(DockerContainerDto? Container, bool EngineAvailable, bool Owned);
}
