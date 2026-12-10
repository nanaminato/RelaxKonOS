using RelaxKonOS.ManagedRuntimes;
using RelaxKonOS.Protocol.ManagedRuntimes;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Server.Proxy;
using RelaxKonOS.Server.Proxy.Mihomo;
using RelaxKonOS.Server.Residency;
using RelaxKonOS.ServerModule.Abstractions;

namespace RelaxKonOS.Server.ManagedRuntimes;

/// <summary>One named recovery across native transactions and the Server publication commit.</summary>
public sealed class MihomoRuntimeRecoveryService(MihomoPublicationStore store, MihomoRuntimeService runtime,
    IMihomoConfigurationPublicationRecovery configuration, MihomoInstallationPublicationService installation,
    MihomoRemovalPublicationService removal, IProxyProfileRepository? profiles = null,
    MihomoSettingsPublicationFiles? settingsFiles = null, IProxyWorkLeaseSource? workLeases = null)
{
    public async Task<RuntimeSwitchResult> RetryAsync(Guid operationId, CancellationToken ct, Action<IModuleWorkLease>? acceptLease = null)
    {
        if (operationId == Guid.Empty) throw new RuntimeLifecycleException("runtime.request_invalid");
        await store.Gate.WaitAsync(ct);
        IModuleWorkLease? work = null;
        try
        {
            var state = await store.ReadAsync(ct);
            if (state.DirectCompensationReceipt(operationId) is { } compensated) return compensated;
            if (state.SubscriptionActivationCompletions?.GetValueOrDefault(operationId) is { } activation)
                return activation.Confirmed
                    ? new RuntimeSwitchResult(operationId, RuntimeSwitchOutcome.Succeeded, null)
                    : new RuntimeSwitchResult(operationId, RuntimeSwitchOutcome.Failed, ProxyProblemCodes.ConfigApplyFailed);
            if (state.HasDirectCompletion(operationId))
                return new RuntimeSwitchResult(operationId, RuntimeSwitchOutcome.Succeeded, null);
            if (state.DirectReload is { } direct)
            {
                if (direct.OperationId != operationId) throw new RuntimeLifecycleException("runtime.recovery_target_conflict");
                try { return await store.RecoverDirectReloadUnderGateAsync(state, profiles, ct, settingsFiles); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { throw new RuntimeLifecycleException("runtime.publication_recovery_failed"); }
            }
            if (state.Pending is not { } pending)
                return await runtime.RecoverUnderGateAsync(Guid.NewGuid(), operationId, CancellationToken.None)
                    ?? throw new RuntimeLifecycleException("runtime.recovery_absent");
            if (pending.OperationId != operationId) throw new RuntimeLifecycleException("runtime.recovery_target_conflict");
            work = pending.ConfigurationPlan is not null && pending.TunIntent is not null
                ? await (workLeases ?? throw new RuntimePolicyException("runtime.publication_work_unavailable")).AcquireAsync(CancellationToken.None)
                : null;
            if (work is not null && acceptLease is not null)
            {
                acceptLease(work);
                work = null;
            }
            var result = pending.RemovalPlan is not null ? await removal.RecoverUnderGateAsync(state, CancellationToken.None)
                : pending.InstallationPlan is not null ? await installation.RecoverUnderGateAsync(state, CancellationToken.None)
                : pending.ConfigurationPlan is not null ? await configuration.RecoverUnderGateAsync(state, CancellationToken.None)
                : throw new RuntimeLifecycleException("runtime.installation_publication_required");
            switch (result.Outcome)
            {
                // This is the combined recovery result, not a fabricated Helper receipt.
                case MihomoPublicationOutcome.Confirmed:
                    return new RuntimeSwitchResult(operationId, RuntimeSwitchOutcome.Succeeded, null);
                case MihomoPublicationOutcome.RecoveryRequired:
                    return new RuntimeSwitchResult(operationId, RuntimeSwitchOutcome.RecoveryRequired, result.Receipt?.ProblemCode ?? "runtime.publication_unconfirmed");
            }

            if (pending.Profile?.ActivationSubscriptionId is not null)
                return new RuntimeSwitchResult(operationId, RuntimeSwitchOutcome.Failed, ProxyProblemCodes.ConfigApplyFailed);
            return result.Receipt ?? new RuntimeSwitchResult(operationId, RuntimeSwitchOutcome.Failed, "runtime.operation_not_started");
        }
        catch (RuntimePolicyException ex) { throw new RuntimeLifecycleException(ex.ProblemCode); }
        finally
        {
            store.Gate.Release();
            work?.Dispose();
        }
    }
}
