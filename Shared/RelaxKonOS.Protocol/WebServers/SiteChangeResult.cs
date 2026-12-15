using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.WebServers;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApplySiteChangeRequest([property: JsonRequired] Guid OperationId,
    [property: JsonRequired] string ReviewId, [property: JsonRequired] SiteChangeIntent Intent);

public enum SiteChangeOutcome
{
    InProgress = 1, Verified, DiskVerified, Rejected, Conflict, Restored, Unconfirmed, RecoveryRequired
}

public sealed record SiteChangeResult([property: JsonRequired] Guid OperationId,
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<SiteChangeOutcome>))] SiteChangeOutcome Outcome,
    [property: JsonRequired] string Stage,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool? Switched,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool? ValidationPassed,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool? ReloadConfirmed,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool? ProbePassed,
    [property: JsonRequired] bool RefreshRequired);
