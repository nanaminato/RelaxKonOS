using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;

namespace RelaxKonOS.Server.FileServices;

internal static class ShareObservations
{
    internal static Observation<FileShareItem> Missing(string source, bool unsupported = false) =>
        new(ObservationSummary.Create(DateTimeOffset.UtcNow,
            [new(source, unsupported ? ObservationSourceStatus.Unsupported : ObservationSourceStatus.Failed,
                [new(source, unsupported ? "unsupported" : "unavailable", !unsupported)])]), []);

    internal static FileShareItem Item(string provider, FileShareDto share, ShareOwnershipEvidence ownership,
        string? revision, bool readable, bool complete, bool permissionsLossless = false)
    {
        var decision = !complete || !readable || ownership is ShareOwnershipEvidence.Unknown or ShareOwnershipEvidence.Pending
            ? ActionAvailability.Unknown
            : !share.Managed || share.Drifted || !permissionsLossless ? ActionAvailability.Denied : ActionAvailability.RequiresConfirmation;
        var reason = decision switch
        {
            ActionAvailability.Unknown => "evidence_incomplete",
            ActionAvailability.Denied when !permissionsLossless => "permissions_not_representable",
            ActionAvailability.Denied => "ownership_unconfirmed",
            _ => "host_elevation"
        };
        // Observation-local key, never accepted as a mutation grant.
        return new(new(provider, Guid.NewGuid().ToString("N"), provider, revision, share,
            [new("edit", decision, reason), decision != ActionAvailability.Unknown
                ? new("remove", ActionAvailability.Denied, "creation_continuity_unverified")
                : new("remove", decision, reason)]), ownership, readable);
    }
}
