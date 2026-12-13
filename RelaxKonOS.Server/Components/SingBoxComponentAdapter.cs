using RelaxKonOS.Server.ManagedRuntimes;
using RelaxKonOS.Server.Privileged;
using RelaxKonOS.Protocol.ManagedRuntimes;
namespace RelaxKonOS.Server.Components;

/// <summary>Linux component-center packages use the host's configured APT sources.</summary>
public sealed class SingBoxComponentAdapter(SingBoxRuntimeService runtime, IPrivilegedOperationTransport helper)
    : ArchiveComponentAdapter(ComponentIds.SingBox, ct => runtime.QueryAsync(ct), runtime.PlanAsync, runtime.ObserveComponentAsync)
{
    private readonly HostPackageComponentAdapter _packages = new(ComponentIds.SingBox, helper);
    public override IReadOnlyList<ComponentModeSupport> Modes => OperatingSystem.IsLinux() ? _packages.Modes : base.Modes;
    public override async Task<ComponentObservationFacts> ReadFactsAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsLinux()) return await base.ReadFactsAsync(ct);
        var archive = await base.ReadFactsAsync(ct);
        if (archive.State is { Ownership: RuntimeOwnership.Managed } || archive.State?.RecoveryRequired == true)
            return archive with { Problems = [ComponentProblemCodes.ExecutionUnavailable] };
        return (await _packages.ReadFactsAsync(ct)).After(archive);
    }
    public override async Task<ComponentPlanResult> PlanAsync(ComponentPlanRequest request, CancellationToken ct)
    {
        if (!OperatingSystem.IsLinux()) return await base.PlanAsync(request, ct);
        var view = await ReadFactsAsync(ct);
        return view.Problems.Count > 0 ? new ComponentPlanResult(request, view.State, null, view.Problems, []) : await _packages.PlanAsync(request, ct);
    }
    public override async Task<ComponentExecutionResult> ExecuteAsync(ComponentExecuteRequest request, CancellationToken ct)
    {
        if (!OperatingSystem.IsLinux()) return await base.ExecuteAsync(request, ct);
        var plan = await PlanAsync(request.Request, ct);
        return plan.Allowed ? await _packages.ExecuteAsync(request, ct)
            : new ComponentExecutionResult(ComponentId, ComponentExecutionOutcome.Refused, plan.Problems, [], plan.State, null);
    }
}
