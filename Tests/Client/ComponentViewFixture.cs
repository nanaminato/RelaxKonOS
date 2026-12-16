using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ManagedRuntimes;

internal static class ComponentViewFixture
{
    public static ComponentStateView Create(string id, ComponentState? state, IReadOnlyList<ComponentModeSupport> modes,
        IReadOnlyList<string> problems, IReadOnlyList<ComponentPinnedArchive>? PinnedArchives = null, long PinRevision = 0,
        Guid? CommittedOperationId = null, Guid? PendingOperationId = null, ComponentInstalledPackage? InstalledPackage = null,
        bool ExternalPackageChange = false, string? RecordedPackageVersion = null)
    {
        var unsupported = problems.Contains(ComponentProblemCodes.PlatformUnsupported);
        var status = state is not null ? ObservationSourceStatus.Succeeded :
            unsupported ? ObservationSourceStatus.Unsupported : ObservationSourceStatus.Failed;
        var summary = ObservationSummary.Create(DateTimeOffset.UnixEpoch,
            [new("fixture", status, state is null ? [new("fixture", unsupported
                ? ComponentProblemCodes.PlatformUnsupported : ComponentProblemCodes.StateUnavailable, false)] : [])]);
        if (state is not null && modes.Count == 0) modes = [new(state.Mode, state.Target.Os, true, null)];
        return new(id, state, modes, problems, PinnedArchives, PinRevision, CommittedOperationId, PendingOperationId,
            InstalledPackage, ExternalPackageChange, RecordedPackageVersion)
        {
            OperationStatus = state?.RecoveryRequired == true ? ComponentOperationStatus.RecoveryRequired
                : PendingOperationId != null ? ComponentOperationStatus.Active : ComponentOperationStatus.None,
            Observation = summary,
            Actions = state is null ? [] : (state.RecoveryRequired ? new[] { "recover" }
                : PendingOperationId != null ? Array.Empty<string>() : new[] { "install", "update", "uninstall", "register" })
                .Select(action => new ComponentActionDecision(state.Mode, new(action,
                    ActionAvailability.RequiresConfirmation, "observation.confirmationRequired"))).ToArray()
        };
    }
}
