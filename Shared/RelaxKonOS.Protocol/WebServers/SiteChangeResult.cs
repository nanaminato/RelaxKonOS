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
        // A lost Helper response has no stage evidence. Core checkpoints instead
        // describe the last persisted dispatch or the failure being compensated.
        var none = Switched == null && ValidationPassed == null && ReloadConfirmed == null && ProbePassed == null;
        var failed = Switched == true && (ValidationPassed, ReloadConfirmed, ProbePassed) is
            (false, null, null) or (true, false, null) or (true, true, false);
        var stageMatches = Stage switch
        {
            "Preparing" or "Switching" => none,
            "Switched" => Switched == true && ValidationPassed == null && ReloadConfirmed == null && ProbePassed == null,
            "Reloading" => Switched == true && ValidationPassed == true && ReloadConfirmed == null && ProbePassed == null,
            "Reloaded" => Switched == true && ValidationPassed == true && ReloadConfirmed == true && ProbePassed == null,
            "Restoring" or "RestoredDisk" or "RestoringService" => failed,
            _ => false
        };
        ObservationGuard.Require(OperationId != Guid.Empty && RefreshRequired == (Outcome != SiteChangeOutcome.InProgress)
            && Outcome switch
            {
                SiteChangeOutcome.InProgress => stageMatches,
                SiteChangeOutcome.Unconfirmed => Stage == "Unconfirmed" ? none :
                    stageMatches && Stage is "Switching" or "Reloading" or "RestoringService",
                SiteChangeOutcome.RecoveryRequired => Stage == "RecoveryRequired" ? none :
                    stageMatches && Stage is "Switched" or "Reloaded" or "Restoring" or "RestoredDisk",
                _ when Stage != Outcome.ToString() => false,
                SiteChangeOutcome.Verified => Switched == true && ValidationPassed == true
                    && ReloadConfirmed == true && ProbePassed == true,
                SiteChangeOutcome.DiskVerified => Switched == true && ValidationPassed == true
                    && ReloadConfirmed == null && ProbePassed == null,
                // A later local inspection cannot reconstruct the original dispatch.
                SiteChangeOutcome.ReconciledCandidate or SiteChangeOutcome.ReconciledOriginal =>
                    Switched == null && ValidationPassed == true && ReloadConfirmed == null && ProbePassed != false,
                SiteChangeOutcome.Restored => failed,
                SiteChangeOutcome.ValidationFailed => Switched == false && ValidationPassed == false
                    && ReloadConfirmed == null && ProbePassed == null,
                // Recovery before dispatch can reject an operation with no exchange result.
                SiteChangeOutcome.Rejected when none => true,
                SiteChangeOutcome.Conflict or SiteChangeOutcome.Rejected => Switched == false && ValidationPassed == null
                    && ReloadConfirmed == null && ProbePassed == null,
                _ => false
            });
    }
}
