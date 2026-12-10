using RelaxKonOS.Protocol.ManagedRuntimes;
using RelaxKonOS.Server.ManagedRuntimes;

namespace RelaxKonOS.Server.Components;

/// <summary>
/// Observes and plans through the mihomo publication-aware domain service. Execution stays with
/// its installation/removal/configuration coordinators, which own publication and credentials.
/// </summary>
public sealed class MihomoComponentAdapter(MihomoRuntimePublicationReader runtime,
    RelaxKonOS.Server.Proxy.IProxyRuntimeManager statusReader, RelaxKonOS.Server.Privileged.IPrivilegedOperationTransport helper,
    Func<string?, RuntimePlanRequest, CancellationToken, Task<RuntimePlanResult>> planArchive)
    : ArchiveComponentAdapter(RelaxKonOS.Protocol.ManagedRuntimes.ComponentIds.Mihomo, runtime.ObserveAsync, planArchive)
{
    private readonly HostPackageComponentAdapter _packages = new("mihomo", helper);
    public override IReadOnlyList<RelaxKonOS.Protocol.ManagedRuntimes.ComponentModeSupport> Modes => OperatingSystem.IsLinux()
        ? [.. _packages.Modes, new ComponentModeSupport(RelaxKonOS.Protocol.ManagedRuntimes.ComponentSourceMode.ManagedArchive, "linux", true, null)]
        : base.Modes;
    public override async Task<ComponentPlanResult> PlanAsync(ComponentPlanRequest request, CancellationToken ct)
    {
        if (!OperatingSystem.IsLinux()) return await base.PlanAsync(request, ct);
        var view = await StateAsync(ct);
        return view.Problems.Count > 0 ? new ComponentPlanResult(request, view.State, null, view.Problems, []) : await _packages.PlanAsync(request, ct);
    }
    public override async Task<ComponentExecutionResult> ExecuteAsync(ComponentExecuteRequest request, CancellationToken ct)
    {
        if (!OperatingSystem.IsLinux()) return await base.ExecuteAsync(request, ct);
        var plan = await PlanAsync(request.Request, ct);
        return plan.Allowed ? await _packages.ExecuteAsync(request, ct)
            : new ComponentExecutionResult(ComponentId, ComponentExecutionOutcome.Refused, plan.Problems, [], plan.State, null);
    }
    public override async Task<RelaxKonOS.Protocol.ManagedRuntimes.ComponentStateView> StateAsync(CancellationToken ct)
    {
        if (OperatingSystem.IsLinux())
        {
            var archive = await base.StateAsync(ct);
            if (archive.State is { Ownership: RelaxKonOS.Protocol.ManagedRuntimes.RuntimeOwnership.Managed } || archive.State?.RecoveryRequired == true)
                return archive with { Problems = [RelaxKonOS.Protocol.ManagedRuntimes.ComponentProblemCodes.ExecutionUnavailable] };
            // An official release archive installed here is a real managed installation even though
            // it was not reached through the signed runtime-source path.
            if (await OfficialInstallationAsync(ct) is { } installed) return installed;
            return await _packages.StateAsync(ct);
        }
        if (!OperatingSystem.IsWindows()) return await base.StateAsync(ct);
        var status = await statusReader.GetAsync("mihomo", ct);
        var ownership = status.IntegrityVerified ? RelaxKonOS.Protocol.ManagedRuntimes.RuntimeOwnership.Managed
            : status.State == RelaxKonOS.Protocol.Proxy.ProxyRuntimeState.NotInstalled ? RelaxKonOS.Protocol.ManagedRuntimes.RuntimeOwnership.Absent
            : RelaxKonOS.Protocol.ManagedRuntimes.RuntimeOwnership.Unknown;
        return new ComponentStateView(ComponentId, new ComponentState(ComponentId, Environment.MachineName, ComponentRevision.Of(status.Version, status.State.ToString()), ownership,
            RelaxKonOS.Protocol.ManagedRuntimes.ComponentSourceMode.ManagedArchive,
            new RuntimeTarget("windows", System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(), null, null,
                RelaxKonOS.Protocol.ManagedRuntimes.RuntimeInstallMode.Archive, "scm"), status.Version, false), Modes, []);
    }

    /// <summary>
    /// The official release archive is installed by the proxy runtime manager into its own engine
    /// layout, not through the publication ledger, so the ledger cannot describe it. Reading it back
    /// from that manager keeps "installed" an observed fact rather than an inference.
    /// </summary>
    private async Task<RelaxKonOS.Protocol.ManagedRuntimes.ComponentStateView?> OfficialInstallationAsync(CancellationToken ct)
    {
        var status = await statusReader.GetAsync(ComponentId, ct);
        if (status.Mode != RelaxKonOS.Protocol.Proxy.ProxyRuntimeMode.Managed || !status.IntegrityVerified
            || string.IsNullOrEmpty(status.Version)) return null;
        return new ComponentStateView(ComponentId, new ComponentState(ComponentId, Environment.MachineName,
            ComponentRevision.Of(status.Version, status.State.ToString()),
            RelaxKonOS.Protocol.ManagedRuntimes.RuntimeOwnership.Managed,
            RelaxKonOS.Protocol.ManagedRuntimes.ComponentSourceMode.ManagedArchive,
            new RuntimeTarget("linux", System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(), null, null,
                RelaxKonOS.Protocol.ManagedRuntimes.RuntimeInstallMode.Archive, "systemd"), status.Version, false), Modes, []);
    }
}
