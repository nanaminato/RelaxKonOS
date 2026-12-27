using System.Text.Json.Serialization;

namespace RelaxKonOS.Protocol.WebServers;

// Publication records describe platform intent. A null revision means that the native files
// could not be corroborated. They are never a substitute for the native site inventory.
public sealed record NginxPublicationRecords(IReadOnlyList<WebServerSiteDto> Records, string? Revision)
{
    [JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public Guid? PendingOperationId { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NginxPublicationIntent(string? ExpectedRevision, UpsertWebServerSiteRequest? Definition,
    string? WithdrawId, DateTimeOffset? WithdrawUpdatedAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NginxPublicationReview([property: JsonRequired] Guid OperationId, string ReviewId, long ExpiresAtUnixSeconds, string ExpectedRevision,
    string SiteId, string Name, bool Withdraw, bool GrantReadAccess);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NginxPublicationCommit(NginxPublicationIntent Intent, NginxPublicationReview Review, bool Confirmed);

public sealed record NginxPublicationResult([property: JsonRequired] Guid OperationId, string SiteId, WebServerSiteDto? Record, bool Withdrawn);

// Metadata only. Acknowledging the observed disk state never proves a previous reload.
public sealed record NginxPublicationReceipt([property: JsonRequired] Guid OperationId,
    [property: JsonRequired] string Outcome, [property: JsonRequired] bool Withdrawn,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] DateTimeOffset? UpdatedAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AcknowledgeNginxPublication(string ExpectedRevision, bool Confirmed);
