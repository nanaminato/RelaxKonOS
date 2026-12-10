using RelaxKonOS.Protocol.Installations;
using RelaxKonOS.Protocol.ManagedRuntimes;
using RelaxKonOS.Protocol.Privileged;
using RelaxKonOS.Server.ManagedRuntimes;
using RelaxKonOS.Server.TaskOrchestration;

namespace RelaxKonOS.Server.Installations;

/// <summary>Uses the existing host ledger; channel secrets and binary paths never enter its request.</summary>
public sealed class SingBoxInstallationService(SingBoxRuntimeService runtime,
    RelaxKonOS.Server.Components.ComponentLifecycleRegistry? components = null,
    RelaxKonOS.Server.Privileged.IPrivilegedOperationTransport? helper = null) : InstallationService<ManagedRuntimeInstallationRequest>
{
    public override InstallationServiceId Id => InstallationServiceId.SingBox;
    public static IReadOnlyList<string> ResourceKeys { get; } = Array.AsReadOnly<string>(["service:SingBox", "runtime:sing-box", .. OperatingSystem.IsLinux() ? new[] { "linux:apt-dpkg" } : Array.Empty<string>()]);
    public override IReadOnlyList<string> Resources => ResourceKeys;
    protected override bool Confirmed(ManagedRuntimeInstallationRequest request) => request.Confirmed;
    protected override bool Supports(InstallationOperationKind kind) => kind is InstallationOperationKind.Install
        or InstallationOperationKind.Upgrade or InstallationOperationKind.Repair or InstallationOperationKind.Rollback
        or InstallationOperationKind.Uninstall;

    protected override void ValidateRequest(InstallationOperationKind kind, ManagedRuntimeInstallationRequest request, string idempotencyKey)
    {
        if (request.Recovery is { } recovery)
        {
            Check(OperatingSystem.IsLinux() && request.FrozenPackage is null && request.Plan is null, InstallationProblemCodes.InvalidRequest);
            ComponentPackageInstallations.ValidateRecovery(ComponentIds.SingBox, kind, recovery);
            return;
        }
        if (request.FrozenPackage is { } package)
        {
            Check(OperatingSystem.IsLinux() && request.Plan is null, InstallationProblemCodes.InvalidRequest);
            ComponentPackageInstallations.Validate(ComponentIds.SingBox, kind, package, idempotencyKey);
            return;
        }
        var plan = request.Plan;
        if (plan is not { RuntimeId: "sing-box", Request: not null })
            throw new InstallationException(InstallationProblemCodes.InvalidRequest, 400);
        var change = kind switch
        {
            InstallationOperationKind.Install => RuntimeChange.Install,
            InstallationOperationKind.Upgrade => RuntimeChange.Update,
            InstallationOperationKind.Repair => RuntimeChange.Repair,
            InstallationOperationKind.Rollback => RuntimeChange.Rollback,
            InstallationOperationKind.Uninstall => RuntimeChange.Uninstall,
            _ => throw new InstallationException(InstallationProblemCodes.NotSupported, 400)
        };
        // Removal is the only change that carries no release; a retained-data default is the request's own field.
        if (change == RuntimeChange.Uninstall)
        {
            if (plan.Release is not null || plan.Request.ReleaseId is not null)
                throw new InstallationException(InstallationProblemCodes.InvalidRequest, 400);
        }
        else if (plan.Release is not { RuntimeId: "sing-box" } release || plan.Request.ReleaseId != release.ReleaseId)
            throw new InstallationException(InstallationProblemCodes.InvalidRequest, 400);
        if (plan.Request.Change != change || plan.Request.InstallationId == Guid.Empty)
            throw new InstallationException(InstallationProblemCodes.InvalidRequest, 400);
        Check(plan.Request.IdempotencyKey == idempotencyKey, InstallationProblemCodes.IdempotencyConflict);
    }

    protected override async Task ExecuteAsync(InstallationOperationKind kind, ManagedRuntimeInstallationRequest options,
        string actor, IInstallationProgress progress, CancellationToken ct)
    {
        if (options.Recovery is { } recovery)
        {
            await ComponentPackageInstallations.ExecuteRecoveryAsync(recovery, progress, helper!, ct);
            return;
        }
        if (options.FrozenPackage is { } package)
        {
            await ComponentPackageInstallations.ExecuteAsync(components!, package, progress, ct);
            return;
        }
        // The Host decides which stages can still be abandoned; it reports that with each stage frame, and
        // this initial one matches its own Preflight.
        await progress.ReportAsync(new InstallationProgress(InstallationStage.Preflight, Cancellable: true), ct);
        try
        {
            var result = progress is ITaskInstallationProgress task
                ? await runtime.ExecuteTaskAsync(progress.OperationId, options.Plan!, task.Authority, ct)
                : await runtime.ExecuteAsync(progress.OperationId, options.Plan!, ct);
            // A cancellation the Host actually performed is its own outcome, not a failure.
            if (result.Outcome == RuntimeSwitchOutcome.Cancelled)
                throw new InstallationCancelledException(result.ProblemCode ?? "runtime.operation_cancelled");
            Check(result.Outcome == RuntimeSwitchOutcome.Succeeded, result.ProblemCode ?? "runtime.operation_failed");
        }
        catch (RuntimeLifecycleException ex) { throw new InstallationException(ex.ProblemCode); }
    }

    /// <summary>
    /// The root transaction survives this worker's token, so a cancellation is delivered to the Host instead.
    /// The worker keeps waiting for the Host's receipt, which is what makes the ledger truthful.
    /// </summary>
    public override bool CooperativeCancel => true;

    public override async Task RequestCancelAsync(InstallationOperationDto operation, CancellationToken ct)
    {
        try { await runtime.RequestCancelAsync(operation.OperationId, ct); }
        catch (RuntimeLifecycleException ex) { throw new InstallationException(ex.ProblemCode); }
    }

    public override async Task<InstallationRecovery> RecoverAsync(InstallationOperationDto operation, CancellationToken ct)
    {
        if (OperatingSystem.IsLinux() && helper is not null)
        {
            var packages = await helper.ExecuteAsync(new PrivilegedOperationRequest(RelaxKonOS.Protocol.Privileged.PrivilegedOperationKind.ComponentPackageQuery, ComponentId: ComponentIds.SingBox, OperationId: operation.OperationId), ct);
            if (packages.ComponentPackage is { } facts && (facts.CommittedOperationId == operation.OperationId || facts.PendingOperationId == operation.OperationId || facts.RecoveryReceipt?.OperationId == operation.OperationId))
                return await ComponentPackageInstallations.RecoverAsync(ComponentIds.SingBox, operation.OperationId, helper, ct, operation.Kind);
        }
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var snapshot = await runtime.QueryAsync(ct, operation.OperationId);
                if (snapshot.Receipt is { } receipt) return FromReceipt(receipt);
                if (snapshot.PendingOperationId is null)
                    return new InstallationRecovery(InstallationOperationState.Interrupted, "runtime.operation_interrupted");
                if (snapshot.PendingOperationId != operation.OperationId)
                    return new InstallationRecovery(InstallationOperationState.Failed, "runtime.recovery_target_conflict");
                var recovered = await runtime.RecoverAsync(Guid.NewGuid(), operation.OperationId, ct);
                if (recovered is not null)
                    return recovered.OperationId == operation.OperationId ? FromReceipt(recovered)
                        : new InstallationRecovery(InstallationOperationState.Failed, "runtime.helper_response_invalid");
            }
            catch (RuntimeLifecycleException ex) when (ex.ProblemCode == "runtime.instance_busy")
            {
                // An OS-held instance lock proves another worker still owns the transaction.
                // Keep its ledger entry active; do not restart it or infer termination from a wait timeout.
                await Task.Delay(250, ct);
            }
            catch (RuntimeLifecycleException ex) { return new InstallationRecovery(InstallationOperationState.Failed, ex.ProblemCode); }
        }
    }

    private static InstallationRecovery FromReceipt(RuntimeSwitchResult result) => result.Outcome switch
    {
        RuntimeSwitchOutcome.Succeeded => new InstallationRecovery(InstallationOperationState.Succeeded),
        RuntimeSwitchOutcome.Interrupted => new InstallationRecovery(InstallationOperationState.Interrupted, result.ProblemCode),
        RuntimeSwitchOutcome.Cancelled => new InstallationRecovery(InstallationOperationState.Interrupted, result.ProblemCode),
        _ => new InstallationRecovery(InstallationOperationState.Failed, result.ProblemCode ?? "runtime.recovery_required")
    };
}
