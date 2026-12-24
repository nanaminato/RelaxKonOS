using System.Text.Json.Serialization;

namespace RelaxKonOS.Protocol.WebServers;

// Publication records describe platform intent. A null revision means that the native files
// could not be corroborated. They are never a substitute for the native site inventory.
public sealed record NginxPublicationRecords(IReadOnlyList<WebServerSiteDto> Records, string? Revision);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NginxPublicationIntent(string? ExpectedRevision, UpsertWebServerSiteRequest? Definition,
    string? WithdrawId, DateTimeOffset? WithdrawUpdatedAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NginxPublicationReview(string ReviewId, long ExpiresAtUnixSeconds, string ExpectedRevision,
    string SiteId, string Name, bool Withdraw, bool GrantReadAccess);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NginxPublicationCommit(NginxPublicationIntent Intent, NginxPublicationReview Review, bool Confirmed);

public sealed record NginxPublicationResult(string SiteId, WebServerSiteDto? Record, bool Withdrawn);
