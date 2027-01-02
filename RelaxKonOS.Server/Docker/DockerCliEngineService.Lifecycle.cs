using RelaxKonOS.Protocol.ApplicationDeployments;
using RelaxKonOS.Protocol.Docker;
using RelaxKonOS.Server.ApplicationDeployments;

namespace RelaxKonOS.Server.Docker;

public sealed partial class DockerCliEngineService
{
    private LifecycleTarget? Lifecycle { get; init; }

    internal async Task<DockerCliEngineService> PinLifecycleAsync(ApplicationRecord app,
        DeploymentOperationKind kind, bool force, CancellationToken ct)
    {
        if (app.ManagedCompose || app.Id == Guid.Empty || app.CurrentRevisionId is not Guid revision || revision == Guid.Empty ||
            app.ContainerName != ApplicationDeploymentValidation.ContainerName(app.Id) ||
            app.ContainerId is not { } id || !DockerResourceCatalog.IsFullId(id) ||
            kind is not (DeploymentOperationKind.Start or DeploymentOperationKind.Stop or DeploymentOperationKind.Restart or DeploymentOperationKind.Delete))
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.DriftUnownedResource);
        var endpoint = await SelectedLocalEndpointAsync(ct) ??
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ResourceConflict);
        using var reader = LocalDockerInventoryReader.Open(endpoint);
        var engine = await reader.DeploymentEngineAsync(ct);
        var target = new LifecycleTarget(app.Id, revision, id, engine, kind, force);
        return new(options, proxyResolver, logger) { PinnedEndpoint = endpoint, Lifecycle = target };
    }

    internal string? LifecycleEngine => Lifecycle?.Engine;

    internal async Task VerifyLifecycleAsync(CancellationToken ct)
    {
        if (Lifecycle == null || PinnedEndpoint == null) throw new InvalidOperationException("Missing lifecycle target.");
        using var reader = LocalDockerInventoryReader.Open(PinnedEndpoint);
        await reader.CheckLifecycleAsync(Lifecycle.Application, Lifecycle.Revision, Lifecycle.Container, Lifecycle.Engine, Lifecycle.ExpectedRunning, ct);
    }

    // A restart admits one stop followed by one start. A failed command cannot be replayed on this pin.
    private sealed record LifecycleTarget(Guid Application, Guid Revision, string Container, string Engine,
        DeploymentOperationKind Kind, bool Force)
    {
        private int _step;
        internal bool? ExpectedRunning => Volatile.Read(ref _step) switch
        {
            0 => null,
            1 => Kind == DeploymentOperationKind.Start,
            _ => true
        };

        internal bool Permits(IReadOnlyList<string> args)
        {
            var step = Volatile.Read(ref _step);
            return Matches(args, step);
        }

        internal bool Consume(IReadOnlyList<string> args)
        {
            var step = Volatile.Read(ref _step);
            return Matches(args, step) && Interlocked.CompareExchange(ref _step, step + 1, step) == step;
        }

        private bool Matches(IReadOnlyList<string> args, int step)
        {
            if (step == 1 && Kind == DeploymentOperationKind.Delete)
                return args is ["rm", var removed] && removed == Container;
            if (step == 0 && Kind is DeploymentOperationKind.Stop or DeploymentOperationKind.Restart or DeploymentOperationKind.Delete)
                return Force ? args is ["stop", "--time=0", var forced] && forced == Container
                    : args is ["stop", var graceful] && graceful == Container;
            return (step == 0 && Kind == DeploymentOperationKind.Start || step == 1 && Kind == DeploymentOperationKind.Restart)
                && args is ["start", var id] && id == Container;
        }
    }
}

internal sealed partial class LocalDockerInventoryReader
{
    internal async Task CheckLifecycleAsync(Guid app, Guid revision, string container, string engine, bool? expectedRunning, CancellationToken ct)
    {
        if (!DockerResourceCatalog.IsFullId(container) || await DeploymentEngineAsync(ct) != engine)
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ResourceConflict);
        using var document = await GetAsync(endpoint, $"containers/{container}/json", ct);
        var row = document.RootElement;
        var labels = Field(Field(row, "Config"), "Labels");
        if (Text(row, "Id") != container || Text(row, "Name") != "/" + ApplicationDeploymentValidation.ContainerName(app) ||
            Text(labels, ApplicationDeploymentValidation.ManagedLabel) != "true" ||
            Text(labels, ApplicationDeploymentValidation.OwnerLabel) != ApplicationDeploymentValidation.OwnerValue ||
            Text(labels, ApplicationDeploymentValidation.ApplicationIdLabel) != app.ToString("D") ||
            Text(labels, ApplicationDeploymentValidation.RoleLabel) != ApplicationDeploymentValidation.RoleCandidate ||
            Text(labels, ApplicationDeploymentValidation.RevisionIdLabel) != revision.ToString("D"))
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.DriftUnownedResource);
        if (expectedRunning.HasValue)
        {
            var state = Field(row, "State");
            var status = Text(state, "Status");
            if (expectedRunning.Value
                ? status != "running" || Field(state, "Running").ValueKind != System.Text.Json.JsonValueKind.True
                : status is not ("created" or "exited") || Field(state, "Running").ValueKind != System.Text.Json.JsonValueKind.False)
                throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ResourceConflict);
        }
        if (await DeploymentEngineAsync(ct) != engine)
            throw new ApplicationDeploymentException(ApplicationDeploymentProblemCodes.ResourceConflict);
    }
}
