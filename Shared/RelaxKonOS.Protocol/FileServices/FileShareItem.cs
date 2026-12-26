using System.Text.Json;
using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.FileServices;

public enum ShareOwnershipEvidence { Unknown = 1, NoRecord, Recorded, Pending, DedicatedFile }

public sealed record FileShareItem(
    [property: JsonRequired] ObservedResource<FileShareDto> Resource,
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<ShareOwnershipEvidence>))]
    ShareOwnershipEvidence Ownership,
    [property: JsonRequired] bool SharePermissionsReadable,
    ShareAclSummary? ShareAcl = null) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        if (Resource?.Value is not { Permissions: not null } share || string.IsNullOrWhiteSpace(share.Id)
            || string.IsNullOrWhiteSpace(share.Name) || !Enum.IsDefined(Ownership)
            || share.Permissions.Any(p => p is null)
            || (share.Managed && Ownership is ShareOwnershipEvidence.Unknown or ShareOwnershipEvidence.NoRecord))
            throw new JsonException("Invalid share observation.");
    }
}

public static class ShareReviewCoverage
{
    // Only the ordinary access assessment may be missing. Changing access also requires a
    // separately validated host policy. Never infer effective user rights from this coverage.
    public static bool CoversSambaDiskProperties(ObservationSummary summary) =>
        summary is { Outcome: ObservationOutcome.Partial, Sources: [{ SourceId: "samba.disk",
            Status: ObservationSourceStatus.Succeeded, Issues: [{ SourceId: "samba.disk", Code: "effective_access_unverified" }] }] };
}
