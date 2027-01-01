using RelaxKonOS.ManagedRuntimes;
using RelaxKonOS.Protocol.ManagedRuntimes;
using RelaxKonOS.Protocol.Proxy;
using RelaxKonOS.Server.ManagedRuntimes;

namespace RelaxKonOS.Server.Proxy.Mihomo;

/// <summary>Shared current-identity checks. Caller must hold the publication gate.</summary>
internal static class MihomoManagedPublicationVerification
{
    internal static async Task<RuntimeInstallationSnapshot> VerifyAsync(IProxyPlatformPaths paths,
        IProxyControllerSecretStore controllerSecrets, IMihomoRuntimeReceiptReader? managedRuntime,
        MihomoPublicationState state, CancellationToken ct, bool allowRetainedRemoval = false)
    {
        if (managedRuntime is null || state.Published is null || state.Pending is not null)
            throw new RuntimePolicyException("runtime.publication_unconfirmed");
        // ReadExisting never repairs or regenerates a revoked credential.
        if (await controllerSecrets.ReadExistingAsync(ct) != state.Published.ControllerSecret)
            throw new RuntimePolicyException("runtime.credentials_revoked");
        if (await new MihomoPublicationFiles(paths).IdentityAsync(ct) != state.Identity)
            throw new RuntimePolicyException("runtime.configuration_drift");
        var observed = await managedRuntime.QueryHelperAsync(ct);
        if (allowRetainedRemoval && observed.Installation.Ownership == RuntimeOwnership.Absent
            && state.LastRemoval is { Confirmed: true } removal)
        {
            var removed = await managedRuntime.QueryHelperAsync(ct, removal.OperationId);
            if (MatchesRetainedRemoval(state, removal.OperationId, removed)) return removed;
        }
        if (observed.Installation.Ownership != RuntimeOwnership.Managed || observed.ActiveRevisionId is null
            || observed.PendingOperationId is not null || observed.Installation.RecoveryRequired || observed.ConfigurationIdentity != state.Identity)
            throw new RuntimePolicyException("runtime.publication_unconfirmed");
        return observed;
    }

    // A subsequent TUN start/stop can advance the runtime state revision.
    // The committed publication, active binary and configuration must still agree.
    internal static bool MatchesTunPublication(MihomoPublicationState state, RuntimeInstallationSnapshot observed) =>
        state.Published?.NetworkTransitionRequired == true && state.Pending is null &&
        state.LastOperationId is Guid publication && observed.Installation is
            { RuntimeId: "mihomo", Ownership: RuntimeOwnership.Managed, RecoveryRequired: false } &&
        observed.PendingOperationId is null && observed.PendingStage is null && observed.ProblemCode is null &&
        observed.MihomoTunPublicationId == publication && observed.MihomoTunRunning.HasValue &&
        observed.CommitWitness is { } proof && RuntimeCommitWitnessRules.BoundToSnapshot(proof, observed) &&
        proof.OperationId == publication && proof.ActiveRevisionId == observed.ActiveRevisionId &&
        proof.Installation.ActiveReleaseId == observed.Installation.ActiveReleaseId &&
        proof.MeasuredVersion == observed.MeasuredVersion &&
        proof.ConfigurationIdentity == state.Identity && observed.ConfigurationIdentity == state.Identity;

    internal static bool MatchesRetainedRemoval(MihomoPublicationState state, Guid operationId,
        RuntimeInstallationSnapshot removed) => removed.Installation.RuntimeId == "mihomo"
        && removed.Installation.Ownership == RuntimeOwnership.Absent && removed.PendingOperationId is null
        && removed.ProblemCode is null && removed.ConfigurationIdentity == state.Identity
        && removed.MihomoTunPublicationId is null && removed.Receipt?.OperationId == operationId
        && RuntimeCommitWitnessRules.Matches(removed.CommitWitness, removed);
}
