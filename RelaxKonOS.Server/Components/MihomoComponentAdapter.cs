using RelaxKonOS.Protocol.ManagedRuntimes;
using RelaxKonOS.Server.ManagedRuntimes;

namespace RelaxKonOS.Server.Components;

/// <summary>
/// Observes and plans through the mihomo publication-aware domain service. Execution stays with
/// its installation/removal/configuration coordinators, which own publication and credentials.
/// </summary>
public sealed class MihomoComponentAdapter(MihomoRuntimePublicationReader runtime,
    Func<CancellationToken, Task<(RuntimeOwnership Ownership, string? Version)>> observeOfficial,
    RelaxKonOS.Server.Privileged.IPrivilegedOperationTransport helper,
    Func<string?, RuntimePlanRequest, CancellationToken, Task<RuntimePlanResult>> planArchive)
    : ArchiveComponentAdapter(RelaxKonOS.Protocol.ManagedRuntimes.ComponentIds.Mihomo, runtime.ObserveAsync, planArchive, runtime.ObserveComponentAsync)
{
    private readonly HostPackageComponentAdapter _packages = new("mihomo", helper);
    public override IReadOnlyList<RelaxKonOS.Protocol.ManagedRuntimes.ComponentModeSupport> Modes => OperatingSystem.IsLinux()
        ? [.. _packages.Modes, new ComponentModeSupport(RelaxKonOS.Protocol.ManagedRuntimes.ComponentSourceMode.ManagedArchive, "linux", true, null)]
        : base.Modes;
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
    public override async Task<ComponentObservationFacts> ReadFactsAsync(CancellationToken ct)
    {
        if (OperatingSystem.IsLinux())
        {
            var archive = await base.ReadFactsAsync(ct);
            if (archive.State is { Ownership: RelaxKonOS.Protocol.ManagedRuntimes.RuntimeOwnership.Managed } || archive.State?.RecoveryRequired == true)
                return archive with { Problems = [RelaxKonOS.Protocol.ManagedRuntimes.ComponentProblemCodes.ExecutionUnavailable] };
            // An official release archive installed here is a real managed installation even though
            // it was not reached through the signed runtime-source path.
            var official = await OfficialInstallationAsync(ct);
            if (official.State is { Ownership: RuntimeOwnership.Managed or RuntimeOwnership.External } or { ActiveVersion: not null })
                return official.After(archive);
            return (await _packages.ReadFactsAsync(ct)).After(official.After(archive));
        }
        if (!OperatingSystem.IsWindows()) return await base.ReadFactsAsync(ct);
        return await OfficialInstallationAsync(ct);
    }

    private async Task<ComponentObservationFacts> OfficialInstallationAsync(CancellationToken ct)
    {
        var (ownership, version) = await observeOfficial(ct);
        var target = new RuntimeTarget(ComponentPlatforms.Name,
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(),
            null, null, RuntimeInstallMode.Archive, OperatingSystem.IsWindows() ? "scm" : "systemd");
        var state = new ComponentState(ComponentId, Environment.MachineName,
            ComponentRevision.Of(version, ownership.ToString()), ownership, ComponentSourceMode.ManagedArchive,
            target, version, false);
        return new ComponentObservationFacts(ComponentId, state, Modes,
            ownership == RuntimeOwnership.Unknown ? [ComponentProblemCodes.StateUnavailable] : []).From("officialEngine");
    }
}
