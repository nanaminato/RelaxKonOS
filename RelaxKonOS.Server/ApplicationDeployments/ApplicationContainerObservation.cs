using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.Docker;

namespace RelaxKonOS.Server.ApplicationDeployments;

/// <summary>Reads the canonical container without creating or changing a workload.</summary>
internal sealed class ApplicationContainerObservation(DeploymentObservationEngine source)
{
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

    internal async Task<RuntimeView> ObserveAsync(ApplicationRecord application, CancellationToken ct) =>
        (await ObserveBatchAsync([application], static () => Task.CompletedTask, ct))[0];

    // One listing for the whole response. Never merge observations from two daemons,
    // including a daemon replacement at the same socket.
    internal async Task<RuntimeView[]> ObserveBatchAsync(ApplicationRecord[] applications,
        Func<Task> requireCurrent, CancellationToken ct)
    {
        async Task CheckAsync()
        {
            ct.ThrowIfCancellationRequested();
            await requireCurrent();
            ct.ThrowIfCancellationRequested();
        }

        await CheckAsync();
        if (applications.Length == 0) return [];
        var views = new RuntimeView[applications.Length];
        try
        {
            var identity = await source.Identify(ct);
            await CheckAsync();
            var engine = source.Pin(identity.Endpoint);
            var containers = await engine.ListContainersAsync(ct);
            for (var i = 0; i < applications.Length; i++)
            {
                var application = applications[i];
                var candidate = Match(containers, application);
                if (candidate == null)
                {
                    views[i] = new(null, true, true);
                    continue;
                }

                if (!DockerResourceCatalog.IsFullId(candidate.Id)) continue;
                await CheckAsync();
                if (await source.Identify(ct) != identity) return new RuntimeView[applications.Length];
                await CheckAsync();
                var details = await engine.GetContainerAsync(candidate.Id, ct);
                if (details == null || candidate.Id != details.Id) continue;
                var owned = Owns(application, details);
                views[i] = new(owned ? candidate with { State = details.State, Status = details.Status } : candidate,
                    true, owned);
            }
            await CheckAsync();
            if (await source.Identify(ct) != identity) return new RuntimeView[applications.Length];
            await CheckAsync();
            return views;
        }
        catch (Exception error) when (error is DockerReadException or IOException or InvalidOperationException
            or TimeoutException or System.Text.Json.JsonException)
        {
            ct.ThrowIfCancellationRequested();
            return new RuntimeView[applications.Length];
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
