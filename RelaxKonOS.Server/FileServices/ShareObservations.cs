using RelaxKonOS.Protocol.Common;
using RelaxKonOS.Protocol.FileServices;

namespace RelaxKonOS.Server.FileServices;

internal static class ShareObservations
{
    internal static Observation<FileShareItem> Missing(string source, bool unsupported = false) =>
        new(ObservationSummary.Create(DateTimeOffset.UtcNow,
            [new(source, unsupported ? ObservationSourceStatus.Unsupported : ObservationSourceStatus.Failed,
                [new(source, unsupported ? "unsupported" : "unavailable", !unsupported)])]), []);

    internal static bool MatchesRetained(IReadOnlyList<FileShareItem> expected, Observation<FileShareItem> current,
        string revision)
    {
        if (!ShareReviewCoverage.CoversSambaDiskProperties(current.Summary) ||
            current.Items.Count != expected.Count) return false;
        for (var i = 0; i < expected.Count; i++)
        {
            var before = expected[i];
            var after = current.Items[i];
            var value = after.Resource.Value;
            if (after.Resource.ProviderId != "samba.disk" || after.Resource.Revision != revision ||
                after.Ownership != before.Ownership || after.SharePermissionsReadable != before.SharePermissionsReadable ||
                after.ShareAcl != before.ShareAcl || !value.Permissions.SequenceEqual(before.Resource.Value.Permissions) ||
                value with { Permissions = before.Resource.Value.Permissions } != before.Resource.Value) return false;
        }
        return true;
    }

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
