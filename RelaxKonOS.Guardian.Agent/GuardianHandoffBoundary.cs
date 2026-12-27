namespace RelaxKonOS.Guardian.Agent;

// --- C05 ProcessGuardian ---
internal enum GuardianOwnershipKind { NativeService = 1, IndependentAgent = 2 }
internal sealed record GuardianWorkloadSummary(string WorkloadId, GuardianOwnershipKind Ownership, string ActiveExecutorId, bool SurvivesPlatformStop);

internal static class GuardianHandoffBoundary
{
    internal static bool CanClaimExclusiveControl(GuardianWorkloadSummary workload, string candidateExecutorId, bool previousStopped) =>
        workload.Ownership == GuardianOwnershipKind.IndependentAgent &&
        !string.IsNullOrWhiteSpace(candidateExecutorId) &&
        (workload.ActiveExecutorId == candidateExecutorId || previousStopped);
}

internal sealed record GuardianControllerLease(FileStream Handle)
{
    internal bool Owns(string directory) => Handle.CanWrite && !Handle.SafeFileHandle.IsClosed &&
        Handle.Name == Path.GetFullPath(Path.Combine(directory, ".owner.lock"));
}
