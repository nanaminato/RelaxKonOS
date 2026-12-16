using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.FileServices;

public enum ShareOperationStage
{
    Prepared = 1, Dispatching, NativeCommitted, Verified, ConfigurationOnly, Compensated,
    Conflict, Rejected, Unknown, ReconciliationRequired
}

public enum ShareRecoveryObservation { None = 1, Before, ExpectedAfter, Different, Missing, Unavailable }

public enum ShareRecordState { Pending = 1, NotRequired, Recorded, Failed }
public enum ShareVerificationState { Pending = 1, ConfigurationOnly, Verified, Failed, Unknown }

public sealed record ShareChangeResult(
    [property: JsonRequired] Guid OperationId,
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<ShareOperationStage>))]
    ShareOperationStage Stage,
    [property: JsonRequired, JsonIgnore(Condition = JsonIgnoreCondition.Never)] bool? NativeCommitted,
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<ShareRecordState>))]
    ShareRecordState LedgerState,
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<ShareRecordState>))]
    ShareRecordState AuditState,
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<ShareVerificationState>))]
    ShareVerificationState VerificationState,
    [property: JsonRequired] bool Reobserve,
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<ShareRecoveryObservation>))]
    ShareRecoveryObservation RecoveryObservation = ShareRecoveryObservation.None);
