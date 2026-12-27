using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.WebServers;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ApplySiteChangeRequest([property: JsonRequired] Guid OperationId,
    [property: JsonRequired] string ReviewId, [property: JsonRequired] SiteChangeIntent Intent);

public enum SiteChangeOutcome
{
    InProgress = 1, Verified, DiskVerified, Rejected, ValidationFailed, Conflict, Restored, Unconfirmed, RecoveryRequired,
    ReconciledCandidate, ReconciledOriginal
}

public sealed record SiteChangeResult([property: JsonRequired] Guid OperationId,
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<SiteChangeOutcome>))] SiteChangeOutcome Outcome,
    [property: JsonRequired] string Stage,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool? Switched,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool? ValidationPassed,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool? ReloadConfirmed,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool? ProbePassed,
    [property: JsonRequired] bool RefreshRequired) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        ObservationGuard.Require(OperationId != Guid.Empty && ObservationGuard.Identifier(Stage)
            && RefreshRequired == (Outcome != SiteChangeOutcome.InProgress)
            && Outcome switch
            {
                SiteChangeOutcome.Verified => Switched == true && ValidationPassed == true
                    && ReloadConfirmed == true && ProbePassed == true,
                SiteChangeOutcome.DiskVerified => Switched == true && ValidationPassed == true
                    && ReloadConfirmed == null && ProbePassed == null,
                // A later local inspection confirms the current state only. It cannot
                // reconstruct dispatch or reload completion after a lost response.
                SiteChangeOutcome.ReconciledCandidate or SiteChangeOutcome.ReconciledOriginal =>
                    Stage == Outcome.ToString() && Switched == null && ValidationPassed == true
                    && ReloadConfirmed == null && ProbePassed != false,
                SiteChangeOutcome.Restored => Switched == true,
                SiteChangeOutcome.ValidationFailed => Switched == false && ValidationPassed == false
                    && ReloadConfirmed == null && ProbePassed == null,
                SiteChangeOutcome.Conflict or SiteChangeOutcome.Rejected => Switched != true,
                SiteChangeOutcome.InProgress or SiteChangeOutcome.Unconfirmed or SiteChangeOutcome.RecoveryRequired => true,
                _ => false
            });
    }
}
