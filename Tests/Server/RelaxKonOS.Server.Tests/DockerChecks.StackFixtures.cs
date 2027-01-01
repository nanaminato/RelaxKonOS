using RelaxKonOS.ServerModule.Docker.Contracts;
using System.Collections.Concurrent;
using RelaxKonOS.Server.EventAlerts;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.Server.Startup;

internal static partial class DockerChecks
{
/// <summary>A store over a fixed directory, with a ceiling high enough that exclusion rules under test
/// are the per-project ones rather than the concurrency ceiling.</summary>
internal static DockerStackOperationStore NewStackStore(string dataDirectory, int maximumConcurrent)
{
    Directory.CreateDirectory(dataDirectory);
    return new(new TestHostEnvironment(dataDirectory),
        Options.Create(new DockerComposeOptions { DataDirectory = dataDirectory, MaximumConcurrentOperations = maximumConcurrent }));
}

internal static DockerStackOperationCoordinator NewStackCoordinator(string dataDirectory, IDockerComposeService compose,
    IHostApplicationLifetime lifetime, int maximumConcurrent, IOperationalEventPublisher? eventPublisher = null,
    IResidentModuleWorkLeaseSource? leases = null) =>
    new(NewStackStore(dataDirectory, maximumConcurrent), new OperationTestScopeFactory<IDockerComposeService>(() => compose),
        Options.Create(new DockerComposeOptions { DataDirectory = dataDirectory, MaximumConcurrentOperations = maximumConcurrent }),
        lifetime, eventPublisher ?? new CaptureOperationalEvents(), NullLogger<DockerStackOperationCoordinator>.Instance, leases ?? new TestResidentBackgroundLeases());

private sealed class LiveWorkEvents(ModuleResidencyCoordinator residency) : IOperationalEventPublisher
{
    internal int Calls;
    internal bool Unprotected;
    public Task PublishAsync(OperationalEventSignal signal, CancellationToken cancellationToken = default)
    {
        Calls++;
        Unprotected |= !residency.HasBackgroundWork(RelaxKonOS.Server.Startup.ServerModules.DockerId);
        return Task.CompletedTask;
    }
}

internal sealed class CaptureOperationalEvents : IOperationalEventPublisher
{
    private readonly ConcurrentQueue<OperationalEventSignal> signals = new();
    internal OperationalEventSignal[] Signals => [.. signals];
    public Task PublishAsync(OperationalEventSignal signal, CancellationToken cancellationToken = default)
    {
        signals.Enqueue(signal);
        return Task.CompletedTask;
    }

    internal async Task WaitForAsync(Guid operationId)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(5);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (signals.Any(signal => signal.OperationId == operationId)) return;
            await Task.Delay(10);
        }
        throw new InvalidOperationException($"No operational event was published for {operationId}.");
    }
}

internal static DockerStackServiceDto RunningService(string service) =>
    new(service, $"shop-{service}-1", "nginx:alpine", "running", "Up 2 seconds");

internal static DockerStackServiceDto StoppedService(string service) =>
    new(service, $"shop-{service}-1", "nginx:alpine", "exited", "Exited (0) 2 seconds ago");

/// <summary>Waits for the outcome the worker writes, so the classification is asserted on the record
/// the server persisted rather than on a value the test guessed.</summary>
internal static async Task<DockerStackOperationDto> AwaitTerminalOperationAsync(DockerStackOperationCoordinator coordinator, Guid operationId)
{
    var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
    while (DateTimeOffset.UtcNow < deadline)
    {
        if (coordinator.Get(operationId) is { } operation && !DockerStackOperationStore.Active(operation)) return operation;
        await Task.Delay(10);
    }
    throw new InvalidOperationException($"Operation {operationId} did not reach a terminal state.");
}

internal static async Task AwaitRunningOperationAsync(DockerStackOperationCoordinator coordinator, Guid operationId)
{
    var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
    while (DateTimeOffset.UtcNow < deadline)
    {
        if (coordinator.Get(operationId) is { State: DockerStackOperationState.Running }) return;
        await Task.Delay(10);
    }
    throw new InvalidOperationException($"Operation {operationId} never entered the running state.");
}

/// <summary>Runs a synchronous admission check and returns the domain refusal it raised.</summary>
internal static async Task<DockerStackException> CaptureStackFailureAsync(Func<Task<DockerStackOperationDto>> action, string message)
{
    try { await action(); }
    catch (DockerStackException error) { return error; }
    throw new InvalidOperationException(message);
}

internal static DockerStackException CaptureStackFailure(Action action, string message)
{
    try { action(); }
    catch (DockerStackException exception) { return exception; }
    throw new InvalidOperationException(message);
}
}

