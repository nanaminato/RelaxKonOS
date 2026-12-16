using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ManagedRuntimes;

namespace RelaxKonOS.Server.Components;

/// <summary>Per-read native facts. Adapters never carry claims, UI decisions or a previous caller's view.</summary>
public sealed record ComponentObservationFacts(string ComponentId, ComponentState? State,
    IReadOnlyList<ComponentModeSupport> Modes, IReadOnlyList<string> Problems,
    IReadOnlyList<ComponentPinnedArchive>? PinnedArchives = null, long PinRevision = 0,
    Guid? CommittedOperationId = null, Guid? PendingOperationId = null,
    ComponentInstalledPackage? InstalledPackage = null, bool ExternalPackageChange = false,
    string? RecordedPackageVersion = null)
{
    public IReadOnlyList<ObservationSource> Sources { get; init; } = [];
    internal ComponentOperationStatus? VerifiedOperation { get; init; }
    internal ComponentOperationStatus OperationStatus => VerifiedOperation ??
        (PendingOperationId != null || State?.RecoveryRequired == true
            ? ComponentOperationStatus.ReviewRequired : ComponentOperationStatus.None);

    internal ComponentObservationFacts From(string sourceId) =>
        this with { Sources = [ComponentObservationSource.Describe(sourceId, this)] };

    // A later provider cannot prove absence when a higher-priority provider failed.
    internal ComponentObservationFacts After(ComponentObservationFacts prior)
    {
        var sources = prior.Sources.Concat(Sources).ToArray();
        var uncertain = prior.Sources.Any(s => s.Status != ObservationSourceStatus.Succeeded || s.Issues.Count != 0);
        if (!uncertain) return this with { Sources = sources };
        return this with
        {
            Sources = sources,
            State = State is null ? null : State with { Ownership = RuntimeOwnership.Unknown },
            Problems = Problems.Append(ComponentProblemCodes.StateUnavailable).Distinct().ToArray()
        };
    }

    internal ComponentStateView Project(string requestedId, DateTimeOffset observedAt, bool manage)
    {
        // The archive Helper verifies its machine identity hash against the ledger.
        // Native packages and official engines use the OS machine name instead.
        var archiveIdentity = State?.Mode == ComponentSourceMode.ManagedArchive
            && Sources is [{ SourceId: "runtimeArchive" }];
        if (ComponentId != requestedId || State is not null && (State.ComponentId != requestedId
            || string.IsNullOrWhiteSpace(State.HostId)
            || !archiveIdentity && !string.Equals(State.HostId, Environment.MachineName, StringComparison.Ordinal)))
            throw new ComponentLifecycleException(ComponentProblemCodes.StateUnavailable);
        var summary = ObservationSummary.Create(observedAt, Sources);
        var view = new ComponentStateView(ComponentId,
            summary.Outcome is ObservationOutcome.Unsupported or ObservationOutcome.Unavailable ? null : State,
            Modes, Problems, PinnedArchives, PinRevision, CommittedOperationId, PendingOperationId, InstalledPackage,
            ExternalPackageChange, RecordedPackageVersion)
        {
            OperationStatus = OperationStatus,
            Observation = summary,
            Actions = ComponentActionPolicy.Evaluate(this, summary, manage)
        };
        view.OnDeserialized();
        return view;
    }
}
