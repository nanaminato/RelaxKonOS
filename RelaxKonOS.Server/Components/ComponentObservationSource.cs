using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.ManagedRuntimes;

namespace RelaxKonOS.Server.Components;

/// <summary>Classify one attempted source. An absent package is a fact, not a failed read.</summary>
internal static class ComponentObservationSource
{
    public static ObservationSource Describe(string id, ComponentObservationFacts facts)
    {
        if (facts.State is null)
        {
            if (facts.Problems is [ComponentProblemCodes.PlatformUnsupported])
                return new(id, ObservationSourceStatus.Unsupported,
                    [new(id, ComponentProblemCodes.PlatformUnsupported, false)]);
            // A missing provider or an unknown error cannot prove platform incompatibility.
            var code = facts.Problems.Contains(ComponentProblemCodes.PackageIndexUnavailable)
                ? ComponentProblemCodes.PackageIndexUnavailable : ComponentProblemCodes.StateUnavailable;
            return new(id, ObservationSourceStatus.Failed, [new(id, code, true)]);
        }

        List<ObservationIssue> gaps = [];
        if (facts.State.Ownership == RuntimeOwnership.Unknown)
            gaps.Add(new(id, "observation.insufficientEvidence", false));
        foreach (var problem in facts.Problems.Distinct(StringComparer.Ordinal))
        {
            if (problem is ComponentProblemCodes.StateUnavailable or ComponentProblemCodes.PackageIndexUnavailable)
                gaps.Add(new(id, problem, true));
            if (problem is ComponentProblemCodes.PlatformUnsupported)
                gaps.Add(new(id, "observation.identityConflict", false));
        }
        return new(id, ObservationSourceStatus.Succeeded, gaps);
    }
}