/// <summary>
/// Compose executor whose every answer is chosen by the test, so the coordinator's outcome
/// classification can be verified without a Docker host.
/// </summary>
internal sealed class FakeComposeService : IDockerComposeService
{
    public IReadOnlyList<string> PreviewServices { get; set; } = [];
    public DockerStackMutationResult NextResult { get; set; } = new(true, string.Empty, []);
    public IReadOnlyList<DockerStackServiceDto> Observed { get; set; } = [];
    public List<DockerStackOperationKind> AppliedActions { get; } = [];
    public int DeployCalls { get; private set; }
    public ManagedComposePlan? ManagedPreview { get; private set; }
    public int ListServicesCalls { get; private set; }
    public volatile bool ObservationUnavailable;
    private TaskCompletionSource? observationGate;

    public Task HoldNextObservation()
    {
        observationGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        return observationGate.Task;
    }
    /// <summary>Holds a deployment inside the Engine call so a test can cancel it while it is active.</summary>
    public bool BlockOnDeploy { get; set; }
    internal Action? OnDeploy { get; init; }
    private readonly TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public void ReleaseDeploy() => gate.TrySetResult();

    public Task<IReadOnlyList<DockerStackDto>> ListAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<DockerStackDto>>([]);

    public Task<DockerStackPreviewDto> PreviewAsync(DockerStackDefinitionDto definition, CancellationToken cancellationToken = default) =>
        Task.FromResult(new DockerStackPreviewDto(definition.Name,
            DockerStackValidation.DraftVersion(definition.Name, definition.ComposeYaml, new string('A', 64)),
            [.. PreviewServices.Select(service => new DockerStackPreviewServiceDto(service, "nginx:alpine", []))], [], []));

    public Task<DockerStackDefinitionDto?> GetDefinitionAsync(string name, CancellationToken cancellationToken = default) =>
        Task.FromResult<DockerStackDefinitionDto?>(null);

    public Task<DockerStackPreviewDto> PreviewManagedAsync(ManagedComposePlan plan, CancellationToken cancellationToken = default)
    {
        OnManagedPreview?.Invoke();
        ManagedPreview = plan;
        if (ManagedPreviewProblem is { } problem) throw new DockerStackException(problem);
        return Task.FromResult(new DockerStackPreviewDto(plan.Project, "fixture", [], [], []));
    }

    internal Action? OnManagedPreview { get; set; }
    public string? ManagedPreviewProblem { get; set; }
    public int ManagedDeployCalls { get; private set; }
    internal Action<ManagedComposePlan, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>>? OnManagedDeploy { get; set; }
    public Task<DockerStackMutationResult> DeployManagedAsync(ManagedComposePlan plan,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> environment, CancellationToken cancellationToken = default)
    {
        ManagedDeployCalls++;
        OnManagedDeploy?.Invoke(plan, environment);
        return Task.FromResult(NextResult);
    }

    public async Task<IReadOnlyList<DockerStackServiceDto>> ListServicesAsync(string name, CancellationToken cancellationToken = default)
    {
        ListServicesCalls++;
        if (Interlocked.Exchange(ref observationGate, null) is { } held)
        {
            held.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
        if (ObservationUnavailable) throw new DockerStackException(DockerStackProblem.EngineUnavailable, 503);
        return Observed;
    }

    public async Task<DockerStackMutationResult> DeployAsync(DockerStackDeployRequest request, CancellationToken cancellationToken = default)
    {
        DeployCalls++;
        OnDeploy?.Invoke();
        if (BlockOnDeploy) await gate.Task;
        return NextResult;
    }

    public Task<DockerProjectImpact> InspectDiscardAsync(string name, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

    public Task<DockerProjectImpact> InspectActionAsync(string name, CancellationToken cancellationToken = default) =>
        Task.FromResult(new DockerProjectImpact(new string('A', 64), 1, 0, 0));

    public Task<DockerStackMutationResult> ApplyActionAsync(string name, DockerStackOperationKind action, string expectedRevision,
        CancellationToken cancellationToken = default)
    {
        AppliedActions.Add(action);
        return Task.FromResult(NextResult);
    }
}

/// <summary>Lifetime the coordinator links its own cancellation to. It never stops during a test.</summary>
internal sealed class TestApplicationLifetime : IHostApplicationLifetime
{
    public CancellationToken ApplicationStarted => CancellationToken.None;
    public CancellationToken ApplicationStopping => CancellationToken.None;
    public CancellationToken ApplicationStopped => CancellationToken.None;
    public void StopApplication() { }
}

/// <summary>No outbound proxy, which is what a default install resolves to. The live stack check talks to
/// the local Engine exactly as that install does.</summary>
internal sealed class DisabledDockerProxyResolver : IDockerProxyResolver
{
    public Task<DockerProxyResolution> ResolveAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new DockerProxyResolution(false, DockerProxySource.Custom, string.Empty, string.Empty,
            string.Empty, false, false, false, false, string.Empty, false, string.Empty));

    public void Invalidate() { }
}
