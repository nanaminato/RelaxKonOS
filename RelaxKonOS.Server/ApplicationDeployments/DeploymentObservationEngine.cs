using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.Docker;
using RelaxKonOS.Server.EventAlerts;

namespace RelaxKonOS.Server.ApplicationDeployments;

// Deployment ownership is independent of the optional Docker manager. Never grant
// raw Docker inventory access to a deployment reader.
internal sealed record DeploymentObservationEngine(
    Func<CancellationToken, Task<(string Endpoint, string EngineId)>> Identify,
    Func<string, IDockerEngineService> Pin)
{
    internal static DeploymentObservationEngine Local(IServiceProvider services) =>
        ForEngine(services.GetRequiredService<IDockerEngineService>(), services.GetService<DockerApiHealth>());

    internal static DeploymentObservationEngine ForEngine(IDockerEngineService engine, DockerApiHealth? health)
    {
        return new(async ct =>
        {
            if (engine is not DockerCliEngineService cli || await cli.SelectedLocalEndpointAsync(ct) is not { } endpoint)
                throw new DockerReadException("docker.endpoint_unsupported");
            return (endpoint, await LocalDockerInventoryReader.ReadEngineIdAsync(endpoint, health, ct));
        }, endpoint => ((DockerCliEngineService)engine).PinRead(endpoint));
    }

    internal async Task<DeploymentLogDto> ReadAsync(ApplicationDeploymentManager manager, Guid id, int tail,
        Func<Task> requireCurrent, CancellationToken ct)
    {
        await requireCurrent();
        var app = manager.Require(id);
        var container = app.ContainerId;
        DeploymentLogDto Empty() => new(id, null, app.CurrentRevisionId, [], false);
        if (app.ManagedCompose || app.CurrentRevisionId is null || container == null) return Empty();
        static ApplicationDeploymentException Drift() => new(ApplicationDeploymentProblemCodes.DriftUnownedResource, 409);
        static ApplicationDeploymentException Unavailable() => new(ApplicationDeploymentProblemCodes.EngineUnavailable, 409);
        if (!DockerResourceCatalog.IsFullId(container)) throw Drift();

        async Task VerifyAsync()
        {
            ct.ThrowIfCancellationRequested();
            await requireCurrent();
            var current = manager.Require(id);
            if (app.UpdatedAt != current.UpdatedAt || app.CurrentRevisionId != current.CurrentRevisionId ||
                container != current.ContainerId || app.ContainerName != current.ContainerName || current.ManagedCompose)
                throw Drift();
        }

        try
        {
            var identity = await Identify(ct);
            await VerifyAsync();
            var engine = Pin(identity.Endpoint);
            var before = await engine.GetContainerAsync(container, ct);
            if (before == null || !ApplicationContainerObservation.Owns(app, before)) throw Drift();
            await VerifyAsync();
            if (await Identify(ct) != identity) throw Unavailable();
            await VerifyAsync();
            var logs = await engine.GetContainerLogsAsync(container, Math.Clamp(tail, 1, 1000), ct);
            await VerifyAsync();
            var after = await engine.GetContainerAsync(container, ct);
            if (after == null || !ApplicationContainerObservation.Owns(app, after)) throw Drift();
            if (logs == null || await Identify(ct) != identity) throw Unavailable();
            await VerifyAsync();
            return new(id, container, app.CurrentRevisionId,
                    [.. logs.Lines.Select(ApplicationDeploymentLogSanitizer.Sanitize)], logs.Truncated);
        }
        catch (Exception ex) when (ex is DockerReadException or IOException or TimeoutException
            or InvalidOperationException or System.Text.Json.JsonException)
        {
            ct.ThrowIfCancellationRequested();
            throw Unavailable();
        }
    }
}
