using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.ServerModule.Docker.Contracts;

namespace RelaxKonOS.Server.Docker;

/// <summary>Routes Engine lifecycle requests through the selected module generation.</summary>
public sealed class DockerEngineControlService(
    IDockerEngineHostController controller,
    IDockerEngineService engine,
    ILogger<DockerEngineControlService> logger)
{
    internal DockerComposeExecution Execution { private get; init; } = DockerComposeExecution.Shared;

    public Task<DockerDaemonObservation?> ObserveAsync(CancellationToken ct) => controller.ObserveAsync(ct);

    public async Task<DockerEngineControlResult> ApplyAsync(string action, bool confirmed, DockerDaemonObservation expected,
        CancellationToken cancellationToken = default)
    {
        var host = new Host(controller, engine, logger, action, confirmed, expected);
        using var lease = Execution.Acquire<IDockerEngineControlService>(DockerComposeExecution.EngineControlEntryType,
            host);
        var result = await lease.Executor.ApplyAsync(action, confirmed, cancellationToken).ConfigureAwait(false);
        return result with { AcknowledgedRevision = host.AcknowledgedRevision };
    }

    private sealed class Host(IDockerEngineHostController controller, IDockerEngineService engine,
        ILogger<DockerEngineControlService> logger, string reviewed, bool confirmed, DockerDaemonObservation expected) : IDockerEngineControlHost
    {
        private int dispatched;
        public string? AcknowledgedRevision { get; private set; }
        public bool IsSupported => controller.IsSupported;

        public async Task<DockerEngineControlResult> ApplyAsync(DockerEngineAction action, CancellationToken cancellationToken)
        {
            if (DockerEngineActionRoutes.Segment(action) != reviewed ||
                !confirmed && action != DockerEngineAction.Start || Interlocked.Exchange(ref dispatched, 1) != 0)
                return new(false, DockerEngineProblem.InvalidAction, null);
            if (engine is DockerCliEngineService cli)
            {
                try
                {
                    if (await cli.SelectedLocalEndpointAsync(cancellationToken) == null)
                        return new(false, DockerEngineProblem.PlatformUnsupported, null);
                }
                catch (DockerReadException)
                {
                    return new(false, DockerEngineProblem.ActionFailed, null);
                }
            }
            logger.LogInformation("Docker engine action requested. Action={Action}", DockerEngineActionRoutes.Segment(action));
            var result = await controller.ApplyAsync(action, expected, cancellationToken);
            if (!result.Success && result.ProblemCode == "docker.resources.facts_changed")
                return new(false, result.ProblemCode, null);
            if (result.Success) AcknowledgedRevision = result.Observed?.Revision;
            DockerStatusDto? status = null;
            try { status = await engine.GetStatusAsync(cancellationToken); }
            catch (Exception exception) when (exception is InvalidOperationException or IOException)
            {
                logger.LogWarning("The Docker engine status could not be read after an engine action. Action={Action}", DockerEngineActionRoutes.Segment(action));
            }
            return new DockerEngineControlResult(result.Success, result.Success ? string.Empty : result.ProblemCode, status);
        }
    }
}
