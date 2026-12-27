using System.Text.Json.Serialization;
using RelaxKonOS.Protocol.Common;

namespace RelaxKonOS.Protocol.GatewayProxy;

public enum SquidCommitState { NotSubmitted, Unknown, Published, Restored }
public enum SquidPublishOutcome { Conflict, Denied, Invalid, ConfigurationOnly, Verified, Compensated, Reconcile, ReconciledCandidate, ReconciledOriginal }

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SquidPublishResult(
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<SquidCommitState>))] SquidCommitState Commit,
    [property: JsonRequired, JsonConverter(typeof(ObservationEnumConverter<SquidPublishOutcome>))] SquidPublishOutcome Outcome)
    : IJsonOnDeserialized
{
    public void OnDeserialized() => ObservationGuard.Require(Enum.IsDefined(Commit) && this is
        (SquidCommitState.Published, SquidPublishOutcome.Verified or SquidPublishOutcome.ConfigurationOnly or SquidPublishOutcome.ReconciledCandidate) or
        (SquidCommitState.Restored, SquidPublishOutcome.Compensated or SquidPublishOutcome.ReconciledOriginal) or
        (SquidCommitState.NotSubmitted, SquidPublishOutcome.Conflict or SquidPublishOutcome.Invalid or SquidPublishOutcome.Denied) or
        (_, SquidPublishOutcome.Reconcile));
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SquidListenerSubmission([property: JsonRequired] SquidListenerReport Report,
    [property: JsonRequired] bool Confirmed) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        ObservationGuard.Require(Confirmed && Report?.Outcome == SquidParseOutcome.Accepted);
        Report.OnDeserialized();
        ObservationGuard.Require(OperationId != Guid.Empty);
    }

    // The client knows the receipt key before dispatch, even if the response is lost.
    [JsonIgnore] public Guid OperationId => Guid.ParseExact(Report.ValidationId![..32], "N");
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SquidListenerQuery([property: JsonRequired] Guid OperationId) : IJsonOnDeserialized
{
    public void OnDeserialized() => ObservationGuard.Require(OperationId != Guid.Empty);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SquidListenerReceipt([property: JsonRequired] Guid OperationId,
    [property: JsonRequired] SquidPublishResult Result) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        ObservationGuard.Require(OperationId != Guid.Empty && Result != null);
        Result.OnDeserialized();
    }
}

// Only Core constructs this private Helper command. No native revisions or candidate digests cross HTTP.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SquidListenerCommand([property: JsonRequired] string Scope, SquidListenerCheck? Check = null,
    string? CandidateHash = null, DateTimeOffset? ExpiresAt = null) : IJsonOnDeserialized
{
    public void OnDeserialized()
    {
        ObservationGuard.Require(SquidListenerCheck.Digest(Scope) && (Check == null
            ? CandidateHash == null && ExpiresAt == null
            : SquidListenerCheck.Digest(CandidateHash) && ExpiresAt is { } expiry && expiry != default && expiry.Offset == TimeSpan.Zero));
        Check?.OnDeserialized();
    }
    public override string ToString() => "Squid listener command";
}
