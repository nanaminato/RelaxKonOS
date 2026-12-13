using RelaxKonOS.ManagedRuntimes;
using RelaxKonOS.Protocol.ManagedRuntimes;
using RelaxKonOS.Server.ManagedRuntimes;

namespace RelaxKonOS.Server.Components;

/// <summary>
/// The ledgered archive runtime, exposed through the component-neutral shape. It adds no capability:
/// the plan still comes from the same domain service and the Helper still revalidates it.
/// </summary>
public abstract class ArchiveComponentAdapter : IComponentLifecycleAdapter
{
    private readonly Func<CancellationToken, Task<RuntimeInstallationSnapshot>> _query;
    private readonly Func<CancellationToken, Task<RuntimeInstallationSnapshot>> _observe;
    private readonly Func<string?, RuntimePlanRequest, CancellationToken, Task<RuntimePlanResult>> _plan;
    public string ComponentId { get; }

    protected ArchiveComponentAdapter(string componentId,
        Func<CancellationToken, Task<RuntimeInstallationSnapshot>> query,
        Func<string?, RuntimePlanRequest, CancellationToken, Task<RuntimePlanResult>> plan,
        Func<CancellationToken, Task<RuntimeInstallationSnapshot>> observe)
    {
        ComponentId = componentId;
        this._query = query;
        _observe = observe;
        this._plan = plan;
    }

    public virtual IReadOnlyList<ComponentModeSupport> Modes { get; } =
        [new(ComponentSourceMode.ManagedArchive, "linux", true, null), new(ComponentSourceMode.ManagedArchive, "windows", true, null)];

    public virtual async Task<ComponentObservationFacts> ReadFactsAsync(CancellationToken ct)
    {
        try
        {
            var snapshot = await _observe(ct);
            var state = Map(snapshot);
            return new ComponentObservationFacts(ComponentId, state, Modes,
                snapshot.ProblemCode is { } code ? [code] : [],
                PendingOperationId: snapshot.PendingOperationId).From("runtimeArchive");
        }
        catch (RuntimeLifecycleException) { return new ComponentObservationFacts(ComponentId, null, Modes, [ComponentProblemCodes.StateUnavailable]).From("runtimeArchive"); }
    }

    public virtual async Task<ComponentPlanResult> PlanAsync(ComponentPlanRequest request, CancellationToken ct)
    {
        if (!string.Equals(request.ComponentId, ComponentId, StringComparison.Ordinal))
            throw new ComponentLifecycleException(ComponentProblemCodes.UnknownComponent);
        if (request.Mode != ComponentSourceMode.ManagedArchive)
            return new ComponentPlanResult(null, null, null, [ComponentProblemCodes.SourceModeUnsupported], []);
        if (request.Change == RuntimeChange.Configure || string.IsNullOrWhiteSpace(request.IdempotencyKey)
            || request.IdempotencyKey.Length > 128)
            return new ComponentPlanResult(null, null, null, [ComponentProblemCodes.RequestInvalid], []);

        var snapshot = await _query(ct);
        var state = Map(snapshot);
        if (!string.IsNullOrWhiteSpace(request.HostId) && !string.Equals(request.HostId, state.HostId, StringComparison.Ordinal))
            return new ComponentPlanResult(null, state, null, [ComponentProblemCodes.RequestInvalid], []);
        if (request.ExpectedRevision != state.Revision)
            return new ComponentPlanResult(null, state, null, [ComponentProblemCodes.StateRevisionConflict], []);
        var removal = request.Change == RuntimeChange.Uninstall;
        if (removal ? request.ReleaseId is not null : string.IsNullOrWhiteSpace(request.ReleaseId))
            return new ComponentPlanResult(null, state, null, [ComponentProblemCodes.RequestInvalid], []);
        if (!removal && !RuntimeValidation.Identifier(request.SourceId))
            return new ComponentPlanResult(null, state, null, [ComponentProblemCodes.RequestInvalid], []);

        var result = await _plan(request.SourceId, new RuntimePlanRequest(snapshot.Installation.InstallationId,
            snapshot.Installation.HostId, request.Change, request.ExpectedRevision, request.ExpectedSourceRevision,
            request.ExpectedTrustRevision, request.ReleaseId, request.IdempotencyKey, KeepData: request.KeepData), ct);
        return new ComponentPlanResult(request, state, result.Plan?.Release is { } release ? ComponentFrozenTarget.FromArchive(release) : null,
            [.. result.Problems], []);
    }

    /// <summary>
    /// A ledgered runtime executes through its domain coordinator or approved task plan, never through
    /// this route. Saying so is better than accepting a request this adapter cannot honour.
    /// </summary>
    public virtual Task<ComponentExecutionResult> ExecuteAsync(ComponentExecuteRequest request, CancellationToken ct) =>
        Task.FromResult(new ComponentExecutionResult(ComponentId, ComponentExecutionOutcome.Refused,
            [ComponentProblemCodes.ExecutionUnavailable], [], null, null));

    private ComponentState Map(RuntimeInstallationSnapshot snapshot)
    {
        if (!string.Equals(snapshot.Installation.RuntimeId, ComponentId, StringComparison.Ordinal))
            throw new RuntimeLifecycleException(ComponentProblemCodes.StateUnavailable);
        return new ComponentState(ComponentId, snapshot.Installation.HostId,
            snapshot.Installation.StateRevision, snapshot.Installation.Ownership, ComponentSourceMode.ManagedArchive,
            snapshot.Installation.Target, snapshot.MeasuredVersion, snapshot.Installation.RecoveryRequired);
    }
}
